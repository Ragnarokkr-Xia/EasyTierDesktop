# EasyTier Desktop Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build a C#/.NET 11 desktop EasyTier client with an AwAUI GUI, a new FFI-based backend process, local network management, runtime views, and EasyTier Config Server support.

**Architecture:** `EasyTierDesktop.App` (AwAUI + AwA.Arc controls) talks over a local length-prefixed JSON socket to `EasyTierDesktop.Backend`, which owns SQLite/config storage and embeds EasyTier through `libeasytier_ffi` 2.7.1. Shared wire DTOs live in `EasyTierDesktop.Contracts`.

**Tech Stack:** .NET 11, AwAUI 0.3.3 (Desktop.App, Markup, Headless tests) + AwA.Arc `AwAUI.Arc` 0.3.2 (controls, icons via `ArcIcons`), Microsoft.Data.Sqlite 10.0.16, Tomlyn 2.11.6, xUnit 2.9.3, native `libeasytier_ffi` 2.7.1.

**Spec:** `docs/superpowers/specs/2026-12-22-easytier-desktop-design.md`

## Global Constraints

- All projects target `net11.0`; no Qt, no `qtet-daemon`, no JSON-RPC socket protocol.
- Backend embeds FFI v2.7.1 from `https://github.com/710850609/easytier-ffi`; ABI baseline is EasyTier upstream tag v2.7.1.
- No `qtet://` config URLs, no `field_mapping.json`, no favorite/favorites page or table, no bundled public servers list.
- UI is AwAUI-native using **AwA.Arc** controls (`AwAUI.Arc` 0.3.2, namespace `AwA.Arc`), not a pixel copy of QtEasyTier and not Shadcn/Fluent controls; four pages: Network, Logs, Config Server, Settings.
- Arc startup sequence: `ArcTheme.Register(); ArcControls.Register();` in `Application.Initialize()`, `ArcTheme.Attach(root)` on mount, appearance via `ArcTheme.Apply(t => t.Dark(...))`; icons via `ArcIcons`.
- Config Server-managed instances are read-only, never persisted as local configs; `autoConnect` is independent of Connect/Disconnect.
- Secrets and token-bearing Config Server URLs never appear in logs/events; `settings.json` mode `0600` on Unix.
- All FFI calls go through `IFfiRuntime`; the native callback never calls FFI directly.
- Working directory: repository root. Keep commits local.

## Review Focus

1. FFI callback arriving during disconnect/shutdown/idle: no FFI calls from callback thread, no deadlock, no stale remote entry resurrected.
2. Partial, coalesced, zero-length, oversized, or malformed IPC input and protocol-mismatch first frame: clean error, connection closes only when required, backend stays alive.
3. Instance failure after start returns success (TUN permission, bad config, name collision): transitions to Error, reconnect cache cleared, message visible, delete still works.
4. Config Server run/delete events racing with local configs and out-of-order delivery: local instance wins name collisions, remote list stays consistent, remote operations rejected with `readonly_instance`.
5. Missing native library, corrupted settings/DB, or malformed persisted config: backend still starts, non-FFI features work, clear `ffi_unavailable`/validation errors, defaults normalized.

---

### Task 1: Solution scaffold, wire contracts, framing

**Files:**
- Create: `Directory.Build.props`, `Directory.Packages.props`, `.gitignore`, `EasyTierDesktop.slnx`
- Create: `src/EasyTierDesktop.Contracts/EasyTierDesktop.Contracts.csproj`
- Create: `src/EasyTierDesktop.Contracts/Protocol/ProtocolConstants.cs`, `Envelopes.cs`, `ProtocolJson.cs`, `FrameCodec.cs`
- Create: `src/EasyTierDesktop.Contracts/Dto/Enums.cs`, `Models.cs`, `Dtos.cs`, `Operations.cs`
- Create: `src/EasyTierDesktop.Backend/EasyTierDesktop.Backend.csproj`, `src/EasyTierDesktop.App/EasyTierDesktop.App.csproj` (empty stubs for now)
- Create: `tests/EasyTierDesktop.Tests/EasyTierDesktop.Tests.csproj`, `tests/EasyTierDesktop.Tests/Protocol/FrameCodecTests.cs`

**Interfaces:**
- Produces `EasyTierDesktop.Contracts.Protocol`: `Protocol.ProtocolVersion=1`, `Protocol.MaxFrameBytes=16*1024*1024`; `RequestEnvelope{Kind="req",Id,Op,Payload}`, `ResponseEnvelope{Kind="res",Id,Ok,Payload?,Error?}`, `EventEnvelope{Kind="evt",Topic,Payload}`, `ErrorPayload{Code,Message}`; `ProtocolJson.Options/ToElement<T>/FromElement<T>`; `FrameCodec.Encode(ReadOnlySpan<byte>)`, `FrameReader.Append(ReadOnlySpan<byte>)`, `FrameReader.TryRead(out byte[] payload)` returning `FrameReadStatus {Frame,NeedMoreData,Invalid}`.
- Produces DTOs: `NetworkConfig`, `ServerPeer`, `ProxyNetwork`, `AppSettings`, `ConfigServerSettings`, and all wire DTOs from the spec (`ConfigSummary`, `RemoteSummary`, `ConfigListResult`, `NodeInfo`, `RuntimeLogLine`, `RuntimeSnapshot`, `ConfigServerStatus`, `AppLogEntry`, `SystemInfo`, `RuntimeStateChange`); enums `ConfigSource{Local,ConfigServer}`, `RunState{Stopped,Starting,Running,Stopping,Error}`, `ConfigServerState{Disconnected,Starting,Connecting,Connected,Stopping}`, `LogLevel{Info,Warning,Error}`; constants `Operations.*`, `EventTopics.*`, `ErrorCodes.*` with the exact strings from the spec.

- [ ] **Step 1: Scaffold repo and projects**

