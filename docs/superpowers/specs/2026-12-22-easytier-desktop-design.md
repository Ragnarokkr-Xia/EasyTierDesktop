# EasyTier Desktop — Design

Date: 2026-12-22
Status: Draft for approval
Working name: **EasyTier Desktop** (`EasyTierDesktop`)

## 1. Intent and why

Build a cross-platform desktop EasyTier client in C# / .NET 11 with an AwAUI GUI using **AwA.Arc** controls. It mirrors the core workflows of QtEasyTier but uses its own AwA.Arc visual design (no pixel copy), and does not use Qt, `qtet-daemon`, or its JSON-RPC socket protocol.

The backend is reimplemented as a separate C# process that embeds EasyTier through the native FFI library (`libeasytier_ffi`). In addition to the features QtEasyTier already has, the app must support connecting to an EasyTier **Config Server**, receiving instance configurations from it, and running those instances.

I take the purpose to be a practical replacement for QtEasyTier with no Qt runtime dependency and with Config Server support built into the desktop client.

## 2. Goals, non-goals, anti-goals

### Goals (first delivery)

1. A new solution containing an AwAUI desktop frontend and a separate C# backend that owns the EasyTier FFI library.
2. The existing QtEasyTier flows:
   - Network instances: list, create, rename, delete, import/export as TOML file, start/stop. (`qtet://` config share URLs are explicitly not supported.)
   - Basic and Advanced configuration editors covering the same EasyTier fields.
   - Runtime view: node list (local/P2P/relay/server, latency, protocol) and per-instance runtime logs; export logs.
   - Application log page with level filter, clear, and retention limit.
   - Settings: theme (auto/light/dark), language (system/zh-CN/zh-TW/en), auto reconnect, hide server nodes, log level, log retention, backend status.
   - Bottom status bar showing backend connectivity.
3. Config Server (new):
   - Dedicated page to enter server URL, optional hostname, machine ID, secure mode; connect and disconnect.
   - Instances pushed by the Config Server appear in the network list marked as Config Server-managed, read-only, with runtime status and logs.
   - Disconnect stops Config Server-managed instances; on reconnect the server pushes the current set again.
4. Backend runs as its own process; frontend auto-starts it when missing and talks to it over a local socket using our own length-prefixed JSON protocol (not JSON-RPC).
5. Automated tests for domain logic, protocol framing, backend services with a fake FFI layer, real native FFI smoke tests where privilege is not required, and AwAUI headless UI checks.

### Non-goals (first delivery)

- OS service installation/elevation automation (systemd unit, Windows SCM service, UAC/pkexec helper). The backend is service-hostable, but install/uninstall buttons, autostart at login, and a privileged relaunch flow are deferred.
- DDE/DTK desktop integration and the deepin tray plugin.
- Temporary credential management UI (`CredentialManageRpcService`). Secure-mode configuration fields remain; managing credentials is deferred.
- Automatic update download/install.
- Any use of EasyTier data-plane FFI functions.
- Mobile platforms.

### Anti-goals

- No `qtet-daemon` binary, no Qt runtime, no `QLocalSocket`, no JSON-RPC envelope.
- No silent privilege escalation and no world-writable backend socket.
- No storing of Config Server-managed instances as local configurations; the server stays the source of truth.
- No direct FFI calls from the AwAUI UI process.

## 3. Constraints and platform facts

- Target framework: `net11.0` for all projects, built and run with the .NET 11 SDK/runtime.
- GUI engine/control library: AwAUI **0.3.3** (`AwAUI.Desktop.App`, `AwAUI.Markup`, debug-only `AwAUI.DevTools`, test `AwAUI.Headless`) plus **AwA.Arc** `AwAUI.Arc` **0.3.2** (umbrella: Primitives, Extras, Tables, Charts; built against AwAUI 0.3.3). Namespace `AwA.Arc`; icons via `ArcIcons`; do not reference `AwAUI.Shadcn`/`AwAUI.Icons.Lucide`.
  - Startup: `ArcTheme.Register(); ArcControls.Register();` in `Application.Initialize()` (before mounting UI), then `ArcTheme.Attach(root)` after root creation.
  - Theme: semantic Arc tokens/classes (`bg-surface`, `text-foreground`, `text-secondary`, `border-border`, etc.); switch appearance via `ArcTheme.Apply(t => t.Dark(...))`. Respect Arc motion/reduced-motion behavior; no custom animation ignoring `ArcThemeManager.MotionLevel`.
- Native library: prebuilt FFI releases from `https://github.com/710850609/easytier-ffi`. Pinned version **v2.7.1**.
  - Asset naming: `easytier-ffi-<platform>-<arch>-v<version>.tar.gz`, e.g. `easytier-ffi-linux-x86_64-v2.7.1.tar.gz`.
  - Archive contains the shared library, a `.sha256` file, and `BUILD_INFO.txt`.
  - Verified exports include all functions needed below (`parse_config`, `run_network_instance`, `delete_network_instance`, `retain_network_instance`, `list_instance`, `collect_network_infos`, `call_json_rpc`, `start_config_server_client`, `stop_config_server_client`, `is_config_server_client_connected`, `get_error_msg`, `free_string`).
  - Platforms targeted by design: Linux x86_64/aarch64, Windows x86_64, macOS x86_64/aarch64. Linux x86_64 is the verification platform in this environment.
