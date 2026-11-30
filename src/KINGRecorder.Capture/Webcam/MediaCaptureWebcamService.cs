using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;
using KINGRecorder.Core.Exceptions;
using KINGRecorder.Core.Interfaces;
using KINGRecorder.Core.Media;
using KINGRecorder.Core.Models;

namespace KINGRecorder.Capture.Webcam;

/// <summary>
/// Webcam capture through Windows.Media.Capture: a CPU frame reader converts each camera frame to BGRA and keeps
/// the latest one for the overlay compositor.
/// </summary>
public sealed class MediaCaptureWebcamService : IWebcamService
{
    private readonly ILogger<MediaCaptureWebcamService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private MediaCapture? _mediaCapture;
    private MediaFrameReader? _reader;
    private CapturedImage? _latestFrame;
    private bool _disposed;

    public MediaCaptureWebcamService(ILogger<MediaCaptureWebcamService> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public bool IsPreviewing => _reader is not null;

    public CapturedImage? LatestFrame => Volatile.Read(ref _latestFrame);

    public async Task<IReadOnlyList<CameraInfo>> GetAvailableCamerasAsync(CancellationToken ct = default)
    {
        try
        {
            var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
            return devices
                .Where(device => device.IsEnabled)
                .Select(device => new CameraInfo(device.Id, device.Name))
                .ToList();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Enumerating cameras failed.");
            return Array.Empty<CameraInfo>();
        }
    }

    public async Task StartCameraAsync(string? deviceId = null, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(deviceId))
            {
                var cameras = await GetAvailableCamerasAsync(ct).ConfigureAwait(false);
                deviceId = cameras.FirstOrDefault()?.Id
                    ?? throw new CaptureDeviceException("No camera is connected.");
            }

            var mediaCapture = new MediaCapture();
            try
            {
                await mediaCapture.InitializeAsync(new MediaCaptureInitializationSettings
                {
                    VideoDeviceId = deviceId,
                    StreamingCaptureMode = StreamingCaptureMode.Video,
                    MemoryPreference = MediaCaptureMemoryPreference.Cpu,
                    SharingMode = MediaCaptureSharingMode.SharedReadOnly,
                });

                var source = mediaCapture.FrameSources.Values
                    .Where(candidate => candidate.Info.SourceKind == MediaFrameSourceKind.Color)
                    .OrderBy(candidate => candidate.Info.MediaStreamType == Windows.Media.Capture.MediaStreamType.VideoPreview ? 0 : 1)
                    .FirstOrDefault()
                    ?? throw new CaptureDeviceException("The camera exposes no colour video stream.");

                var reader = await mediaCapture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8);
                reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
                reader.FrameArrived += OnFrameArrived;

                var status = await reader.StartAsync();
                if (status != MediaFrameReaderStartStatus.Success)
                {
                    reader.FrameArrived -= OnFrameArrived;
                    reader.Dispose();
                    throw new CaptureDeviceException($"The camera could not start streaming ({status}).");
                }

                _mediaCapture = mediaCapture;
                _reader = reader;
                _logger.LogInformation("Webcam started: {DeviceId}.", deviceId);
            }
            catch
            {
                mediaCapture.Dispose();
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopCameraAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task StopCoreAsync()
    {
        var reader = _reader;
        _reader = null;
        if (reader is not null)
        {
            reader.FrameArrived -= OnFrameArrived;
            try
            {
                await reader.StopAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Stopping the camera frame reader failed.");
            }

            reader.Dispose();
        }

        _mediaCapture?.Dispose();
        _mediaCapture = null;
        Volatile.Write(ref _latestFrame, null);
    }

    private void OnFrameArrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        try
        {
            using var frame = sender.TryAcquireLatestFrame();
            var bitmap = frame?.VideoMediaFrame?.SoftwareBitmap;
            if (bitmap is null)
            {
                return;
            }

            using var bgra = bitmap.BitmapPixelFormat == BitmapPixelFormat.Bgra8
                ? SoftwareBitmap.Copy(bitmap)
                : SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8);

            var pixels = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
            bgra.CopyToBuffer(pixels.AsBuffer());
            Volatile.Write(ref _latestFrame, new CapturedImage(bgra.PixelWidth, bgra.PixelHeight, pixels));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Dropped a camera frame.");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            StopCoreAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Disposing the webcam failed.");
        }

        _gate.Dispose();
    }
}
