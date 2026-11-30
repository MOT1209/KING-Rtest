# KING RECORDER — Architecture

**Status of this document:** describes what exists in the code today (Phase 6). Everything below is implemented and
covered by CI; the device paths (capture, WASAPI, camera, Media Foundation) still need a manual check on Windows.

- Target stack: C# 13 / .NET 10 (`net10.0-windows10.0.19041.0`), WinUI 3 + Windows App SDK 1.5, Direct3D 11, x64.
- Product identity: KING RECORDER 1.0.0 MVP, Premium KING palette (charcoal black `#0C0D10`, gold `#D4AF37`,
  recording red `#EF4444`).

---

## 1. Project layout and dependency direction

```text
KINGRecorder.App  (WinUI 3 shell, DispatcherQueue adapter, composition root)
   ├── KINGRecorder.Presentation    (Main/Setup/Library view models, localization, IUiDispatcher; no WinUI reference)
   ├── KINGRecorder.Core            (models, interfaces, state table, SystemClock, PNG writer, overlay drawing) — no dependencies
   ├── KINGRecorder.Capture         (Windows.Graphics.Capture, still capture, webcam via Windows.Media.Capture)
   ├── KINGRecorder.Audio           (WASAPI loopback + microphone, sinc resampler, clocked mixer)
   ├── KINGRecorder.Recording       (RecordingEngine, Media Foundation encoder, PauseTimeline, OverlayCompositor)
   └── KINGRecorder.Infrastructure  (settings, recordings library, MP4 duration reader, file logger)
```

Dependency rule: every product project may reference `Core`; `Core` references nothing. `Recording` also references
`Capture` and `Audio` but consumes only `Core` abstractions (the project references are currently unnecessary and are
kept only to avoid churn).

```mermaid
graph TD
    App[KINGRecorder.App<br/>WinUI 3 + MVVM + DI] --> Core[KINGRecorder.Core]
    App --> Capture[KINGRecorder.Capture]
    App --> Audio[KINGRecorder.Audio]
    App --> Recording[KINGRecorder.Recording]
    App --> Infra[KINGRecorder.Infrastructure]
    App --> Pres[KINGRecorder.Presentation<br/>ViewModel + IUiDispatcher]
    Pres --> Core
    Pres --> Infra
    Capture --> Core
    Audio --> Core
    Recording --> Core
    Recording -.unused.-> Capture
    Recording -.unused.-> Audio
    Infra --> Core
```

---

## 2. Composition root and service lifetimes

Registration lives next to each implementation so it can be unit tested without the WinUI host:

| Extension | Location | Registrations |
|---|---|---|
| `AddKingRecorderInfrastructure()` | `src/KINGRecorder.Infrastructure/InfrastructureServiceCollectionExtensions.cs` | `SettingsManager` → singleton |
| `AddKingRecorderCapture()` | `src/KINGRecorder.Capture/CaptureServiceCollectionExtensions.cs` | `Direct3D11CaptureEngine` singleton + `IScreenCaptureService` from the same instance; `IWebcamService` → `MediaCaptureWebcamService` |
| `AddKingRecorderAudio()` | `src/KINGRecorder.Audio/AudioServiceCollectionExtensions.cs` | `WasapiAudioCaptureService` singleton + `IAudioCaptureService` from the same instance |
| `AddKingRecorderRecording()` | `src/KINGRecorder.Recording/RecordingServiceCollectionExtensions.cs` | `IVideoCompositor` → `OverlayCompositor`, `IEncoderService` → `MediaFoundationEncoderService`, fallbacks `UnavailableWebcamService` / `NoMouseClickSource` when the host registers none, `RecordingEngine` singleton + `IRecordingEngine` |
| App (`Program.cs`) | `src/KINGRecorder.App` | file logger, `LowLevelMouseHook` as `IMouseClickSource`, `ShellFileLauncher`, `AreaSelector`, `FolderPickerService`, `WindowHost`, `IUiDispatcher` |

All registrations use `TryAdd`, so a host or a test can substitute an implementation without duplicate registration.

`Program.Main` builds the provider with `ValidateOnBuild = true` and `ValidateScopes = true`, so a misconfigured
graph fails at startup instead of at first use, and disposes the provider in a `finally` block when `Application.Start`
returns.

### Ownership and disposal rules

1. **The DI container owns every disposable service.** `RecordingEngine` collaborates with capture/audio/compositor/
   encoder but never disposes them.
2. `RecordingEngine` releases only its own state: `ShutdownAsync()` waits for an in-flight lifecycle operation,
   aborts the started pipeline stages, deletes the incomplete output, resets the stopwatch and clears its event
   handlers. `Dispose()` is the bounded synchronous fallback for callers that cannot await (5 s per gate, then it
   logs and defers). Both are idempotent and neither disposes capture/audio/compositor/encoder.