- **Authoritative ABI baseline:** EasyTier upstream tag `v2.7.1` (commit `0d9c52b169dc2112687ddefcf571cd01d383193c`), files under `easytier-contrib/easytier-ffi/src/` (`lib.rs`, `config_server.rs`, `types.rs`, `instance_api.rs`, `json_rpc.rs`, `error.rs`). The Linux release archive does not ship a header, so the builder checks in a reference header `native/include/easytier_ffi.h` reconstructed from those sources and cross-checked against the 2.6.4 header from `qteasytier/qtet-daemon` for unchanged functions. The C# declarations must match that baseline exactly.
  - `KeyValuePair { const char* key; const char* value; }` (`repr(C)`).
  - All functions use the C ABI (`extern "C"`, Cdecl).
  - Callback: `void (*)(const char* event_json, void* user_data)`. `event_json` is valid only for the duration of the callback.
  - Full 2.7.1 callback JSON: `{"event":"run_network_instance"|"delete_network_instance","success":true,"instance_id":"<uuid>","instance_name":"...","network_name":"...","error":null}`. v2.7.1 always emits `success:true`; backend handles `success:false`/non-null `error` defensively for forward compatibility.
  - `get_error_msg(const char** out)` yields one allocated string (null if none); `call_json_rpc` takes raw JSON payload (no Base64 layer) and returns allocated response JSON; `collect_network_infos` returns allocated `key`/`value` strings. All freed with `free_string`.
- **Compatibility baseline for QtEasyTier:** `https://github.com/qteasytier/qt-easy-tier` at `master` commit `6a8e660fde2e3a11962bfc33592c27bb09dd96a2` (project version 3.3.0, EasyTier FFI 2.6.4 upstream). Reference sources (for behavior/layout only, not copied into the product): `assets/docs/readme.png` (visual reference), `src/config/NetworkConfToml.cpp`, `src/core/viewmodels/ConfigEditorViewModel.cpp`, `src/core/runtime/StatusMonitor.cpp`, `src/qml/**`. `field_mapping.json`, `qtet://` URL encoding, and `publicservers.json` are out of scope; no bundled public servers list exists.
- FFI context is a process-global singleton; one backend process per user is the single owner.
- Creating a TUN device needs root on Linux and Administrator on Windows. Without privilege, instances configured with `no_tun = true` and FFI management/Config Server calls still work; TUN instances fail with the FFI error message.
- Machine has an unrelated system EasyTier service on RPC port 15888. The FFI library has no RPC portal, so there is no port conflict; tests must still use unique network names and clean up instances.
- SQLite library `Microsoft.Data.Sqlite`, TOML parser `Tomlyn`, and test stack `xunit` are requested third-party dependencies (see Section 12).

## 4. Approaches considered

1. **C# backend orchestrating `easytier-core` / `easytier-cli` child processes.** Lower interop risk, but many processes, CLI JSON coupling, and Config Server state inferred from logs.
2. **C# backend embedding `libeasytier_ffi` via P/Invoke (chosen).** Single backend process, direct lifecycle APIs, exact `is_config_server_client_connected`, and callback events for Config Server instance changes. Cost: ship native library per platform and manage C ABI memory.
3. **One `easytier-core` process plus direct EasyTier management RPC implementation.** Avoids native embedding but requires reimplementing an undocumented RPC client; highest risk.

Approach 2 was chosen by the user. The prebuilt FFI release repo removes the need to build Rust locally.

## 5. Architecture

```
┌──────────────────────────────┐        ┌───────────────────────────────────────┐
│ EasyTierDesktop.App (AwAUI)  │        │ EasyTierDesktop.Backend (C# process)  │
│  Pages / State / ViewModels  │        │  IPC server                           │
│  BackendClient               │◄──────►│  Services: configs, runtime, config   │
│                              │ local  │  server, logs, settings               │
└──────────────────────────────┘ socket │  FfiRuntime (managed facade)          │
                                        │  EasyTierFfi (LibraryImport)          │
                                        │  SQLite repositories + settings JSON  │
                                        └──────────────────┬────────────────────┘
                                                           │ P/Invoke
                                              ┌────────────▼────────────┐
                                              │ libeasytier_ffi (2.7.1) │
                                              └─────────────────────────┘
```

The backend is a console executable with no console UI (`WinExe` on Windows handled by packaging). It is designed to be hostable by a service wrapper later: no direct dependency on a terminal, file logging, configurable socket path.

### Projects

| Project | Type | Responsibility |
| --- | --- | --- |
| `src/EasyTierDesktop.Contracts` | class library | IPC envelopes, DTOs, enums, stable error codes, protocol version. No dependencies. |
| `src/EasyTierDesktop.Backend` | executable | FFI interop, domain/config logic, SQLite storage, services, IPC server. |
| `src/EasyTierDesktop.App` | AwAUI desktop executable | UI pages/components, client-side state, IPC client, localization, theme. |
| `tests/EasyTierDesktop.Tests` | xUnit | Unit/integration/headless tests for all non-GUI and GUI state pieces. |

No separate `Core` project is required initially; backend domain classes live in `EasyTierDesktop.Backend/Domain` and are testable without the FFI.

## 6. Backend

### 6.1 FFI interop (`Interop/EasyTierFfi.cs`, `Interop/FfiRuntime.cs`)