```bash
cd /path/to/EasyTierDesktop
git init
dotnet new sln -n EasyTierDesktop --format slnx
dotnet new classlib -n EasyTierDesktop.Contracts -o src/EasyTierDesktop.Contracts
dotnet new console -n EasyTierDesktop.Backend -o src/EasyTierDesktop.Backend
dotnet new console -n EasyTierDesktop.App -o src/EasyTierDesktop.App
dotnet new xunit -n EasyTierDesktop.Tests -o tests/EasyTierDesktop.Tests
dotnet sln EasyTierDesktop.slnx add src/EasyTierDesktop.Contracts src/EasyTierDesktop.Backend src/EasyTierDesktop.App tests/EasyTierDesktop.Tests
dotnet add src/EasyTierDesktop.Backend reference src/EasyTierDesktop.Contracts
dotnet add src/EasyTierDesktop.App reference src/EasyTierDesktop.Contracts
dotnet add tests/EasyTierDesktop.Tests reference src/EasyTierDesktop.Contracts src/EasyTierDesktop.Backend src/EasyTierDesktop.App
```
Set `<OutputType>WinExe</OutputType>`, `<AwAUIMarkupBuiltInNamespaces>none</AwAUIMarkupBuiltInNamespaces>` and package references in `EasyTierDesktop.App.csproj`: `AwAUI.Desktop.App` 0.3.3, `AwAUI.Markup` 0.3.3, `AwAUI.Arc` 0.3.2 (umbrella; brings Arc Primitives/Extras/Tables/Charts and Tailwind), `AwAUI.DevTools` 0.3.3 Debug-only, and in tests `AwAUI.Headless` 0.3.3. Do not reference `AwAUI.Shadcn`, `AwAUI.Icons.Lucide`, or `AwAUI.Tailwind` directly. Central versions in `Directory.Packages.props`: AwAUI `0.3.3`, AwAUI.Arc `0.3.2`, Microsoft.Data.Sqlite `10.0.16`, Tomlyn `2.11.6`, xunit `2.9.3`, xunit.runner.visualstudio `3.1.5`, Microsoft.NET.Test.Sdk `18.13.0`. In `Directory.Build.props`: `TargetFramework net11.0`, `Nullable enable`, `ImplicitUsings enable`, `LangVersion latest`.

- [ ] **Step 2: Write failing frame tests**

`FrameCodecTests` cases:
- `Encode_Then_Read_RoundTrips`: encode `{"kind":"req"}` UTF-8, append, `TryRead` returns Frame with identical bytes.
- `Reader_Handles_Partial_And_Coalesced_Frames`: feed one frame 1 byte at a time (NeedMoreData until final byte), then two frames in one Append (two Frame reads, then NeedMoreData).
- `Reader_Rejects_Zero_And_Oversized_Length`: 4-byte header `00 00 00 00` and length `MaxFrameBytes+1` both return Invalid and reset the buffer.
- `ProtocolJson_Uses_CamelCase_And_String_Enums`: serialize `AppSettings`/`RunState.Running`, assert `"themeMode"` and `"running"` appear.

- [ ] **Step 3: Run tests to confirm failure**

Run: `dotnet test tests/EasyTierDesktop.Tests/EasyTierDesktop.Tests.csproj --filter FullyQualifiedName~FrameCodecTests`
Expected: FAIL (types missing).

- [ ] **Step 4: Implement contracts**

`FrameReader` stores a growing `byte[]` buffer; `TryRead` peeks the big-endian length, returns `NeedMoreData` if incomplete, `Invalid` for length 0 or `> MaxFrameBytes`, otherwise copies the payload out and compacts remaining bytes. `ProtocolJson.Options` uses `JsonSerializerDefaults.Web` plus `JsonStringEnumConverter(JsonNamingPolicy.CamelCase)`. `NetworkConfig` defaults match spec §6.2 exactly (dhcp=true, privateMode=true, enableEncryption=true, encryptionAlgorithm=`aes-gcm`, mtu=1380, bindDevice=true, multiThread=true, enableIpv6=true, defaultProtocol=`tcp`; others false/empty). `Operations` strings: `system.hello`, `config.list/get/create/save/rename/delete/reset/importFile/exportFile`, `network.start/stop`, `runtime.snapshot/exportLogs`, `configServer.getState/updateSettings/connect/disconnect`, `log.list/clear`, `settings.get/update`.

- [ ] **Step 5: Run tests and commit**

Run: `dotnet test tests/EasyTierDesktop.Tests/EasyTierDesktop.Tests.csproj --filter FullyQualifiedName~FrameCodecTests`
Expected: PASS. Commit: `git add -A && git commit -m "scaffold solution and wire contracts"`.

---

### Task 2: Network config domain — TOML, validation, X25519

**Files:**
- Create: `src/EasyTierDesktop.Backend/Domain/DomainException.cs`, `NetworkConfigToml.cs`, `ConfigValidator.cs`, `X25519.cs`
- Test: `tests/EasyTierDesktop.Tests/Domain/NetworkConfigTomlTests.cs`, `ConfigValidatorTests.cs`, `X25519Tests.cs`

**Interfaces:**
- Produces `DomainException(string code, string message) : Exception` (`Code` property).
- Produces `NetworkConfigToml.Write(NetworkConfig config, bool includeInstanceName) -> string`; `NetworkConfigToml.Read(string toml, string instanceName, string displayName) -> NetworkConfig` (throws `DomainException(ErrorCodes.ValidationFailed, ...)` on parse error).
- Produces `ConfigValidator.Validate(NetworkConfig config) -> IReadOnlyList<string>` (instance name and display name required; duplicate server URIs; proxy CIDR non-empty/unique; allow non-empty and subset of tcp/udp/icmp).
- Produces `X25519.GeneratePrivateKeyBase64() -> string`; `X25519.DerivePublicKeyBase64(string privateKeyBase64) -> string`.

- [ ] **Step 1: Write failing tests**

Tests:
- `Defaults_Match_Spec` (all defaults listed above).
- `Write_Omits_Ipv4_When_Dhcp_And_Omits_InstanceName_For_Export`: includes `[network_identity]`, `[[peer]]`, `[[proxy_network]]`, `[flags]`; exported TOML lacks `instance_name`; runtime payload includes it; `dhcp = true` omits `ipv4`; `dhcp = false` emits `ipv4 = "10.0.0.2/24"`.
- `Read_RoundTrips_Written_Config`: all bool/string/list fields, server key, proxy mapped CIDR/allow, secure mode private key; `Read` applies defaults and sets supplied instance/display names.
- `Read_Invalid_Toml_Throws_ValidationFailed`.
- `Write_SecureMode_Adds_Derived_PublicKey_When_PrivateKey_Provided`.
- `X25519_Matches_Rfc7748_Alice_Vector`: private hex `77076d0a7318a57d3c16c17251b26645df4c2f87ebc0992ab177fba51db92c2a` → public hex `8520f0098930a754748b7ddcb43ef75a0dbf3a0d26381af4eba4a98eaa9b4e6a`; `GeneratePrivateKeyBase64` returns 32 bytes and derived key is 32 bytes.
- Validator cases: duplicate URI, duplicate CIDR, empty CIDR, empty allow, invalid protocol, empty display name.

- [ ] **Step 2: Run tests to confirm failure**

Run: `dotnet test tests/EasyTierDesktop.Tests/EasyTierDesktop.Tests.csproj --filter "FullyQualifiedName~Domain"`
Expected: FAIL.