3. `Program.Main` awaits `IRecordingEngine.ShutdownAsync()` in a `finally` block **before** disposing the service
   provider, so no container-owned service is released while the engine still uses it.
4. `MainViewModel` is transient, marshals engine notifications through `IUiDispatcher`, and unsubscribes exactly
   once in `Dispose`, which `App.OnLaunched` hooks to `Window.Closed`.
5. Unavailable capabilities are registered as explicit throwing stubs, never as silent no-ops and never as fake
   producers of output.

---

## 3. Recording session state machine

The authoritative table is `src/KINGRecorder.Core/State/RecordingStateTransitions.cs`; the engine validates every
transition through it and the unit tests assert the table directly.

```mermaid
stateDiagram-v2
    [*] --> Idle
    Idle --> Initializing : Start
    Initializing --> Recording : encoder+capture+audio started
    Initializing --> Idle : cancelled
    Initializing --> Error : initialization failed
    Recording --> Paused : (reserved — not reachable today)
    Paused --> Recording : (reserved — not reachable today)
    Recording --> Stopping : Stop / Cancel
    Paused --> Stopping : Stop / Cancel
    Stopping --> Finalizing : pipeline stopped
    Stopping --> Idle : cancelled before finalize
    Finalizing --> Completed : output file produced
    Finalizing --> Error : finalize failed / no output
    Completed --> Idle : session released
    Recording --> Error : runtime failure
    Paused --> Error : runtime failure
    Stopping --> Error : stop failure
    Finalizing --> Error : finalize failure
    Error --> Idle : Cancel
    Error --> Initializing : Start (retry)
```

Guarantees implemented in Phase 0.2:

- **Validated transitions only.** Anything outside the table throws `InvalidOperationException` from
  `EnsureTransition`, so an illegal sequence cannot be represented.
- **Serialized lifecycle.** A `SemaphoreSlim` gate serializes `Start`/`Stop`/`Cancel`; concurrent `Start` calls
  cannot both begin a session, and a second `Stop` cannot double-finalize.
- **Recovery.** A failed session lands in `Error`, which has explicit exits to `Idle` (cancel) and `Initializing`
  (retry). Failures never permanently lock the engine.
- **Partial initialization cleanup.** Each pipeline stage is tracked (`_encoderStarted`, `_captureStarted`,
  `_audioStarted`); on failure or cancellation only the started stages are stopped, and only once.
- **Cancellation.** A cancelled token rethrows `OperationCanceledException` unchanged, cleans up partial state and
  returns the engine to `Idle`.
- **Error fidelity.** The original exception type, message, stack trace and inner exception are preserved (`throw;`,
  no blanket rewrapping).
- **Honest pause.** `PauseRecordingAsync` throws `NotSupportedException` while `Recording` and keeps recording,
  because no capture/encode pipeline exists to suspend. `Paused` remains defined for the future pipeline.
- **Isolated notifications (Phase 0.2.1).** The transition is committed before any subscriber runs; each subscriber
  is invoked inside its own `try`/`catch`, and failures are logged with the transition and the subscriber type. A
  subscriber can neither abort a transition, skip later subscribers, nor replace the recording exception.
- **Coordinated shutdown (Phase 0.2.1).** `ShutdownAsync` takes both gates, aborts the session, removes its
  incomplete file and refuses further operations; the state then moves to `Idle` when the table allows it, otherwise
  to `Error` with the shutdown reason.
- **No incomplete output.** Failed or cancelled initialization deletes the file the encoder had already opened.

`DurationUpdated` is raised once with the final duration on a successful stop. Periodic ticking requires the real
capture clock and arrives with Phase 1.

### UI dispatch path (Phase 0.2.1)

```text
RecordingEngine (any thread)
   └── StateChanged / DurationUpdated
          └── MainViewModel handler          (never touches bindings)
                 └── IUiDispatcher.TryEnqueue(...)        Presentation: no WinUI types
                        └── DispatcherQueueUiDispatcher   App: DispatcherQueue.TryEnqueue
                               └── queued callback: re-checks IsDisposed, then sets observable properties
```

- `Core`, `Recording` and `Presentation` contain no WinUI reference, which is what lets
  `KINGRecorder.Presentation.Tests` drive the ViewModel with a deterministic fake dispatcher and no XAML host.
- Notifications are always queued, never applied inline, so the UI observes the engine's raise order exactly.
- A rejected enqueue (`false`, dispatcher shutting down) is logged and dropped; a throwing dispatcher is caught and
  logged, so it cannot reach the engine's thread.