- Use `[LibraryImport("easytier_ffi")]` / `[DllImport]` with explicit `CallingConvention.Cdecl`; all strings UTF-8.
- Struct:

  ```csharp
  [StructLayout(LayoutKind.Sequential)]
  struct KeyValuePair { public IntPtr Key; public IntPtr Value; }
  ```

- Native library is loaded from the backend output directory (`libeasytier_ffi.so`, `easytier_ffi.dll`, `libeasytier_ffi.dylib`). If loading fails, backend starts in `ffiUnavailable` state and reports a clear error; UI status shows backend not ready. Non-FFI features (config list/edit, logs, settings) stay usable.
- Memory rules:
  - Every native string returned by `get_error_msg`, `call_json_rpc`, and each `KeyValuePair.Key/Value` from `list_instance` / `collect_network_infos` is copied to a managed string and freed with `free_string`.
  - `get_error_msg` returns one pointer; null means no message.
  - `collect_network_infos` is called with a capacity (e.g. 64) and retried once with a larger buffer if the returned count equals capacity.
- Managed facade exposes:
  - `ParseConfig(string toml)`
  - `RunNetworkInstance(string toml)`
  - `DeleteNetworkInstances(IReadOnlyList<string> names)`
  - `RetainNetworkInstances(IReadOnlyList<string> names)`
  - `ListInstances()` → name/ID pairs
  - `CollectNetworkInfos(int max)` → list of `(Name, Json)`
  - `CallJsonRpc(service, method, domain, payloadJson)` → JSON string
  - `StartConfigServerClient(url, hostname, machineId, secureMode, callback, userData)`
  - `StopConfigServerClient()`, `IsConfigServerClientConnected()`
- Callback:
  - Static `[UnmanagedCallersOnly]` method receives `eventJson` + `userData`.
  - `userData` is a `GCHandle` to the `FfiRuntime` or a static bridge.
  - The callback only copies the UTF-8 JSON string into a thread-safe queue and writes to a wake-up `Channel`. It must **never** call any FFI function, because the FFI rejects re-entrant calls from the callback thread.
- All FFI calls run on one dedicated single-threaded worker loop (`Channel<FfiWorkItem>`). Services await results with `TaskCompletionSource`. This serializes native state access and keeps the IPC server responsive.
- On backend shutdown: stop Config Server client, then retain/delete all instances, dispose handles, free library if unloaded (not required on process exit).

### 6.2 Configuration domain

`NetworkConfig` reproduces the EasyTier fields and defaults of QtEasyTier:

- Metadata: `InstanceName` (unique key), `DisplayName`.
- Basic: hostname, networkName, networkSecret, dhcp (default true), ipv4, latencyFirst (false), privateMode (true), servers (uri + optional publicKey).
- Encryption/basic: enableEncryption (true), encryptionAlgorithm (`aes-gcm`), noTun (false), mtu (1380), listenAddresses, proxyNetworks (cidr, mappedCidr, allow default tcp/udp/icmp), customRoutes.
- Transport flags: enableKcpProxy, disableKcpInput, enableQuicProxy, disableQuicInput, disableRelayKcp, disableRelayQuic, enableRelayForeignNetworkKcp, enableRelayForeignNetworkQuic.
- P2P: disableUdpHolePunching, disableTcpHolePunching, disableUpnp, needP2p, lazyP2p, p2pOnly, disableP2p, disableSymHolePunching, relayAllPeerRpc, bindDevice (default true).
- Performance/system: multiThread (default true), useSmoltcp, enableIpv6 (default true), devName.
- Services: enableExitNode, systemForwarding, acceptDns, defaultProtocol (default `tcp`), exitNodes, enableForeignNetworkWhitelist, foreignNetworkWhitelist.
- Secure mode: secureModeEnabled, localPrivateKey, credentialFile.

Behavior:
- `NetworkConfigToml`: deterministic writer matching QtEasyTier TOML layout (`instance_name` optional; root fields; `[secure_mode]`; `[network_identity]`; `[[peer]]`; `[[proxy_network]]`; `[flags]`). When `dhcp = true`, `ipv4` is omitted. Runtime payload includes `instance_name`; file export omits it.
- Secure mode: when enabled, generate X25519 key pair if private key is empty; derive `local_public_key` from `local_private_key` for TOML. .NET has no built-in X25519 public API suitable here; implement RFC 7748 X25519 scalar multiplication in managed code (small, testable) rather than adding a crypto package.
- `ConfigValidator`: non-empty display name on create/rename; duplicate server URIs rejected; proxy CIDR must be non-empty, unique, allow list non-empty and only tcp/udp/icmp. Field-level UI validation mirrors these messages.
- Config import/export is TOML file only. Imported file may have any valid `.toml`/text extension chosen in the file picker; exported file path gets `.toml` appended when missing. No `qtet://` URL encoding/decoding and no `field_mapping.json` asset.
- Config import creates a new local config with a unique instance name; import of a config whose network name duplicates an existing local config is still allowed (names are per-instance).
- New config: unique instance name `ET-<8 hex>`, display name `新配置 N` (localized on frontend; backend stores the given display name; default generated using current UI culture-neutral `New Configuration N`? Decision below).

**Decision:** display name generated by backend as `New Configuration N` / `新配置 N` based on the frontend-supplied `locale` hint in the create request; instance name is `ET-<8 hex>`.

### 6.3 Services

