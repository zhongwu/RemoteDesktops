# HANDOFF.md

> Update this file at the end of every completed job (see `AGENTS.md`).

## Current State

- **Last updated:** 2026-12-22
- **Branch:** `main` (in sync with `origin/main`; `AGENTS.md` and `HANDOFF.md` committed after `acc8852`)
- **Latest release tag:** `v1.0.0` (pushed to `origin`, points to `acc88521e359e546b8c57798bcf67d4c0bb3243d`)
- **GitHub:** `https://github.com/zhongwu/RemoteDesktops`
- **Working tree:** Clean (all changes committed and pushed to `origin/main`)

## Completed Work

### Recent Commits (newest first)
- `acc8852` — Add GitHub Actions CI and Release workflows for MSI installer
  - `.github/workflows/ci.yml` (push/PR to `main`, uploads `RemoteDesktops-win-x64` artifact with `.msi`, portable `.zip`, `SHA256SUMS.txt`).
  - `.github/workflows/release.yml` (`v*.*.*` tags or manual `workflow_dispatch`, publishes GitHub Release via `gh release`).
  - `Package.wxs` uses `$(sys.SOURCEFILEDIR)..\..\Assets\app.ico`; `build-installer.ps1` passes `-p:Version=$Version`.
- `a203718` — Add drag/drop tab reordering, tear-off windows, and re-docking
  - `Services/TabDragHelper.cs`, `Views/SessionWindow.xaml(.cs)`, `tests/RemoteDesktops.Tests/TabDragHelperTests.cs`.
  - Live tab reorder, drag-out tear-off, drag-back / **Dock** re-dock with visual drop highlight, **Connect in New Window** context menu option.
  - Live transfer for VNC; seamless reconnect + SSH tunnel/credential handoff for RDP (`RdpHandoffState`).
- `baf36cf` — Add multi-resolution app icon
  - `Assets/app.ico` (16, 24, 32, 48, 64, 128, 256 px PNG-compressed ICO) wired into `.csproj`, all 4 WPF dialogs/windows, and `Package.wxs` (`ARPPRODUCTICON` + Start Menu shortcut).
- `19a73b0` — Add Apache 2.0 license (`LICENSE`, `Copyright 2026 Zhong Wu`)
- `84c2d35` — Add RD Gateway and SSH tunneling support (Milestone 3)
  - `Services/SshTunnel.cs` (`ssh.exe` local forwarding), `TransportSettings2` RD Gateway config with optional DPAPI-encrypted separate gateway credentials, `tests/RemoteDesktops.Tests/SshTunnelTests.cs`.
- `d260b6c` — Add VNC ZRLE/Zlib encodings, VeNCrypt TLS, and viewer UX controls (Milestone 2)
  - `Services/VncEncodingDecoder.cs`, VeNCrypt 0.2 TLS in `VncClient.cs`, View-Only / Fit-vs-1:1 / auto-hide floating bar in `VncSessionView`, `tests/RemoteDesktops.Tests/VncEncodingAndTlsTests.cs`.
- `fdaf70e` — Add RDP resource sharing, disconnect diagnostics, and VNC clipboard (Milestone 1)
  - Per-connection clipboard/drives/printers/audio toggles, `Services/RdpDisconnectReasons.cs`, `Services/ClipboardMonitor.cs`, RFC 6143 Latin-1 clipboard in `VncClient`.
- `0437052` — Add README and clean up VS Code solution setting
- Earlier commits (`3299d0c`, `3722055`, `739a42b`) were rewritten to `Zhong Wu <zwu_98@yahoo.com>` and force-pushed to `origin/main`.

### Current Job
- Created `AGENTS.md` (repository instructions, architecture gotchas, mandatory handoff rule).
- Created `HANDOFF.md` (this file), committed and pushed with `AGENTS.md` to `origin/main`.

## Latest Verification

- `dotnet test RemoteDesktops.slnx -c Release` — **Passed: 57/57** (0 failed, 0 skipped, 804 ms) *(run before adding `AGENTS.md`/`HANDOFF.md`)*.
- `.\installer\build-installer.ps1 -Version 1.0.0 -FrameworkDependent` — **Succeeded: 0 warnings, 0 errors**, produced `artifacts\installer\RemoteDesktops-1.0.0-x64.msi` (360,448 bytes) *(run before adding `AGENTS.md`/`HANDOFF.md`)*.
- `v1.0.0` tag verified pointing to `acc88521e359e546b8c57798bcf67d4c0bb3243d` and pushed to `origin`.

## Open Items / Next Steps

1. Confirm the `v1.0.0` **Release** workflow succeeded on GitHub Actions (`https://github.com/zhongwu/RemoteDesktops/actions`) and assets appear under Releases (`https://github.com/zhongwu/RemoteDesktops/releases/tag/v1.0.0`).
2. Optional future enhancements (not started):
   - VNC Extended Clipboard (UTF-8 / Unicode / emoji) and dynamic `DesktopSize` / `ExtendedDesktopSize` + `Cursor` pseudo-encodings.
   - VNC Tight encoding.
   - RDP per-drive-letter redirection picker, multi-monitor (`UseMultimon`), experience/performance presets, and `.rdp` import/export.
   - Optional WiX RTF license dialog in `Package.wxs`.
