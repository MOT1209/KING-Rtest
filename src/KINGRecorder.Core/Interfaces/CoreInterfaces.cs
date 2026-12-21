using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using KINGRecorder.Core.Enums;
using KINGRecorder.Core.Models;

namespace KINGRecorder.Core.Interfaces;

public interface IScreenCaptureService : IDisposable
{
    /// <summary>
    /// Raised for every captured frame, on a capture thread. The texture in the event arguments is only valid
    /// while the handler runs; a consumer that needs it later must copy it.
    /// </summary>
    event EventHandler<FrameArrivedEventArgs>? FrameArrived;

    /// <summary>
    /// Raised when the captured source disappears (the window was closed, the display was disconnected). No
    /// further frames arrive afterwards; the recording should be stopped.
    /// </summary>
    event EventHandler? CaptureSourceClosed;

    bool IsCapturing { get; }

    /// <summary>
    /// Returns the size in physical pixels (even-aligned) of the frames that <see cref="StartCaptureAsync"/> would
    /// deliver for <paramref name="options"/>, without starting a capture. The encoder is configured with it.
    /// </summary>
    Size ResolveCaptureSize(RecordingOptions options);

    Task<IReadOnlyList<DisplayInfo>> GetDisplaysAsync(CancellationToken ct = default);
    Task<IReadOnlyList<WindowInfo>> GetOpenWindowsAsync(CancellationToken ct = default);
    Task StartCaptureAsync(RecordingOptions options, CancellationToken ct = default);
    Task StopCaptureAsync(CancellationToken ct = default);

    /// <summary>
    /// Captures one still frame of the display, window or region described by <paramref name="options"/>,
    /// independently of (and concurrently with) a running recording.
    /// </summary>
    Task<Media.CapturedImage> CaptureStillAsync(RecordingOptions options, CancellationToken ct = default);
}

public interface IWebcamService : IDisposable
{
    bool IsPreviewing { get; }

    Task<IReadOnlyList<CameraInfo>> GetAvailableCamerasAsync(CancellationToken ct = default);

    /// <summary>Opens the camera (the first one when <paramref name="deviceId"/> is null) and starts delivering frames.</summary>
    Task StartCameraAsync(string? deviceId = null, CancellationToken ct = default);

    Task StopCameraAsync(CancellationToken ct = default);

    /// <summary>The most recent camera frame (BGRA), or null before the first frame. The instance is never mutated.</summary>
    Media.CapturedImage? LatestFrame { get; }
}

public interface IAudioCaptureService : IDisposable
{
    event EventHandler<AudioDataEventArgs>? AudioDataAvailable;

    /// <summary>Peak levels (0..1) of each source after gain, raised about 20 times per second while capturing.</summary>
    event EventHandler<AudioLevelsEventArgs>? LevelsUpdated;

    bool IsCapturing { get; }
    Task<IReadOnlyList<AudioDeviceInfo>> GetMicrophonesAsync(CancellationToken ct = default);
    Task StartAsync(bool captureMic, string? micId, float micVol, bool captureSystem, float sysVol, CancellationToken ct = default);
    void UpdateVolumes(float micVol, float sysVol);
    Task StopAsync(CancellationToken ct = default);
}

/// <summary>
/// Draws overlays (the webcam picture-in-picture) onto each encoded frame.
/// </summary>
public interface IVideoCompositor : IDisposable
{
    /// <summary>True while an overlay is active for the current recording.</summary>
    bool IsActive { get; }

    /// <summary>
    /// Prepares the overlays (webcam, click highlights) of <paramref name="options"/> for a recording of
    /// <paramref name="frameWidth"/> x <paramref name="frameHeight"/>. A camera that cannot be opened disables the
    /// webcam overlay (logged) instead of failing the recording.
    /// </summary>
    Task StartAsync(RecordingOptions options, int frameWidth, int frameHeight, CancellationToken ct = default);

    /// <summary>Draws the overlays into a BGRA frame in place. Called by the encoder for every frame.</summary>
    void ComposeInto(Span<byte> bgraFrame, int width, int height, int stride);

    Task StopAsync(CancellationToken ct = default);
}

