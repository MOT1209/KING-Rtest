using System.Drawing;

namespace KINGRecorder.Core.Media;

/// <summary>Pure helpers for the video frame geometry the encoder accepts.</summary>
public static class VideoDimensions
{
    /// <summary>The smallest frame side the encoder is configured with.</summary>
    public const int MinimumSide = 16;

    /// <summary>
    /// H.264 with 4:2:0 chroma subsampling needs even dimensions. Rounds down to the nearest even value and never
    /// returns less than <see cref="MinimumSide"/>.
    /// </summary>
    public static int AlignToEven(int value)
    {
        var aligned = value & ~1;
        return aligned < MinimumSide ? MinimumSide : aligned;
    }

    /// <summary>Aligns both sides of a frame size with <see cref="AlignToEven"/>.</summary>
    public static Size AlignToEven(Size size) => new(AlignToEven(size.Width), AlignToEven(size.Height));

    /// <summary>
    /// Clamps <paramref name="region"/> into a surface of <paramref name="surfaceWidth"/> x <paramref name="surfaceHeight"/>
    /// pixels. Returns <see cref="Rectangle.Empty"/> when nothing of the region lies on the surface.
    /// </summary>
    public static Rectangle ClampToSurface(Rectangle region, int surfaceWidth, int surfaceHeight)
    {
        if (surfaceWidth <= 0 || surfaceHeight <= 0)
        {
            return Rectangle.Empty;
        }

        var clamped = Rectangle.Intersect(region, new Rectangle(0, 0, surfaceWidth, surfaceHeight));
        return clamped.Width <= 0 || clamped.Height <= 0 ? Rectangle.Empty : clamped;
    }
}
