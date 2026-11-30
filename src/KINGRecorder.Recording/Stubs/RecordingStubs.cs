using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using KINGRecorder.Core.Interfaces;
using KINGRecorder.Core.Models;

namespace KINGRecorder.Recording.Stubs;

public sealed class UnavailableVideoCompositor : IVideoCompositor
{
    public void Initialize(int outputWidth, int outputHeight)
    {
        throw new NotSupportedException("Direct3D 11 Video Compositor is scheduled for Phase 2 implementation.");
    }

    public IntPtr Composite(IntPtr screenSurface, IntPtr? webcamSurface, WebcamOverlaySettings overlaySettings)
    {
        throw new NotSupportedException("Direct3D 11 Video Compositor is scheduled for Phase 2 implementation.");
    }

    public void Dispose()
    {
    }
}

public sealed class UnavailableWebcamService : IWebcamService
{
#pragma warning disable CS0067
    public event EventHandler<WebcamFrameEventArgs>? WebcamFrameArrived;
#pragma warning restore CS0067

    public bool IsPreviewing => false;

    public Task<IReadOnlyList<CameraInfo>> GetAvailableCamerasAsync(CancellationToken ct = default)
    {
        throw new NotSupportedException("Webcam capture is scheduled for Phase 2 implementation.");
    }

    public Task StartCameraAsync(string? deviceId = null, CancellationToken ct = default)
    {
        throw new NotSupportedException("Webcam capture is scheduled for Phase 2 implementation.");
    }

    public Task StopCameraAsync(CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }

    public void Dispose()
    {
    }
}

public sealed class UnavailableEncoderService : IEncoderService
{
    public Task InitializeAsync(string outputPath, int width, int height, int fps, int bitrateBps, bool includeAudio, CancellationToken ct = default)
    {
        throw new NotSupportedException("Media Foundation H.264 Encoder is scheduled for Phase 4 implementation.");
    }

    public void WriteVideoSample(IntPtr texturePointer, Rectangle sourceRegion, TimeSpan timestamp)
    {
        throw new NotSupportedException("Media Foundation H.264 Encoder is scheduled for Phase 4 implementation.");
    }

    public void WriteAudioSample(byte[] audioBuffer, int length, TimeSpan timestamp)
    {
        throw new NotSupportedException("Media Foundation H.264 Encoder is scheduled for Phase 4 implementation.");
    }

    public void Pause()
    {
        throw new NotSupportedException("Media Foundation H.264 Encoder is scheduled for Phase 4 implementation.");
    }

    public void Resume()
    {
        throw new NotSupportedException("Media Foundation H.264 Encoder is scheduled for Phase 4 implementation.");
    }

    public Task FinalizeAsync(CancellationToken ct = default)
    {
        throw new NotSupportedException("Media Foundation H.264 Encoder is scheduled for Phase 4 implementation.");
    }

    public void Dispose()
    {
    }
}