- `ConfigService`: CRUD on local configs in SQLite; rename; reset-to-defaults; import/export TOML file; save immediate (frontend debounces edits ~300 ms and calls save).
- `RuntimeService`:
  - Start local config: serialize TOML with `instance_name`, call `RunNetworkInstance`; set state Starting; store reconnect cache entry; write app log; push state event.
  - Stop local config: call `DeleteNetworkInstances([instanceName])`; state Stopping → Stopped; remove reconnect cache; push event.
  - Delete running config: stop first, then delete from SQLite.
  - Stop all on backend shutdown (best effort).
  - 2-second reconciliation tick on FFI worker: `CollectNetworkInfos`, parse each value.
    - Running info JSON contains `running`, `error_msg`, `my_node_info`, `routes`, `peers`, `events` (same shape QtEasyTier parses).
    - Map state: stopped config not in manager; newly started present with `running=false` → Starting; `running=true` → Running; `error_msg` non-empty → Error. Timeout 15 s from start with no Running becomes Error with message.
    - Push state deltas (`runtime.stateChanged`).
    - Build node list: local node + routes excluding self; direct peers from `peers[].conns[]`; protocol from `tunnel.tunnel_type`; latency from `stats.latency_us` (minimum, µs→ms floor), fallback `path_latency`; public server detection from `feature_flag.is_public_server`; connection type levels Local/Server/P2P/Relay (`green`/`blue`/`orange`/`red` mapping decided in UI).
    - Runtime log: format `events[]` entries (level, time, message) into readable lines; retain per-instance ring buffer (max 1000 lines). Push incremental batches or let UI poll `runtime.snapshot`.
  - Reconnect cache (precise lifetime):
    - Entry `(instance_name, config_json)` is inserted only after `RunNetworkInstance` returns success (it represents the desired-running set), regardless of whether auto reconnect is currently enabled.
    - Entry is removed on explicit stop, config delete, startup reconnect `RunNetworkInstance` failure, or when a running instance transitions to Error.
    - Backend startup order: (1) if auto reconnect is enabled, run cached entries in insertion order; failed runs are removed and logged; (2) then, if Config Server auto-connect is enabled, start the Config Server client.
    - Startup name collision: local reconnect runs first, so a later Config Server `run_network_instance` with an existing name is rejected by FFI and never appears in the remote list; the local instance wins. No automatic retry of a rejected remote instance is performed by the backend.
- `ConfigServerService`:
  - State enum: `Disconnected`, `Starting`, `Connecting`, `Connected`, `Stopping`.
  - Settings ownership: connection fields (`url`, `hostname`, `machineId`, `secureMode`) and the independent `autoConnect` switch are persisted in settings JSON via `configServer.updateSettings` while state is `Disconnected`. UI edits are debounced (~300 ms) to that operation. Empty machine ID is replaced with a generated UUID before save. `configServer.connect` accepts no connection payload; it persists nothing by itself and uses the saved settings (so "Connect" sends any pending field edit first). `Disconnect` never changes `autoConnect`; the switch is a preference, not a connection side effect. At backend startup, if `autoConnect` is true and `url` is non-empty, auto-start the connection using saved settings.
  - `Connect()`:
    - Validate URL (full URL for 2.7.x; `udp|tcp|ws|wss://host:port/path`; reject whitespace-only/malformed) and non-empty machine ID (auto-generated if empty). 
    - Reject if already active (`config_server_active`). Call `StartConfigServerClient`. On failure return FFI error and stay Disconnected.
    - On success state=`Connecting`; poll `IsConfigServerClientConnected` every 1 s (or after events) → `Connected` when true; if previously connected and false → `Connecting` (client retries internally).
  - Callback events: `event` = `run_network_instance` or `delete_network_instance`; fields `success`, `instance_id`, `instance_name`, `network_name`, `error`. FFI 2.7.1 emits `success:true`, `error:null`; backend still defines behavior for failure events:
    - Copy to pending event queue; worker drains. On run with `success:true`: upsert `RemoteInstance { InstanceId, InstanceName, NetworkName, AddedAt }`; mark runtime state Starting; query runtime snapshot; push `configServer.instancesChanged`.
    - On run with `success:false` or non-null `error`: do not add/keep a remote entry; log error and push event `configServer.error {message}`.
    - On delete with `success:true`: remove from remote map; push `configServer.instancesChanged`.
    - On delete with `success:false` or non-null `error`: keep the existing remote entry, log error and push `configServer.error`.
  - Remote instances are listed through `config.list` with `source: "configServer"`, `readOnly: true`, plus `instanceId` and `networkName`. They do not exist in SQLite, cannot be edited/renamed/deleted/started/stopped. Start/stop/delete/save commands targeting them return `readonly_instance`.
  - `Disconnect()`: state `Stopping`; call `StopConfigServerClient`, which deletes managed instances and may emit delete events. In FFI 2.7.1 the client is taken and marked inactive even when deletion partially fails (the call returns -1 with an error). Therefore, regardless of result: clear remote map and pending remote events; state `Disconnected`. On stop failure, additionally log the error, push `configServer.error`, and best-effort call `DeleteNetworkInstances` for the previously tracked remote names to avoid leftovers. `Disconnect` is also allowed while state is `Connecting`.
  - Backend restart: remote map is empty until Config Server reconnects and pushes configs; no stale remote entries.