- [ ] **Step 3: Implement domain**

Use Tomlyn for `Read`; hand-write TOML in the order from spec §6.2. Escape strings (`\\`, `"`, `\n`). Emit only non-default flag booleans except always emit `mtu`, `encryption_algorithm`, `default_protocol` when non-empty; omit empty arrays. `[secure_mode]` emits `enabled = true`, private key, derived public key (generate random private key for output only when enabled and key empty). Implement RFC 7748 X25519 scalar multiplication with `BigInteger` little-endian clamping (no extra crypto dependency); base64 standard encoding. Validator messages are stable English text.

- [ ] **Step 4: Run tests and commit**

Run: `dotnet test tests/EasyTierDesktop.Tests/EasyTierDesktop.Tests.csproj --filter "FullyQualifiedName~Domain"`
Expected: PASS. Commit: `git add -A && git commit -m "add network config TOML, validation, and X25519"`.

---

### Task 3: Storage, settings, application logs

**Files:**
- Create: `src/EasyTierDesktop.Backend/AppPaths.cs`, `Storage/AppDatabase.cs`, `Storage/ConfigRepository.cs`, `Storage/LogRepository.cs`, `Storage/ReconnectCacheRepository.cs`, `Services/SettingsService.cs`, `Services/LogService.cs`
- Test: `tests/EasyTierDesktop.Tests/Storage/StorageTests.cs`, `SettingsServiceTests.cs`, `LogServiceTests.cs`

**Interfaces:**
- Produces `AppPaths.Resolve(string? dataDirOverride = null)` with `DataDirectory`, `DatabasePath`, `SettingsPath`, `SocketPath`, `LogsDirectory`; Linux default `$XDG_CONFIG_HOME/EasyTierDesktop` or `~/.config/EasyTierDesktop`, socket in `$XDG_RUNTIME_DIR/easytier-desktop/backend.sock` else `<data>/backend.sock`; env `EASYTIER_DESKTOP_DATA_DIR` and `EASYTIER_DESKTOP_SOCKET` override.
- Produces `ConfigRepository(AppDatabase db)`: `IReadOnlyList<NetworkConfig> List()`, `NetworkConfig? Get(string instanceName)`, `void Upsert(NetworkConfig config)`, `bool Rename(string instanceName, string displayName)`, `bool Delete(string instanceName)`, `string GenerateUniqueInstanceName()` (`ET-<8 lowercase hex>`, retry until absent).
- Produces `LogRepository(AppDatabase db)`: `long Add(DateTimeOffset ts, LogLevel level, string source, string message)`, `IReadOnlyList<AppLogEntry> List(LogLevel? level = null)`, `int Count()`, `void DeleteOldestBeyond(int max)`, `void Clear()`.
- Produces `ReconnectCacheRepository(AppDatabase db)`: `IReadOnlyDictionary<string,string> LoadAll()` (name→config JSON), `void Put(string name, string configJson)`, `void Remove(string name)`, `void Clear()`.
- Produces `SettingsService(string path)`: `AppSettings Load()`, `AppSettings Save(AppSettings settings)`, `static AppSettings Normalize(AppSettings settings)`.
- Produces `LogService(LogRepository repo, Func<AppSettings> settings)`: `Info(source,msg)`, `Warning(source,msg)`, `Error(source,msg)`, `IReadOnlyList<AppLogEntry> List(string levelFilter)`, `void Clear()`, respecting `LogLevel` threshold (0=info, 1=warning, 2=error, 3=off) and `MaxLogEntries` retention.

- [ ] **Step 1: Write failing tests**

- Repositories (temp DB via `AppPaths.Resolve(tempDir)`): config upsert/get/list/rename/delete survive closing and reopening DB; schema created idempotently; unique name avoids collision; reconnect cache put/remove/load; logs add/count/delete-oldest/clear.
- Settings: missing/corrupt file returns defaults; `Save` writes camelCase JSON, Unix mode 0600, reload round-trips; `Normalize` clamps `MaxLogEntries` to 1..1000, `LogLevel` to 0..3, invalid theme/language to `auto`/`system`, empty `ConfigServer.Hostname` allowed, null nested objects replaced.
- LogService: threshold filters info at LogLevel 1, error still logged at 2, nothing at 3; retention trims to max; `List("warning")` filters.

- [ ] **Step 2: Run tests to confirm failure**

Run: `dotnet test tests/EasyTierDesktop.Tests/EasyTierDesktop.Tests.csproj --filter "FullyQualifiedName~Storage|FullyQualifiedName~SettingsService|FullyQualifiedName~LogService"`
Expected: FAIL.

- [ ] **Step 3: Implement storage and services**

SQLite schema from spec §6.4 **without** `favorite_nodes`. Use WAL or default journal, `PRAGMA busy_timeout=3000`. JSON config uses `ProtocolJson.Options`. `File.SetUnixFileMode(path, UserRead|UserWrite)` on Unix after saving settings (create temp file then move or set mode before write). `SettingsService.Save` normalizes before writing.

- [ ] **Step 4: Run tests and commit**

Run the same filtered tests; expected PASS. Commit: `git add -A && git commit -m "add SQLite storage, settings, and logging"`.

---

### Task 4: Native FFI layer and fetch scripts

**Files:**
- Create: `scripts/fetch-ffi.sh`, `scripts/fetch-ffi.ps1`, `native/include/easytier_ffi.h` (reference header from upstream v2.7.1 ABI)
- Create: `src/EasyTierDesktop.Backend/Interop/NativeEasyTierFfi.cs`, `IFfiRuntime.cs`, `FfiRuntime.cs`
- Modify: `src/EasyTierDesktop.Backend/EasyTierDesktop.Backend.csproj` (copy native library to output), `tests/EasyTierDesktop.Tests/EasyTierDesktop.Tests.csproj` (copy native library to test output)
- Test: `tests/EasyTierDesktop.Tests/Interop/FfiRuntimeTests.cs`, `NativeFfiSmokeTests.cs`

