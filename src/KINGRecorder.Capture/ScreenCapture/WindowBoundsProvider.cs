using System;
using System.Drawing;
using KINGRecorder.Core.Interfaces;

namespace KINGRecorder.Capture.ScreenCapture;

/// <summary>Adapts the capture layer's Win32 window-bounds helper to the Core contract.</summary>
public sealed class WindowBoundsProvider : IWindowBoundsProvider
{
    public bool TryGetVisibleWindowBounds(IntPtr windowHandle, out Rectangle bounds) =>
        Direct3D11CaptureEngine.TryGetVisibleWindowBounds(windowHandle, out bounds);
}
