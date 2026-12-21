using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using KINGRecorder.Core.Enums;
using KINGRecorder.Core.Interfaces;
using KINGRecorder.Core.Models;

namespace KINGRecorder.Recording.Tests.Fakes;

/// <summary>
/// Deterministic test doubles for the pipeline boundaries. They are only used to verify engine
/// lifecycle behaviour; they do not claim that real capture or encoding exists.
/// </summary>
internal sealed class FakeScreenCaptureService : IScreenCaptureService
{
    public event EventHandler<FrameArrivedEventArgs>? FrameArrived
    {
        add { }
        remove { }
    }

    public event EventHandler? CaptureSourceClosed;

    public bool IsCapturing { get; private set; }

    public bool IsDisposed { get; private set; }

    public int StartCount { get; private set; }

    public int StopCount { get; private set; }

    public Exception? StartFailure { get; set; }

    /// <summary>The frame size reported to the engine; the encoder must be opened with it.</summary>
    public Size CaptureSize { get; set; } = new(2560, 1440);

    public Size ResolveCaptureSize(RecordingOptions options) => CaptureSize;

    public int StillCount { get; private set; }

    public TaskCompletionSource StillCaptureEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource? StillCaptureGate { get; set; }

    public bool IgnoreStillCaptureCancellation { get; set; }

    public async Task<KINGRecorder.Core.Media.CapturedImage> CaptureStillAsync(RecordingOptions options, CancellationToken ct = default)
    {
        StillCount++;
        StillCaptureEntered.TrySetResult();

        if (StillCaptureGate is not null)
        {
            if (IgnoreStillCaptureCancellation)
            {
                await StillCaptureGate.Task.ConfigureAwait(false);
            }
            else
            {
                await StillCaptureGate.Task.WaitAsync(ct).ConfigureAwait(false);
            }
        }

        return new KINGRecorder.Core.Media.CapturedImage(2, 2, new byte[16]);
    }

    /// <summary>Simulates the captured window being closed by the user.</summary>
    public void RaiseCaptureSourceClosed() => CaptureSourceClosed?.Invoke(this, EventArgs.Empty);

    public int StopFailureCount { get; set; }

    public Task<IReadOnlyList<DisplayInfo>> GetDisplaysAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<DisplayInfo>>(Array.Empty<DisplayInfo>());

    public Task<IReadOnlyList<WindowInfo>> GetOpenWindowsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<WindowInfo>>(Array.Empty<WindowInfo>());

    public Task StartCaptureAsync(RecordingOptions options, CancellationToken ct = default)
    {
        StartCount++;

        if (StartFailure is not null)
        {
            throw StartFailure;
        }

        IsCapturing = true;
        return Task.CompletedTask;
    }

    public Task StopCaptureAsync(CancellationToken ct = default)
    {
        StopCount++;
        IsCapturing = false;

        if (StopFailureCount > 0)
        {
            StopFailureCount--;
            throw new InvalidOperationException("Simulated screen capture stop failure.");
        }

        return Task.CompletedTask;
    }

    public void Dispose() => IsDisposed = true;
}

internal sealed class FakeAudioCaptureService : IAudioCaptureService
{
    public event EventHandler<AudioDataEventArgs>? AudioDataAvailable
    {
        add { }
        remove { }
    }

    public event EventHandler<AudioLevelsEventArgs>? LevelsUpdated
    {
        add { }
        remove { }
    }

    public bool IsCapturing { get; private set; }

    public bool IsDisposed { get; private set; }

    public int StartCount { get; private set; }

    public int StopCount { get; private set; }

    /// <summary>When set, the audio stop fails so a session teardown can be proven to clean up safely.</summary>
    public Exception? StopFailure { get; set; }

    public Task<IReadOnlyList<AudioDeviceInfo>> GetMicrophonesAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<AudioDeviceInfo>>(Array.Empty<AudioDeviceInfo>());

    public Task StartAsync(bool captureMic, string? micId, float micVol, bool captureSystem, float sysVol, CancellationToken ct = default)
    {
        StartCount++;
        IsCapturing = true;
        return Task.CompletedTask;
    }

    public void UpdateVolumes(float micVol, float sysVol)
    {
    }

    public Task StopAsync(CancellationToken ct = default)
    {
        StopCount++;
        IsCapturing = false;

        if (StopFailure is not null)
        {
            throw StopFailure;
        }

        return Task.CompletedTask;
    }

    public void Dispose() => IsDisposed = true;
}

internal sealed class FakeEncoderService : IEncoderService
{
    public string? OutputPath { get; private set; }

    public int InitializeCount { get; private set; }

    public int FinalizeCount { get; private set; }

    public bool IsDisposed { get; private set; }

    /// <summary>When set, <see cref="InitializeAsync"/> throws this exception.</summary>
    public Exception? InitializeFailure { get; set; }

    /// <summary>When true, initialization creates the output file so a session can be finalized.</summary>
    public bool WriteOutputFile { get; set; }

    /// <summary>
    /// When set, the output file is written first and this exception is thrown afterwards, so a test can
    /// prove that a failed initialization removes the partially written file.
    /// </summary>
    public Exception? FailAfterWritingOutput { get; set; }