**Interfaces:**
- Produces `record FfiInstanceRef(string Name, string Id)`, `record FfiInstanceInfo(string Name, string Json)`, `record ConfigServerEvent(string Event, bool Success, string InstanceId, string InstanceName, string NetworkName, string? Error)`.
- Produces `IFfiRuntime : IAsyncDisposable` with `bool IsAvailable`, `string? UnavailableReason`, `string Version`, `Task ParseConfigAsync(string toml, CancellationToken ct=default)`, `Task RunNetworkInstanceAsync(string toml, CancellationToken ct=default)`, `Task DeleteNetworkInstancesAsync(IReadOnlyList<string> names, CancellationToken ct=default)`, `Task<IReadOnlyList<FfiInstanceRef>> ListInstancesAsync(...)`, `Task<IReadOnlyList<FfiInstanceInfo>> CollectNetworkInfosAsync(int max=64, ...)`, `Task<string> CallJsonRpcAsync(string service, string method, string domain, string payloadJson, ...)`, `Task StartConfigServerClientAsync(string url, string hostname, string machineId, bool secureMode, ...)`, `Task StopConfigServerClientAsync(...)`, `Task<bool> IsConfigServerClientConnectedAsync(...)`, `event Action<ConfigServerEvent>? ConfigServerEvent`.
- Failure behavior: native non-zero → throw `DomainException(ErrorCodes.FfiError, lastErrorMessage)`. `FfiRuntime` wraps a single `SemaphoreSlim(1,1)` gate so native calls never overlap.

- [ ] **Step 1: Fetch scripts and header**

`fetch-ffi.sh`: vars `EASYTIER_FFI_VERSION` (default `2.7.1`), detect `uname -s` → `linux|macos`, `uname -m` → `x86_64|aarch64`; URL `${EASYTIER_FFI_BASE_URL:-https://github.com/710850609/easytier-ffi/releases/download}/v$VERSION/easytier-ffi-$PLATFORM-$ARCH-v$VERSION.tar.gz`; download with curl, verify `.sha256` from archive, copy `libeasytier_ffi.so|dylib` (or `easytier_ffi.dll`) to repo `native/`. PowerShell script performs the same for Windows. Add comment-only reference header with exact signatures from spec §3 (builder reconstructs from upstream v2.7.1 `lib.rs/config_server.rs/types.rs`, cross-checking the cached 2.6.4 header).

- [ ] **Step 2: Write failing tests**

Fake-based `FfiRuntimeTests`:
- error message conversion: fake native failure returns `ffi_error` and message; `GetError` string freed (verify via fake native wrapper).
- callback parsing: `ConfigServerEvent` JSON maps fields; null `error` → null.
- `FfiRuntime` serializes overlapping calls (fake native tracks max concurrency == 1).
Native smoke tests (`NativeFfiSmokeTests`, skipped via `Assert.Skip` when library missing):
- `ListInstances_OnFreshManager_Is_Empty`.
- `ParseConfig_Invalid_Toml_Throws_FfiError`.
- `Run_NoTun_Instance_Then_Collect_Then_Delete`: unique instance/network names, `no_tun = true`, high random listener port `tcp://127.0.0.1:<port>`; run; poll `CollectNetworkInfos` up to 10 s for entry; delete; confirm absent.
- `ConfigServer_Start_UnreachableUrl_IsNotConnected_Then_Stop`: `udp://127.0.0.1:59999/test`, UUID machine id; start succeeds; `IsConnected` false; stop succeeds.

- [ ] **Step 3: Run tests to confirm failure, then implement**

Run tests (expect FAIL missing types). Implement `NativeEasyTierFfi` with `[DllImport("easytier_ffi", CallingConvention=CallingConvention.Cdecl, ExactSpelling=true)]`, UTF-8 marshaling, `KeyValuePair` struct, `get_error_msg`/`free_string`; callback via static delegate + `GCHandle` userData; callback only parses JSON/enqueues/raises event. Library resolution: `EASYTIER_FFI_PATH` env wins via `NativeLibrary.SetDllImportResolver`, else default name. On load failure set `IsAvailable=false`, `UnavailableReason`, and all operation calls throw `ffi_unavailable`.

- [ ] **Step 4: Run tests and commit**

Run: `bash scripts/fetch-ffi.sh` then `dotnet test tests/EasyTierDesktop.Tests/EasyTierDesktop.Tests.csproj --filter "FullyQualifiedName~Interop"`. Expected: PASS (native smoke either PASS or explicitly skipped). Commit: `git add -A && git commit -m "add native EasyTier FFI layer and fetch scripts"`.

---

### Task 5: Runtime parsing and RuntimeService

**Files:**
- Create: `src/EasyTierDesktop.Backend/Domain/RuntimeParsing.cs`, `Services/RuntimeService.cs`
- Test: `tests/EasyTierDesktop.Tests/Services/RuntimeParsingTests.cs`, `RuntimeServiceTests.cs`, `Fakes/FakeFfiRuntime.cs`

**Interfaces:**
- Produces `RuntimeParsing.ParseNodes(string runningInfoJson, bool hideServerNodes) -> IReadOnlyList<NodeInfo>`; `RuntimeParsing.ParseLogs(string runningInfoJson) -> IReadOnlyList<RuntimeLogLine>`; `RuntimeParsing.ParseState(string runningInfoJson) -> (bool Running, string? Error)`.
- Produces `RuntimeService(IFfiRuntime ffi, ConfigRepository configs, ReconnectCacheRepository reconnect, LogService log, Func<AppSettings> settings, Func<DateTimeOffset>? now = null)`:
  - `RunState GetState(string instanceName)` (Stopped when untracked)
  - `Task<RunState> StartAsync(string instanceName)`, `Task StopAsync(string instanceName)`, `Task StopAllAsync()`
  - `Task ReconcileAsync()`, `void StartMonitor(TimeSpan? interval = null)`, `Task StopMonitorAsync()` (monitor calls reconcile every 2 s; tests call `ReconcileAsync` directly)
  - `Task<RuntimeSnapshot> GetSnapshotAsync(string instanceName)`
  - `Task<string> ExportLogsAsync(string instanceName, string path)`
  - `Task ReconnectCachedAsync()`
  - `void RegisterRemote(string instanceName, string instanceId, string networkName)`, `void RemoveRemote(string instanceName)`, `void ClearRemote()`
  - events `StateChanged(RuntimeStateChange)`, `LogsChanged(string instanceName)`
- State rules per spec §6.3: cache put after Run success; remove on stop/delete/startup failure/Error; 15 s Starting timeout; tracked `Running` missing from collect → Error; explicit Stop accepts Starting/Running/Error, throws `not_running` for Stopped, returns Stopped after FFI delete; `Error` retry allowed by StartAsync.

- [ ] **Step 1: Write failing parsing tests**

Use synthetic running-info JSON matching FFI output (`my_node_info`, `routes`, `peers`, `events`):
- local node IP/hostname/protocol; P2P green (<60 ms), relay orange with `path_latency` >=200 red latency, public server blue + hidable when `hideServerNodes=true`; self route skipped.
- events array newest-first is reversed to oldest-first; `TunDeviceReady`, `PeerAdded`, `PeerConnAdded`, `Connecting`, `ConnectError` produce non-empty lines; unknown event skipped.
- state parse: running true, error_msg non-empty takes precedence.

- [ ] **Step 2: Write failing RuntimeService tests with FakeFfiRuntime**

