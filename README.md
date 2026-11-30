# KING RECORDER — Professional Native Windows Screen Recording Studio

**Version:** 1.0.0 MVP
**Target Platform:** Windows 11 (Build 22621+) / Windows 10 (Build 22621+), x64
**Architecture:** Native Windows Desktop (WinUI 3 + Windows App SDK 1.5 + .NET 10)
**Design Identity:** Premium KING (charcoal black, gold, recording red)
**Engineering phase:** 7 — library editing, configurable shortcuts, app icon, **awaiting a manual recording check on Windows**

> **Honest status (Phase 5):** recording (display, window, custom area), system + microphone audio, pause/resume,
> screenshots, webcam picture-in-picture, click highlighting, the setup screen, the library, global hotkeys and the
> English/Arabic (RTL) UI are implemented. Everything builds and the automated tests pass on Windows CI, but those
> tests cover the logic, not the devices: capture, WASAPI, the camera and Media Foundation are only proven by
> recording on a real Windows machine, and that check has **not** been done yet.

---

## 1. What exists today

| Capability | Status |
|---|---|
| Solution (12 projects, .NET 10, x64, central package management, Vortice.Windows 3.8 for D3D11/DXGI/MF) | CI green |
| Display and window enumeration (refresh rate, per-monitor DPI, cloaked windows filtered) | Implemented, unit tested |
| Recording lifecycle (state machine, cancellation, recovery, coordinated shutdown, incomplete-output cleanup) | Implemented, unit tested |
| Screen capture (Windows.Graphics.Capture): chosen display via `HMONITOR`, window, custom area, cursor on/off, resize, source-closed → auto stop | Implemented; geometry unit tested; **needs a manual check** |
| Audio: WASAPI loopback + microphone, any device format → 48 kHz stereo (windowed-sinc resampler), clock-driven mixer, live levels, volume changes while recording | Implemented; DSP unit tested; **needs a manual check** |
| Encoding: Media Foundation H.264 + AAC → MP4 at native size, quality-based bitrate, hardware MFTs; experimental zero-copy GPU mode with CPU fallback | Implemented; **needs a manual check** |
| Pause / resume (paused interval removed from the file timeline) | Implemented, unit tested |
| Screenshots (PNG, works during a recording) | Implemented; PNG writer unit tested |
| Webcam picture-in-picture (camera choice, corner, circle/rounded, size, border) | Implemented; drawing unit tested; **needs a manual check** |
| Mouse click highlighting (fading rings, left/right colours) | Implemented; drawing unit tested; **needs a manual check** |
| Setup screen, recordings library (open / show in folder / delete), countdown, global hotkeys | Implemented; view models and library unit tested |
| English / Arabic UI with right-to-left layout | Implemented; translations unit tested |
| Drag-to-select area on a frozen screen image, folder picker | Implemented; **needs a manual check** |
| Mini toolbar while recording, notification-area icon, app hidden from its own recordings | Implemented; **needs a manual check** |
| Daily log files (`%LocalAppData%\KINGRecorder\logs`), crash logging, "Open logs folder" | Implemented; logger unit tested |
| Installer (Inno Setup) and portable zip, self-contained, built by CI; GitHub Release on `v*` tags | Implemented in CI; not code-signed |
| Library thumbnails, trim without re-encoding, animated GIF export | Implemented; GIF encoder and trim logic unit tested; **needs a manual check** |
| Configurable global shortcuts | Implemented; parser unit tested |
| App icon (window, taskbar, tray, installer) | Implemented |

### Installing

Download `KINGRecorder-Setup-<version>-x64.exe` (or the portable zip) from the `kingrecorder-installer` artifact of
a CI run, or from the GitHub Release of a `v*` tag. The build is self-contained (no .NET or Windows App Runtime
needed). It is **not code-signed**, so Windows SmartScreen shows a warning on first run ("More info" → "Run anyway").

### Hotkeys (defaults, configurable in the setup panel)

| Keys | Action |
|---|---|
| Ctrl+Shift+R | Start / stop recording (cancels a running countdown) |
| Ctrl+Shift+P | Pause / resume |
| Ctrl+Shift+S | Screenshot |

### Engineering standards

- `.NET 10` (`net10.0-windows10.0.19041.0`) with `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`.
- SDK pinned in `global.json`; package versions centralized in `Directory.Packages.props`.
- Strict P/Invoke layout: `MONITORINFOEX` 104 B, `DEVMODE` 220 B, `RECT` 16 B, 4-byte `BOOL` for `DWMWA_CLOAKED`.
- Explicit unavailable implementations; no fabricated output files, meters or success reports.
- Single resource ownership: the DI container disposes services, `RecordingEngine` disposes only its own state.

---

## 2. Solution structure

