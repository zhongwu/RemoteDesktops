# AGENTS.md

Instructions for AI coding agents working in the **RemoteDesktops** repository.

## Mandatory Handoff Rule

- **Update `HANDOFF.md` every time you finish a job** (before sending your final reply).
- **Before creating and pushing a release tag (`v*.*.*`), always update, commit, and push `HANDOFF.md` on `main` first** so the release tag includes the up-to-date handoff state and leaves the working tree clean.
- Keep it accurate and concise: record what changed, the current branch/HEAD/tag state, verification results (exact commands and pass/fail counts), uncommitted files, and any open items or next steps.
- Also read `HANDOFF.md` at the start of a new task so you pick up from the latest state.

## Project Overview

- **RemoteDesktops** is a Windows desktop RDP & VNC connection manager written in C# / WPF (`net10.0-windows`, x64) with zero third-party runtime NuGet dependencies.
- **Solution file:** `RemoteDesktops.slnx` (includes `RemoteDesktops.csproj` and `tests/RemoteDesktops.Tests/RemoteDesktops.Tests.csproj`).
- **Installer:** WiX Toolset v6 (`installer/RemoteDesktops.Setup/RemoteDesktops.Setup.wixproj`, `WixToolset.Sdk/6.0.2`), built via `installer/build-installer.ps1`.
- **License:** Apache License, Version 2.0 (`LICENSE`, `Copyright 2026 Zhong Wu`).

## Common Commands

```powershell
# Run app
dotnet run --project RemoteDesktops.csproj

# Build solution (app + tests)
dotnet build RemoteDesktops.slnx

# Run tests (xUnit)
dotnet test RemoteDesktops.slnx -c Release

# Build framework-dependent MSI (fast local check; requires .NET 10 Desktop Runtime on target)
.\installer\build-installer.ps1 -Version 1.0.0 -FrameworkDependent

# Build self-contained MSI (default; used by CI/CD)
.\installer\build-installer.ps1 -Version 1.0.0
```

> **Sandbox note:** On Windows, `dotnet` CLI commands may fail in restricted sandboxes due to telemetry registry access (`SecurityException`), and `.git` writes / network pushes require write/network access.

## Architecture & Key Files

| Area | Files |
| --- | --- |
| App & theme | `App.xaml(.cs)`, `Assets/app.ico` (multi-res 16–256 px icon) |
| Main workspace & tabs | `MainWindow.xaml(.cs)`, `Services/TabDragHelper.cs`, `Views/SessionWindow.xaml(.cs)` |
| Models | `Models/AppDataStore.cs`, `Models/ConnectionItem.cs`, `Models/FolderItem.cs`, `Models/ProtocolType.cs` |
| RDP | `Controls/RdpAxHost.cs`, `Controls/RdpSessionView.xaml(.cs)`, `Services/RdpDisconnectReasons.cs` |
| VNC | `Services/VncClient.cs`, `Services/VncEncodingDecoder.cs`, `Controls/VncSessionView.xaml(.cs)` |
| Shared services | `Services/EncryptionService.cs`, `Services/StorageService.cs`, `Services/ClipboardMonitor.cs`, `Services/SshTunnel.cs`, `Services/UpdateChecker.cs` |
| Dialogs | `Views/AboutDialog.xaml(.cs)`, `Views/ConnectionDialog.xaml(.cs)`, `Views/PasswordPromptDialog.xaml(.cs)`, `Views/RenameDialog.xaml(.cs)` |
| Tests | `tests/RemoteDesktops.Tests/` (`InternalsVisibleTo` enabled in `RemoteDesktops.csproj`) |
| Installer & CI/CD | `installer/build-installer.ps1`, `installer/RemoteDesktops.Setup/Package.wxs`, `.github/workflows/ci.yml`, `.github/workflows/release.yml` |

## Conventions & Critical Gotchas