Fake supports queues of results/errors, an in-memory info map, configurable config-server connect flag, `EmitConfigServerEvent`, and counters. Tests:
- `Start_Success_Tracks_Starting_And_Caches_Config`; then `Reconcile_Running_Info` → Running + StateChanged.
- `Reconcile_ErrorInfo_Moves_To_Error_And_Removes_Cache`; `Reconcile_StartTimeout_After_15s_Is_Error`; `Reconcile_Missing_Running_Instance_Is_Error`.
- `Stop_WhileRunning_Deletes_RemovesCache_And_EmitsStopped`; `Stop_WhenStopped_Throws_NotRunning`.
- `Start_WhileAlreadyRunning_Throws_AlreadyRunning`.
- `ReconnectCached_RunsAll_And_RemovesFailures`.
- `RegisterRemote_Reconcile_UpdatesRemoteState_NoCache`; `ClearRemote_RemovesAll`.
- `GetSnapshot_Stopped_ReturnsEmpty`; `GetSnapshot_UsesCollectedData_And_FiltersServerNodes_FromSettings`.
- `ExportLogs_WritesTextFile`.

- [ ] **Step 3: Run tests to confirm failure, then implement**

Implement parsing and service with an internal lock/`SemaphoreSlim` around the tracker map; FFI calls awaited outside lock where needed; events raised after releasing. Log start/stop/errors via `LogService`. `GetSnapshotAsync` triggers `ReconcileAsync` once if tracked and no cached info, then builds snapshot from cache; for unknown local name (exists in DB, untracked) returns Stopped; for unknown entirely throws `not_found`.

- [ ] **Step 4: Run tests and commit**

Run: `dotnet test tests/EasyTierDesktop.Tests/EasyTierDesktop.Tests.csproj --filter "FullyQualifiedName~Runtime"`
Expected: PASS. Commit: `git add -A && git commit -m "add runtime parsing and instance runtime service"`.

---

### Task 6: ConfigServerService

**Files:**
- Create: `src/EasyTierDesktop.Backend/Services/ConfigServerService.cs`
- Test: `tests/EasyTierDesktop.Tests/Services/ConfigServerServiceTests.cs`

**Interfaces:**
- Produces `ConfigServerService(IFfiRuntime ffi, SettingsService settings, RuntimeService runtime, LogService log, TimeSpan? pollInterval = null) : IAsyncDisposable`:
  - `Task InitializeAsync()` (starts event/monitor loop; auto-connects when `AutoConnect && Url` non-empty)
  - `Task<ConfigServerStatus> GetStatusAsync()`, `Task<ConfigServerStatus> UpdateSettingsAsync(ConfigServerSettings serverSettings)`, `Task<ConfigServerStatus> ConnectAsync()`, `Task<ConfigServerStatus> DisconnectAsync()`
  - `bool ContainsRemote(string instanceName)`, `RemoteSummary? FindRemote(string instanceName)`
  - events `StateChanged(ConfigServerStatus)`, `InstancesChanged(IReadOnlyList<RemoteSummary>)`, `ErrorOccurred(string message)`
- Semantics per spec §6.3: UpdateSettings only while Disconnected, empty MachineId → new UUID; Connect uses saved settings; state Connecting→Connected via poll; events `run_network_instance`/`delete_network_instance` with failure handling; Disconnect always clears remotes + sets Disconnected + best-effort cleanup + ErrorOccurred on stop failure; never modifies AutoConnect; callback handler only enqueues to `Channel<ConfigServerEvent>`.

- [ ] **Step 1: Write failing tests**

Tests with FakeFfiRuntime (poll interval 5 ms):
- `UpdateSettings_Persists_And_GeneratesMachineId_WhenEmpty`; rejects while active with `config_server_active`.
- `Connect_UsesSavedSettings_Transitions_Connecting_Then_Connected_WhenFakeConnected`.
- `Connect_WhenFfiThrows_ReturnsDisconnected_WithLastError_AndRethrowsFfiError`.
- `RunEvent_RegistersRemote_AndRaisesInstancesChanged`; `DeleteEvent_RemovesRemote`; failed run/delete events follow spec; events arriving during callback do not call FFI synchronously.
- `Disconnect_ClearsRemote_DoesNotChangeAutoConnect_And_ConnectedFalse`.
- `Disconnect_WhenStopFails_StillDisconnects_ClearsRemotes_CallsCleanupDelete_AndRaisesError`.
- `Initialize_AutoConnects_WhenEnabled` (fake settings with autoConnect true/url set, state becomes Connecting/Connected).
- `Startup_AfterReconnect_HasNoStaleRemoteEntries` (new service instance status remote empty).

- [ ] **Step 2: Run tests to confirm failure, then implement**

Use `Channel<ConfigServerEvent>` unbounded; subscribe to `ffi.ConfigServerEvent` → `TryWrite`; monitor loop every poll interval drains channel and polls connected state; `DisconnectAsync` sets Stopping, calls stop in try/catch, drains channel, clears runtime remotes + map, sets Disconnected, persists nothing to autoConnect, raises events. Best-effort cleanup: on stop failure call `DeleteNetworkInstancesAsync(trackedNames)` inside try/catch.

- [ ] **Step 3: Run tests and commit**

Run: `dotnet test tests/EasyTierDesktop.Tests/EasyTierDesktop.Tests.csproj --filter FullyQualifiedName~ConfigServerServiceTests`
Expected: PASS. Commit: `git add -A && git commit -m "add Config Server service with callback-driven remote instances"`.

---

### Task 7: IPC server, command router, backend host

**Files:**
- Create: `src/EasyTierDesktop.Backend/Ipc/IEventPublisher.cs`, `Ipc/IpcServer.cs`, `Ipc/IpcConnection.cs`, `Ipc/CommandRouter.cs`, `Hosting/BackendHost.cs`
- Replace: `src/EasyTierDesktop.Backend/Program.cs`
- Test: `tests/EasyTierDesktop.Tests/Ipc/CommandRouterTests.cs`, `IpcServerTests.cs`, `Hosting/BackendHostTests.cs`

