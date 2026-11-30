using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using KINGRecorder.Core.Interfaces;
using KINGRecorder.Core.Models;

namespace KINGRecorder.Recording.Stubs;

public sealed class UnavailableWebcamService : IWebcamService
{
    public bool IsPreviewing => false;

    public KINGRecorder.Core.Media.CapturedImage? LatestFrame => null;

    public Task<IReadOnlyList<CameraInfo>> GetAvailableCamerasAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<CameraInfo>>(Array.Empty<CameraInfo>());

    public Task StartCameraAsync(string? deviceId = null, CancellationToken ct = default)
    {
        throw new NotSupportedException("No webcam service is registered in this composition.");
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
