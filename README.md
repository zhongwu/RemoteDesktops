# RemoteDesktops

A dark-themed Windows WPF desktop application (`net10.0-windows`) for organizing and running **RDP** and **VNC** remote desktop sessions in tabs or borderless fullscreen.

## Download

Download the latest self-contained Windows x64 installer (`.msi`) or portable archive (`.zip`) — along with `SHA256SUMS.txt` — from [GitHub Releases](https://github.com/zhongwu/RemoteDesktops/releases).

For development builds, open any successful run under the repository's **Actions** tab (**CI** workflow) and download the `RemoteDesktops-win-x64` artifact.

## Features

- **Connection & Folder Organization**
  - Organize connections into nested folders and subfolders (plus an `All Connections` view).
  - Instant search across connection name, host, username, and folder, alongside a protocol filter (`All` / `RDP` / `VNC`).
  - Switch between **Thumbnail**, **Table**, and **Compact List** views; your preferred view mode is persisted automatically.
  - Create, edit, rename, and delete connections and folders via toolbar buttons, context menus, or keyboard shortcuts. Deleting a folder moves its connections back to Root.

- **Tabbed, Floating & Fullscreen Sessions**
  - Keep multiple live RDP and VNC sessions open concurrently in tabs. Session controls remain hosted without re-parenting when switching tabs, keeping native RDP sessions intact.
  - Drag tabs horizontally to reorder live (zero disconnect), or drag a tab out of the tab strip to pop it into a floating window; drag a floating window's title bar back onto the main tab strip to re-dock it. Both **RDP** and **VNC** sessions move live without disconnecting.
  - Right-click connections to **Connect in New Window**, or open sessions in borderless fullscreen (`F11` or per-connection **Open fullscreen** preference).
  - Records each connection's last connected timestamp only once the session is established.

- **Embedded Native RDP** (`Controls/RdpSessionView.xaml.cs`, `Controls/RdpAxHost.cs`, `Services/RdpDisconnectReasons.cs`)
  - Hosts the native Windows Remote Desktop ActiveX control (`MsTscAx`) without requiring generated interop assemblies.
  - Per-connection resource sharing toggles for **clipboard** (default on), **host drives** (default off), **local printers** (default off), and **remote audio playback** (default on).
  - **RD Gateway** support (`TransportSettings2`) with local-address bypass and shared or separate DPAPI-encrypted gateway credentials.
  - Dynamic desktop resolution and High-DPI display scaling (`UpdateSessionDisplaySettings`) matched to the local monitor, with `SmartSizing` fallback.
  - CredSSP support, custom RDP port configuration, human-readable disconnect reason messages, and clean reconnect handling (waits for the previous session to close).
  - Compact session bar that can be pinned or set to auto-hide as a floating top-edge bar (hover at the top edge to reveal).
  - One-click fallback to launch the connection in the external Windows `mstsc.exe` client.

- **SSH Tunneling** (`Services/SshTunnel.cs`)
  - Optional local port forwarding through an SSH jump host for both **RDP** and **VNC** sessions using Windows' built-in OpenSSH client (`ssh.exe`).
  - Supports `ssh-agent`, default keys, `~/.ssh/config`, and an optional explicit private key file, with automatic tunnel teardown on disconnect or close.

- **Built-in Pure-C# VNC Client** (`Services/VncClient.cs`, `Services/VncEncodingDecoder.cs`, `Services/ClipboardMonitor.cs`, `Controls/VncSessionView.xaml.cs`)
  - Implements RFB **3.3 / 3.7 / 3.8** supporting `None`, **VNC Authentication** (DES challenge-response), and **VeNCrypt 0.2 TLS** (`X509None`, `X509Vnc`, `X509Plain`, `TLSNone`, `TLSVnc`, `TLSPlain`, `Plain`).
  - Bidirectional Latin-1 text clipboard sync (`ServerCutText` / `ClientCutText`) controlled by the per-connection **Share clipboard** option.
  - Supports **CopyRect**, **ZRLE**, **Zlib** (persistent zlib streams), and **Raw** encodings, pointer and scroll-wheel forwarding, keyboard-layout-aware character and special-key mapping, and a **Ctrl+Alt+Del** toolbar button.
  - Viewer controls: **Fit / 1:1 scrollable scaling**, **View-Only** toggle, and a pinnable / auto-hide floating session bar matching the RDP view.
  - Isolated per-attempt sessions and an ordered outgoing writer prevent stale reconnects from affecting active sessions.

- **Credential Security & Safe Storage** (`Services/EncryptionService.cs`, `Services/StorageService.cs`)
  - Optionally save passwords encrypted with **Windows DPAPI** (`CurrentUser` scope via `crypt32.dll`). Prompts on connect when a password isn't saved or cannot be decrypted (e.g., saved by another Windows user or on another computer).
  - Atomic JSON writes (temp file + replace) with an automatic `.bak` backup.
  - Preserves unreadable data files as `connections.corrupt-<timestamp>.json`, restores from backup when available, and normalizes duplicate IDs, invalid values, or folder parent cycles on load.

- **Update Checker & About Dialog** (`Services/UpdateChecker.cs`, `Views/AboutDialog.xaml(.cs)`)
  - Silently checks GitHub Releases on startup (showing a toolbar **Update** button when a newer version is available) and supports manual checks from the **About** dialog with release notes and a direct `.msi` download link.

## Requirements

- **OS:** Windows 10 / 11 (x64)
- **Building from source:** [.NET 10 SDK](https://dotnet.microsoft.com/download) (`net10.0-windows`)
- **Running:**
  - Self-contained builds and the default MSI installer bundle the runtime.
  - Framework-dependent builds require the **.NET 10 Desktop Runtime**.

## Getting Started

```powershell
# Run the application
dotnet run --project RemoteDesktops.csproj

# Build the solution (app + tests)
dotnet build RemoteDesktops.slnx

# Run automated tests (xUnit)
dotnet test RemoteDesktops.slnx

# Publish a self-contained win-x64 build
dotnet publish RemoteDesktops.csproj -c Release -r win-x64 --self-contained true
```

Preconfigured VS Code tasks for building (Debug/Release), running, cleaning, and publishing are available in `.vscode/tasks.json`.

## Building the MSI Installer (WiX)

`installer/build-installer.ps1` publishes the app to `artifacts\publish` and builds an x64 MSI installer using **WiX Toolset v6** (`WixToolset.Sdk/6.0.2`, restored automatically from NuGet). Only the .NET SDK is required locally.

```powershell
# Default: self-contained installer (needs internet on first run to restore runtime packages)
# Produces artifacts\installer\RemoteDesktops-1.0.0-x64.msi
.\installer\build-installer.ps1

# Custom version and smaller framework-dependent installer (requires .NET 10 Desktop Runtime on target)
.\installer\build-installer.ps1 -Version 1.2.0 -FrameworkDependent
```

Installer details:
- Installs per-machine to `C:\Program Files\RemoteDesktops` (changeable in the wizard).
- Creates an All Users Start Menu shortcut.
- Uses a fixed `UpgradeCode` for in-place major upgrades and prevents downgrades.
- Leaves per-user connection data in `%LocalAppData%\RemoteDesktops` untouched.

### Publishing a Release (CI/CD)

Two GitHub Actions workflows automate builds and downloads:
- **CI** (`.github/workflows/ci.yml`): Runs on every push/PR to `main`, executes `dotnet test RemoteDesktops.slnx -c Release`, and uploads the self-contained `.msi`, portable `.zip`, and `SHA256SUMS.txt` as the `RemoteDesktops-win-x64` workflow artifact.
- **Release** (`.github/workflows/release.yml`): Publishes a GitHub Release with the `.msi`, portable `.zip`, and `SHA256SUMS.txt` attached whenever you push a version tag or run the workflow manually:
  ```powershell
  git tag v1.0.0
  git push origin v1.0.0
  ```
  Or trigger **Actions → Release → Run workflow** on GitHub and enter a version (`x.y.z`).

## Data Storage & Security

- Connection data and view preferences are stored in `%LocalAppData%\RemoteDesktops\connections.json` (with automatic `connections.json.bak` backup).
- On first launch, two sample connections are seeded under **Work Servers** and **Home Lab**.
- Saved passwords are encrypted with Windows DPAPI under the current Windows user profile (`CurrentUser` scope) and are never stored in plaintext.

## Keyboard Shortcuts

| Shortcut | Context | Action |
| --- | --- | --- |
| `F11` | Active session tab | Toggle fullscreen (handled locally even during VNC sessions) |
| `F2` | Connections tab | Rename the selected connection or custom folder |
| Double-click | Connection card / row | Connect using the connection's preferred mode |
| `Ctrl+Alt+End` | Focused RDP session | Send `Ctrl+Alt+Del` to the remote machine |

## Project Structure

```text
RemoteDesktops/
├── App.xaml(.cs)                 # Application theme resources and startup error handling
├── MainWindow.xaml(.cs)          # Tabbed workspace, folder tree, views, search/filter, fullscreen
├── RemoteDesktops.csproj         # WPF + WinForms (.NET 10) project definition
├── RemoteDesktops.slnx           # Solution file (app + tests)
├── .github/
│   └── workflows/                # GitHub Actions CI and Release workflows (ci.yml, release.yml)
├── Assets/
│   └── app.ico                   # Multi-resolution application icon (16–256 px)
├── Controls/
│   ├── ISessionView.cs           # Common interface for embedded session tabs
│   ├── RdpAxHost.cs              # Native MsTscAx ActiveX host and COM interface
│   ├── RdpSessionView.xaml(.cs)  # Embedded RDP view, DPI scaling, auto-hide bar, mstsc fallback
│   └── VncSessionView.xaml(.cs)  # VNC framebuffer rendering, mouse/keyboard forwarding
├── Models/
│   ├── AppDataStore.cs           # Persisted root store (folders, connections, view mode)
│   ├── ConnectionItem.cs         # Connection configuration and display properties
│   ├── FolderItem.cs             # Hierarchical folder model
│   └── ProtocolType.cs           # ProtocolType and ViewMode enums
├── Services/
│   ├── ClipboardMonitor.cs       # Reference-counted Win32 clipboard listener per HWND
│   ├── EncryptionService.cs      # Windows DPAPI encryption/decryption (crypt32.dll)
│   ├── RdpDisconnectReasons.cs   # Human-readable RDP extended disconnect reason mapping
│   ├── SshTunnel.cs              # OpenSSH (ssh.exe) local port-forwarding tunnel manager
│   ├── StorageService.cs         # Atomic JSON persistence, backups, corruption recovery, normalization
│   ├── TabDragHelper.cs          # Tab reorder, tear-off, and dock-zone geometry helpers
│   ├── UpdateChecker.cs          # GitHub Releases update checker
│   ├── VncClient.cs              # Pure-C# RFB 3.3/3.7/3.8 client with VeNCrypt TLS
│   └── VncEncodingDecoder.cs     # Persistent Zlib inflater and Zlib/ZRLE rectangle decoders
├── Views/
│   ├── AboutDialog.xaml(.cs)          # About dialog with GitHub Release update checker
│   ├── ConnectionDialog.xaml(.cs)     # Create/edit connection dialog
│   ├── PasswordPromptDialog.xaml(.cs) # Password prompt when not saved or unavailable
│   ├── RenameDialog.xaml(.cs)         # Rename/create folder or connection dialog
│   └── SessionWindow.xaml(.cs)        # Detached floating session window with drag-to-dock
├── tests/
│   └── RemoteDesktops.Tests/     # xUnit tests for encryption, storage recovery, and VncClient
├── installer/
│   ├── build-installer.ps1       # PowerShell script to publish and build the MSI
│   └── RemoteDesktops.Setup/     # WiX v6 setup project and Package.wxs
└── .vscode/                      # VS Code tasks, launch config, and recommended extensions
```

## License

Licensed under the [Apache License, Version 2.0](LICENSE).
