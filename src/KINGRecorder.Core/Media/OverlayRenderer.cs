using System;
using System.Drawing;
using System.Globalization;
using KINGRecorder.Core.Enums;

namespace KINGRecorder.Core.Media;

/// <summary>
/// Pure CPU drawing of the webcam picture-in-picture onto a BGRA frame: placement, aspect-fill scaling,
/// rounded-rectangle or circle mask and a border.
/// </summary>
public static class OverlayRenderer
{
    /// <summary>Distance between the overlay and the frame edge, as a fraction of the frame's shorter side.</summary>
    public const double MarginFraction = 0.025;

    /// <summary>
    /// Where the overlay goes: its width is <paramref name="sizePercent"/> of the frame width, its height follows the
    /// camera aspect ratio (a circle is square), and it sits in <paramref name="corner"/> with a margin.
    /// </summary>
    public static Rectangle ComputeTarget(int frameWidth, int frameHeight, int sizePercent, CornerPlacement corner, WebcamShape shape, double cameraAspect)
    {
        var width = (int)Math.Round(frameWidth * Math.Clamp(sizePercent, 5, 90) / 100.0);
        var aspect = shape == WebcamShape.Circle || cameraAspect <= 0 ? 1.0 : cameraAspect;
        var height = (int)Math.Round(width / aspect);
        if (height > frameHeight)
        {
            height = frameHeight;
            width = (int)Math.Round(height * aspect);
        }

        var margin = (int)Math.Round(Math.Min(frameWidth, frameHeight) * MarginFraction);
        var left = corner is CornerPlacement.TopLeft or CornerPlacement.BottomLeft;
        var top = corner is CornerPlacement.TopLeft or CornerPlacement.TopRight;
        var x = left ? margin : frameWidth - width - margin;
        var y = top ? margin : frameHeight - height - margin;
        return new Rectangle(Math.Max(0, x), Math.Max(0, y), width, height);
    }

