# Phase 4.1 — First real MP4 pipeline

## Why
A full review of `main` at `71e8480` (Windows CI green) found that the capture → encode path merged in PR #4
compiled but could not produce a valid recording on a real machine. This phase fixes those defects and wires the
pipeline end to end.

## Review findings and what changed

| # | Finding (before) | Fix (this phase) |
|---|---|---|
| 1 | The capture passed the WinRT `IDirect3DSurface` pointer; the encoder wrapped it as an `ID3D11Texture2D` (undefined behaviour). | `CaptureInterop.GetTexture2D` reaches the texture through `IDirect3DDxgiInterfaceAccess`. |
| 2 | The frame was recycled (`using var frame`, pool of 2) while the sink writer could still read it. | The encoder copies the frame region (GPU) into its own staging texture and reads it back before the call returns. |
| 3 | The encoder was always opened at 1920×1080 regardless of the captured size. | `IScreenCaptureService.ResolveCaptureSize` reports the real, even-aligned size; the engine opens the encoder with it. Smaller frames are padded with black. |
| 4 | Video used QPC `SystemRelativeTime`, audio used `DateTime.UtcNow` since start; nothing rebased them. | `SystemClock` (QPC) is the one time base; the encoder rebases every sample to its start time and drops frames above the configured rate. |
| 5 | WASAPI float/44.1 kHz/multichannel buffers were declared to MF as PCM16 48 kHz stereo. | `AudioSampleConverter` + `StereoLinearResampler` convert every device format to 48 kHz stereo; the mixer emits PCM16. |
| 6 | Encoder writes raced finalisation from other threads; COM samples/buffers leaked per frame. | One lock guards every sink-writer access; every sample, buffer and texture wrapper is disposed. |
| 7 | Full-screen capture always used the first display. | The chosen display is resolved to its `HMONITOR` and captured through `IGraphicsCaptureItemInterop.CreateForMonitor`. |
| 8 | Custom-area capture recorded the whole display. | The selection is translated to pixels, clamped, and used as the frame source region. |
| 9 | Stop left event subscriptions and D3D devices alive; a closed window left the engine in `Recording`. | Stop releases everything; `CaptureSourceClosed` makes the engine stop and finalize the recording. |
| 10 | Microphone audio was mixed only when buffer sizes matched exactly (almost never); silent loopback stopped the track. | `ClockedAudioMixer` emits a continuous track on the clock (100 ms behind real time), mixing whatever each source queued and padding with silence. Opening no requested source now fails loudly. |
| 11 | `MediaFactory.Startup(1, 0)` used an invalid version and ran per session. | `MediaManager.Startup()` once per service; `Shutdown()` on dispose. |
| 12 | RGB input had no stride (upside-down video risk); AAC had no valid byte rate; an empty audio stream breaks finalisation. | Positive default stride, 16000 B/s AAC, PCM block alignment, a short silence when no audio arrived, and no audio stream when audio is off. |
| 13 | `DurationUpdated` fired only at stop. | It ticks every second while recording; the final value on stop is always the last one. |

## Tests added
- Core: `VideoDimensionsTests`, `SystemClockTests`.
- Capture: `FrameRegionTests` (content clamp, crop, DPI translation, invalid regions).
- Recording: `AudioSampleConverterTests`, `StereoLinearResamplerTests`, `ClockedAudioMixerTests`,
  `RecordingPipelineWiringTests` (capture size → encoder, audio track flag, auto-stop on source close, bitrate).

## Not yet verified
The authoring container has no .NET SDK; build and tests are verified only by Windows CI. The native path (Windows
Graphics Capture, WASAPI devices, Media Foundation) needs a manual recording on Windows:
1. Full screen, 10 s, system audio + microphone → file opens, native resolution, audio in sync.
2. Window capture, resize during recording, then close the window → recording stops and the file is valid.
3. Custom area on a 150 % DPI display → only the selected area is recorded.

## Known limitations
- Frames go through a CPU read-back; a zero-copy GPU path (DXGI device manager) is a later optimisation.
- Linear resampling; a windowed-sinc resampler can replace it without API changes.
- SharpDX 4.2 is unmaintained; migrating to Vortice.Windows is planned separately.
- Webcam overlay (Phase 2), pause/resume and screenshots remain unimplemented and throw.
