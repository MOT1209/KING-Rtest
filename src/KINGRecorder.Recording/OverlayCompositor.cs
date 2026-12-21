using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using KINGRecorder.Core.Enums;
using KINGRecorder.Core.Interfaces;
using KINGRecorder.Core.Media;
using KINGRecorder.Core.Models;
using KINGRecorder.Core.Timing;

namespace KINGRecorder.Recording;

/// <summary>
/// Draws the overlays onto every encoded frame: the webcam picture-in-picture and fading rings at mouse clicks.
/// </summary>
/// <remarks>
/// The encoder already has each frame in system memory, so overlays are composed on the CPU right before the frame
/// is handed to Media Foundation. The camera runs at its own rate; each video frame uses the most recent image.
/// </remarks>
public sealed class OverlayCompositor : IVideoCompositor
{
    /// <summary>How long a click ring stays visible.</summary>
    public static readonly TimeSpan ClickRingDuration = TimeSpan.FromMilliseconds(500);

    private static readonly (byte B, byte G, byte R) LeftClickColor = (0x37, 0xAF, 0xD4);  // gold
    private static readonly (byte B, byte G, byte R) RightClickColor = (0x44, 0x44, 0xEF); // red

    private readonly IWebcamService _webcam;
    private readonly IMouseClickSource _clicks;
    private readonly IWindowBoundsProvider _windowBounds;
    private readonly ILogger<OverlayCompositor> _logger;
    private readonly object _sync = new();

    private WebcamOverlaySettings? _webcamSettings;
    private (byte B, byte G, byte R) _borderColor;
    private bool _cameraStarted;
    private bool _highlightClicks;
    private Point _captureOrigin;
    private IntPtr _trackedWindow;
    private double _dpiScale = 1.0;
    private int _composeErrors;

    public OverlayCompositor(
        IWebcamService webcam,
        IMouseClickSource clicks,
        IWindowBoundsProvider windowBounds,
        ILogger<OverlayCompositor> logger)
    {
        _webcam = webcam ?? throw new ArgumentNullException(nameof(webcam));
        _clicks = clicks ?? throw new ArgumentNullException(nameof(clicks));
        _windowBounds = windowBounds ?? throw new ArgumentNullException(nameof(windowBounds));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>True while the webcam overlay is drawn.</summary>
    public bool IsActive
    {
        get
        {
            lock (_sync)
            {
                return _webcamSettings is not null;
            }
        }
    }

    /// <summary>True while click rings are drawn.</summary>
    public bool IsHighlightingClicks
    {
        get
        {
            lock (_sync)
            {
                return _highlightClicks;
            }
        }
    }

    public async Task StartAsync(RecordingOptions options, int frameWidth, int frameHeight, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        await StopAsync(ct).ConfigureAwait(false);

        lock (_sync)
        {
            _highlightClicks = options.HighlightClicks;
            _captureOrigin = ComputeCaptureOrigin(options);
            _trackedWindow = options.Mode == CaptureMode.Window && options.TargetWindow is not null
                ? options.TargetWindow.Handle
                : IntPtr.Zero;
            _dpiScale = options.TargetDisplay?.DpiScale is > 0 and var scale ? scale : 1.0;
            _composeErrors = 0;
        }

        _clicks.SetCaptureEnabled(options.HighlightClicks);

        var settings = options.WebcamSettings;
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
            _webcamSettings = settings;
            _borderColor = OverlayRenderer.ParseColor(settings.BorderColor);
        }

        _logger.LogInformation("Webcam overlay active: {Corner}, {Shape}, {Size}%.", settings.Corner, settings.Shape, settings.SizePercent);
    }

    /// <summary>
    /// The screen position (physical pixels) of the top-left pixel of the recorded frame, used to place clicks.
    /// </summary>
    public static Point ComputeCaptureOrigin(RecordingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        switch (options.Mode)
        {
            case CaptureMode.Window when options.TargetWindow is not null:
                return options.TargetWindow.Bounds.Location;

            case CaptureMode.CustomArea when options.CustomRegion is not null:
            {
                var display = options.TargetDisplay?.Bounds.Location ?? Point.Empty;
                var region = options.CustomRegion;
                return new Point(
                    display.X + (int)Math.Round(region.X * region.DpiScale),
                    display.Y + (int)Math.Round(region.Y * region.DpiScale));
            }

            default:
                return options.TargetDisplay?.Bounds.Location ?? Point.Empty;
        }
    }

