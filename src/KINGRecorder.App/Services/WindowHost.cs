using System;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace KINGRecorder.App.Services;

/// <summary>Gives services that need an owner (pickers, overlays) access to the main window.</summary>
public sealed class WindowHost
{
    public Window? MainWindow { get; set; }

    public IntPtr MainHandle => MainWindow is null ? IntPtr.Zero : WindowNative.GetWindowHandle(MainWindow);

    public static AppWindow AppWindowOf(Window window) =>
        AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(WindowNative.GetWindowHandle(window)));
}
