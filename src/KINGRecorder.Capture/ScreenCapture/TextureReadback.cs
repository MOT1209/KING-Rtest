using System;
using System.Drawing;
using System.Runtime.InteropServices;
using SharpDX.Direct3D11;
using KINGRecorder.Core.Media;

namespace KINGRecorder.Capture.ScreenCapture;

/// <summary>Copies a region of a GPU texture into system memory as tightly packed BGRA.</summary>
internal static class TextureReadback
{
    public static CapturedImage Read(IntPtr texturePointer, Rectangle region)
    {
        // The pointer is borrowed from the capture frame; the wrapper takes its own reference.
        Marshal.AddRef(texturePointer);
        using var source = new Texture2D(texturePointer);
        using var device = source.Device;
        var context = device.ImmediateContext;

        using var staging = new Texture2D(device, new Texture2DDescription
        {
            Width = region.Width,
            Height = region.Height,
            MipLevels = 1,
            ArraySize = 1,
            Format = SharpDX.DXGI.Format.B8G8R8A8_UNorm,
            SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CpuAccessFlags = CpuAccessFlags.Read,
            OptionFlags = ResourceOptionFlags.None,
        });

        context.CopySubresourceRegion(
            source,
            0,
            new ResourceRegion
            {
                Left = region.X,
                Top = region.Y,
                Front = 0,
                Right = region.Right,
                Bottom = region.Bottom,
                Back = 1,
            },
            staging,
            0);

        var stride = region.Width * 4;
        var pixels = new byte[stride * region.Height];
        var mapped = context.MapSubresource(staging, 0, MapMode.Read, MapFlags.None);
        try
        {
            for (var y = 0; y < region.Height; y++)
            {
                Marshal.Copy(mapped.DataPointer + (y * mapped.RowPitch), pixels, y * stride, stride);
            }
        }
        finally
        {
            context.UnmapSubresource(staging, 0);
        }

        return new CapturedImage(region.Width, region.Height, pixels);
    }
}
