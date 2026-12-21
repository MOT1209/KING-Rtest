# KING RECORDER — Dependencies and Platform Targets

**Last reviewed:** 2026-12-20. The version source of truth is `Directory.Packages.props`; platform targets are in
`Directory.Build.props` and the Windows app project. Historical phase reports may contain older dependency versions and
OS requirements.

## Platform and SDK

| Component | Current target | Notes |
|---|---|---|
| .NET SDK | `10.0.100` from `global.json` (`rollForward: latestMinor`) | All projects target .NET 10. |
| Target framework | `net10.0-windows10.0.22621.0` | Shared by the solution projects. |
| Minimum Windows | Windows 11 22H2, build `22621`, x64 | Project metadata, app manifest and installer minimum are aligned. Windows 10 and ARM64 are not supported targets. |
| Windows App SDK | `1.5.240802000` | WinUI 3 application shell. |
| Windows SDK BuildTools | `10.0.26100.1742` | XAML/native interop build tooling; this is the compile SDK, not the minimum runtime OS. |

## Centrally managed NuGet packages

Versions below match `Directory.Packages.props` at the review date. Keep package references versionless in project files
and update the central version when upgrading.

| Package(s) | Version | Usage |
|---|---:|---|
| `CommunityToolkit.Mvvm` | `8.3.2` | Presentation ViewModels and source-generated commands/properties. |
| `Microsoft.Extensions.DependencyInjection`, `.Abstractions` | `9.0.0` | Composition root and layer registrations. |
| `Microsoft.Extensions.Logging`, `.Abstractions`, `.Console` | `9.0.0` | Structured logging and console provider. |
| `Microsoft.WindowsAppSDK` | `1.5.240802000` | WinUI 3 and Windows App SDK runtime integration. |
| `Microsoft.Windows.SDK.BuildTools` | `10.0.26100.1742` | Windows SDK headers, metadata and build tasks. |
| `Vortice.Direct3D11`, `Vortice.DXGI`, `Vortice.MediaFoundation` | `3.8.3` | Direct3D/DXGI capture and Media Foundation encoding/editing interop. |
| `NAudio.Core`, `NAudio.Wasapi` | `2.2.1` | WASAPI microphone and system-audio capture. |
| `Microsoft.NET.Test.Sdk` | `17.11.1` | Test project runner integration. |
| `xunit` | `2.9.2` | Unit test framework. |
| `xunit.runner.visualstudio` | `2.8.2` | Visual Studio and `dotnet test` adapter. |

## Media and performance expectations

- Video capture uses Windows.Graphics.Capture and Direct3D 11; audio capture uses WASAPI; recording and editing use
  Windows Media Foundation. These paths require Windows and device/driver validation.
- The encoder requests Media Foundation hardware transforms when available. An optional GPU-surface path can avoid a
  CPU read-back, but is off by default, disabled while webcam/click overlays are active, and falls back to the CPU path
  if setup fails.
- Users cannot select vendor-specific NVENC, Quick Sync, or AMF modes; no such vendor selection is implemented.
  Output dimensions follow the actual capture size; output-resolution presets are not exposed.
- No supported-hardware throughput or power benchmarks are published. Do not infer 4K/60-fps performance from package
  selection or from unit tests; test on the intended Windows hardware before making performance claims.

## Validation boundary

The automated tests exercise portable logic and fakes. They do not validate physical capture devices, audio endpoints,
camera availability, Media Foundation codec support, GPU drivers, installation, or performance. See
[`BUILD_VALIDATION.md`](BUILD_VALIDATION.md) for the latest known CI baseline and the outstanding manual checks.
