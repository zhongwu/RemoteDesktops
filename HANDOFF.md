# HANDOFF.md

> Update this file at the end of every completed job (see `AGENTS.md`).

## Current State

- **Last updated:** 2026-12-23
- **Branch:** `main` (in sync with `origin/main`; `AGENTS.md`/`HANDOFF.md` release rule committed after `9ac0f9a`)
- **Latest release tag:** `v1.0.2` (pushed to `origin`, points to `9ac0f9a`; `v1.0.1` run `51246797780` succeeded in 2m18s; `v1.0.0` at `acc8852` published cleanly)
- **GitHub:** `https://github.com/zhongwu/RemoteDesktops`
- **Working tree:** Clean (all changes committed and pushed to `origin/main`)

## Completed Work

### Recent Commits (newest first)
- `9ac0f9a` — Add GitHub Release update checker and About dialog *(tagged `v1.0.2`)*
  - `Services/UpdateChecker.cs`, `Views/AboutDialog.xaml(.cs)`, silent startup check + toolbar **Update** pill button in `MainWindow`, default `<Version>` (`1.0.1`) in `RemoteDesktops.csproj`, `tests/RemoteDesktops.Tests/UpdateCheckerTests.cs`, and `README.md` update.
- `d2e52a7` — Upgrade GitHub Actions to Node 24 versions and update HANDOFF.md *(tagged `v1.0.1`)*
  - Upgraded `actions/checkout` (`v4` → `v7`), `actions/setup-dotnet` (`v4` → `v6`), and `actions/upload-artifact` (`v4` → `v7`) in `.github/workflows/ci.yml` and `.github/workflows/release.yml` to clear the Node.js 20 deprecation warning.
  - Cut and pushed tag `v1.0.1` (includes the 3 tab drag/drop & VNC tunnel commits below plus `AGENTS.md`/`HANDOFF.md`).
- `f12dc97` — Add AGENTS.md and HANDOFF.md
- `c7c81cd` — Highlight only target drop slot when re-docking tab *(author: `zhowu <zhong.wu.ext@nokia.com>`)*
- `1269c0d` — Fix tab drag/drop tear-off, live RDP reparenting, and single-bar docking *(author: `zhowu <zhong.wu.ext@nokia.com>`)*
- `d754e17` — Keep VNC SSH tunnel alive when reparenting session view *(author: `zhowu <zhong.wu.ext@nokia.com>`)*
- `acc8852` — Add GitHub Actions CI and Release workflows for MSI installer *(tagged `v1.0.0`)*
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
- Updated `AGENTS.md` with the mandatory rule to update, commit, and push `HANDOFF.md` on `main` **before** tagging and pushing any `v*.*.*` release (and added `UpdateChecker.cs` / `AboutDialog.xaml(.cs)` to the architecture table).
- Previous job: created and pushed annotated tag `v1.0.2` pointing to `9ac0f9a` (`Add GitHub Release update checker and About dialog`); run `51402249331` (`v1.0.2`) was `in_progress`, and `v1.0.1` run `51246797780` completed with `success` (2m18s).

## Latest Verification

- `dotnet test RemoteDesktops.slnx -c Release` — **Passed: 95/95** (0 failed, 0 skipped, 483 ms).
- `.\installer\build-installer.ps1 -Version 1.0.0 -FrameworkDependent` — **Succeeded: 0 warnings, 0 errors**, produced `artifacts\installer\RemoteDesktops-1.0.0-x64.msi` (360,448 bytes) *(previous run)*.
- `v1.0.0` **Release** workflow run `51242731766` — **Success** (2m12s, published `2026-12-23T04:01:55Z`):
  - `RemoteDesktops-1.0.0-x64.msi` (62,734,852 bytes), `RemoteDesktops-1.0.0-win-x64-portable.zip` (76,271,619 bytes), `SHA256SUMS.txt` (205 bytes).
- `v1.0.1` **Release** workflow run `51246797780` — **Success** (2m18s).
- `v1.0.2` **Release** workflow run `51402249331` — **In progress** (started `2026-12-23T18:05:41Z`, tag verified at `9ac0f9a1db36bb2ce90878e12a8075d27e906b3c`).
- Upgraded action runtimes verified against GitHub API latest releases: `actions/checkout@v7.0.1`, `actions/setup-dotnet@v6.1.0`, `actions/upload-artifact@v7.0.2`.

## Open Items / Next Steps

1. Confirm the `v1.0.2` **Release** workflow run `51402249331` succeeds on GitHub Actions (`https://github.com/zhongwu/RemoteDesktops/actions`) and assets appear under Releases (`https://github.com/zhongwu/RemoteDesktops/releases/tag/v1.0.2`).
2. Optional: rewrite author on intervening commits `d754e17`, `1269c0d`, `c7c81cd` from `zhowu <zhong.wu.ext@nokia.com>` to `Zhong Wu <zwu_98@yahoo.com>` if desired (note: requires force-push and moving tags if rewriting history).
3. Optional future enhancements (not started):
   - VNC Extended Clipboard (UTF-8 / Unicode / emoji) and dynamic `DesktopSize` / `ExtendedDesktopSize` + `Cursor` pseudo-encodings.
   - VNC Tight encoding.
   - RDP per-drive-letter redirection picker, multi-monitor (`UseMultimon`), experience/performance presets, and `.rdp` import/export.
   - Optional WiX RTF license dialog in `Package.wxs`.