/// <summary>Recent mouse clicks anywhere on the desktop, for click highlighting.</summary>
public interface IMouseClickSource
{
    /// <summary>Clicks that happened at or after <paramref name="since"/> (<see cref="KINGRecorder.Core.Timing.SystemClock"/> time).</summary>
    IReadOnlyList<MouseClick> ClicksSince(TimeSpan since);

    /// <summary>Enables click-location collection only while a recording with click highlighting is active.</summary>
    void SetCaptureEnabled(bool enabled);
}

/// <summary>Resolves the current physical-pixel bounds of a captured top-level window.</summary>
public interface IWindowBoundsProvider
{
    bool TryGetVisibleWindowBounds(IntPtr windowHandle, out Rectangle bounds);
}

/// <summary>Edits finished recordings: trimming and GIF export.</summary>
public interface IMediaEditor
{
    /// <summary>
    /// Copies <paramref name="start"/>..<paramref name="end"/> of an MP4 into a new file without re-encoding. The cut
    /// starts at the key frame at or before <paramref name="start"/>. Returns the new file's path.
    /// </summary>
    Task<string> TrimAsync(string sourcePath, TimeSpan start, TimeSpan end, CancellationToken ct = default);

    /// <summary>Renders <paramref name="start"/>..<paramref name="end"/> of an MP4 as an animated GIF. Returns its path.</summary>
    Task<string> ExportGifAsync(string sourcePath, TimeSpan start, TimeSpan end, GifExportSettings settings, CancellationToken ct = default);
}

/// <summary>GIF export options.</summary>
/// <param name="MaxWidth">Frames wider than this are scaled down (aspect kept).</param>
/// <param name="FramesPerSecond">GIF frame rate.</param>
/// <param name="MaxDurationSeconds">Longest clip that is exported; longer ranges are cut.</param>
public sealed record GifExportSettings(int MaxWidth = 640, int FramesPerSecond = 10, double MaxDurationSeconds = 30);

public interface IEncoderService : IDisposable
{
    /// <summary>
    /// Opens the output file described by <paramref name="settings"/>: H.264 video, plus an AAC track fed by
    /// <see cref="WriteAudioSample"/> when <see cref="EncoderSettings.IncludeAudio"/> is set.
    /// </summary>
    Task InitializeAsync(EncoderSettings settings, CancellationToken ct = default);

    /// <summary>
    /// Encodes one frame. <paramref name="texturePointer"/> is an <c>ID3D11Texture2D*</c> in BGRA format that is only
    /// valid for the duration of the call; <paramref name="sourceRegion"/> is the part of it that holds the picture.
    /// <paramref name="timestamp"/> uses the <see cref="KINGRecorder.Core.Timing.SystemClock"/> time base.
    /// </summary>
    void WriteVideoSample(IntPtr texturePointer, Rectangle sourceRegion, TimeSpan timestamp);

    /// <summary>
    /// Encodes interleaved 16-bit PCM, 48 kHz, stereo audio (<see cref="AudioDataEventArgs"/>). The timestamp uses
    /// the <see cref="KINGRecorder.Core.Timing.SystemClock"/> time base.
    /// </summary>
    void WriteAudioSample(byte[] audioBuffer, int length, TimeSpan timestamp);

    /// <summary>
    /// Pauses the output timeline: samples captured from now until <see cref="Resume"/> are dropped and the file
    /// continues without a gap after resuming.
    /// </summary>
    void Pause();

    /// <summary>Resumes the output timeline after <see cref="Pause"/>.</summary>
    void Resume();

    Task FinalizeAsync(CancellationToken ct = default);
}

/// <summary>What the encoder produces.</summary>
/// <param name="OutputPath">The MP4 file to write.</param>
/// <param name="Width">Even frame width in pixels.</param>
/// <param name="Height">Even frame height in pixels.</param>
/// <param name="Fps">Target frame rate.</param>
/// <param name="BitrateBps">H.264 bitrate.</param>
/// <param name="IncludeAudio">Whether an AAC audio track is written.</param>
public sealed record EncoderSettings(string OutputPath, int Width, int Height, int Fps, int BitrateBps, bool IncludeAudio)
{
    /// <summary>
    /// Experimental: hand frames to Media Foundation as GPU surfaces (no CPU read-back). Overlays are not drawn in
    /// this mode, and the encoder falls back to the CPU path if the GPU path cannot be set up.
    /// </summary>
    public bool UseGpuSurfaces { get; init; }
}