```text
KINGRecorder.sln
├── Directory.Build.props            # Shared .NET 10 / warnings-as-errors properties
├── Directory.Packages.props         # Central package versions
├── global.json                      # SDK 10.0.100 (rollForward: latestMinor)
├── src/
│   ├── KINGRecorder.App/            # WinUI 3 shell, DispatcherQueue adapter, composition root
│   ├── KINGRecorder.Presentation/   # MainViewModel, IUiDispatcher (no WinUI reference; unit tested)
│   ├── KINGRecorder.Core/           # Models, enums, interfaces, exceptions, state table
│   ├── KINGRecorder.Capture/        # Win32 enumeration today; Windows.Graphics.Capture in Phase 1
│   ├── KINGRecorder.Audio/          # Device enumeration today; WASAPI in Phase 3
│   ├── KINGRecorder.Recording/      # Session lifecycle engine; explicit unavailable stubs
│   └── KINGRecorder.Infrastructure/ # Settings persistence
├── tests/
│   ├── KINGRecorder.Core.Tests/            # State machine
│   ├── KINGRecorder.Capture.Tests/         # Interop layout, DPI, cancellation, DI
│   ├── KINGRecorder.Recording.Tests/       # Engine lifecycle, event isolation, shutdown, DI
│   ├── KINGRecorder.Presentation.Tests/    # ViewModel threading with a fake dispatcher
│   └── KINGRecorder.Infrastructure.Tests/  # Settings persistence, DI
├── docs/
│   ├── PHASE_0_2_1_REPORT.md               # Phase 0.2.1 lifecycle/threading report (current)
│   ├── PHASE_0_2_AUDIT.md                  # Phase 0.2 audit
│   ├── PHASE_0_2_IMPLEMENTATION_REPORT.md  # Phase 0.2 changes, evidence, readiness
│   ├── ARCHITECTURE.md                     # Implemented vs target architecture
│   ├── BUILD_VALIDATION.md                 # Build, test and CI instructions
│   ├── DEPENDENCIES.md
│   ├── MIGRATION_PLAN.md
│   ├── FINAL_ENGINEERING_AUDIT.md          # Earlier audit (see its Phase 0.2 correction note)
│   └── PHASE_0_1*_REPORT.md
├── .github/workflows/windows-build.yml     # Windows CI (green on phase-0.2.1-lifecycle-hardening)
```

---

## 3. Building and testing

### Prerequisites

- Windows 10 build 19041+ or Windows 11 (x64).
- .NET SDK `10.0.100` (as pinned by `global.json`) or newer `10.0.x` minor.
- Optional: Visual Studio 2022 17.10+ with Windows App SDK C# templates.

```powershell
dotnet --info
dotnet restore KINGRecorder.sln
dotnet build KINGRecorder.sln -c Debug -p:Platform=x64
dotnet test  KINGRecorder.sln -c Debug --no-build -p:Platform=x64 --logger trx
dotnet build KINGRecorder.sln -c Release -p:Platform=x64
```

### Validation status

Windows CI is green on commit `9542c1b9a091`:
[run 42677180920](https://github.com/MOT1209/KING-Rtest/actions/runs/42677180920) — restore, Debug x64 build,
**167 passed / 0 failed / 0 skipped** across five test projects, Release x64 build. The workstation that authored
this work has no .NET SDK (every `dotnet` command exits `127`), so all numbers come from CI. Details:
[docs/BUILD_VALIDATION.md](docs/BUILD_VALIDATION.md).

### CI

`.github/workflows/windows-build.yml` runs on `windows-latest` with `contents: read`, installs the SDK from
`global.json`, restores, builds Debug x64, runs the tests (one TRX per project), builds Release x64 and uploads both
artifacts. It triggers on `main`, `phase-*`, `repair/**`, and on pull requests to `main`; `workflow_dispatch` is
enabled.

---

## 4. Documentation index

- [Phase 7 Report](docs/PHASE_7_REPORT.md) — thumbnails, trim, GIF, shortcuts, icon.
- [Phase 6 Report](docs/PHASE_6_REPORT.md) — logs, area selection, mini toolbar, tray, installer.
- [Phase 5 Report](docs/PHASE_5_REPORT.md) — remaining features, the Vortice migration and what still needs a manual check.
- [Phase 4.1 Report](docs/PHASE_4_1_REPORT.md) — review findings and the first end-to-end MP4 pipeline.
- [Phase 0.2.1 Report](docs/PHASE_0_2_1_REPORT.md) — lifecycle, UI-threading and shutdown repairs with evidence.
- [Phase 0.2 Audit](docs/PHASE_0_2_AUDIT.md) — what is implemented, partial, missing, or broken.
- [Phase 0.2 Implementation Report](docs/PHASE_0_2_IMPLEMENTATION_REPORT.md) — changes, validation evidence, readiness.
- [Architecture](docs/ARCHITECTURE.md) — layers, DI lifetimes, ownership rules, state machine, target pipelines.
- [Build Validation](docs/BUILD_VALIDATION.md) — commands, environment requirements, CI stages, failure triage.
- [Dependencies](docs/DEPENDENCIES.md) — package evaluation.
- [Migration Plan](docs/MIGRATION_PLAN.md) — phased roadmap.

---

## 5. License

MIT — see [LICENSE](LICENSE).