- `LogService`: app log persisted in SQLite; levels info/warning/error; max entries from settings; clear; list newest first or chronological (UI decision: newest first like original? original displays in insertion order; choose newest last? UI shows list; design: return chronological ascending, frontend scrolls to latest). Log level filter mapping: setting 0=info,1=warning,2=error,3=off (matching original indices where 0=信息,1=警告,2=错误,3=关闭).
- `SettingsService`: JSON file; defaults and normalization (same as original plus config server fields). Theme/language defaults. `hideServerNodes`, `maxLogEntries` clamp 1..1000, `logLevel` 0..3.

### 6.4 SQLite schema

Path: `AppPaths.DataDirectory` (Linux `~/.config/EasyTierDesktop` or `$XDG_CONFIG_HOME/EasyTierDesktop`, Windows `%APPDATA%\EasyTierDesktop`, macOS `~/Library/Application Support/EasyTierDesktop`). Files: `easytier-desktop.db`, `settings.json`, `logs/` for backend file logs.

```sql
network_configs(instance_name TEXT PRIMARY KEY, display_name TEXT NOT NULL,
                config_json TEXT NOT NULL, created_at TEXT NOT NULL, updated_at TEXT NOT NULL);
app_logs(id INTEGER PRIMARY KEY AUTOINCREMENT, timestamp TEXT NOT NULL, level TEXT NOT NULL,
         source TEXT NOT NULL, message TEXT NOT NULL);
reconnect_cache(instance_name TEXT PRIMARY KEY, config_json TEXT NOT NULL, updated_at TEXT NOT NULL);
```

`config_json` stores the full `NetworkConfig` (System.Text.Json, source-generated context for AOT friendliness). Schema initialized idempotently at backend startup.

## 7. Frontend/backend IPC

- Transport:
  - Unix: Unix domain socket at `$XDG_RUNTIME_DIR/easytier-desktop/backend.sock` (fallback `AppPaths.DataDirectory/backend.sock`), directory mode 0700, socket mode 0600.
  - Windows: named pipe `\\.\pipe\EasyTierDesktop-<currentUserSid>` (user-scoped) via `NamedPipeServerStream`/`NamedPipeClientStream`.
  - Override: env `EASYTIER_DESKTOP_SOCKET` (used by tests and custom launches).
- Framing: 4-byte big-endian unsigned length + UTF-8 JSON payload; max frame 16 MiB. Reject zero/oversized frames; close that client.
- Envelope (not JSON-RPC):
  - Request: `{"kind":"req","id":123,"op":"config.list","payload":{...}}`
  - Success response: `{"kind":"res","id":123,"ok":true,"payload":{...}}`
  - Error response: `{"kind":"res","id":123,"ok":false,"error":{"code":"not_found","message":"..."}}`
  - Event: `{"kind":"evt","topic":"runtime.stateChanged","payload":{...}}`
- Protocol version 1. First request must be `system.hello` with `{protocol:1, client:"app", version:"..."}`; mismatched protocol returns `protocol_mismatch` error and closes.
- Version compatibility rule: protocol version is the compatibility gate. A backend with the same protocol but a different app version is accepted; Settings shows both versions so the mismatch is visible. On `protocol_mismatch`, the frontend does not kill or replace the backend (another GUI may own it); it stays disconnected and shows an actionable error with the socket path and how to stop/restart the stale backend.
- Multiple sequential/pipelined requests per connection allowed; responses may be out of order matched by `id`. Backend supports multiple GUI clients (latest state broadcast to all), but normally one.
- Events are best-effort push; frontend can always re-query state for resync.

### Operations (initial set)

| Operation | Payload → Result |
| --- | --- |
| `system.hello` | `{protocol, client, version}` → `{backendVersion, protocol, ffiVersion, ffiLoaded, privileged, socketPath}` |
| `config.list` | `{}` → `{local:[ConfigSummary], remote:[RemoteSummary]}` |
| `config.get` | `{instanceName}` → `NetworkConfig` (local only) |
| `config.create` | `{locale?}` → `{instanceName}` |
| `config.save` | `{config}` → `{ok:true}` (validates; fails if readonly/remote) |
| `config.rename` | `{instanceName, displayName}` → `{ok:true}` |
| `config.delete` | `{instanceName}` → `{ok:true}` (stops first if running) |
| `config.reset` | `{instanceName}` → `NetworkConfig` defaults saved |
| `config.importFile` | `{path}` → `{instanceName}` (TOML file) |
| `config.exportFile` | `{instanceName, path}` → `{path}` (TOML file) |
| `network.start` | `{instanceName}` → `{state}` |
| `network.stop` | `{instanceName}` → `{state}` |
| `runtime.snapshot` | `{instanceName}` → `{state, stateMessage, nodes:[NodeInfo], logs:[RuntimeLogLine]}` |
| `runtime.exportLogs` | `{instanceName, path}` → `{path}` |
| `configServer.getState` | `{}` → `{state, connected, url, hostname, machineId, secureMode, autoConnect, remote:[RemoteSummary], lastError}` |
| `configServer.updateSettings` | `{url, hostname, machineId, secureMode, autoConnect}` → state (only while `Disconnected`; empty machineId replaced by new UUID; does not connect) |
| `configServer.connect` | `{}` → state (uses saved settings; returns `validation_failed` if URL missing/invalid; rejects if active) |
| `configServer.disconnect` | `{}` → state (clears remote entries regardless of FFI stop result; may push `configServer.error`) |
| `log.list` | `{level:"all"|"info"|"warning"|"error", limit?}` → `[LogEntry]` |
| `log.clear` | `{}` → `{ok:true}` |
| `settings.get` | `{}` → `Settings` |
| `settings.update` | `{settings}` → `Settings` |

