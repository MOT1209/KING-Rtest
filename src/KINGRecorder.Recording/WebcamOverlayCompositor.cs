using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using KINGRecorder.Core.Enums;
using KINGRecorder.Core.Interfaces;
using KINGRecorder.Core.Media;
using KINGRecorder.Core.Models;

namespace KINGRecorder.Recording;

/// <summary>
/// Draws the latest webcam frame as a picture-in-picture onto every encoded frame.
/// </summary>
/// <remarks>
/// The encoder already has each frame in system memory, so the overlay is composed on the CPU right before the
/// frame is handed to Media Foundation. The camera runs at its own rate; each video frame uses the most recent
/// camera image.
/// </remarks>
public sealed class WebcamOverlayCompositor : IVideoCompositor
{
    private readonly IWebcamService _webcam;
    private readonly ILogger<WebcamOverlayCompositor> _logger;
    private readonly object _sync = new();

    private WebcamOverlaySettings? _settings;
    private (byte B, byte G, byte R) _borderColor;
    private int _frameWidth;
    private int _frameHeight;
    private bool _cameraStarted;
    private int _composeErrors;

    public WebcamOverlayCompositor(IWebcamService webcam, ILogger<WebcamOverlayCompositor> logger)
    {
        _webcam = webcam ?? throw new ArgumentNullException(nameof(webcam));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public bool IsActive
    {
        get
        {
            lock (_sync)
            {
                return _settings is not null;
            }
        }
    }

    public async Task StartAsync(WebcamOverlaySettings settings, int frameWidth, int frameHeight, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await StopAsync(ct).ConfigureAwait(false);

        if (!settings.IsEnabled)
        {
            return;
        }

        try
        {
            await _webcam.StartCameraAsync(settings.DeviceId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // A missing or busy camera must not cost the user the screen recording.
            _logger.LogWarning(ex, "The webcam could not be started; recording without the webcam overlay.");
            return;
        }

        lock (_sync)
        {
            _cameraStarted = true;
            _settings = settings;
            _borderColor = OverlayRenderer.ParseColor(settings.BorderColor);
            _frameWidth = frameWidth;
            _frameHeight = frameHeight;
            _composeErrors = 0;
        }

        _logger.LogInformation("Webcam overlay active: {Corner}, {Shape}, {Size}%.", settings.Corner, settings.Shape, settings.SizePercent);
    }

    public void ComposeInto(Span<byte> bgraFrame, int width, int height, int stride)
    {
        WebcamOverlaySettings? settings;
        (byte B, byte G, byte R) border;
        lock (_sync)
        {
            settings = _settings;
            border = _borderColor;
        }

        if (settings is null || _webcam.LatestFrame is not { } camera)
        {
            return;
        }

        try
        {
            var aspect = camera.Height > 0 ? (double)camera.Width / camera.Height : 1.0;
            var corner = settings.Corner == CornerPlacement.Custom ? CornerPlacement.BottomRight : settings.Corner;
            var target = OverlayRenderer.ComputeTarget(width, height, settings.SizePercent, corner, settings.Shape, aspect);
            if (settings.Corner == CornerPlacement.Custom && settings.CustomPosition is Point custom)
            {
                target.Location = new Point(
                    Math.Clamp(custom.X, 0, Math.Max(0, width - target.Width)),
                    Math.Clamp(custom.Y, 0, Math.Max(0, height - target.Height)));
            }

            OverlayRenderer.Draw(bgraFrame, width, height, stride, camera, target, settings.Shape, settings.BorderWidth, border);
        }
        catch (Exception ex)
        {
            if (Interlocked.Increment(ref _composeErrors) == 1)
            {
                _logger.LogError(ex, "Drawing the webcam overlay failed; further failures are not logged.");
            }
        }
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        bool wasStarted;
        lock (_sync)
        {
            wasStarted = _cameraStarted;
            _cameraStarted = false;
            _settings = null;
        }

        if (!wasStarted)
        {
            return;
        }

        try
        {
            await _webcam.StopCameraAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Stopping the webcam failed.");
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _settings = null;
        }
    }
}