public interface IRecordingEngine : IDisposable, IAsyncDisposable
{
    RecordingState State { get; }
    TimeSpan ElapsedDuration { get; }
    event EventHandler<RecordingStateChangedEventArgs>? StateChanged;
    event EventHandler<TimeSpan>? DurationUpdated;
    Task StartRecordingAsync(RecordingOptions options, CancellationToken ct = default);
    Task PauseRecordingAsync(CancellationToken ct = default);
    Task ResumeRecordingAsync(CancellationToken ct = default);
    Task<RecordingItem> StopRecordingAsync(CancellationToken ct = default);
    Task CancelRecordingAsync(CancellationToken ct = default);
    Task<string> CaptureScreenshotAsync(RecordingOptions options, CancellationToken ct = default);

    /// <summary>
    /// Coordinated shutdown used by the application: refuses new operations, signals cancellation through the
    /// engine-owned cancellation source, waits for active capture/recording work to release its pipeline services,
    /// aborts the active session and removes its incomplete output. It has no timeout: callers must not dispose
    /// container-owned services while an operation may still be using them. Safe to call repeatedly.
    /// </summary>
    Task ShutdownAsync();
}

public class FrameArrivedEventArgs : EventArgs
{
    /// <summary>An <c>ID3D11Texture2D*</c> (BGRA) owned by the capture source, valid only during the event.</summary>
    public IntPtr TexturePointer { get; }

    /// <summary>The part of the texture holding the picture, in physical pixels (crop for custom-area capture).</summary>
    public Rectangle SourceRegion { get; }

    /// <summary>Capture time in the <see cref="KINGRecorder.Core.Timing.SystemClock"/> time base.</summary>
    public TimeSpan Timestamp { get; }

    public int Width => SourceRegion.Width;

    public int Height => SourceRegion.Height;

    public FrameArrivedEventArgs(IntPtr texturePointer, Rectangle sourceRegion, TimeSpan timestamp)
    {
        TexturePointer = texturePointer;
        SourceRegion = sourceRegion;
        Timestamp = timestamp;
    }
}

/// <summary>
/// Mixed audio ready for encoding: interleaved 16-bit PCM, 48 kHz, stereo (<see cref="SampleRate"/>,
/// <see cref="Channels"/>, <see cref="BitsPerSample"/>). The timestamp uses the <see cref="KINGRecorder.Core.Timing.SystemClock"/> time base.
/// </summary>
public class AudioDataEventArgs : EventArgs
{
    public const int SampleRate = 48000;
    public const int Channels = 2;
    public const int BitsPerSample = 16;
    public const int BlockAlign = Channels * BitsPerSample / 8;
    public const int BytesPerSecond = SampleRate * BlockAlign;

    public byte[] Buffer { get; }
    public int BytesRecorded { get; }
    public TimeSpan Timestamp { get; }

    public AudioDataEventArgs(byte[] buffer, int bytesRecorded, TimeSpan timestamp)
    {
        Buffer = buffer;
        BytesRecorded = bytesRecorded;
        Timestamp = timestamp;
    }
}

/// <summary>Peak levels (0..1) of the microphone and system audio since the previous report.</summary>
public class AudioLevelsEventArgs : EventArgs
{
    public float MicrophonePeak { get; }
    public float SystemPeak { get; }

    public AudioLevelsEventArgs(float microphonePeak, float systemPeak)
    {
        MicrophonePeak = microphonePeak;
        SystemPeak = systemPeak;
    }
}

public class RecordingStateChangedEventArgs : EventArgs
{
    public RecordingState OldState { get; }
    public RecordingState NewState { get; }
    public string? ErrorMessage { get; }

    public RecordingStateChangedEventArgs(RecordingState oldState, RecordingState newState, string? errorMessage = null)
    {
        OldState = oldState;
        NewState = newState;
        ErrorMessage = errorMessage;
    }
}
