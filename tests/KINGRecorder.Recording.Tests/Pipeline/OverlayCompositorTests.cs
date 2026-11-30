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

    private OverlayCompositor Create() => new(_webcam, _clicks, NullLogger<OverlayCompositor>.Instance);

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

    private sealed class FakeClickSource : IMouseClickSource
    {
        public List<MouseClick> Clicks { get; } = new();

        public IReadOnlyList<MouseClick> ClicksSince(TimeSpan since) => Clicks.Where(c => c.Time >= since).ToList();
    }
}
