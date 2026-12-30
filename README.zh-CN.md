# EasyTier Desktop

[English](README.md) | 简体中文

EasyTier Desktop 是一个跨平台的 [EasyTier](https://github.com/EasyTier/EasyTier) 桌面客户端，使用 C# 与 .NET 11 编写。

- **前端：** 独立的桌面进程，使用 [AwAUI](https://github.com/AwAUI/AwAUI) 0.3.3 与 [AwA.Arc](https://github.com/AwAUI/AwA.Arc)（`AwAUI.Arc` 0.3.2）控件和图标（`ArcIcons`）构建。
- **后端：** 独立的 C# 进程，负责配置存储（SQLite）、应用日志、运行时状态，并通过原生 `libeasytier_ffi` 2.7.2 库嵌入 EasyTier。
- **IPC：** 前后端通过本地套接字通信（Linux/macOS 上为 Unix domain socket，Windows 上为名称和 ACL 可配置的命名管道），使用自定义的长度前缀 JSON 协议。
- **页面：** 网络配置、日志、配置服务端、设置。主题（auto/light/dark）和语言（system、`zh-CN`、`zh-TW`、`en`）可从左侧图标栏切换。

关闭 GUI 后后端可以继续保持运行（ detached，用于维持配置服务端连接）；后端按用户/套接字保证单实例。

## 截图

以下截图展示真实的 EasyTier Desktop 界面（使用预置的演示数据）。每张图片沿对角线分割：左侧为浅色主题，右侧为深色主题。

| 网络配置 — 运行时 | 网络配置 — 编辑器 |
| --- | --- |
| ![网络配置页的运行实例运行状态视图](docs/images/network-runtime.png)<br>**运行时视图** — 运行中的实例，显示节点、代理网段和监听器 | ![网络配置页的已停止实例配置编辑器](docs/images/network-editor.png)<br>**配置编辑器** — 已停止实例的基础设置 |
| **日志** | **配置服务端** |
| ![日志页](docs/images/logs.png)<br>**日志** — 持久化应用日志与级别过滤 | ![配置服务端页](docs/images/config-server.png)<br>**配置服务端** — 连接状态、连接设置与托管实例 |
| **设置** | |
| ![设置页](docs/images/settings.png)<br>**设置** — 行为、日志级别与保留条数以及版本信息 | |

## 与 QtEasyTier 的关系

本项目以 [QtEasyTier](https://github.com/qteasytier/qt-easy-tier) 作为 EasyTier 桌面工作流的行为参考，但它是独立的 C#/.NET 实现，拥有自己的架构和 UI，不复用该项目的运行时组件或资源。

**相似之处**

- 核心网络实例工作流：本地配置列表/新建/重命名/删除、TOML 导入导出、启动/停止、运行时节点状态与运行日志、持久化应用日志以及设置。
- 配置服务端支持：URL/主机名/机器 ID/安全模式/自动连接设置、连接/断开，以及只读的服务端托管实例（带运行时状态和日志）。

**不同之处**

- 前端使用 AwAUI + AwA.Arc 控件（C#/.NET 11）构建，拥有独立的视觉设计，而不是 Qt/QML。
- 后端是独立的 C# 进程并嵌入原生 EasyTier FFI 库（`libeasytier_ffi` 2.7.2），而不是 Qt daemon 或 JSON-RPC socket 接口；前后端 IPC 使用基于 Unix domain socket 或 Windows 命名管道的自定义长度前缀 JSON 协议。
- 额外后端/平台特性：基于 SQLite 的重连缓存、滚动文件日志、损坏数据库恢复、可配置的 Unix socket 权限和 Windows 管道名称/ACL，以及前端重连与重同步。

## 前置条件

- **.NET SDK 11 或更高版本**用于构建，**.NET 11 运行时**用于运行开发（框架依赖）构建。所有项目目标框架均为 `net11.0`。Release 发布使用 NativeAOT（应用和后端均已启用 `PublishAot`），因此发布后的 Linux 可执行文件不需要 .NET 运行时；在 Linux 上使用 NativeAOT 发布需要 `clang` 和 `zlib1g-dev`。
- **Rust 1.95 或更高版本**、`git`、`protoc` 以及 C 工具链，用于从上游源码构建原生 EasyTier FFI 库。Linux 上推荐安装 `clang`、`llvm`、`lld`、`mold`（`mold` 不可用时构建脚本会回退到 `lld` 或 `bfd`）。
- **网络访问**：用于拉取固定版本的 EasyTier 源码标签，除非你自行提供预编译库（见下文 `EASYTIER_FFI_PATH`）。
- **支持平台：** Linux（x86_64/aarch64）、Windows（x86_64/arm64）、macOS（x86_64/arm64）。FFI 构建脚本支持 Linux、macOS 和 Windows（Git Bash）；发布工作流在 Linux 上测试并打包 Linux 和 Windows。Linux x86_64 是本仓库用于端到端验证的平台。
- **构建、测试、配置编辑、日志、设置、Config Server 管理调用以及 `no_tun = true` 实例均不需要 root/Administrator 权限。** 真实 TUN 创建在 Linux 上需要 root，在 Windows 上需要 Administrator。

## 快速开始

以下所有命令都应从仓库根目录运行。

### 1. 构建原生 EasyTier FFI 库

Linux/macOS/Windows（Git Bash）：

```bash
bash scripts/build-ffi.sh
```

脚本会从 `https://github.com/EasyTier/EasyTier` 浅拉取固定版本 EasyTier 上游标签 **v2.7.2** 到 `native/.easytier-ffi-build`，执行 `cargo build --release --package easytier-ffi` 构建 `easytier-ffi` crate，并把生成的动态库（`libeasytier_ffi.so`、`libeasytier_ffi.dylib` 或 `easytier_ffi.dll`）安装到 `native/`。构建目录和二进制文件已被 gitignore；当库存在时 MSBuild 会将其复制到后端和测试输出目录。重复运行脚本会复用缓存的源码检出和 Cargo target 目录，因此重建是增量的。首次构建需要联网拉取源码和 Cargo 依赖，可能需要几分钟。

- 可用 `EASYTIER_VERSION` 覆盖 EasyTier 标签或 ref（默认 `v2.7.2`；本产品针对 2.7.2 设计和测试）。
- 可用 `EASYTIER_REPO_URL` 覆盖上游仓库地址（用于镜像）。
- 可用 `EASYTIER_FFI_BUILD_DIR` 覆盖构建目录，或用 `EASYTIER_FFI_TARGET_DIR` 覆盖 Cargo target 目录。
- 如果已有预安装的库，可设置 `EASYTIER_FFI_PATH=/path/to/libeasytier_ffi.so`（或 `.dylib`/`.dll`），后端会优先加载该文件。

### 2. 构建与测试

```bash
dotnet build EasyTierDesktop.slnx -c Debug
dotnet test tests/EasyTierDesktop.Tests/EasyTierDesktop.Tests.csproj
```

- 构建可能输出已有的 `NU1507` 警告（多个 NuGet 包源但未配置包源映射），这些不是构建错误。
- 测试项目使用 xUnit。原生 FFI smoke 测试在库存在时运行，库缺失时会显示为 skipped。
- 解决方案包含：
  - `src/EasyTierDesktop.Contracts` — 共享协议 envelope、DTO 和错误码。
  - `src/EasyTierDesktop.Backend` — FFI 互操作、配置/TOML 领域逻辑、SQLite 存储、服务和 IPC 服务端。
  - `src/EasyTierDesktop.App` — AwAUI/AwA.Arc 桌面应用。
  - `tests/EasyTierDesktop.Tests` — 单元、集成、fake FFI、headless UI 状态和原生 smoke 测试。

### 3. 运行

#### 方式 A：开发辅助脚本（推荐）

```bash
bash scripts/run-dev.sh [应用参数...]
```

`scripts/run-dev.sh` 会构建后端和应用（默认 Debug，可用 `CONFIGURATION=Release` 覆盖），定位构建出的后端可执行文件，将其设置为 `EASYTIER_DESKTOP_BACKEND`，并带上你传入的参数启动应用。`EASYTIER_DESKTOP_SOCKET`、`EASYTIER_DESKTOP_DATA_DIR` 和 `EASYTIER_FFI_PATH` 等环境变量会被传递。如果原生库缺失，脚本会提示运行 `scripts/build-ffi.sh`（后端仍可启动并报告 FFI 不可用）。请不要使用 root 运行。

#### 方式 B：手动启动后端，再启动应用

```bash
dotnet run --project src/EasyTierDesktop.Backend -- \
  --socket /tmp/easytier-desktop-dev/backend.sock \
  --data-dir /tmp/easytier-desktop-dev/data

EASYTIER_DESKTOP_SOCKET=/tmp/easytier-desktop-dev/backend.sock \
EASYTIER_DESKTOP_DATA_DIR=/tmp/easytier-desktop-dev/data \
dotnet run --project src/EasyTierDesktop.App --
```

应用必须指向手动启动的后端所使用的同一个 socket 和数据目录（例如通过上面的环境变量，或都不覆盖而使用默认路径）；否则应用会连接自己的默认端点并可能自动启动另一个后端。如果配置的端点上没有后端监听，应用会尝试连接并在不可达时以 detached 方式自动启动一个后端（除非已有实例在运行）。

**后端参数：**

| 参数 | 说明 |
| --- | --- |
| `--socket <path>` | 监听的 Unix socket 路径或 Windows 命名管道路径。 |
| `--data-dir <path>` | 数据目录，用于保存 `easytier-desktop.db`、`settings.json` 和 `logs/`。 |
| `--ffi <path>` | 原生 FFI 库路径；会为该进程设置 `EASYTIER_FFI_PATH`。 |
| `--socket-dir-mode <octal>` | Unix socket 父目录权限（默认 `0700`；覆盖 `EASYTIER_DESKTOP_SOCKET_DIR_MODE`）。 |
| `--socket-mode <octal>` | Unix socket 文件权限（默认 `0600`；覆盖 `EASYTIER_DESKTOP_SOCKET_MODE`）。 |
| `--pipe-name <name>` | 仅 Windows：命名管道名称或完整 `\\.\pipe\...` 路径（自动规范化；覆盖 `EASYTIER_DESKTOP_PIPE_NAME`）。 |
| `--pipe-acl <list>` | 仅 Windows：允许访问管道的账户列表（逗号/分号分隔；覆盖 `EASYTIER_DESKTOP_PIPE_ACL`）。 |

**环境变量覆盖：**

| 变量 | 使用者 | 说明 |
| --- | --- | --- |
| `EASYTIER_FFI_PATH` | 后端 | 原生 FFI 库的显式路径（`libeasytier_ffi.so`、`libeasytier_ffi.dylib`、`easytier_ffi.dll`）。 |
| `EASYTIER_DESKTOP_BACKEND` | 应用 | 后端可执行文件的显式路径；跳过同级目录/开发布局发现。 |
| `EASYTIER_DESKTOP_SOCKET` | 应用 + 后端 | 覆盖 IPC 端点路径（Unix socket 路径，或 Windows 管道名/完整 `\\.\pipe\...` 路径）。前后端必须一致。 |
| `EASYTIER_DESKTOP_PIPE_NAME` | 应用 + 后端 | 仅 Windows：覆盖命名管道名称（裸名称或完整 `\\.\pipe\...` 路径）；当 `EASYTIER_DESKTOP_SOCKET` 未设置时使用。 |
| `EASYTIER_DESKTOP_PIPE_ACL` | 后端 | 仅 Windows：允许连接管道的账户或 SID 列表，逗号/分号分隔，可选 `:read`、`:write`、`:readwrite`（默认）或 `:full`；例如 `Users` 或 `BUILTIN\Users:readwrite`。 |
| `EASYTIER_DESKTOP_DATA_DIR` | 应用 + 后端 | 覆盖数据目录。前后端必须一致。 |
| `EASYTIER_DESKTOP_SOCKET_DIR_MODE` | 后端 | Unix socket 父目录的八进制权限（默认 `0700`）。显式设置时，即使目录已存在也会应用该权限。至少需要 owner `rwx`（`0700`）；例如 `0770` 用于同组共享访问。 |
| `EASYTIER_DESKTOP_SOCKET_MODE` | 后端 | Unix socket 文件的八进制权限（默认 `0600`）。至少需要 owner `rw`（`0600`）；例如 `0660` 用于同组共享访问。 |

Socket 权限适用于 Unix；Windows 使用名称和 ACL 可配置的命名管道（见下文）。权限值必须是 `0000` 到 `0777` 之间的八进制权限；无效值会让后端报错退出。放宽这些权限会把本机 IPC 端点暴露给其他用户/组，请使用满足需求的最小权限。

**Windows 命名管道名称与 ACL：**

- 应用和后端的默认管道均为 `\\.\pipe\EasyTierDesktop-Backend`（不再按 SID 区分，因此系统服务和桌面用户可以共享）。可通过 `EASYTIER_DESKTOP_PIPE_NAME=MyPipe`、`EASYTIER_DESKTOP_SOCKET=MyPipe`（裸名称或完整 `\\.\pipe\...` 路径）或后端 `--pipe-name` / `--socket` 覆盖；应用和后端必须使用相同名称。
- 未设置 `EASYTIER_DESKTOP_PIPE_ACL` 时，服务端使用 `PipeOptions.CurrentUserOnly`，只有同一用户可以连接（适合普通单用户运行）。
- 如需允许其他用户/组（例如桌面用户连接以 Windows 服务运行的后端），可设置 `EASYTIER_DESKTOP_PIPE_ACL`（或 `--pipe-acl`），填写逗号/分号分隔的 Windows 账户名或 SID，可选权限 `read`、`write`、`readwrite`（默认）或 `full`；例如 `EASYTIER_DESKTOP_PIPE_ACL=Users` 或 `EASYTIER_DESKTOP_PIPE_ACL="BUILTIN\Users:readwrite;NT AUTHORITY\Authenticated Users"`。SID 可写成 `S-1-5-32-545` 或 `*S-1-5-32-545`。后端进程账户和 `BUILTIN\Administrators` 始终保留 `FullControl`。
- 设置 ACL 会移除 `CurrentUserOnly` 并把访问权限授予列出的主体；能够连接管道的用户即可控制后端，若后端以特权运行，也包括 TUN/网络操作。请只授予满足需求的最小组/用户。

**后端自动启动发现顺序**（应用在 socket 不可达时使用）：

1. `EASYTIER_DESKTOP_BACKEND` 指定的可执行文件路径（如果设置）。
2. 应用可执行文件旁边的同级 `EasyTierDesktop.Backend`（或 `.exe`）。
3. 开发布局 `src/EasyTierDesktop.Backend/bin/<Debug|Release>/net11.0/EasyTierDesktop.Backend`。

应用会以 detached 方式带 `--socket <path>` 和 `--data-dir <path>` 启动后端，等待 socket 就绪后执行 `system.hello` 握手。

**停止后端。** detached 后端在 GUI 窗口关闭后会继续运行（这是有意设计，以便维持配置服务端连接）。可在拥有它的终端中按 `Ctrl+C` 停止，发送 `SIGTERM`（Linux/macOS 上 `kill <pid>`），或在 Windows 上用任务管理器/`taskkill` 结束进程。后端持有 socket 旁边的锁文件（`<socket>.lock`，Windows 命名管道为数据目录下的 `backend.lock`）；同一 socket 上的第二个后端会立即退出，因此如果在已有实例运行时启动自定义实例，原来的实例会继续占用。

在开发辅助脚本/手动运行中，应用启动的后端是 detached 子进程；Linux 上可用 `pgrep -af EasyTierDesktop.Backend` 找到它，完成后停止该 PID。

#### 以 systemd 用户服务运行后端（Linux）

示例 unit 位于 `scripts/easytier-desktop-backend.service`。它以当前用户身份运行后端（非特权；`no_tun = true` 和配置服务端功能可用，真实 TUN 不可用），默认程序位置为 `~/.local/share/EasyTierDesktop`（Release 发布输出；unit 中为 `%h/.local/share/EasyTierDesktop`），使用默认 socket/数据路径以便应用自动连接，并在失败时重启。

将后端（以及可选的前端）发布到 `~/.local/share/EasyTierDesktop`，例如：

```bash
dotnet publish src/EasyTierDesktop.Backend/EasyTierDesktop.Backend.csproj -c Release -o ~/.local/share/EasyTierDesktop
dotnet publish src/EasyTierDesktop.App/EasyTierDesktop.App.csproj -c Release -o ~/.local/share/EasyTierDesktop
```

如果安装到其他位置（例如 `/opt/EasyTierDesktop`），请调整 unit 中的 `WorkingDirectory`、`EASYTIER_FFI_PATH` 和 `ExecStart`，然后安装并启用：

```bash
mkdir -p ~/.config/systemd/user
cp scripts/easytier-desktop-backend.service ~/.config/systemd/user/
# 如果路径或构建配置不同，编辑复制后的 unit
systemctl --user daemon-reload
systemctl --user enable --now easytier-desktop-backend.service
```

常用命令：

```bash
systemctl --user status easytier-desktop-backend.service
journalctl --user -u easytier-desktop-backend.service -f
systemctl --user disable --now easytier-desktop-backend.service
```

如果已有后端在运行（例如应用自动以 detached 方式启动的），请先停止它：后端的锁文件会阻止第二个实例启动。

#### 以系统服务运行后端（Linux，支持 TUN）

需要真实 TUN 创建时，可使用 `scripts/easytier-desktop-backend.system.service` 将后端安装为 `/opt/EasyTierDesktop` 下的系统服务。示例以 `easytier:easytier` 用户/组运行，并设置 `AmbientCapabilities=CAP_NET_ADMIN CAP_NET_RAW` 与 `CapabilityBoundingSet=CAP_NET_ADMIN CAP_NET_RAW`（非 root 用户/组创建 TUN 设备和管理路由所必需；如果改为 `User=root` 可删除这两行）。如果不存在 `easytier` 系统用户/组，请先创建，例如 `sudo useradd --system --user-group --home-dir /var/lib/easytier-desktop --shell /usr/sbin/nologin easytier`。该 unit 使用 systemd 管理的 `StateDirectory=easytier-desktop`（`/var/lib/easytier-desktop`，`0700`），后端在 `/tmp/easytier-desktop` 下创建 socket 目录（`0770`，属主 `easytier:easytier`），监听 `/tmp/easytier-desktop/backend.sock`，socket 权限为 `0660`。将桌面用户加入 `easytier` 组并重新登录（或调整 `Group` 为你的管理组）后即可连接。

发布 Release 并安装：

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

启动应用并指向系统 socket：

```bash
EASYTIER_DESKTOP_SOCKET=/tmp/easytier-desktop/backend.sock /opt/EasyTierDesktop/EasyTierDesktop.App
```

`CAP_NET_ADMIN`/`CAP_NET_RAW` capabilities 使后端无需以 UID 0 运行即可完成真实 TUN 和网络操作。注意：`system.hello` 中的 `privileged` 标志（以及 UI 的未提权警告）仍按 UID 0/Administrator 判断，因此这个非 root 服务会报告 `privileged = false` 并可能显示警告，尽管其 capabilities 实际生效。配置了 `easytier` 组的用户可以通过 socket 操作后端；请保护该组，因为获得该组权限即可控制该特权后端。

## 权限与 TUN

- 创建真实 TUN 设备需要 **Linux 上的 root**（或 `CAP_NET_ADMIN`/`CAP_NET_RAW` capabilities）、**Windows 上的 Administrator**，或 macOS 上合适的驱动/权限。
- 由非特权 GUI 自动启动的后端以用户权限运行。它仍然可以管理本地配置、持久化日志/设置、调用 FFI 管理 API、连接/断开配置服务端，以及运行配置了 `no_tun = true` 的网络。
- 在非特权后端上启动需要 TUN 的实例会因 EasyTier FFI 错误而失败；实例进入 Error 状态，在编辑器中显示错误徽章/消息，可编辑修正配置，也可从行操作重试或停止。
- `system.hello` 会报告后端的 `privileged` 标志；设置页会显示该状态，状态栏在后端非特权时显示警告。真实 TUN 需要你自行以提权方式启动后端（例如 Linux 上使用 `sudo`），并通过 `EASYTIER_DESKTOP_SOCKET`/默认 socket 让应用连接它。

## 使用说明

### 网络配置页

- 左侧列表显示本地配置和 Config Server 托管的实例。每行显示状态圆点/文字以及操作（启动/停止、重命名、删除；只读远程实例不显示这些操作）。
- **新建配置** 创建本地配置（唯一实例名 `ET-<8 位十六进制>`）。**导入配置** 将 TOML 文件导入为新的本地配置。**导出配置** 将选中配置写入 `.toml` 文件。
- 选中已停止或 Error 的本地配置会打开编辑器，包含 **基础设置** 和 **高级设置** 标签，覆盖 EasyTier 基础/网络身份/加密/接口/传输/P2P/性能/系统/服务/安全模式等字段。标题徽章反映实际实例状态，Error 实例会在提示条中显示状态消息以便修正配置。编辑会短暂防抖后自动保存；**重置** 恢复默认值。详情标题/列表中也提供重命名/删除及确认对话框；Error 行还提供重试（播放）和停止操作。
- 启动配置后右侧切换为运行时视图，包含 **运行状态**（状态、状态消息、节点卡片及 local/server/P2P/relay 标签、延迟、协议）和 **运行日志** 标签，以及 **导出日志**。
- 如果后端连接丢失或启动失败，状态栏会显示错误，应用约每 2 秒重试一次；连接成功后执行完整重同步（系统信息、设置、配置服务端状态、配置列表、日志和选中实例）。
- Config Server 托管的行会显示徽章和只读标记；选中后显示只读运行时视图，没有启动/停止/编辑/删除操作。

### 日志页

- 显示持久化的应用日志（时间、级别、来源、消息），最新记录在底部。
- 过滤标签：全部 / Info / Warning / Error；计数器显示已保存条数 / 配置的上限。
- **清空日志** 清除持久化应用日志。日志级别和最大条数在设置页配置。

### 配置服务端页

- 连接状态卡片：彩色状态圆点、状态文字（未连接、正在启动、正在连接、已连接、正在断开）以及最近错误提示（如有）。
- 连接设置卡片：服务器 URL（`udp://host:22020/token` 形式）、可选 Hostname、机器 ID（预填/可重新生成 UUID）、安全模式开关和自动连接开关。字段在断开时可编辑并自动保存（防抖）；连接期间禁用。**连接** 会校验并使用已保存的设置建立连接；连接期间可 **断开连接**。
- 托管实例卡片列出配置服务端推送的实例，并提供 **在网络配置中查看** 操作。
- 语义说明见下文“配置服务端说明”。

### 设置页

- **行为：** 自动重连、隐藏服务器节点。
- **日志：** 日志级别（Info/Warning/Error/Off）和最大日志条数（1–1000）。
- **版本信息：** 应用版本、EasyTier FFI 版本、后端版本、后端状态、FFI 加载标志、特权标志和 socket 路径。FFI 库加载失败时会显示提示。
- **关于：** EasyTier 和 AwAUI 链接。
- **主题和语言** 从左侧栏切换：主题按 auto → light → dark 循环；语言打开对话框选择 System / 简体中文 / 繁體中文 / English。两者都会持久化到设置。

## 配置服务端说明

- URL 格式：`udp|tcp|ws|wss://host:port/path`，必须包含明确端口（token 位于 URL 路径中，例如 `udp://server.example:22020/my-token`）。包含空白或格式错误的 URL 会返回校验错误。
- `hostname` 可选；`machineId` 在保存/连接前如果为空会自动生成 UUID；`secureMode` 启用安全模式连接行为。
- **自动连接** 是独立持久化的开关，不会被“连接”或“断开连接”修改。当后端启动时若自动连接开启且 URL 非空，会在恢复本地重连缓存实例后自动启动配置服务端客户端。
- **连接** 使用已保存的设置启动配置服务端客户端。连接不可达服务器时状态显示为 **正在连接**（EasyTier 内部重试）；服务端握手成功后切换为 **已连接**。
- Config Server 推送的实例在本地是 **内存态且只读** 的：不会写入本地 SQLite 配置表，不能在 UI 中编辑/重命名/删除/启动/停止，断开后也不会恢复。**断开连接** 会停止 Config Server 托管的实例并清空远程列表；本地实例不受影响。
- 本地配置名称始终优先：如果 Config Server 推送的 `run_network_instance` 事件与任何本地配置（即使已停止）实例名相同，该事件会被忽略并记录日志，本地配置保持可编辑和可启动。
- 配置服务端连接不需要 root/Administrator 即可测试。

## 数据位置与安全

路径由 `AppPaths`（后端）和 `BackendEndpoint`（应用）解析：

| 平台 | 数据目录 | 默认 IPC 端点 |
| --- | --- | --- |
| Linux | `$XDG_CONFIG_HOME/EasyTierDesktop` 或 `~/.config/EasyTierDesktop` | `$XDG_RUNTIME_DIR/easytier-desktop/backend.sock`，否则 `<data>/backend.sock` |
| Windows | `%APPDATA%\EasyTierDesktop` | `\\.\pipe\EasyTierDesktop-Backend`（可用 `EASYTIER_DESKTOP_PIPE_NAME` / `EASYTIER_DESKTOP_SOCKET` 覆盖） |
| macOS | `~/Library/Application Support/EasyTierDesktop` | 设置了 `$XDG_RUNTIME_DIR/easytier-desktop/backend.sock` 时使用它，否则 `<data>/backend.sock` |

数据目录内容：

- `easytier-desktop.db` — SQLite 数据库：本地网络配置（`config_json`，包含网络密钥/私钥）、持久化应用日志和重连缓存。
- `settings.json` — 应用设置：主题/语言、日志级别/保留条数、行为开关以及配置服务端连接字段（含 token 的 URL、主机名、机器 ID、安全模式、自动连接）。原子写入；Unix 上文件和新建的父数据目录使用仅用户权限（`settings.json` 权限 `0600`，新数据目录 `0700`）。
- `logs/` — 后端滚动文件日志，命名为 `backend-yyyyMMdd.log`（文件达到 5 MiB 时使用编号后缀；超过 7 天的文件会被清理）。所有后端 Info/Warning/Error 消息（包括启动/诊断日志）都会写入文件日志，同时 Logs 页面显示 SQLite `app_logs` 表（遵循配置的日志级别和保留条数）。运行日志按运行实例保存在内存中，可从运行时视图导出。
- 如果 SQLite 数据库因内容损坏而无法打开，启动时会把数据库（以及 `-wal`/`-shm` 侧文件）重命名为 `easytier-desktop.db.corrupt-<UTC 时间戳>`，重新创建空数据库，记录警告并继续启动，使配置/日志/设置功能保持可用。
- Unix socket 和锁文件（`<socket>.lock`）；目录和 socket 默认为仅用户访问。Windows 上锁文件为 `<data>/backend.lock`。

**安全提示：** 网络密钥、私钥和配置服务端 URL/token 以明文保存在数据目录（SQLite 或 `settings.json`）中。数据目录属于敏感信息：请使用操作系统账户权限保护，不要同步或提交到版本库。本应用不使用操作系统钥匙串/凭据管理器。包含 token 的配置服务端 URL 会从应用日志和错误事件中脱敏，但配置文件本身仍包含密钥。Unix 上 `settings.json` 权限为 `0600` 以降低风险。

## 原生 FFI 详情

- 后端集成使用从 EasyTier 上游 **v2.7.2** 源码构建的原生 **EasyTier FFI** 库（commit `2d5d1c9ee8538dbed4e3111f4f19e73a279a7d3c`，LGPL-3.0 许可）。`easytier-ffi` crate 位于上游仓库的 `easytier-contrib/easytier-ffi`。
- `scripts/build-ffi.sh` 拉取固定 EasyTier 标签，以 Release 模式构建 `easytier-ffi`，并把 `libeasytier_ffi.so`、`libeasytier_ffi.dylib` 或 `easytier_ffi.dll` 复制到 `native/`。
- `native/include/easytier_ffi.h` 是检入仓库的参考头文件，基于上游 v2.7.2 FFI 源码重建（FFI C ABI 与 v2.7.1 相比没有变化），并针对未变函数与 EasyTier v2.6.4 FFI 头文件交叉核对。它仅作为托管 P/Invoke 层的文档，不参与编译。
- 如果库缺失或加载失败，后端仍会启动；非 FFI 功能（配置列表/编辑、日志、设置）仍可用，依赖 FFI 的操作返回 `ffi_unavailable`。可设置 `EASYTIER_FFI_PATH`（或 `--ffi`）指向自定义库。
- FFI 回调永远不会直接调用 FFI；事件会排队并异步处理，所有 FFI 调用通过 `IFfiRuntime` 串行化。
- 后端暴露上述自定义本地 IPC 协议；不使用其他管理 socket 协议。

## 自动构建与发布

- 手动运行 `.github/workflows/ci.yml`（仅 `workflow_dispatch`）会构建或恢复缓存的原生 FFI、构建解决方案并在 Linux 和 Windows 上运行测试。在 `main` 上运行还会预热默认分支的 FFI 缓存，供 tag 发布复用。
- 推送版本标签（`v*`）或手动运行 `.github/workflows/release.yml` 会构建或恢复缓存的 native FFI、在 Linux 上运行测试、使用 NativeAOT 发布 Linux 和 Windows 版应用与后端、打包 Release 压缩包并上传 artifact，然后创建 GitHub Release，包含 `EasyTierDesktop-linux.tar.gz`、`EasyTierDesktop-windows.zip` 和 `SHA256SUMS.txt`。

```bash
git tag v0.1.0
git push origin v0.1.0
```

发布任务使用内置的 `GITHUB_TOKEN`；如果无法创建 Release，请在仓库设置中为 GitHub Actions 开启 **Read and write permissions**（Workflow permissions）。

## 开发与测试

- 运行测试：`dotnet test tests/EasyTierDesktop.Tests/EasyTierDesktop.Tests.csproj`。测试覆盖配置默认值/校验/TOML 往返与 X25519、SQLite 存储、TCP/IPC 帧、命令路由、fake FFI 服务（运行时/配置服务端/重连缓存）、前端状态/本地化/表单 schema/headless 检查，以及原生 FFI smoke 测试。
- 原生 smoke 测试（`NativeFfiSmokeTests`）执行不需要特权的真实 FFI 调用：空实例列表、无效配置错误处理、启动/采集/删除唯一的 `no_tun` 实例，以及启动并停止指向不可达本地 UDP 地址的 Config Server 客户端。当 `native/` 没有当前平台的库时它们会自动跳过。
- `scripts/run-dev.sh` 是推荐的快速启动路径；`bash -n scripts/run-dev.sh` 可检查脚本语法。
- 真实 TUN 设备创建（需要 root/Administrator）和真实 Config Server 推送行为（需要真实服务端和凭据）不在自动测试范围内，需要使用相应权限/服务端手动验证。

## 许可证

本项目使用 **GNU Lesser General Public License v3.0（LGPL-3.0）** 许可；详见 [LICENSE](LICENSE)。第三方组件及其许可证列在 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) 中。EasyTier FFI 原生库单独以 LGPL-3.0 分发。
