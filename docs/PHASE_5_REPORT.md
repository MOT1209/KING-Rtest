# Phase 5 — Feature completion

Everything that remained after Phase 4.1, implemented in small batches. Each batch was green on Windows CI before
the next one started.

## Features

| Area | What was added | Where |
|---|---|---|
| Pause / resume | `PauseTimeline` maps capture timestamps onto the file timeline: samples captured while paused are dropped and later ones shift back, so the file has no gap. Late audio captured before the pause is kept. | `Recording/Timeline`, `RecordingEngine` |
| Screenshots | `CaptureStillAsync` grabs one frame on its own capture session (works during a recording); dependency-free `PngWriter`. | `Capture`, `Core/Media/PngWriter.cs` |
| Setup screen | Mode, display, window, custom area, system audio, microphone (device + volume), frame rate, quality, cursor, click highlighting, GPU encoding, countdown, output folder, webcam options, language. Saved after every change. | `RecordingSetupViewModel`, `MainWindow.xaml` |
| Library | Finished recordings and screenshots, newest first; MP4 duration read from `moov/mvhd`; open, show in Explorer, delete; refreshes after each save. | `Infrastructure/Library`, `LibraryViewModel` |
| Hotkeys | Ctrl+Shift+R / P / S via `RegisterHotKey` and a window subclass (work while another app has focus). | `App/Services/GlobalHotkeys.cs` |
| Countdown | 0 / 3 / 5 / 10 s before a recording starts; cancellable. | `MainViewModel` |
| Audio levels | Peak meters for microphone and system audio. | `WasapiAudioCaptureService`, setup panel |
| Arabic | All strings in English and Arabic; the layout mirrors right-to-left. | `Presentation/Localization` |
| Webcam overlay | Windows.Media.Capture camera, latest BGRA frame drawn per encoded frame: corner, circle or rounded rectangle, size, border. A missing or busy camera disables the overlay instead of failing the recording. | `Capture/Webcam`, `OverlayCompositor`, `OverlayRenderer` |
| Click highlighting | Low-level mouse hook; fading gold (left) / red (right) rings at the click position in the frame. | `App/Services/LowLevelMouseHook.cs`, `OverlayCompositor` |

## Technical changes

- **SharpDX 4.2 → Vortice.Windows 3.8.3** for Direct3D 11, DXGI and Media Foundation.
- **Windowed-sinc resampler** (Blackman, 32 taps, anti-aliasing cut-off) replaces linear interpolation; sine
  fidelity is tested below 1 % error for 44.1, 96 and 16 kHz input.
- **Experimental zero-copy GPU encoding:** frames go to Media Foundation as DXGI surfaces through a DXGI device
  manager on the capture device (now created with video support and multithread protection). Only used when no
  overlay is drawn; falls back to the CPU path when it cannot be set up. Off by default.
- CI also runs on `ccr-*` branches; AI Studio tool artifacts were removed from the repository.

## What still needs a manual check on Windows

The automated tests cover logic (timelines, geometry, DSP, drawing, view models, library). Devices and drivers can
only be checked by running the app:

1. Full screen, 10 s, system audio + microphone: plays back, native resolution, audio in sync.
2. Pause for a few seconds, resume, stop: no gap, duration excludes the pause.
3. Window capture, resize, then close the window: the recording stops and stays valid.
4. Custom area at 150 % DPI: only the selected area is recorded.
5. Webcam overlay in each corner and shape; click highlighting on a second monitor.
6. Screenshot during a recording; library shows both; hotkeys while another app has focus.
7. Arabic UI; GPU encoding on and off (compare CPU usage).
