# Phase 6 — Usability, diagnostics and installer

## Diagnostics
- `FileLoggerProvider` (Infrastructure, no new dependency): one file per day in `%LocalAppData%\KINGRecorder\logs`,
  last 7 days kept, written by a background thread so capture and audio threads never wait on disk.
- Unhandled, unobserved-task and XAML exceptions are logged; startup logs version, OS and runtime.
- Library buttons: "Open logs folder" and "Open recordings folder".

**When reporting a problem, send the log file of that day.**

## Usability
- **Select area on screen:** the main window hides, the chosen display is captured once and shown full screen; drag a
  rectangle (right-click or Esc cancels). The area is stored in DIPs with the display's scale and the mode switches
  to custom area.
- **Browse…** opens the system folder picker for the output folder.
- **Hide KING RECORDER from recordings** (on by default): `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)`.
- **Mini toolbar:** while recording, the main window minimizes and a small always-on-top bar shows the time, pause /
  resume and stop. It is excluded from capture.
- **Notification-area icon:** left click shows the window; the menu has start/stop, pause/resume, screenshot, exit;
  a balloon reports each saved recording or screenshot.
- Window capture uses the DWM visible frame bounds, so click rings line up with the window content.

## Installer
CI job `package` (after build and tests): `dotnet publish` self-contained win-x64 with the Windows App SDK
self-contained, then Inno Setup (`installer/KINGRecorder.iss`, English + Arabic wizard) builds
`KINGRecorder-Setup-<version>-x64.exe`; a portable zip is produced as well. Both are uploaded as the
`kingrecorder-installer` artifact; pushing a `v*` tag also creates a GitHub Release with them.

Not done: **code signing** (needs a certificate; until then SmartScreen warns on first run) and MSIX packaging.

## Still to verify on Windows
Everything in `docs/PHASE_5_REPORT.md`, plus: area selection on a scaled display, the mini toolbar and tray menu, the
app not appearing in its own recording, and installing / uninstalling with the setup.