**Interfaces:**
- Produces `IEventPublisher.Publish(string topic, object payload)`.
- Produces `CommandRouter(ConfigRepository configs, ConfigService configService, RuntimeService runtime, ConfigServerService configServer, LogService log, SettingsService settings, IFfiRuntime ffi, IEventPublisher publisher, string socketPath, string backendVersion, bool privileged)`: `Task<ResponseEnvelope> HandleAsync(RequestEnvelope request, CancellationToken ct=default)`; operations table from spec §7 (no favorite/URL ops). `Operations` handlers may call services; maps `DomainException.Code` directly, `JsonException`→`validation_failed`, other→`internal_error` (logged).
- Produces `ConfigService(ConfigRepository repo)` in `Services/ConfigService.cs`: `NetworkConfig Create(string locale)`, `NetworkConfig Get(name)`, `NetworkConfig Save(NetworkConfig)`, `void Rename(name, displayName)`, `void Delete(name)`, `NetworkConfig Reset(name)`, `NetworkConfig ImportFile(path)`, `string ExportFile(name, path)`.
- Produces `IpcServer(IpcEndpoint endpoint, CommandRouter router) : IEventPublisher, IAsyncDisposable` with `Task StartAsync(CancellationToken ct)`, `Task WaitForShutdownAsync()`; listens on Unix `Socket(UnixDomainSocketEndPoint)` (chmod 0600, dir 0700) or Windows named pipe `\\.\pipe\EasyTierDesktop-<user>`; frame max 16 MiB; first request must be `system.hello` with protocol 1 else `protocol_mismatch` response + close.
- Produces `BackendHost` wiring: lock file, `AppPaths`, DB, services, router, server, runtime monitor, config server init, graceful shutdown on cancellation; `Program` parses `--socket`, `--data-dir`, `--ffi`, sets up SIGINT/SIGTERM.

- [ ] **Step 1: Write failing tests**

`CommandRouterTests` with fake FFI/publisher/in-memory services (temp dirs):
- `SystemHello_ReturnsVersions_And_FfiFlags`; wrong protocol → `protocol_mismatch`.
- `ConfigCrud_RoundTrip`: create (locale `zh-CN` → `新配置 1`, `en` → `New Configuration 1`), list, get, save (normalizes), rename, export file (adds `.toml` when missing), import file, reset, delete; events publisher records `config.listChanged`.
- `RemoteInstance_AllLocalOps_Return_ReadonlyInstance` (save/get/rename/delete/start/stop).
- `List_IncludesLocalAndRemote_WithStates`.
- `RuntimeSnapshot_And_LogsEndpoints`; `LogList_FiltersAndClear`; `SettingsUpdate_NormalizesAndPersists`.
- `ConfigServerOps_DelegateAndMapErrors`.
`IpcServerTests` (Unix): start server on temp socket; client sends raw frames:
- handshake then `config.create` gets response and event broadcast on mutation;
- two requests pipelined get two responses with matching ids;
- partial frame (split header/payload) works;
- zero-length/oversized length closes that client while second client still works;
- first frame not `system.hello` → `protocol_mismatch` then EOF.
`BackendHostTests`: second host on same socket/data dir exits/does not steal lock; starting host auto-connects config server when fake settings enabled (or verify via `Initialize` ordering).

- [ ] **Step 2: Run tests to confirm failure, then implement**

Implement `ConfigService`, router switch, IpcServer accept loop with `IEventPublisher` broadcast (per-client write gate), `BackendHost`, `Program`. Event forwarding: subscribe services → publish event topics from `EventTopics`. `config.list` combines local summaries (runtime state) + remote summaries (runtime state). `config.delete`: if local active, `StopAsync` ignoring `not_running`, untrack, then `configService.Delete`, cache cleanup, log, publish listChanged. `network.start/stop`: reject remote names readonly; call runtime; publish handled by RuntimeService events. `system.hello` payload type `{Protocol,Client,Version}`; response `SystemInfo`. `runtime.snapshot` for remote or tracked local returns runtime snapshot; unknown local name that exists in DB returns Stopped snapshot; else `not_found`.

- [ ] **Step 3: Run tests and commit**

Run: `dotnet test tests/EasyTierDesktop.Tests/EasyTierDesktop.Tests.csproj --filter "FullyQualifiedName~Ipc|FullyQualifiedName~BackendHost"`
Expected: PASS. Commit: `git add -A && git commit -m "add IPC server, command router, and backend host"`.

---

### Task 8: Frontend service layer — client, launcher, store, localization, form schema

**Files:**
- Create: `src/EasyTierDesktop.App/Services/IBackendClient.cs`, `BackendClient.cs`, `BackendLauncher.cs`, `AppStore.cs`, `Localization.cs`, `FormSchema.cs`, `AppVersion.cs`
- Test: `tests/EasyTierDesktop.Tests/App/AppStoreTests.cs`, `LocalizationTests.cs`, `FormSchemaTests.cs`, `BackendClientTests.cs`, `Fakes/FakeBackendClient.cs`

**Interfaces:**
- Produces `IBackendClient : IAsyncDisposable`: `Task EnsureConnectedAsync(CancellationToken)`, `Task<SystemInfo> HelloAsync(...)`; typed methods for every operation in spec §7; `event Action<string, JsonElement>? EventReceived`; `bool IsConnected`; `string? LastError`.
- Produces `BackendClient(BackendEndpoint endpoint)` implementing framing/handshake/request correlation/event pump/reconnect using `BackendLauncher` to spawn backend when socket absent (`EASYTIER_DESKTOP_BACKEND`, sibling, or dev path `src/EasyTierDesktop.Backend/bin/<cfg>/net11.0/EasyTierDesktop.Backend`).
- Produces `AppStore(IBackendClient client, Func<Task<SystemInfo>>? hello = null)` exposing `State<T>` properties: `Connection` (`Disconnected/Connecting/Connected/Error`), `Page` (`Network/Logs/ConfigServer/Settings`), `Configs`, `SelectedInstance`, `EditingConfig`, `Runtime`, `ConfigServer`, `Logs`, `LogFilter`, `Settings`, `ErrorMessage`, `Busy`; methods `InitializeAsync`, `SelectPageAsync`, `RefreshConfigsAsync`, `SelectConfigAsync`, `CreateConfigAsync`, `SaveConfigAsync`, `RenameConfigAsync`, `DeleteConfigAsync`, `ResetConfigAsync`, `ImportConfigFileAsync`, `ExportConfigFileAsync`, `StartAsync`, `StopAsync`, `RefreshRuntimeAsync`, `ExportRuntimeLogsAsync`, `UpdateConfigServerSettingsAsync`, `ConnectConfigServerAsync`, `DisconnectConfigServerAsync`, `RefreshLogsAsync`, `ClearLogsAsync`, `UpdateSettingsAsync`, `DismissError`, `T(key)`.
- Produces `Localization`: supported languages `system/zh-CN/zh-TW/en`; `string T(string key, string language, string? systemLanguage = null)`; dictionaries for all UI keys; fallback en → key.
- Produces `FormSchema`: metadata records `FormCard(Tab,Title,Fields)`, `FormField(Key,TitleKey,Type,Options,From,To)` matching spec §6.2 basic/advanced groups; `IReadOnlyList<FormCard> Basic`, `Advanced`.