    public void ComposeInto(Span<byte> bgraFrame, int width, int height, int stride)
    {
        WebcamOverlaySettings? settings;
        (byte B, byte G, byte R) border;
        bool highlightClicks;
        Point origin;
        double dpiScale;
        IntPtr trackedWindow;
        lock (_sync)
        {
            settings = _webcamSettings;
            border = _borderColor;
            highlightClicks = _highlightClicks;
            origin = _captureOrigin;
            dpiScale = _dpiScale;
            trackedWindow = _trackedWindow;
        }

        try
        {
            if (settings is not null && _webcam.LatestFrame is { } camera)
            {
                DrawWebcam(bgraFrame, width, height, stride, settings, camera, border);
            }

            if (highlightClicks)
            {
                // A window can move while it is recorded: place clicks relative to where it is now.
                if (trackedWindow != IntPtr.Zero
                    && _windowBounds.TryGetVisibleWindowBounds(trackedWindow, out var windowBounds))
                {
                    origin = windowBounds.Location;
                }

                DrawClicks(bgraFrame, width, height, stride, origin, dpiScale, SystemClock.Now);
            }
        }
        catch (Exception ex)
        {
            if (Interlocked.Increment(ref _composeErrors) == 1)
            {
                _logger.LogError(ex, "Drawing an overlay failed; further failures are not logged.");
            }
        }
    }

    private static void DrawWebcam(Span<byte> frame, int width, int height, int stride, WebcamOverlaySettings settings, CapturedImage camera, (byte B, byte G, byte R) border)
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

        OverlayRenderer.Draw(frame, width, height, stride, camera, target, settings.Shape, settings.BorderWidth, border);
    }

    /// <summary>Draws a ring for each recent click: it grows and fades out over <see cref="ClickRingDuration"/>.</summary>
    public void DrawClicks(Span<byte> frame, int width, int height, int stride, Point origin, double dpiScale, TimeSpan now)
    {
        foreach (var click in _clicks.ClicksSince(now - ClickRingDuration))
        {
            var age = (now - click.Time).TotalMilliseconds / ClickRingDuration.TotalMilliseconds;
            if (age < 0 || age > 1)
            {
                continue;
            }

            var center = new Point(click.ScreenPosition.X - origin.X, click.ScreenPosition.Y - origin.Y);
            var radius = (14 + (22 * age)) * dpiScale;
            var opacity = 0.85 * (1 - age);
            OverlayRenderer.DrawRing(frame, width, height, stride, center, radius, 4 * dpiScale, opacity, click.IsRightButton ? RightClickColor : LeftClickColor);
        }
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        bool wasStarted;
        lock (_sync)
        {
            wasStarted = _cameraStarted;
            _cameraStarted = false;
            _webcamSettings = null;
            _highlightClicks = false;
            _trackedWindow = IntPtr.Zero;
        }

        _clicks.SetCaptureEnabled(false);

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
            _webcamSettings = null;
            _highlightClicks = false;
        }

        _clicks.SetCaptureEnabled(false);
    }
}

/// <summary>Click source used when no desktop mouse hook is available (tests, headless compositions).</summary>
public sealed class NoMouseClickSource : IMouseClickSource
{
    public IReadOnlyList<MouseClick> ClicksSince(TimeSpan since) => Array.Empty<MouseClick>();

    public void SetCaptureEnabled(bool enabled)
    {
    }
}

/// <summary>Window-bounds fallback used by tests and hosts without the Windows capture integration.</summary>
public sealed class NoWindowBoundsProvider : IWindowBoundsProvider
{
    public bool TryGetVisibleWindowBounds(IntPtr windowHandle, out Rectangle bounds)
    {
        bounds = Rectangle.Empty;
        return false;
    }
}