Events:
- `backend.statusChanged` → `{ffiLoaded, privileged, message}`
- `runtime.stateChanged` → `{instanceName, state, stateMessage}`
- `runtime.logsChanged` → `{instanceName}` (UI re-queries snapshot)
- `configServer.stateChanged` → state object
- `configServer.instancesChanged` → `{remote:[RemoteSummary]}`
- `configServer.error` → `{message}` (callback failure or disconnect cleanup failure)
- `config.listChanged` → `{}` (local list changed)

Stable error codes: `bad_request`, `protocol_mismatch`, `not_found`, `validation_failed`, `readonly_instance`, `already_running`, `not_running`, `ffi_unavailable`, `ffi_error`, `config_server_active`, `config_server_not_active`, `io_error`, `internal_error`.

### Backend process lifecycle

- Backend single-instance lock: acquire an exclusive lock file next to the socket before listening; second instance exits.
- Frontend `BackendClient.EnsureConnectedAsync()`: try connect (2 s); if missing, locate backend executable:
  1. `EASYTIER_DESKTOP_BACKEND` env var (dev/tests),
  2. sibling `EasyTierDesktop.Backend` in app directory,
  3. dev layout `src/EasyTierDesktop.Backend/bin/<config>/net11.0/...`.
  Start it detached with `--socket <path>` (and hidden/no window on Windows), wait up to 10 s for socket, then handshake. Retry every 2 s while disconnected; show status bar red/orange/green.
- Backend keeps running when GUI closes if started detached (so Config Server stays connected); this is intentional. If the GUI launched it, logs note PID. Backend exits on SIGTERM/Ctrl+C or `system.shutdown` (not exposed in UI first delivery).
- Privilege check in backend: on Unix `geteuid()==0`; on Windows check admin role. Report in `system.hello`. UI shows a warning banner on Network page when starting a TUN instance on unprivileged backend, using the FFI error message.

## 8. Frontend (AwAUI)

### Visual language

The user explicitly allowed an independent AwAUI design; QtEasyTier styling is no longer a constraint. Keep the functional layout patterns below, choose tasteful AwAUI-native visuals.

- Stack: **AwA.Arc** controls on AwAUI (`AwAUI.Arc` 0.3.2): Arc `Button`, `Input`/`FormItem`, `Switch`, `Select`, `Tabs`, `Dialog`, `Card`, `Badge`, `Alert`, `Tooltip`, `ScrollArea`, `SegmentedControl`/`ChipGroup`, `EmptyState` etc. with Arc semantic tokens and Tailwind utility classes; icons via `ArcIcons`. Clean light/dark Arc theme. Use comfortable spacing and responsive resizing rather than copying the QtEasyTier screenshot. Arc controls that need optional packages are avoided; use the umbrella `AwAUI.Arc` family only.
- Window: `EasyTier Desktop`, default 1080×720, minimum 780×560. Native title bar. Main layout:
  - Left 64 px icon rail: app mark; nav buttons (Network, Logs, Config Server, Settings); spacer; language menu; theme cycle button. Active button has accent background; tooltips on hover.
  - Main content area fills remainder.
  - Bottom 28 px status bar: colored dot + backend status text; right side optional Config Server connection indicator.
- Network page uses a master-detail layout: instance list on the left (cards/rows with state indicator, status text, start/stop action), detail panel on the right with tabs and scrollable card groups. Other pages use a centered, max-width content column inside a scroll area. Page titles 24 px bold, controls 13–14 px, consistent gaps.
- Status colors: green (running/connected), orange (transition/connecting), red (error/disconnected), blue (informational/P2P); dark variants adjusted for contrast. Selected row accent-tinted.
- Localization: zh-CN (default), zh-TW, en; system follows OS culture; instant switch without reload. Strings in frontend resource dictionaries; backend messages remain English detail + stable code, frontend localizes known codes and shows detail. Page titles: 网络配置 / 运行日志 / 配置服务端 / 设置.

### Pages

1. **Network**
   - Left panel (approx. 240 px): title `实例列表`; list of local and remote entries; empty state; bottom buttons `新建配置` (primary) and `导入配置` (outline, opens a TOML file picker directly; no URL import dialog).
   - Row: display name (or instance name), state text (未运行/启动中/运行中/停止中/出错), left stripe colored when active/error, right action button (play green for stopped, red square for running; hidden/disabled for remote). Busy states disable action. Context menu on local rows: rename, delete (confirm dialogs). Clicking selects.
   - Right panel states:
     - None selected: centered hint `请先选中或新建配置项`.
     - Local stopped or error: editor with line tabs `基础设置` / `高级设置`, matching original field grouping and controls (text, password with reveal, switch, combo, number input 576–1500, editable string lists, server list, proxy network list, file path, key actions). Immediate auto-save debounce 300 ms; bottom bar `导出配置`, `清空配置`.
     - Local running/starting/stopping: runtime view with tabs `运行状态` / `运行日志`; node cards (IP, hostname, local badge or colored connection-type badge; latency colored by thresholds; protocol) and log text area; bottom buttons `导出日志` (and credential button omitted in first delivery).
     - Remote (Config Server-managed): read-only runtime view with header badge `配置服务端` + instance name/network name; tabs `运行状态` / `运行日志`; no edit/delete/start/stop actions. If server removes it while selected, selection clears.
   - `dhcp=true` disables IPv4 input; whitelist switch controls whitelist input. Server list/proxy list add/edit/delete via dialogs. Editing is disabled while state is Starting/Stopping (and for running we show runtime anyway).