- [ ] **Step 1: Write failing tests**

- `LocalizationTests`: each page/nav key exists in all 3 explicit languages; unknown language falls back to en; system maps `zh-TW`/`zh-CN`/other.
- `FormSchemaTests`: covers every `NetworkConfig` editable property (reflection list vs schema keys); basic/advanced cards titles; dhcp/whitelist field keys present; ranges MTU 576–1500.
- `AppStoreTests` with FakeBackendClient:
  - selecting stopped local loads config + editing mode; selecting running local loads snapshot; remote selection read-only and Save/Delete/Start/Stop reject locally without calling client; remote removal clears selection.
  - save debounce/coalescing: multiple edits call save once with latest config (inject debounce or call explicit flush); errors set ErrorMessage.
  - create selects new config; delete clears selection when selected; start/stop refresh state and snapshot.
  - config server settings edit calls updateSettings; disconnect keeps AutoConnect value; event `configServer.instancesChanged` updates Configs and selected remote.
  - settings update applies theme/language and refreshes config list when hideServerNodes changes.
- `BackendClientTests` (Unix socket test server): handshake, request response, event dispatch, disconnect fails pending request cleanly; protocol mismatch sets error and does not report connected.

- [ ] **Step 2: Run tests to confirm failure, then implement**

Implement client transport using `FrameCodec`/`FrameReader`, `Socket`/`NetworkStream`, JSON envelopes; pending request dictionary `ConcurrentDictionary<long, TaskCompletionSource<ResponseEnvelope>>`; read loop dispatches events; connect loop with 2 s retry; launcher starts backend detached (Unix `Process.Start` with `UseShellExecute=false`, redirect no; Windows hidden). Implement `AppStore` with immutable list updates and all events marshaled to a UI dispatcher (`SynchronizationContext` captured or `Action<Action>` injected; default immediate for tests). Save autosave: `SaveConfigAsync(config, bool debounced = true)`; test calls `FlushSaveAsync()`.

- [ ] **Step 3: Run tests and commit**

Run: `dotnet test tests/EasyTierDesktop.Tests/EasyTierDesktop.Tests.csproj --filter "FullyQualifiedName~AppStore|FullyQualifiedName~Localization|FullyQualifiedName~FormSchema|FullyQualifiedName~BackendClient"`
Expected: PASS. Commit: `git add -A && git commit -m "add frontend client, store, localization, and form schema"`.

---

### Task 9: AwAUI app shell and Network page

**Files:**
- Replace: `src/EasyTierDesktop.App/Program.cs`
- Create: `src/EasyTierDesktop.App/App.awaui`, `App.awaui.cs`, `_Imports.awaui`, `Styles/app.css`, `Components/IconRail.awaui`, `Components/StatusBar.awaui`, `Components/ConfirmDialog.awaui`, `Components/PromptDialog.awaui`
- Create: `src/EasyTierDesktop.App/Pages/NetworkPage.awaui`, `NetworkPage.awaui.cs`, `ConfigEditor.awaui`, `ConfigEditor.awaui.cs`, `StringListEditor.awaui`, `ServerListEditor.awaui`, `ProxyListEditor.awaui`, `RuntimeView.awaui`
- Test: extend `tests/EasyTierDesktop.Tests/App/AppStoreTests.cs` for UI-facing derived state (`ShowEditor`, `ShowRuntime`, `SelectedIsRemote`, `SelectedRunState`)

**Interfaces:**
- Consumes `AppStore`, `FormSchema`, `Localization`, and **AwA.Arc** controls (`AwA.Arc.Button`, `Input`, `PasswordField`, `FormItem`, `Switch`, `Select`/`SelectOption`, `Tabs`/`TabsList`/`TabsTrigger`/`TabsContent`, `Dialog`/`DialogContent`/`DialogHeader`/`DialogTitle`/`DialogDescription`/`DialogFooter`/`DialogClose`, `Card`/`CardHeader`/`CardTitle`/`CardDescription`/`CardContent`/`CardFooter`, `Badge` with `BadgeVariant`, `Alert`, `Tooltip`, `ScrollArea`, `EmptyState`, `Spinner`), icons via `ArcIcons`. Check exact API in `https://awaui.com/arc/components/<name>.md` before writing each control; do not invent properties.
- `_Imports.awaui`: `@using AwA.Arc`, `@using AwAUI.UI`, `@using AwAUI.Layout`, `@using AwAUI.Svg`, `@using EasyTierDesktop.Contracts`, `@using EasyTierDesktop.App.Components`, `@using EasyTierDesktop.App.Pages`.
- Shell layout: 64 px icon rail (4 nav buttons + language menu + theme cycle), content switch, 28 px status bar. Window 1080×720, min 780×560; DevTools Debug-only.

- [ ] **Step 1: Add failing store tests for view state**

Tests: selection of stopped local yields `ShowEditor=true, ShowRuntime=false, SelectedIsRemote=false`; running yields runtime; remote yields `ShowRuntime=true, SelectedIsRemote=true`; stop/error transitions update derived values.

- [ ] **Step 2: Build shell and Network page**

`Program.cs`: `AwAppBuilder.Create()` (no `.UseShadcnTheme()`) + Debug `.UseDevToolsPanel()` + `.Run<Application>(args)`, custom `Application` with window size 1080×720, title `EasyTier Desktop`. `Application.Initialize()` calls `ArcTheme.Register(); ArcControls.Register();` (using `AwA.Arc`). `App.awaui.cs` creates `AppStore` with `BackendClient`, calls `ArcTheme.Attach(Root)` on mount, `InitializeAsync` in `OnMountAsync`/`OnMounted`, subscribes to events, applies theme via `ArcTheme.Attach(Root)` + `ArcTheme.Apply(t => t.Dark(dark))` (auto mode reads system dark preference), handles language switch. Use Arc semantic utility classes (`bg-background`, `bg-surface`, `text-foreground`, `text-secondary`, `border-border`, `text-accent`, `text-danger`, etc.); no hard-coded colors where an Arc token exists. Network page:
- left list bound to `_store.Configs`; rows with `@key="item.Key"` stable key (local `L:<name>`, remote `R:<id>`), state dot/stripe, play/stop buttons for local, busy disabled, context menu or row action buttons for rename/delete; bottom `新建配置` and `导入配置` (AwAUI file picker, `.toml`).
- right: empty hint; local stopped/error → tabs `基础设置`/`高级设置` with cards from `FormSchema`, fields bound to `_draft` values, debounce save on change; `dhcp` disables IPv4; whitelist switch disables whitelist input; lists/server/proxy dialogs; bottom `导出配置` (save file picker) and `清空配置` (confirm).
- running or remote → `RuntimeView` with tabs `运行状态`/`运行日志`, node cards (IP/hostname/badge/latency/protocol/color classes), log lines, `导出日志`; remote header badge + read-only, no action buttons.
- error/confirm dialogs, global error toast/dialog.

