using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using KINGRecorder.Core.Enums;
using KINGRecorder.Core.Media;
using KINGRecorder.Core.Models;
using KINGRecorder.Recording;
using KINGRecorder.Recording.Tests.Fakes;
using Xunit;

namespace KINGRecorder.Recording.Tests.Pipeline;

public class WebcamOverlayCompositorTests
{
    private static readonly WebcamOverlaySettings Enabled =
        new(true, WebcamShape.RoundedRectangle, CornerPlacement.BottomRight, null, 25, 0, "#D4AF37");

    private readonly FakeWebcamService _webcam = new();

    private WebcamOverlayCompositor Create() => new(_webcam, NullLogger<WebcamOverlayCompositor>.Instance);

    [Fact]
    public async Task Disabled_DoesNotOpenTheCamera()
    {
        using var compositor = Create();

        await compositor.StartAsync(Enabled with { IsEnabled = false }, 1920, 1080);

        Assert.False(compositor.IsActive);
        Assert.Equal(0, _webcam.StartCount);
    }

    [Fact]
    public async Task CameraFailure_DisablesTheOverlayInsteadOfThrowing()
    {
        _webcam.StartFailure = new InvalidOperationException("Camera busy.");
        using var compositor = Create();

        await compositor.StartAsync(Enabled, 1920, 1080);

        Assert.False(compositor.IsActive);
    }

    [Fact]
    public async Task ActiveOverlay_DrawsTheLatestCameraFrameInTheChosenCorner()
    {
        using var compositor = Create();
        await compositor.StartAsync(Enabled, 100, 100);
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
        await compositor.StartAsync(Enabled, 100, 100);

        await compositor.StopAsync();
        _webcam.LatestFrame = new CapturedImage(1, 1, new byte[] { 50, 60, 70, 255 });
        var frame = new byte[100 * 100 * 4];
        compositor.ComposeInto(frame, 100, 100, 400);

        Assert.Equal(1, _webcam.StopCount);
        Assert.All(frame, b => Assert.Equal((byte)0, b));
    }
}