2. **Logs**
   - Title `运行日志`; filter chips All/Info/Warning/Error; counter `已保存 N / M`; `清空日志`; card list with level badge, timestamp, message; empty state.
3. **Config Server** (new)
   - Title `配置服务端`.
   - Card 1 connection status: colored dot, state text (`未连接`, `正在启动`, `正在连接服务端`, `已连接`, `正在断开`), last error.
   - Card 2 connection settings: Server URL (placeholder `udp://host:22020/token`), Hostname (optional, default system hostname), Machine ID (prefilled UUID with regenerate button), Secure mode switch, Auto-connect switch; primary button `连接` or destructive `断开连接` depending on state; inputs and auto-connect switch disabled while active, editable while disconnected and auto-saved (debounced). Connect is disabled for empty/invalid URL. `断开连接` leaves auto-connect unchanged. Explanatory hint: auto-connect reconnects the Config Server when the backend starts.
   - Card 3 managed instances: list of remote instances (name, network name, instance ID, status badge) with `在“网络配置”中查看` action; empty hint when connected but nothing pushed, or when disconnected. Explanatory text: instances are controlled by the server and read-only locally; disconnect stops them.
4. **Settings**
   - Title `设置`; cards: Behavior (auto reconnect switch backed by backend reconnect setting; hide server nodes; auto check updates placeholder removed), Log settings (level select, max entries 1–1000), Version information (app version, EasyTier FFI version via `system.hello`, backend status/privilege, `关于` links), Backend card (state, socket path, FFI loaded, privileged yes/no; no install/uninstall buttons this delivery).
   - Theme/language can also be changed from rail.
   - `autoReconnect` setting in backend persisted in settings JSON; toggle available even when backend connected (backend connected is required to show page at all).

### Client state architecture

- Single `AppStore` (or a small set of AwAUI reactive classes) holding: connection status, current page, configs, remote instances, selected instance, runtime snapshots, config server state, logs, settings, toasts/errors, dialogs.
- `BackendClient`: connection loop, handshake, request/response map, event dispatch; exposes typed async methods for each operation. All calls marshaled to UI thread before updating reactive state.
- Reactive lists replaced immutably (`State<IReadOnlyList<T>>`) per AwAUI rules; stable keys on loops.
- Polling/refresh: events drive updates; on reconnect, full resync (`config.list`, `settings.get`, log when page opens, `configServer.getState`).
- File imports/exports use AwAUI `Platform.Files` pickers and paths.

## 9. Config Server end-to-end flow

1. User opens Config Server page; edits URL, optional hostname, machine ID, secure mode and the auto-connect switch. Each edit is saved via `configServer.updateSettings` (debounced) while disconnected.
2. User clicks Connect. Frontend flushes pending edits, then sends `configServer.connect` with no payload. Backend validates saved settings and calls FFI `start_config_server_client` on the FFI worker.
3. FFI returns 0 immediately even if the server is unreachable; backend state `Connecting`, pushes event. EasyTier retries in the background.
4. Backend polls `is_config_server_client_connected`; when true sets `Connected`.
5. Config Server's reverse RPC calls `run_network_instance` with a config; FFI starts it and invokes the C callback with event JSON. Callback enqueues text. Worker drains: adds remote descriptor, queries runtime snapshot on next tick, pushes `instancesChanged`. Network page now lists it with badge; selecting shows runtime.
6. When server deletes config, FFI stops instance and callback emits `delete_network_instance`; remote entry disappears.
7. Disconnect calls `stop_config_server_client`; FFI stops managed instances and tears down the client even on partial failure. Backend always clears remote entries and sets `Disconnected`, reports any stop error, and best-effort deletes leftovers. `autoConnect` is unchanged. Local instances are unaffected.
8. Backend restart: if `autoConnect` is on, backend starts the Config Server client after restoring local reconnect-cache entries; remote entries appear only when the server pushes them.
9. If user starts a local config with the same instance name as a remote one, FFI returns an error; surfaced as FFI error toast. If a remote config collides with an already-running local instance, FFI rejects it and no remote entry is added.

## 10. Error handling and observability

- Backend logs to rolling files under `AppPaths.DataDirectory/logs` (simple date-stamped files, 7-day or size rotation) and writes app-level events to SQLite `app_logs` (respecting configured level). Never log secrets, private keys, or full config server token URLs in clear.
- FFI failure: read `get_error_msg` immediately on the FFI worker and include as `ffi_error` detail.
- IPC errors: unknown op → `bad_request`; invalid payload → `validation_failed`; socket disconnect fails pending requests with `backend_disconnected` frontend-side.
- UI: global toast/error dialog for failed operations; inline hints in empty states; busy/disabled states during transitions.
- Diagnostics in Settings: backend version, FFI version from `system.hello`, socket path, privilege flag.

## 11. Testing and verification