- `Dispose` is guarded by `Interlocked.Exchange` and every queued callback re-checks the flag, so work queued before
  shutdown cannot reach a closed window.

---

## 4. Implemented native surface (Win32 interop, verified by tests)

`Direct3D11CaptureEngine` contains real, unit-tested P/Invoke definitions:

| Struct / API | Verified property |
|---|---|
| `MONITORINFOEX` | 104 bytes; offsets `cbSize` 0, `rcMonitor` 4, `rcWork` 20, `dwFlags` 36, `szDevice` 40 |
| `DEVMODE` | 220 bytes; explicit offsets (`dmDeviceName` 0 … `dmDisplayFrequency` 184) |
| `RECT` | 16 bytes; offsets 0/4/8/12 |
| `EnumDisplayMonitors` + `GetMonitorInfo` | Monitor enumeration with cancellation |
| `EnumDisplaySettings` + `DM_DISPLAYFREQUENCY` | Real refresh rate, `0` when unknown |
| `shcore!GetDpiForMonitor` / `user32!GetDpiForSystem` | Effective DPI scale, `1.0` fallback, unit tested |
| `EnumWindows` + `DWMWA_CLOAKED` (4-byte BOOL) | Visible, titled, non-cloaked windows |
| `GetWindowThreadProcessId` | Process name, access-denied tolerated |

Phase 4–6 added (all in `CaptureInterop` or the App services): `IDirect3DDxgiInterfaceAccess` (surface → texture),
`IGraphicsCaptureItemInterop.CreateForMonitor`, `DWMWA_EXTENDED_FRAME_BOUNDS`, `RegisterHotKey`, `SetWindowSubclass`,
`SetWindowsHookEx(WH_MOUSE_LL)`, `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` and `Shell_NotifyIcon`.

`SettingsManager` persists `RecordingOptions` as JSON under `%LOCALAPPDATA%\KINGRecorder\settings.json` using a
temporary file plus `File.Replace`, validates volume ranges (including NaN/Infinity) and defaults the output
directory to `%USERPROFILE%\Videos\KING Recorder`.

---

## 5. Video pipeline

```mermaid
sequenceDiagram
    participant WGC as Windows.Graphics.Capture
    participant Enc as MediaFoundationEncoderService
    participant Ovl as OverlayCompositor
    participant Sink as IMFSinkWriter
    WGC->>Enc: FrameArrived (ID3D11Texture2D, source region, QPC time)
    Enc->>Enc: PauseTimeline maps time, frame-rate gate
    alt CPU path (default)
        Enc->>Enc: GPU copy to staging, read back to RGB32 buffer
        Enc->>Ovl: ComposeInto (webcam, click rings)
    else Zero-copy GPU path (opt-in, no overlays)
        Enc->>Enc: GPU copy to a new texture, DXGI surface buffer
    end
    Enc->>Sink: WriteSample (H.264 via hardware MFT when available)
```

The engine asks the capture source for the frame size (`ResolveCaptureSize`), opens the encoder with it, starts the
compositor, then capture and audio. A closed capture source stops and finalizes the recording.

## 6. Audio pipeline

Each WASAPI client (loopback, microphone) delivers its device format; buffers are converted to stereo float,
resampled to 48 kHz by `StereoSincResampler` and queued per source. A 20 ms timer pumps `ClockedAudioMixer`, which
emits a continuous track 100 ms behind real time (silence fills gaps, so silent loopback never stops the track),
applies the gains and converts to 16-bit PCM for the AAC encoder. Peaks are reported for the level meters.

## 7. Time base

`SystemClock` (QPC) is the only clock: frames carry `SystemRelativeTime`, audio blocks are stamped from the same
counter, and `PauseTimeline` maps both onto the file timeline relative to the encoder start, removing paused intervals.

## 8. Known architectural risks

| Risk | Impact | Mitigation |
|---|---|---|
| Device paths are not exercised by automated tests | A driver or device issue only shows on real hardware | Manual checklist in `docs/PHASE_5_REPORT.md`; daily log files for diagnosis |
| Zero-copy GPU path is untested on hardware | Possible black or failed video on some drivers | Off by default; falls back to the CPU path when it cannot be set up |
| CPU read-back costs memory bandwidth at 4K60 | Higher CPU use than the GPU path | GPU path available as opt-in once verified |
| Window capture origin is taken at start | Click rings drift if the window moves during a recording | Acceptable for the MVP; track the window position per frame later |
| The real `DispatcherQueue` adapter is only exercised by a fake | A queue-shutdown issue would not be caught automatically | The adapter has no logic beyond `TryEnqueue` |
| A failed `StopRecordingAsync` keeps its partially written file | A corrupt file can remain after a stop failure | The library hides MP4 files without a `moov` box |