    /// <summary>Optional gate used to force deterministic interleaving in concurrency tests.</summary>
    public TaskCompletionSource? InitializeGate { get; set; }

    /// <summary>When true, the fake remains inside initialization until its gate opens, even after cancellation.</summary>
    public bool IgnoreInitializeCancellation { get; set; }

    /// <summary>Signalled when the encoder enters its initialization phase, for deterministic sequencing.</summary>
    public TaskCompletionSource InitializationEntered { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>True once the engine observed cancellation while the encoder was initializing.</summary>
    public bool CancellationObserved { get; private set; }

    /// <summary>When set, the encoder finalization fails, so a session that reached the finalize stage has an incomplete output.</summary>
    public Exception? FinalizeFailure { get; set; }

    public int Width { get; private set; }

    public int Height { get; private set; }

    public bool IncludeAudio { get; private set; }

    public EncoderSettings? Settings { get; private set; }

    public async Task InitializeAsync(EncoderSettings settings, CancellationToken ct = default)
    {
        InitializeCount++;
        Settings = settings;
        var outputPath = settings.OutputPath;
        OutputPath = outputPath;
        Width = settings.Width;
        Height = settings.Height;
        IncludeAudio = settings.IncludeAudio;

        InitializationEntered.TrySetResult();

        if (InitializeGate is not null)
        {
            try
            {
                if (IgnoreInitializeCancellation)
                {
                    await InitializeGate.Task.ConfigureAwait(false);
                }
                else
                {
                    await InitializeGate.Task.WaitAsync(ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                CancellationObserved = true;
                throw;
            }
        }

        if (InitializeFailure is not null)
        {
            throw InitializeFailure;
        }

        if (WriteOutputFile)
        {
            await File.WriteAllTextAsync(outputPath, "deterministic fake recording payload", ct).ConfigureAwait(false);
        }

        if (FailAfterWritingOutput is not null)
        {
            throw FailAfterWritingOutput;
        }
    }

    public void WriteVideoSample(IntPtr texturePointer, Rectangle sourceRegion, TimeSpan timestamp)
    {
    }

    public void WriteAudioSample(byte[] audioBuffer, int length, TimeSpan timestamp)
    {
    }

    public int PauseCount { get; private set; }

    public int ResumeCount { get; private set; }

    public void Pause() => PauseCount++;

    public void Resume() => ResumeCount++;

    public Task FinalizeAsync(CancellationToken ct = default)
    {
        FinalizeCount++;
        if (FinalizeFailure is not null)
        {
            throw FinalizeFailure;
        }

        return Task.CompletedTask;
    }

    public void Dispose() => IsDisposed = true;
}

internal sealed class FakeVideoCompositor : IVideoCompositor
{
    public bool IsDisposed { get; private set; }

    public bool IsActive { get; private set; }

    public int StartCount { get; private set; }

    public int StopCount { get; private set; }

    public WebcamOverlaySettings? Settings { get; private set; }

    public Task StartAsync(RecordingOptions options, int frameWidth, int frameHeight, CancellationToken ct = default)
    {
        StartCount++;
        Settings = options.WebcamSettings;
        IsActive = options.WebcamSettings.IsEnabled;
        return Task.CompletedTask;
    }

    public void ComposeInto(Span<byte> bgraFrame, int width, int height, int stride)
    {
    }

    public Task StopAsync(CancellationToken ct = default)
    {
        StopCount++;
        IsActive = false;
        return Task.CompletedTask;
    }

    public void Dispose() => IsDisposed = true;
}

internal static class TestRecordingOptions
{
    public static RecordingOptions Create(string outputDirectory) => new(
        Mode: CaptureMode.FullScreen,
        TargetDisplay: null,
        TargetWindow: null,
        CustomRegion: null,
        WebcamSettings: new WebcamOverlaySettings(false, WebcamShape.Circle, CornerPlacement.BottomRight, null, 20, 2, "#D4AF37"),
        CaptureMicrophone: false,
        MicrophoneDeviceId: null,
        MicrophoneVolume: 0.8f,
        CaptureSystemAudio: false,
        SystemAudioVolume: 0.8f,
        FrameRate: VideoFrameRate.Fps60,
        Quality: VideoQuality.High,
        OutputDirectory: outputDirectory);
}

internal sealed class FakeWebcamService : IWebcamService
{
    public bool IsPreviewing { get; private set; }

    public Exception? StartFailure { get; set; }

    public int StartCount { get; private set; }

    public int StopCount { get; private set; }

    public KINGRecorder.Core.Media.CapturedImage? LatestFrame { get; set; }

    public Task<IReadOnlyList<CameraInfo>> GetAvailableCamerasAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<CameraInfo>>(new[] { new CameraInfo("cam-1", "Fake camera") });

    public Task StartCameraAsync(string? deviceId = null, CancellationToken ct = default)
    {
        StartCount++;
        if (StartFailure is not null)
        {
            throw StartFailure;
        }

        IsPreviewing = true;
        return Task.CompletedTask;
    }

    public Task StopCameraAsync(CancellationToken ct = default)
    {
        StopCount++;
        IsPreviewing = false;
        return Task.CompletedTask;
    }

    public void Dispose()
    {
    }
}
