using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using KINGRecorder.Core.Enums;
using KINGRecorder.Core.Interfaces;
using KINGRecorder.Core.Media;
using KINGRecorder.Core.Models;
using KINGRecorder.Core.Timing;
using KINGRecorder.Recording;
using KINGRecorder.Recording.Tests.Fakes;
using Xunit;

namespace KINGRecorder.Recording.Tests.Pipeline;

public class OverlayCompositorTests
{
    private static readonly WebcamOverlaySettings Enabled =
        new(true, WebcamShape.RoundedRectangle, CornerPlacement.BottomRight, null, 25, 0, "#D4AF37");

    private readonly FakeWebcamService _webcam = new();
    private readonly FakeClickSource _clicks = new();

    private OverlayCompositor Create(IWindowBoundsProvider? windowBounds = null) =>
        new(_webcam, _clicks, windowBounds ?? new NoWindowBoundsProvider(), NullLogger<OverlayCompositor>.Instance);

    private static RecordingOptions Options(WebcamOverlaySettings webcam, bool highlightClicks = false) =>
        TestRecordingOptions.Create("C:\\recordings") with { WebcamSettings = webcam, HighlightClicks = highlightClicks };

    [Fact]
    public async Task Disabled_DoesNotOpenTheCamera()
    {
        using var compositor = Create();

        await compositor.StartAsync(Options(Enabled with { IsEnabled = false }), 1920, 1080);

        Assert.False(compositor.IsActive);
        Assert.Equal(0, _webcam.StartCount);
    }

    [Fact]
    public async Task CameraFailure_DisablesTheOverlayInsteadOfThrowing()
    {
        _webcam.StartFailure = new InvalidOperationException("Camera busy.");
        using var compositor = Create();

        await compositor.StartAsync(Options(Enabled), 1920, 1080);

        Assert.False(compositor.IsActive);
    }

    [Fact]
    public async Task ActiveOverlay_DrawsTheLatestCameraFrameInTheChosenCorner()
    {
        using var compositor = Create();
        await compositor.StartAsync(Options(Enabled), 100, 100);
        _webcam.LatestFrame = new CapturedImage(1, 1, new byte[] { 50, 60, 70, 255 });

        var frame = new byte[100 * 100 * 4];
        compositor.ComposeInto(frame, 100, 100, 400);

        // 25 % of 100 px, square camera, 2 px margin: the overlay covers (73..97, 73..97).
        Assert.Equal(50, frame[((85 * 100) + 85) * 4]);
        Assert.Equal(0, frame[((10 * 100) + 10) * 4]);
    }

    [Fact]
    public async Task Stop_ClosesTheCameraAndStopsDrawing()
    {
        using var compositor = Create();
        await compositor.StartAsync(Options(Enabled), 100, 100);

        await compositor.StopAsync();
        _webcam.LatestFrame = new CapturedImage(1, 1, new byte[] { 50, 60, 70, 255 });
        var frame = new byte[100 * 100 * 4];
        compositor.ComposeInto(frame, 100, 100, 400);

        Assert.Equal(1, _webcam.StopCount);
        Assert.All(frame, b => Assert.Equal((byte)0, b));
    }

    [Fact]
    public async Task ClickCapture_IsEnabledOnlyForHighlightedRecordingSessions()
    {
        using var compositor = Create();

        await compositor.StartAsync(Options(Enabled with { IsEnabled = false }), 200, 200);
        Assert.False(_clicks.CaptureEnabled);

        await compositor.StartAsync(Options(Enabled with { IsEnabled = false }, highlightClicks: true), 200, 200);
        Assert.True(_clicks.CaptureEnabled);

        await compositor.StopAsync();
        Assert.False(_clicks.CaptureEnabled);
    }

    [Fact]
    public async Task RecentClick_IsDrawnAsARingAtItsFramePosition()
    {
        using var compositor = Create();
        await compositor.StartAsync(Options(Enabled with { IsEnabled = false }, highlightClicks: true), 200, 200);
        Assert.True(compositor.IsHighlightingClicks);

        var now = TimeSpan.FromSeconds(10);
        _clicks.Clicks.Add(new MouseClick(new Point(100, 100), now, IsRightButton: false));

        var frame = new byte[200 * 200 * 4];
        compositor.DrawClicks(frame, 200, 200, 800, Point.Empty, 1.0, now);

        // Age 0: ring radius 14 px around (100, 100) -> (114, 100) is on the ring, the centre is untouched.
        Assert.NotEqual(0, frame[((100 * 200) + 114) * 4]);
        Assert.Equal(0, frame[((100 * 200) + 100) * 4]);
    }

