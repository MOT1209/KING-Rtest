using System.Drawing;
using KINGRecorder.Core.Media;
using Xunit;

namespace KINGRecorder.Core.Tests.Media;

public class VideoDimensionsTests
{
    [Theory]
    [InlineData(1920, 1920)]
    [InlineData(1921, 1920)]
    [InlineData(1366, 1366)]
    [InlineData(1367, 1366)]
    [InlineData(17, 16)]
    [InlineData(3, VideoDimensions.MinimumSide)]
    [InlineData(0, VideoDimensions.MinimumSide)]
    [InlineData(-5, VideoDimensions.MinimumSide)]
    public void AlignToEven_RoundsDownToEvenWithMinimum(int value, int expected)
    {
        Assert.Equal(expected, VideoDimensions.AlignToEven(value));
    }

    [Fact]
    public void AlignToEven_Size_AlignsBothSides()
    {
        Assert.Equal(new Size(1278, 717 & ~1), VideoDimensions.AlignToEven(new Size(1279, 717)));
    }

    [Fact]
    public void ClampToSurface_KeepsRegionInsideSurface()
    {
        var clamped = VideoDimensions.ClampToSurface(new Rectangle(1800, 1000, 400, 200), 1920, 1080);

        Assert.Equal(new Rectangle(1800, 1000, 120, 80), clamped);
    }

    [Fact]
    public void ClampToSurface_RegionOutsideSurface_ReturnsEmpty()
    {
        Assert.True(VideoDimensions.ClampToSurface(new Rectangle(2000, 0, 100, 100), 1920, 1080).IsEmpty);
        Assert.True(VideoDimensions.ClampToSurface(new Rectangle(0, 0, 100, 100), 0, 1080).IsEmpty);
    }
}
