using System;

namespace KINGRecorder.Core.Media;

/// <summary>Box-filter downscaling of BGRA images (each output pixel averages the source pixels it covers).</summary>
public static class ImageScaler
{
    /// <summary>The size an image of <paramref name="width"/>x<paramref name="height"/> gets when fitted into <paramref name="maxWidth"/>.</summary>
    public static (int Width, int Height) FitWidth(int width, int height, int maxWidth)
    {
        if (width <= maxWidth || maxWidth <= 0)
        {
            return (width, height);
        }

        var scaledHeight = Math.Max(1, (int)Math.Round(height * (double)maxWidth / width));
        return (maxWidth, scaledHeight);
    }

    public static CapturedImage Resize(CapturedImage source, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (width == source.Width && height == source.Height)
        {
            return source;
        }

        var result = new byte[width * height * 4];
        var scaleX = (double)source.Width / width;
        var scaleY = (double)source.Height / height;

        for (var y = 0; y < height; y++)
        {
            var y0 = (int)(y * scaleY);
            var y1 = Math.Max(y0 + 1, Math.Min(source.Height, (int)Math.Ceiling((y + 1) * scaleY)));
            for (var x = 0; x < width; x++)
            {
                var x0 = (int)(x * scaleX);
                var x1 = Math.Max(x0 + 1, Math.Min(source.Width, (int)Math.Ceiling((x + 1) * scaleX)));
                int b = 0, g = 0, r = 0, count = 0;
                for (var sy = y0; sy < y1; sy++)
                {
                    var row = sy * source.Stride;
                    for (var sx = x0; sx < x1; sx++)
                    {
                        var offset = row + (sx * 4);
                        b += source.Bgra[offset];
                        g += source.Bgra[offset + 1];
                        r += source.Bgra[offset + 2];
                        count++;
                    }
                }

                var target = ((y * width) + x) * 4;
                result[target] = (byte)(b / count);
                result[target + 1] = (byte)(g / count);
                result[target + 2] = (byte)(r / count);
                result[target + 3] = 255;
            }
        }

        return new CapturedImage(width, height, result);
    }
}