- Unit tests:
  - NetworkConfig defaults; TOML round-trip incl. DHCP omission, secure mode keys, peers/proxy networks; X25519 known-answer vector.
  - Validator cases.
  - SQLite repositories (temp DB) for configs, logs, reconnect cache.
  - IPC framing with partial frames, multiple frames, zero/oversized frames; envelope serialization.
  - ConfigServerService and RuntimeService state machines against `IFfiRuntime` fake (including callback event handling, stop/disconnect behavior, read-only enforcement).
  - Fake FFI tests for reconnect cache behavior.
- Native interop tests (skipped when library absent):
  - Load `libeasytier_ffi`, call `list_instance`/`collect_network_infos` on empty manager, `RunNetworkInstance` with `no_tun=true` unique config, observe Running in snapshot, `DeleteNetworkInstances`, confirm gone.
  - `StartConfigServerClient` with an unreachable local UDP URL returns success, `IsConfigServerClientConnected` false, then `Stop` succeeds. No root required.
  - `ParseConfig` valid/invalid TOML and error retrieval/free rules.
- Frontend: AwAUI headless tests for core view-model state transitions (selection, read-only remote enforcement, form field metadata, theme/language switch); manual/visual check with the live app via screenshot.
- End-to-end manual check: launch backend and AwAUI app on Linux display, screenshot, create/edit/start `no_tun` instance, view runtime snapshot/logs, Config Server page connect to unreachable URL (shows Connecting), disconnect; verify process stays healthy and tests pass.
- Real TUN and real Config Server push require elevated backend and a server; report as not verified automatically.

## 12. Dependencies, assets, licensing

- NuGet (approval requested):
  - AwAUI 0.3.3 packages + AwAUI.Arc 0.3.2 listed in Section 3 (user-requested UI stack; AwA.Arc controls).
  - `Microsoft.Data.Sqlite` (10.0.16, compatible with net11.0).
  - `Tomlyn` (TOML parse; writer may be hand-rolled).
  - `xunit`, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk`.
- Native: FFI v2.7.1 from `710850609/easytier-ffi` releases; fetch script (`scripts/fetch-ffi.sh` + `.ps1`) downloads the matching platform archive, verifies `.sha256`, extracts to `native/<rid>/`, and MSBuild copies it to backend output. Not committed as binary; CI/dev run the script. Version pinned in one props file. Fallback to `EASYTIER_FFI_PATH` env override.
- No runtime data/assets are copied from QtEasyTier (no `publicservers.json`, no `field_mapping.json`); only behavior and layout are mimicked. Icons use `ArcIcons` shipped with AwA.Arc (Lucide glyphs). Include `THIRD-PARTY-NOTICES.md` covering AwAUI, AwA.Arc (MIT), EasyTier FFI (LGPL-3.0), Lucide, and NuGet packages. Our source code is original C#.
- Project license: not decided by user; default to LGPL-3.0 for ecosystem compatibility with EasyTier and QtEasyTier. Builder may add LICENSE with LGPL-3.0 text and notices.
- Secret storage (settled call): connection fields including a token-bearing Config Server URL are stored in plaintext `settings.json` with file mode 0600 on Unix, consistent with network secrets and private keys already stored in user-only storage. No OS keychain dependency is added. Logs and error events must redact config server URLs/tokens; README documents that the config directory is sensitive.

## 13. Delivery slices (rough)

1. Solution scaffold, props, FFI fetch scripts, contracts, test project.
2. Domain + storage: models, TOML, validator, X25519, SQLite repositories, settings, log service.
3. FFI interop + runtime/config-server services with fake and native tests.
4. IPC server/client + backend host + auto-start + handshake.
5. AwAUI shell (rail, status bar, theme, localization) and Network page with editor/runtime.
6. Logs, Config Server, Settings pages; dialogs; polish.
7. Full test pass, app/backend launch and screenshot verification, README/run instructions.

## 14. Calls made by the planner (check these)

- Working project name: `EasyTierDesktop` (repository root).
- UI style is AwAUI-native using **AwA.Arc** controls (`AwAUI.Arc` 0.3.2 with AwAUI 0.3.3, 1080×720), not a copy of QtEasyTier visuals; only workflow/layout patterns are kept.
- FFI version v2.7.1 from `710850609/easytier-ffi`; ABI baseline is upstream EasyTier v2.7.1 source; a reference header is checked in because the archive has no header.
- QtEasyTier compatibility baseline is master commit `6a8e660` (3.3.0), as listed in Section 3.
- Backend is a per-user detached process auto-started by GUI; OS service/elevation automation deferred. Protocol version is the compatibility gate; stale backend with same protocol is accepted and shown in Settings.
- Config Server gets its own sidebar page; remote instances are read-only, not persisted locally. `autoConnect` is an independent persisted switch; disconnect does not toggle it. Saved settings are used on Connect and at backend startup.
- Reconnect cache semantics, callback failure handling, disconnect failure cleanup, and startup local-before-Config-Server ordering are as settled in Section 6.3.
- Config Server URL (including token) is stored plaintext in mode-0600 settings JSON; redacted from logs.
- `qtet://` config URL import/export is excluded; configs import/export as TOML files only (no `field_mapping.json`). Favorite nodes are excluded entirely (no favorites page, service, table, or operations; no `publicservers.json`).
- First delivery excludes credential-management UI, update download, autostart-at-login, DDE/tray.
- Dependency set and LGPL-3.0 default license/notices as in Section 12.
