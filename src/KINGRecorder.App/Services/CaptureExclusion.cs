using System;
using System.Runtime.InteropServices;

namespace KINGRecorder.App.Services;

/// <summary>Keeps a window out of screen captures (Windows 10 2004+), so the recorder never records itself.</summary>
public static class CaptureExclusion
{
    private const uint WdaNone = 0x00;
    private const uint WdaExcludeFromCapture = 0x11;

    /// <summary>Returns false when the system refused (older Windows or a window of another process).</summary>
    public static bool Apply(IntPtr hwnd, bool exclude) =>
        hwnd != IntPtr.Zero && SetWindowDisplayAffinity(hwnd, exclude ? WdaExcludeFromCapture : WdaNone);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);
}