    [Fact]
    public async Task WindowClickHighlight_UsesCurrentBoundsFromTheProvider()
    {
        var boundsProvider = new FixedWindowBoundsProvider(new Rectangle(50, 60, 300, 200));
        using var compositor = Create(boundsProvider);
        var window = new WindowInfo(new IntPtr(42), "Editor", "code.exe", new Rectangle(10, 20, 300, 200), false);
        var options = Options(Enabled with { IsEnabled = false }, highlightClicks: true) with
        {
            Mode = CaptureMode.Window,
            TargetWindow = window,
        };
        await compositor.StartAsync(options, 200, 200);

        _clicks.Clicks.Add(new MouseClick(new Point(100, 100), SystemClock.Now, IsRightButton: false));
        var frame = new byte[200 * 200 * 4];
        compositor.ComposeInto(frame, 200, 200, 800);

        Assert.True(boundsProvider.CallCount > 0);
        Assert.True(HasRingPixelsNear(frame, 200, 200, new Point(50, 40)));
        Assert.False(HasRingPixelsNear(frame, 200, 200, new Point(90, 80)));
    }

    [Fact]
    public async Task OldClick_IsNotDrawn()
    {
        using var compositor = Create();
        await compositor.StartAsync(Options(Enabled with { IsEnabled = false }, highlightClicks: true), 200, 200);
        var now = TimeSpan.FromSeconds(10);
        _clicks.Clicks.Add(new MouseClick(new Point(100, 100), now - TimeSpan.FromSeconds(2), IsRightButton: false));

        var frame = new byte[200 * 200 * 4];
        compositor.DrawClicks(frame, 200, 200, 800, Point.Empty, 1.0, now);

        Assert.All(frame, b => Assert.Equal((byte)0, b));
    }

    [Fact]
    public void CaptureOrigin_FollowsTheModeDisplayAndRegion()
    {
        var display = new DisplayInfo("\\\\.\\DISPLAY2", "Display 2", 2560, 1440, 60, 1.5, false, new Rectangle(1920, 0, 2560, 1440));
        var window = new WindowInfo(new IntPtr(42), "Editor", "code.exe", new Rectangle(300, 200, 800, 600), false);
        var options = TestRecordingOptions.Create("C:\\recordings") with { TargetDisplay = display, TargetWindow = window };

        Assert.Equal(new Point(1920, 0), OverlayCompositor.ComputeCaptureOrigin(options));
        Assert.Equal(new Point(300, 200), OverlayCompositor.ComputeCaptureOrigin(options with { Mode = CaptureMode.Window }));
        Assert.Equal(
            new Point(1920 + 150, 75),
            OverlayCompositor.ComputeCaptureOrigin(options with { Mode = CaptureMode.CustomArea, CustomRegion = new CaptureRegion(100, 50, 400, 300, 1.5) }));
    }

    private static bool HasRingPixelsNear(byte[] frame, int width, int height, Point center)
    {
        for (var y = Math.Max(0, center.Y - 22); y <= Math.Min(height - 1, center.Y + 22); y++)
        {
            for (var x = Math.Max(0, center.X - 22); x <= Math.Min(width - 1, center.X + 22); x++)
            {
                var distanceSquared = ((x - center.X) * (x - center.X)) + ((y - center.Y) * (y - center.Y));
                if (distanceSquared < 12 * 12 || distanceSquared > 22 * 22)
                {
                    continue;
                }

                var offset = ((y * width) + x) * 4;
                if (frame[offset] != 0 || frame[offset + 1] != 0 || frame[offset + 2] != 0)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private sealed class FixedWindowBoundsProvider : IWindowBoundsProvider
    {
        private readonly Rectangle _bounds;

        public FixedWindowBoundsProvider(Rectangle bounds) => _bounds = bounds;

        public int CallCount { get; private set; }

        public bool TryGetVisibleWindowBounds(IntPtr windowHandle, out Rectangle bounds)
        {
            CallCount++;
            bounds = _bounds;
            return true;
        }
    }

    private sealed class FakeClickSource : IMouseClickSource
    {
        public List<MouseClick> Clicks { get; } = new();

        public bool CaptureEnabled { get; private set; }

        public IReadOnlyList<MouseClick> ClicksSince(TimeSpan since) => Clicks.Where(c => c.Time >= since).ToList();

        public void SetCaptureEnabled(bool enabled) => CaptureEnabled = enabled;
    }
}
