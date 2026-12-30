# EasyTier Desktop

English | [简体中文](README.zh-CN.md)

EasyTier Desktop is a cross-platform desktop client for [EasyTier](https://github.com/EasyTier/EasyTier), written in C# on .NET 11.

- **Frontend:** a separate desktop process built with [AwAUI](https://github.com/AwAUI/AwAUI) 0.3.3 and [AwA.Arc](https://github.com/AwAUI/AwA.Arc) (`AwAUI.Arc` 0.3.2) controls and icons (`ArcIcons`).
- **Backend:** a separate C# process that owns configuration storage (SQLite), application logs, runtime state, and embeds EasyTier through the native `libeasytier_ffi` 2.7.2 library.
- **IPC:** the frontend and backend talk over a local socket (Unix domain socket on Linux/macOS, named pipe on Windows with a configurable name and optional ACL) using a custom length-prefixed JSON protocol.
- **Pages:** Network, Logs, Config Server, and Settings. Theme (auto/light/dark) and language (system, `zh-CN`, `zh-TW`, `en`) can be switched from the left icon rail.

The backend can stay running when the GUI closes (detached, by design, so a Config Server connection can remain active); it is single-instance per user/socket.

## Screenshots

The screenshots below show the real EasyTier Desktop UI with seeded demo data. Each image is split diagonally between the light theme (left) and dark theme (right).

| Network — Runtime | Network — Editor |
| --- | --- |
| ![Network page showing a running instance runtime view](docs/images/network-runtime.png)<br>**Network runtime view** — running instance with nodes, proxy CIDRs, and listeners | ![Network page showing a stopped instance configuration editor](docs/images/network-editor.png)<br>**Configuration editor** — stopped instance basic settings |
| **Logs** | **Config Server** |
| ![Logs page](docs/images/logs.png)<br>**Logs** — persisted application logs with level filters | ![Config Server page](docs/images/config-server.png)<br>**Config Server** — connection status, settings, and managed instances |
| **Settings** | |
| ![Settings page](docs/images/settings.png)<br>**Settings** — behavior, log level and retention, and version information | |

## Relationship to QtEasyTier

This project uses [QtEasyTier](https://github.com/qteasytier/qt-easy-tier) as a behavioral reference for its EasyTier desktop workflows, but is an independent C#/.NET implementation with its own architecture and UI; it shares no runtime components or assets with that project.

**Similarities**

- Core network-instance workflows: local configuration list/create/rename/delete, TOML import/export, start/stop, runtime node status and runtime logs, persisted application logs, and settings.
- Config Server support: URL/hostname/machine ID/secure-mode/auto-connect settings, connect/disconnect, and read-only server-managed instances with runtime status and logs.

**Differences**

- Frontend is built with AwAUI + AwA.Arc controls (C#/.NET 11) with its own visual design, rather than Qt/QML.
- Backend is a separate C# process embedding the native EasyTier FFI library (`libeasytier_ffi` 2.7.2), rather than a Qt daemon or a JSON-RPC socket interface; frontend/backend IPC uses a custom length-prefixed JSON protocol over Unix domain sockets or Windows named pipes.
- Additional backend/platform features: SQLite-backed reconnect cache, rolling file logs, corrupt-database recovery, configurable Unix socket permissions and Windows pipe name/ACL, and frontend reconnect/resync.

## Prerequisites

- **.NET SDK 11 or newer** to build, and the .NET 11 runtime to run development (framework-dependent) builds. All projects target `net11.0`. Release publishes use NativeAOT (`PublishAot` is enabled for the app and backend), so the published Linux executables do not require a .NET runtime; NativeAOT publishing on Linux needs `clang` and `zlib1g-dev`.
- **Rust 1.95 or newer**, `git`, `protoc`, and a C toolchain to build the native EasyTier FFI library from upstream source. On Linux, `clang`, `llvm`, `lld`, and `mold` are recommended (the build script falls back to `lld` or `bfd` when `mold` is unavailable).
- **Network access** to fetch the pinned EasyTier source tag unless you provide a prebuilt library yourself (see `EASYTIER_FFI_PATH` below).
- **Supported platforms:** Linux (x86_64/aarch64), Windows (x86_64/arm64), macOS (x86_64/arm64). The FFI build script supports Linux, macOS, and Windows (Git Bash); the release workflow tests on Linux and packages Linux and Windows. Linux x86_64 is the platform used for end-to-end verification in this repository.
- **No root/Administrator required** for building, tests, configuration editing, logs, settings, Config Server management calls, or `no_tun = true` instances. Real TUN creation needs root on Linux or Administrator on Windows.

## Getting started

All commands below run from the repository root.

### 1. Build the native EasyTier FFI library

Linux/macOS/Windows (Git Bash):

```bash
bash scripts/build-ffi.sh
```

The script shallow-fetches the pinned EasyTier upstream tag **v2.7.2** from `https://github.com/EasyTier/EasyTier` into `native/.easytier-ffi-build`, builds the `easytier-ffi` crate with `cargo build --release --package easytier-ffi`, and installs the resulting shared library (`libeasytier_ffi.so`, `libeasytier_ffi.dylib`, or `easytier_ffi.dll`) into `native/`. The build directory and binary are gitignored; MSBuild copies the library into the backend and test output directories when present. Re-running the script reuses the cached checkout and Cargo target directory, so rebuilds are incremental. The first build needs network access to fetch the source and Cargo dependencies and may take several minutes.

- Override the EasyTier tag or ref with `EASYTIER_VERSION` (default `v2.7.2`; the product is designed and tested against 2.7.2).
- Override the upstream repository (for mirrors) with `EASYTIER_REPO_URL`.
- Override the build directory with `EASYTIER_FFI_BUILD_DIR` or the Cargo target directory with `EASYTIER_FFI_TARGET_DIR`.
- To use a pre-installed library instead, set `EASYTIER_FFI_PATH=/path/to/libeasytier_ffi.so` (or `.dylib`/`.dll`); the backend loads that file if it exists.

### 2. Build and test

```bash
dotnet build EasyTierDesktop.slnx -c Debug
dotnet test tests/EasyTierDesktop.Tests/EasyTierDesktop.Tests.csproj
```

- The build may print pre-existing `NU1507` (multiple package sources without a package source mapping) warnings; these are not build errors.
- The test project uses xUnit. Native FFI smoke tests run when the native library is present and are reported as skipped when it is absent.
- The solution contains:
  - `src/EasyTierDesktop.Contracts` — shared protocol envelopes, DTOs, and error codes.
  - `src/EasyTierDesktop.Backend` — FFI interop, config/TOML domain logic, SQLite storage, services, and IPC server.
  - `src/EasyTierDesktop.App` — AwAUI/AwA.Arc desktop application.
  - `tests/EasyTierDesktop.Tests` — unit, integration, fake-FFI, headless UI-state, and native smoke tests.

### 3. Run

#### Option A: development helper (recommended)

```bash
bash scripts/run-dev.sh [app arguments...]
```

`scripts/run-dev.sh` builds the backend and app (Debug by default; override with `CONFIGURATION=Release`), resolves the built backend executable, sets `EASYTIER_DESKTOP_BACKEND` to it, and launches the app with any arguments you pass. Environment overrides such as `EASYTIER_DESKTOP_SOCKET`, `EASYTIER_DESKTOP_DATA_DIR`, and `EASYTIER_FFI_PATH` are passed through. If the native library is missing it prints a hint to run `scripts/build-ffi.sh` (the backend still starts and reports FFI as unavailable). Run it without root.

#### Option B: start the backend manually, then the app

```bash
dotnet run --project src/EasyTierDesktop.Backend -- \
  --socket /tmp/easytier-desktop-dev/backend.sock \
  --data-dir /tmp/easytier-desktop-dev/data

EASYTIER_DESKTOP_SOCKET=/tmp/easytier-desktop-dev/backend.sock \
EASYTIER_DESKTOP_DATA_DIR=/tmp/easytier-desktop-dev/data \
dotnet run --project src/EasyTierDesktop.App --
```

The app must be pointed at the same socket and data directory as the manually started backend (for example via the environment variables shown above, or by using the default paths without overriding them); otherwise it connects to its default endpoint and may auto-start a different backend. If no backend is listening on the configured endpoint, the app connects to it and starts one detached (unless one is already running).

**Backend arguments:**

| Argument | Meaning |
| --- | --- |
| `--socket <path>` | Unix socket path or Windows named pipe path to listen on. |
| `--data-dir <path>` | Data directory for `easytier-desktop.db`, `settings.json`, and `logs/`. |
| `--ffi <path>` | Path to the native FFI library; sets `EASYTIER_FFI_PATH` for this process. |
| `--socket-dir-mode <octal>` | Unix socket parent directory mode (default `0700`; overrides `EASYTIER_DESKTOP_SOCKET_DIR_MODE`). |
| `--socket-mode <octal>` | Unix socket file mode (default `0600`; overrides `EASYTIER_DESKTOP_SOCKET_MODE`). |
| `--pipe-name <name>` | Windows only: named pipe name or full `\\.\pipe\...` path (normalized; overrides `EASYTIER_DESKTOP_PIPE_NAME`). |
| `--pipe-acl <list>` | Windows only: comma/semicolon-separated principals granted pipe access (overrides `EASYTIER_DESKTOP_PIPE_ACL`). |

**Environment overrides:**

| Variable | Used by | Meaning |
| --- | --- | --- |
| `EASYTIER_FFI_PATH` | Backend | Explicit path to the native FFI library (`libeasytier_ffi.so`, `libeasytier_ffi.dylib`, `easytier_ffi.dll`). |
| `EASYTIER_DESKTOP_BACKEND` | App | Explicit path to the backend executable; bypasses sibling/dev-layout discovery. |
| `EASYTIER_DESKTOP_SOCKET` | App + Backend | Override the IPC endpoint path (Unix socket path, or Windows pipe name/full `\\.\pipe\...` path). Must match between app and backend. |
| `EASYTIER_DESKTOP_PIPE_NAME` | App + Backend | Windows only: override the named pipe name (bare name or full `\\.\pipe\...` path); used when `EASYTIER_DESKTOP_SOCKET` is not set. |
| `EASYTIER_DESKTOP_PIPE_ACL` | Backend | Windows only: comma/semicolon-separated accounts or SIDs allowed to connect to the pipe, optionally with `:read`, `:write`, `:readwrite` (default), or `:full`; e.g. `Users` or `BUILTIN\Users:readwrite`. |
| `EASYTIER_DESKTOP_DATA_DIR` | App + Backend | Override the data directory. Must match between app and backend. |
| `EASYTIER_DESKTOP_SOCKET_DIR_MODE` | Backend | Octal mode for the Unix socket parent directory (default `0700`). When explicitly set, the backend applies it to the socket parent even if the directory already exists. Requires owner `rwx` (at least `0700`); e.g. `0770` for group-shared access. |
| `EASYTIER_DESKTOP_SOCKET_MODE` | Backend | Octal mode for the Unix socket file (default `0600`). Requires owner `rw` (at least `0600`); e.g. `0660` for group-shared access. |

Socket permissions apply on Unix; Windows uses named pipes with a configurable pipe name and optional ACL instead (see below). Values must be octal permissions between `0000` and `0777`; invalid values make the backend exit with an error. Loosening these permissions exposes the local IPC endpoint to other users/groups on the machine, so use the narrowest mode that meets your needs.

**Windows named pipe name and ACL:**

- The default pipe is `\\.\pipe\EasyTierDesktop-Backend` for both app and backend (no longer SID-scoped, so a system service and a desktop user can share it). Override it with `EASYTIER_DESKTOP_PIPE_NAME=MyPipe`, `EASYTIER_DESKTOP_SOCKET=MyPipe` (bare name or full `\\.\pipe\...` path), or backend `--pipe-name` / `--socket`; the app and backend must use the same name.
- Without `EASYTIER_DESKTOP_PIPE_ACL`, the server uses `PipeOptions.CurrentUserOnly`, so only the same user can connect (safe for normal per-user use).
- To allow another user/group (for example a desktop user connecting to a backend running as a Windows service), set `EASYTIER_DESKTOP_PIPE_ACL` (or `--pipe-acl`) to a comma/semicolon-separated list of Windows account names or SIDs, with optional rights `read`, `write`, `readwrite` (default), or `full`: e.g. `EASYTIER_DESKTOP_PIPE_ACL=Users` or `EASYTIER_DESKTOP_PIPE_ACL="BUILTIN\Users:readwrite;NT AUTHORITY\Authenticated Users"`. SIDs may be written as `S-1-5-32-545` or `*S-1-5-32-545`. The server process account and `BUILTIN\Administrators` always keep `FullControl`.
- Setting an ACL removes `CurrentUserOnly` and grants the listed principals access to the pipe; anyone who can connect can control the backend, including TUN/network operations when it runs privileged. Use the narrowest group/SID that meets your needs.

**Backend auto-start discovery order** (used by the app when the socket is not reachable):

1. `EASYTIER_DESKTOP_BACKEND` executable path, if set.
2. Sibling `EasyTierDesktop.Backend` (or `.exe`) next to the app executable.
3. Development layout `src/EasyTierDesktop.Backend/bin/<Debug|Release>/net11.0/EasyTierDesktop.Backend`.

The app starts the backend detached with `--socket <path>` and `--data-dir <path>`, waits for the socket, then performs the `system.hello` handshake.

**Stopping the backend.** A detached backend intentionally keeps running after the GUI window closes (so a connected Config Server stays connected). Stop it with `Ctrl+C` in the terminal that owns it, send `SIGTERM` (`kill <pid>` on Linux/macOS), or end the process from Task Manager/`taskkill` on Windows. The backend holds a lock file next to the socket (`<socket>.lock`, or `backend.lock` in the data directory for Windows named pipes); a second backend on the same socket exits immediately instead of racing the first, so if you start a custom instance while another is running, expect the existing one to remain in charge.

In dev helper/manual runs, the app-launched backend is a detached child; find it with `pgrep -af EasyTierDesktop.Backend` on Linux and stop that PID when finished.

#### Run the backend as a systemd user service (Linux)

A sample unit is provided at `scripts/easytier-desktop-backend.service`. It runs the backend as your user (unprivileged; `no_tun = true` and Config Server features work, real TUN does not), uses `~/.local/share/EasyTierDesktop` as the default program location (Release publish output; `%h/.local/share/EasyTierDesktop` in the unit), uses the default socket/data paths so the app connects to it automatically, and restarts it on failure.

Publish the backend (and optionally the app) to `~/.local/share/EasyTierDesktop`, for example:

```bash
dotnet publish src/EasyTierDesktop.Backend/EasyTierDesktop.Backend.csproj -c Release -o ~/.local/share/EasyTierDesktop
dotnet publish src/EasyTierDesktop.App/EasyTierDesktop.App.csproj -c Release -o ~/.local/share/EasyTierDesktop
```

Or adjust `WorkingDirectory`, `EASYTIER_FFI_PATH`, and `ExecStart` in the unit if you install elsewhere (for example `/opt/EasyTierDesktop`), then install and enable it:

```bash
mkdir -p ~/.config/systemd/user
cp scripts/easytier-desktop-backend.service ~/.config/systemd/user/
# edit the copied unit if your paths/build configuration differ
systemctl --user daemon-reload
systemctl --user enable --now easytier-desktop-backend.service
```

Useful commands:

```bash
systemctl --user status easytier-desktop-backend.service
journalctl --user -u easytier-desktop-backend.service -f
systemctl --user disable --now easytier-desktop-backend.service
```

If a backend is already running (for example started detached by the app), stop it first: the backend's lock file prevents a second instance from starting.

#### Run the backend as a system service (Linux, TUN support)

When you need real TUN creation, install the backend as a system service under `/opt/EasyTierDesktop` using `scripts/easytier-desktop-backend.system.service`. The example runs as the `easytier:easytier` user/group with `AmbientCapabilities=CAP_NET_ADMIN CAP_NET_RAW` and `CapabilityBoundingSet=CAP_NET_ADMIN CAP_NET_RAW` (required for a non-root user/group to create TUN devices and manage routes; remove these lines if you switch to `User=root`). Create the `easytier` system user/group first if it does not exist, for example `sudo useradd --system --user-group --home-dir /var/lib/easytier-desktop --shell /usr/sbin/nologin easytier`. The unit uses systemd-managed `StateDirectory=easytier-desktop` (`/var/lib/easytier-desktop`, `0700`) and the backend creates its socket directory under `/tmp/easytier-desktop` (`0770`, owned by `easytier:easytier`), listening on `/tmp/easytier-desktop/backend.sock` with a `0660` socket. Add desktop users to the `easytier` group and re-login (or adjust `Group` to your admin group) so they can connect.

Publish a Release build and install it:

```bash
dotnet publish src/EasyTierDesktop.Backend/EasyTierDesktop.Backend.csproj -c Release -o publish
dotnet publish src/EasyTierDesktop.App/EasyTierDesktop.App.csproj -c Release -o publish
sudo install -d -m 0755 /opt/EasyTierDesktop
sudo cp -a publish/. /opt/EasyTierDesktop/
sudo chown -R root:root /opt/EasyTierDesktop
sudo install -m 0644 scripts/easytier-desktop-backend.system.service /etc/systemd/system/easytier-desktop-backend.service
sudo systemctl daemon-reload
sudo systemctl enable --now easytier-desktop-backend.service
```

Launch the app pointing at the system socket:

```bash
EASYTIER_DESKTOP_SOCKET=/tmp/easytier-desktop/backend.sock /opt/EasyTierDesktop/EasyTierDesktop.App
```

The `CAP_NET_ADMIN`/`CAP_NET_RAW` capabilities allow real TUN and network operations without running the backend as UID 0. Note that `system.hello`'s `privileged` flag (and the UI's unprivileged warning) still check for UID 0/Administrator, so this non-root service reports `privileged = false` and may show the warning even though its capabilities are effective. Users in the configured `easytier` group can operate the backend through the socket; protect that group accordingly, since it grants control of the privileged backend.

## Privileges and TUN

- Creating a real TUN device requires **root on Linux** (or `CAP_NET_ADMIN`/`CAP_NET_RAW` capabilities), **Administrator on Windows**, or suitable drivers/permissions on macOS.
- A backend auto-started by the unprivileged GUI runs with the user's privileges. It can still manage local configurations, persist logs/settings, call FFI management APIs, connect/disconnect the Config Server, and run networks configured with `no_tun = true`.
- Attempting to start a TUN-requiring instance on an unprivileged backend fails with the EasyTier FFI error; the instance moves to the Error state, shows the error badge/message in the editor, and can be edited to fix the configuration or retried/stopped from the row actions.
- `system.hello` reports the backend's `privileged` flag; Settings shows it, and the status bar shows a warning when the backend is unprivileged. Real TUN use requires launching the backend elevated yourself (for example with `sudo` on Linux) and pointing the app at it via `EASYTIER_DESKTOP_SOCKET`/the default socket.

## Usage overview

### Network page

- Left list shows local configurations and any Config Server-managed instances. Each row shows a state dot/text and actions (start/stop, rename, delete; hidden for read-only remote instances).
- **New Configuration** creates a local config (unique `ET-<8 hex>` instance name). **Import Configuration** imports a TOML file as a new local config. **Export Configuration** writes the selected config to a `.toml` file.
- Selecting a stopped or error local config opens the editor with **Basic** and **Advanced** tabs covering EasyTier basic/network identity/encryption/interface/transport/P2P/performance/system/services/secure-mode fields. The header badge reflects the actual instance state, and an Error instance shows its state message in an alert so the configuration can be fixed. Edits auto-save after a short debounce; **Reset** restores defaults. Rename/delete are also available from the detail header/list with confirmation; Error rows also offer retry (play) and stop actions.
- Starting a config switches the detail panel to the runtime view with **Runtime Status** (state, state message, node cards with local/server/P2P/relay labels, latency, protocol) and **Runtime Logs** tabs, plus **Export Logs**.
- If the backend connection is lost or fails to start, the status bar shows the error and the app retries every ~2 seconds; once connected it performs a full resync of system info, settings, Config Server state, configs, logs, and the selected instance.
- Config Server-managed rows are marked with a badge and read-only; selecting one shows a read-only runtime view with no start/stop/edit/delete actions.

### Logs page

- Shows persisted application logs (timestamp, level, source, message), newest rows at the bottom.
- Filter chips: All / Info / Warning / Error; counter shows saved entries / configured max.
- **Clear Logs** clears persisted application logs. Log level and max entries are configured in Settings.

### Config Server page

- Connection status card: colored state dot, state text (Disconnected, Starting, Connecting, Connected, Stopping), and last error alert if present.
- Connection settings card: Server URL (`udp://host:22020/token` style), optional Hostname, Machine ID (prefilled/regenerated UUID), Secure Mode switch, and Auto-connect switch. Fields are editable while disconnected and auto-saved (debounced); they are disabled while a connection is active. **Connect** validates and connects using the saved settings; **Disconnect** is available while active.
- Managed instances card lists instances pushed by the Config Server with a **View in Network** action.
- See "Config Server notes" below for semantics.

### Settings page

- **Behavior:** Auto-reconnect, Hide Server Nodes.
- **Logs:** log level (Info/Warning/Error/Off) and max log entries (1–1000).
- **Version Information:** app version, EasyTier FFI version, backend version, backend state, FFI-loaded flag, privileged flag, and socket path. An alert appears when the FFI library failed to load.
- **About:** links to EasyTier and AwAUI.
- **Theme and language** are switched from the left rail: theme cycles auto → light → dark; language opens a dialog with System / 简体中文 / 繁體中文 / English. Both persist in settings.

## Config Server notes

- URL format: `udp|tcp|ws|wss://host:port/path` with an explicit port (the token is carried in the URL path, for example `udp://server.example:22020/my-token`). Whitespace or malformed URLs are rejected with a validation message.
- `hostname` is optional; `machineId` is auto-generated (UUID) if left empty before saving/connecting; `secureMode` enables secure-mode connection behavior.
- **Auto-connect** is an independent persisted switch. It is not changed by Connect or Disconnect. When the backend starts with Auto-connect enabled and a non-empty URL, it starts the Config Server client automatically after restoring local reconnect-cache instances.
- **Connect** starts the Config Server client using the saved settings. Against an unreachable server the state shows **Connecting** (EasyTier retries internally); a successful server handshake transitions to **Connected**.
- Instances pushed by the Config Server are **in-memory and read-only** locally: they are never written to the local SQLite config table, cannot be edited/renamed/deleted/started/stopped from the UI, and are not restored after disconnect. **Disconnect** stops Config Server-managed instances and clears the remote list; local instances are unaffected.
- Local configuration names always win: a Config Server run event whose instance name matches any local configuration (even a stopped one) is ignored and logged, so the local configuration stays editable and startable.
- Config Server connections can be exercised without root/Administrator.

## Data locations and security

Paths are resolved by `AppPaths` (backend) and `BackendEndpoint` (app):

| Platform | Data directory | Default IPC endpoint |
| --- | --- | --- |
| Linux | `$XDG_CONFIG_HOME/EasyTierDesktop` or `~/.config/EasyTierDesktop` | `$XDG_RUNTIME_DIR/easytier-desktop/backend.sock`, falling back to `<data>/backend.sock` |
| Windows | `%APPDATA%\EasyTierDesktop` | `\\.\pipe\EasyTierDesktop-Backend` (override with `EASYTIER_DESKTOP_PIPE_NAME` / `EASYTIER_DESKTOP_SOCKET`) |
| macOS | `~/Library/Application Support/EasyTierDesktop` | `$XDG_RUNTIME_DIR/easytier-desktop/backend.sock` if set, otherwise `<data>/backend.sock` |

Data directory contents:

- `easytier-desktop.db` — SQLite database: local network configurations (`config_json` with network secrets/private keys), persisted application logs, and the reconnect cache.
- `settings.json` — application settings including theme/language, log level/retention, behavior switches, and Config Server connection fields (URL with token, hostname, machine ID, secure mode, auto-connect). Written atomically; on Unix the file and parent data directory are created with user-only permissions (`settings.json` mode `0600`, new data directory `0700`).
- `logs/` — backend rolling file logs named `backend-yyyyMMdd.log` (with numbered suffixes when a file reaches the 5 MiB size limit; files older than 7 days are pruned). File logs are written for all backend Info/Warning/Error messages, including startup/diagnostics, alongside the SQLite `app_logs` table shown on the Logs page (which respects the configured log level and retention count). Runtime logs are kept in memory per running instance and can be exported from the runtime view.
- If the SQLite database cannot be opened because its contents are corrupt, startup moves it (and any `-wal`/`-shm` sidecars) to `easytier-desktop.db.corrupt-<UTC timestamp>`, creates a fresh database, logs a warning, and continues starting so configuration/log/settings features remain usable.
- Unix socket and lock file (`<socket>.lock`); directory and socket are user-only. On Windows the lock is `<data>/backend.lock`.

**Security note:** network secrets, private keys, and the Config Server URL/token are stored locally in plaintext inside the data directory (SQLite or `settings.json`). The data directory is sensitive: protect it with OS account permissions and do not sync/commit it. The app does not use an OS keychain/credential manager. Config Server token-bearing URLs are redacted from application logs and error events, but the configuration files themselves contain the secrets. `settings.json` is mode `0600` on Unix as mitigation.

## Native FFI details

- Backend integration uses the native **EasyTier FFI** library built from EasyTier upstream **v2.7.2** (commit `2d5d1c9ee8538dbed4e3111f4f19e73a279a7d3c`, licensed LGPL-3.0). The `easytier-ffi` crate lives in the upstream repository under `easytier-contrib/easytier-ffi`.
- `scripts/build-ffi.sh` fetches the pinned EasyTier tag, builds `easytier-ffi` in Release mode, and copies `libeasytier_ffi.so`, `libeasytier_ffi.dylib`, or `easytier_ffi.dll` into `native/`.
- `native/include/easytier_ffi.h` is a checked-in reference header reconstructed from the upstream v2.7.2 FFI sources (the FFI C ABI is unchanged from v2.7.1) and cross-checked against the EasyTier v2.6.4 FFI header for unchanged functions. It is documentation for the managed P/Invoke layer and is not compiled.
- If the library is missing or fails to load, the backend still starts; non-FFI features (config list/edit, logs, settings) remain usable and FFI-dependent operations return `ffi_unavailable`. Set `EASYTIER_FFI_PATH` (or `--ffi`) to point at a custom library.
- The callback from the FFI library never calls FFI directly; events are queued and processed asynchronously, and FFI calls are serialized through `IFfiRuntime`.
- The backend exposes its own local IPC protocol described above; no other management socket protocol is used.

## Automated builds and releases

- Manually running `.github/workflows/ci.yml` (`workflow_dispatch` only) builds or restores the cached native FFI, builds the solution, and runs tests on Linux and Windows. Running it on `main` also warms the default-branch FFI caches used by tag releases.
- Pushing a version tag (`v*`) or manually running `.github/workflows/release.yml` builds or restores the cached native FFI, tests on Linux, publishes the app and backend with NativeAOT for Linux and Windows, packages the Release archives, uploads the artifacts, and creates a GitHub Release with `EasyTierDesktop-linux.tar.gz`, `EasyTierDesktop-windows.zip`, and `SHA256SUMS.txt`.

```bash
git tag v0.1.0
git push origin v0.1.0
```

The release job uses the built-in `GITHUB_TOKEN`; if releases are blocked, enable **Read and write permissions** for GitHub Actions in the repository settings (Workflow permissions).

## Development and testing

- Run the test suite with `dotnet test tests/EasyTierDesktop.Tests/EasyTierDesktop.Tests.csproj`. Tests cover configuration defaults/validation/TOML round-trip and X25519, SQLite storage, TCP/IPC framing, command routing, fake-FFI services (runtime/config server/reconnect cache), frontend state/localization/form schema/headless checks, and native FFI smoke tests.
- Native smoke tests (`NativeFfiSmokeTests`) exercise real FFI calls that need no privilege: empty instance list, invalid-config error handling, starting/collecting/deleting a unique `no_tun` instance, and starting then stopping a Config Server client aimed at an unreachable local UDP URL. They are skipped automatically when `native/` has no library for the platform.
- `scripts/run-dev.sh` is the supported quick launch path; `bash -n scripts/run-dev.sh` checks its syntax.
- Real TUN device creation (requires root/Administrator) and real Config Server push behavior (requires a live server and credentials) are not covered automatically and require manual verification with the appropriate privilege/server.

## License

This project is licensed under the **GNU Lesser General Public License v3.0 (LGPL-3.0)**; see [LICENSE](LICENSE). Third-party components and their licenses are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). The EasyTier FFI native library is distributed separately under LGPL-3.0.