    /// <summary>Parses "#RRGGBB" into (B, G, R); falls back to gold.</summary>
    public static (byte B, byte G, byte R) ParseColor(string? hex)
    {
        if (hex is { Length: 7 } && hex[0] == '#'
            && int.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
        {
            return ((byte)(rgb & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)((rgb >> 16) & 0xFF));
        }

        return (0x37, 0xAF, 0xD4);
    }

    /// <summary>
    /// Draws <paramref name="camera"/> into <paramref name="target"/> of the frame (aspect-fill, centre crop, nearest
    /// neighbour), masked by <paramref name="shape"/> and outlined by a border of <paramref name="borderWidth"/> pixels.
    /// </summary>
    public static void Draw(
        Span<byte> frame,
        int frameWidth,
        int frameHeight,
        int stride,
        CapturedImage camera,
        Rectangle target,
        WebcamShape shape,
        int borderWidth,
        (byte B, byte G, byte R) borderColor)
    {
        ArgumentNullException.ThrowIfNull(camera);
        var clipped = Rectangle.Intersect(target, new Rectangle(0, 0, frameWidth, frameHeight));
        if (clipped.Width <= 0 || clipped.Height <= 0 || camera.Width <= 0 || camera.Height <= 0)
        {
            return;
        }

        // Aspect-fill: scale so the camera covers the target, then centre-crop the excess.
        var scale = Math.Max((double)target.Width / camera.Width, (double)target.Height / camera.Height);
        var offsetX = ((camera.Width * scale) - target.Width) / 2;
        var offsetY = ((camera.Height * scale) - target.Height) / 2;

        var radius = shape == WebcamShape.Circle
            ? Math.Min(target.Width, target.Height) / 2.0
            : Math.Min(target.Width, target.Height) * 0.12;
        var border = Math.Max(0, borderWidth);

        for (var y = clipped.Top; y < clipped.Bottom; y++)
        {
            var localY = y - target.Y + 0.5;
            var row = frame.Slice(y * stride, frameWidth * 4);
            for (var x = clipped.Left; x < clipped.Right; x++)
            {
                var localX = x - target.X + 0.5;
                var distance = DistanceInside(localX, localY, target.Width, target.Height, radius, shape);
                if (distance < 0)
                {
                    continue; // outside the mask: keep the screen pixel
                }

                var pixel = row.Slice(x * 4, 4);
                if (distance < border)
                {
                    pixel[0] = borderColor.B;
                    pixel[1] = borderColor.G;
                    pixel[2] = borderColor.R;
                    continue;
                }

                var sourceX = Math.Clamp((int)((localX + offsetX) / scale), 0, camera.Width - 1);
                var sourceY = Math.Clamp((int)((localY + offsetY) / scale), 0, camera.Height - 1);
                var source = camera.Bgra.AsSpan((sourceY * camera.Stride) + (sourceX * 4), 3);
                pixel[0] = source[0];
                pixel[1] = source[1];
                pixel[2] = source[2];
            }
        }
    }

    /// <summary>
    /// Blends a ring centred on <paramref name="center"/> into the frame: <paramref name="radius"/> is the ring's centre
    /// line, <paramref name="thickness"/> its width and <paramref name="opacity"/> (0..1) how strongly it covers the frame.
    /// </summary>
    public static void DrawRing(
        Span<byte> frame,
        int frameWidth,
        int frameHeight,
        int stride,
        Point center,
        double radius,
        double thickness,
        double opacity,
        (byte B, byte G, byte R) color)
    {
        if (opacity <= 0 || radius <= 0 || thickness <= 0)
        {
            return;
        }

        var alpha = Math.Clamp(opacity, 0, 1);
        var outer = radius + (thickness / 2);
        var inner = Math.Max(0, radius - (thickness / 2));
        var left = Math.Max(0, (int)Math.Floor(center.X - outer));
        var right = Math.Min(frameWidth - 1, (int)Math.Ceiling(center.X + outer));
        var top = Math.Max(0, (int)Math.Floor(center.Y - outer));
        var bottom = Math.Min(frameHeight - 1, (int)Math.Ceiling(center.Y + outer));

        for (var y = top; y <= bottom; y++)
        {
            for (var x = left; x <= right; x++)
            {
                var dx = x + 0.5 - center.X;
                var dy = y + 0.5 - center.Y;
                var distance = Math.Sqrt((dx * dx) + (dy * dy));
                if (distance < inner || distance > outer)
                {
                    continue;
                }

                var pixel = frame.Slice((y * stride) + (x * 4), 3);
                pixel[0] = (byte)Math.Round((pixel[0] * (1 - alpha)) + (color.B * alpha));
                pixel[1] = (byte)Math.Round((pixel[1] * (1 - alpha)) + (color.G * alpha));
                pixel[2] = (byte)Math.Round((pixel[2] * (1 - alpha)) + (color.R * alpha));
            }
        }
    }

    /// <summary>
    /// Signed distance from the point to the edge of the shape: negative outside, positive inside (in pixels).
    /// </summary>
    internal static double DistanceInside(double x, double y, int width, int height, double radius, WebcamShape shape)
    {
        if (shape == WebcamShape.Circle)
        {
            var cx = width / 2.0;
            var cy = height / 2.0;
            var r = Math.Min(width, height) / 2.0;
            return r - Math.Sqrt(((x - cx) * (x - cx)) + ((y - cy) * (y - cy)));
        }

        // Rounded rectangle: distance to the nearest straight edge, or to the corner arc inside a corner square.
        var edge = Math.Min(Math.Min(x, width - x), Math.Min(y, height - y));
        var cornerX = x < radius ? radius - x : (x > width - radius ? x - (width - radius) : 0);
        var cornerY = y < radius ? radius - y : (y > height - radius ? y - (height - radius) : 0);
        if (cornerX > 0 && cornerY > 0)
        {
            return radius - Math.Sqrt((cornerX * cornerX) + (cornerY * cornerY));
        }

        return edge;
    }
}
