# KING RECORDER — Native Windows Screen Recorder

- **Version:** 1.0.0 MVP
- **Minimum supported OS:** Windows 11 22H2 (build 22621), x64
- **Stack:** WinUI 3, Windows App SDK 1.5, .NET 10, Direct3D 11, Windows Media Foundation

> **Validation status:** the latest successful remote CI baseline is run [46636778178](https://github.com/MOT1209/KING-Rtest/actions/runs/46636778178)
> on the parent commit. It does not validate this branch's uncommitted changes. A new Windows CI run is required;
> hardware capture, WASAPI, camera, Media Foundation, installation, and performance also need physical-device checks.
> See [Build Validation](docs/BUILD_VALIDATION.md).

## What is implemented

| Capability | Status |
|---|---|
| Display, window, and custom-area capture via Windows.Graphics.Capture | Implemented; device validation required |
| WASAPI loopback and microphone capture, mixing and resampling | Implemented; device validation required |
| H.264/AAC MP4 encoding with Media Foundation | Implemented; device validation required |
| Pause/resume timeline, cancellation and incomplete-output cleanup | Implemented; unit tested |
| PNG screenshots, including during a recording | Implemented; unit tested |
| Optional webcam overlay and click highlighting | Implemented; device validation required |
| Setup panel, countdown and configurable global shortcuts | Implemented; unit tested |
| Recordings library, thumbnails, trim and GIF export | Implemented; editing requires Windows Media Foundation validation |
| English/Arabic UI and right-to-left layout | Implemented; unit tested |
| Daily log files, crash logging and installer/portable package workflow | Implemented; release artifacts are not code-signed |

Microphone, system-audio and webcam capture are **off by default**. Click coordinates are retained only while a recording with click highlighting is active. Screen recordings use the capture source's actual dimensions; the application does not currently offer output-resolution or vendor-specific encoder-selection presets.

## Installation

Download the self-contained `KINGRecorder-Setup-<version>-x64.exe` installer or portable archive from a successful CI run or a GitHub Release created from a valid `v<SemVer>` tag. No .NET or Windows App Runtime installation is required. The executable is not code-signed, so Windows SmartScreen may show a warning on first launch.

## Default shortcuts

| Shortcut | Action |
|---|---|
| Ctrl+Shift+R | Start/stop recording; cancels an active countdown |
| Ctrl+Shift+P | Pause/resume |
| Ctrl+Shift+S | Take a screenshot |

Shortcuts can be changed in the setup panel.

## Build and test

Requirements: Windows 11 build 22621 or newer, .NET SDK `10.0.100` (or a later 10.0.x SDK allowed by `global.json`), and x64 build tools.

```powershell
dotnet --info
dotnet restore KINGRecorder.sln
dotnet build KINGRecorder.sln -c Debug -p:Platform=x64
dotnet test KINGRecorder.sln -c Debug --no-build -p:Platform=x64 --logger trx
dotnet build KINGRecorder.sln -c Release -p:Platform=x64
```

The latest successful CI result available during the current review is recorded in [docs/BUILD_VALIDATION.md](docs/BUILD_VALIDATION.md). Changes made after that run require a new CI run before they can be considered validated.

## Repository layout

```text
KINGRecorder.sln
├── Directory.Build.props                 # Shared .NET 10 / Windows 22621 target and warnings-as-errors
├── Directory.Packages.props              # Central package versions
├── global.json                           # .NET SDK 10.0.100, latestMinor roll-forward
├── src/
│   ├── KINGRecorder.App/                 # WinUI shell, composition root and Windows-specific services
│   ├── KINGRecorder.Presentation/        # ViewModels, localization and UI-dispatch abstraction
│   ├── KINGRecorder.Core/                # Models, contracts, media helpers and state machine
│   ├── KINGRecorder.Capture/             # Windows.Graphics.Capture and Direct3D interop
│   ├── KINGRecorder.Audio/               # WASAPI capture and audio processing
│   ├── KINGRecorder.Recording/           # Session lifecycle, Media Foundation encoding and editing
│   └── KINGRecorder.Infrastructure/      # Settings, library and logging
├── tests/                                # Five unit-test projects
├── docs/                                 # Architecture, build validation and historical phase reports
├── installer/KINGRecorder.iss            # Inno Setup definition (Windows 11 build 22621+)
└── .github/workflows/windows-build.yml   # Read-only build/package jobs; tag-gated release job
```

## Engineering and security

- All projects target `net10.0-windows10.0.22621.0`; build warnings are errors.
- Package versions are centrally managed in `Directory.Packages.props`.
- CI uses least-privilege token permissions; only the tag-gated release job can write repository contents.
- The DI container owns pipeline services. Recording shutdown drains active work before service disposal.

## Documentation

- [Architecture](docs/ARCHITECTURE.md)
- [Build and validation status](docs/BUILD_VALIDATION.md)
- [Dependencies](docs/DEPENDENCIES.md)
- [Historical migration plan](docs/MIGRATION_PLAN.md) — superseded; use the current architecture and validation guides above.
- Historical phase and audit reports are retained in `docs/` for context; check their dates and status before relying on them.

## License

MIT — see [LICENSE](LICENSE).