- [ ] **Step 3: Build and launch verification**

Run: `dotnet build EasyTierDesktop.slnx` (Expected 0 errors). Then `dotnet test ... --filter FullyQualifiedName~AppStore` (PASS). Launch app with backend (see Task 11 run commands; use `--software` if GPU issues). Capture screenshot, verify: rail renders, window title, status bar green, create/edit/save/rename/delete, start a `no_tun` config and see runtime view. Fix rendering issues found.

- [ ] **Step 4: Commit**

Commit: `git add -A && git commit -m "add AwAUI shell and network configuration/runtime page"`.

---

### Task 10: Logs, Config Server, Settings pages and polish

**Files:**
- Create: `src/EasyTierDesktop.App/Pages/LogsPage.awaui`, `ConfigServerPage.awaui`, `ConfigServerPage.awaui.cs`, `SettingsPage.awaui`, `SettingsPage.awaui.cs`
- Modify: `src/EasyTierDesktop.App/App.awaui`, `App.awaui.cs`, `Styles/app.css`, `Components/IconRail.awaui`
- Test: extend `AppStoreTests` with config server form/page state (`RemoteForSelected`, log filter counts, settings save effects)

**Interfaces:**
- Consumes `AppStore` methods/events from Task 8; `ConfigServerStatus`, `AppSettings`, `AppLogEntry`.
- Pages:
  - Logs: title, filter chips all/info/warning/error, count `已保存 N / M`, clear button, rows level badge + timestamp + source + message, empty state.
  - Config Server: status card (dot/state text/last error), settings card (URL, hostname, machine id + regenerate, secure mode switch, auto-connect switch; disabled unless Disconnected; debounced `UpdateConfigServerSettingsAsync`; connect/disconnect button; flush pending edits before connect), managed instances card (remote list: name/network name/instance id/state badge + "在网络配置中查看" selects Network and remote row; empty hints), explanatory text.
  - Settings: behavior card (auto reconnect switch → settings update), log settings (level select 0–3, max entries 1–1000), version info (app version, FFI version, backend version, socket path, privileged yes/no, FFI loaded), about links via `Platform.Launcher.LaunchUriAsync`; no service install buttons, no update check.

- [ ] **Step 1: Add failing store tests**

Tests for logs filter application, config server pending-edit flush before connect, remote open-selects-network, settings update calls client and updates state, regenerate machine ID updates settings, disconnect preserves autoConnect.

- [ ] **Step 2: Implement pages and wire events**

Implement pages with **AwA.Arc** controls (`AwA.Arc` namespace, Arc semantic tokens; confirm each control's API from the Arc docs before use); subscribe to events in `AppStore` (`runtime.stateChanged`, `runtime.logsChanged`, `configServer.stateChanged`, `configServer.instancesChanged`, `configServer.error`, `config.listChanged`) and update Configs/Runtime/ConfigServer/selection. Poll `RefreshRuntimeAsync` every 2 s only while runtime view is visible (or rely on logsChanged event). Error events set ErrorMessage toast. Polish spacing/scroll/responsive width.

- [ ] **Step 3: Run tests, build, launch, screenshot**

Run: `dotnet test ... --filter FullyQualifiedName~AppStore` (PASS), `dotnet build EasyTierDesktop.slnx` (0 errors). Launch app, verify all four pages, language switch zh-CN/zh-TW/en, theme cycle light/dark/auto, Config Server connect to unreachable `udp://127.0.0.1:59999/test` shows Connecting, disconnect works, settings persist.

- [ ] **Step 4: Commit**

Commit: `git add -A && git commit -m "add logs, config server, and settings pages"`.

---

### Task 11: Docs, notices, end-to-end verification

**Files:**
- Create: `README.md`, `THIRD-PARTY-NOTICES.md`, `scripts/run-dev.sh`
- Modify: `docs/superpowers/specs/2026-12-22-easytier-desktop-design.md` only if implementation exposed a fact (no scope change)

**Interfaces:** none.

- [ ] **Step 1: Write docs/scripts**

README: prerequisites (.NET SDK, runtime), `bash scripts/fetch-ffi.sh`, `dotnet build`, `dotnet test`, running backend then app (and `EASYTIER_DESKTOP_BACKEND`/`EASYTIER_FFI_PATH` overrides), privilege notes (TUN needs root/admin; backend auto-start is unprivileged; `no_tun` works unprivileged), Config Server usage, data locations, security note (0600 settings, plaintext secrets), excluded features. `scripts/run-dev.sh`: build backend, set env, launch app with passed args. Third-party notices for AwAUI, AwA.Arc (MIT), EasyTier FFI (LGPL-3.0), Lucide glyphs, Microsoft.Data.Sqlite, Tomlyn, xUnit; LICENSE LGPL-3.0.

- [ ] **Step 2: Final verification**

Run:
```bash
dotnet build EasyTierDesktop.slnx -c Debug
dotnet test tests/EasyTierDesktop.Tests/EasyTierDesktop.Tests.csproj
bash scripts/fetch-ffi.sh   # idempotent
```
Expected: build 0 errors, all tests PASS or explicit native skip, script exits 0. Launch backend + app and capture screenshot; smoke test via UI: create config, edit, save, rename, start `no_tun`, runtime tab, logs page, Config Server connect/disconnect, settings theme+language. Stop processes. Record in final report which checks passed and that real TUN/real Config Server push were not automatically verified.

- [ ] **Step 3: Commit**

Commit: `git add -A && git commit -m "add docs, notices, and dev run script"`.

---

## Self-Review Notes

- Spec coverage: network CRUD/editor/import/export, runtime nodes/logs, app logs, settings, Config Server lifecycle/callbacks/read-only/auto-connect, offline FFI absence, IPC, tests, docs are each owned by a task. Excluded items (favorites, public servers, `qtet://`, credentials UI, service install, update download) are intentionally absent.
- Review Focus mapping: (1) Task 6/7 events & disconnect tests; (2) Task 1/7 framing & handshake tests; (3) Task 5 error/timeout tests; (4) Task 5/6/7 collision/readonly/event tests; (5) Task 3 settings corruption, Task 4 missing-library fallback, Task 2 invalid TOML tests.
- Naming consistency: `IFfiRuntime`, `RuntimeService`, `ConfigServerService`, `CommandRouter`, `AppStore`, `IBackendClient`, operation/topic constants are referenced consistently across tasks.
