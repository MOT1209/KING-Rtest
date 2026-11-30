using System;
using System.Drawing;
using System.Runtime.InteropServices;
using Vortice.Direct3D11;
using Vortice.DXGI;
using KINGRecorder.Core.Media;

namespace KINGRecorder.Capture.ScreenCapture;

/// <summary>Copies a region of a GPU texture into system memory as tightly packed BGRA.</summary>
internal static class TextureReadback
{
    public static CapturedImage Read(IntPtr texturePointer, Rectangle region)
    {
        // The pointer is borrowed from the capture frame; the wrapper takes its own reference.
        Marshal.AddRef(texturePointer);
        using var source = new ID3D11Texture2D(texturePointer);
        using var device = source.Device;
        using var context = device.ImmediateContext;

        using var staging = device.CreateTexture2D(
            format: Format.B8G8R8A8_UNorm,
            width: (uint)region.Width,
            height: (uint)region.Height,
            arraySize: 1,
            mipLevels: 1,
            initialData: null,
            bindFlags: BindFlags.None,
            miscFlags: ResourceOptionFlags.None,
            usage: ResourceUsage.Staging,
            cpuAccessFlags: CpuAccessFlags.Read);

        context.CopySubresourceRegion(
            staging,
            0,
            0,
            0,
            0,
            source,
            0,
            new Vortice.Mathematics.Box(region.X, region.Y, 0, region.Right, region.Bottom, 1));

        var stride = region.Width * 4;
        var pixels = new byte[stride * region.Height];
        var mapped = context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            for (var y = 0; y < region.Height; y++)
            {
                Marshal.Copy(mapped.DataPointer + (nint)(y * mapped.RowPitch), pixels, y * stride, stride);
            }
        }
        finally
        {
            context.Unmap(staging, 0);
        }

        return new CapturedImage(region.Width, region.Height, pixels);
    }
}
