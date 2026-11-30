using System;
using System.Linq;
using System.Drawing;
using KINGRecorder.Core.Enums;
using KINGRecorder.Core.Media;
using Xunit;

namespace KINGRecorder.Core.Tests.Media;

public class OverlayRendererTests
{
    [Fact]
    public void ComputeTarget_BottomRight_RespectsSizeAspectAndMargin()
    {
        var target = OverlayRenderer.ComputeTarget(1920, 1080, 25, CornerPlacement.BottomRight, WebcamShape.RoundedRectangle, 16.0 / 9.0);

        Assert.Equal(480, target.Width);
        Assert.Equal(270, target.Height);
        Assert.Equal(1920 - 480 - 27, target.X);
        Assert.Equal(1080 - 270 - 27, target.Y);
    }

    [Fact]
    public void ComputeTarget_CircleIsSquare_TopLeft()
    {
        var target = OverlayRenderer.ComputeTarget(1000, 800, 20, CornerPlacement.TopLeft, WebcamShape.Circle, 16.0 / 9.0);

        Assert.Equal(new Rectangle(20, 20, 200, 200), target);
    }

    [Theory]
    [InlineData("#D4AF37", 0x37, 0xAF, 0xD4)]
    [InlineData("#FF0000", 0x00, 0x00, 0xFF)]
    [InlineData("nonsense", 0x37, 0xAF, 0xD4)]
    public void ParseColor_ReturnsBgr(string hex, byte b, byte g, byte r)
    {
        Assert.Equal((b, g, r), OverlayRenderer.ParseColor(hex));
    }

    [Fact]
    public void Draw_Circle_PaintsCentreAndBorderButKeepsCorners()
    {
        const int size = 40;
        var frame = new byte[size * size * 4];
        var camera = Solid(4, 4, b: 10, g: 20, r: 30);

        OverlayRenderer.Draw(frame, size, size, size * 4, camera, new Rectangle(0, 0, size, size), WebcamShape.Circle, 2, (1, 2, 3));

        Assert.Equal(new byte[] { 10, 20, 30 }, Pixel(frame, size, 20, 20));   // centre: camera
        Assert.Equal(new byte[] { 0, 0, 0 }, Pixel(frame, size, 0, 0));       // corner: untouched screen
        Assert.Equal(new byte[] { 1, 2, 3 }, Pixel(frame, size, 20, 0));      // top edge of the circle: border
    }

    [Fact]
    public void Draw_TargetPartlyOffFrame_IsClipped()
    {
        var frame = new byte[10 * 10 * 4];
        var camera = Solid(2, 2, 9, 9, 9);

        OverlayRenderer.Draw(frame, 10, 10, 40, camera, new Rectangle(5, 5, 20, 20), WebcamShape.RoundedRectangle, 0, (0, 0, 0));

        Assert.Equal(new byte[] { 9, 9, 9 }, Pixel(frame, 10, 9, 9));
        Assert.Equal(new byte[] { 0, 0, 0 }, Pixel(frame, 10, 4, 4));
    }

    private static CapturedImage Solid(int width, int height, byte b, byte g, byte r)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }

        return new CapturedImage(width, height, pixels);
    }

    private static byte[] Pixel(byte[] frame, int width, int x, int y) =>
        frame.AsSpan(((y * width) + x) * 4, 3).ToArray();
}

public class OverlayRingTests
{
    [Fact]
    public void DrawRing_BlendsOnlyTheRingBand()
    {
        var frame = new byte[50 * 50 * 4];

        OverlayRenderer.DrawRing(frame, 50, 50, 200, new Point(25, 25), radius: 10, thickness: 2, opacity: 1.0, color: (200, 100, 50));

        Assert.Equal(200, frame[((25 * 50) + 35) * 4]);       // on the ring (radius 10 to the right)
        Assert.Equal(0, frame[((25 * 50) + 25) * 4]);         // centre
        Assert.Equal(0, frame[((25 * 50) + 45) * 4]);         // outside
    }

    [Fact]
    public void DrawRing_HalfOpacity_BlendsWithTheFrame()
    {
        var frame = Enumerable.Repeat((byte)100, 50 * 50 * 4).ToArray();

        OverlayRenderer.DrawRing(frame, 50, 50, 200, new Point(25, 25), 10, 2, 0.5, (200, 200, 200));

        Assert.Equal(150, frame[((25 * 50) + 35) * 4]);
    }

    [Fact]
    public void DrawRing_NearTheEdge_IsClipped()
    {
        var frame = new byte[20 * 20 * 4];

        OverlayRenderer.DrawRing(frame, 20, 20, 80, new Point(0, 0), 10, 4, 1.0, (255, 255, 255));

        Assert.Equal(255, frame[((0 * 20) + 10) * 4]);
    }
}