1. **WPF + WinForms coexistence (`<UseWindowsForms>true</UseWindowsForms>`):**
   - Always fully qualify ambiguous types such as `System.Windows.Clipboard`, `System.Windows.Point`, `System.Windows.Size`, `System.Windows.Media.Visual`, `System.Windows.Media.Brush`, `System.Windows.Controls.ContextMenu`, `System.Windows.Controls.MenuItem`, `System.Windows.Controls.Primitives.ButtonBase`, `System.Windows.Interop.HwndSource`, and `Microsoft.Win32.OpenFileDialog`.
2. **Keep live sessions out of `TabControl` content:**
   - `MainWindow` hosts session controls inside `ContentHost` separately from the `WorkspaceTabs` tab strip so switching or reordering tabs never re-parents active controls (critical for the native RDP ActiveX control).
   - Keep `ManagerTab` pinned at index `0`.
   - Always store and unsubscribe explicit `Action` delegates (`_tabHandlers` / `SessionWindow`) when moving a session between windows.
3. **RDP ActiveX (`MsTscAx`):**
   - No generated interop assemblies — configure via `dynamic` + `IMsTscNonScriptable`.
   - `AudioRedirectionMode` belongs on `SecuredSettings` (`SecuredSettings3`/`2`/`SecuredSettings`), **not** `AdvancedSettings`.
   - RD Gateway requires `GatewayProfileUsageMethod = 1u` on `TransportSettings2` alongside `GatewayUsageMethod` and `GatewayHostname`.
   - Cross-window RDP moves use `RdpHandoffState` (`DetachForTransfer` / `AdoptHandoff`) to reconnect without re-prompting and hand over any running `SshTunnel`.
4. **VNC (`VncClient` & `VncEncodingDecoder`):**
   - Keep **separate** persistent `VncZlibInflater` instances per session for Zlib (`6`) and ZRLE (`16`); never share one inflater between encodings.
   - VeNCrypt 0.2 byte polarity: version status `0` = OK; subtype ack `1` = OK (`0` = rejected). Refresh `stream = s.Stream!` after upgrading to `SslStream`.
   - `ClipboardMonitor` reference-counts `AddClipboardFormatListener` / `RemoveClipboardFormatListener` per HWND so closing one VNC tab never breaks clipboard sync in another.
   - For TLS unit tests on Windows Schannel, export self-signed certs to PFX and reload with `X509CertificateLoader.LoadPkcs12`.
5. **SSH Tunnel (`SshTunnel`):**
   - Launches Windows' built-in `ssh.exe` using `ProcessStartInfo.ArgumentList` (never shell string interpolation) and validates hosts/usernames against whitespace and leading `-`/`/`.
   - Detects readiness with `IPGlobalProperties.GetActiveTcpListeners()` (zero TCP probe noise) and kills the process tree on reconnect, disconnect, failure, and window close.
6. **Storage & DPAPI (`StorageService` & `EncryptionService`):**
   - New fields on `ConnectionItem` must have safe defaults so legacy `connections.json` files deserialize cleanly; add null-coalescing / bounds checks in `StorageService.Normalize()`.
   - Never silently overwrite an unreadable DPAPI password blob (`_decryptFailed` / `_gatewayDecryptFailed`).
   - Keep `connections.json` atomic saves (`temp` + `File.Replace` with `.bak`) and corruption preservation (`connections.corrupt-<timestamp>.json`).
7. **Git & Release Conventions:**
   - Author/committer name: `Zhong Wu <zwu_98@yahoo.com>`.
   - MSI `ProductVersion` must be numeric `x.y.z` (`major <= 255`, `minor <= 255`, `build <= 65535`).
   - Push only when requested; tags matching `v*.*.*` trigger `.github/workflows/release.yml` automatically.
   - Always update, commit, and push `HANDOFF.md` on `main` **before** tagging and pushing a `v*.*.*` release.
   - Never edit `Package.wxs` icon path back to a CWD-relative path; keep `$(sys.SOURCEFILEDIR)..\..\Assets\app.ico`.
