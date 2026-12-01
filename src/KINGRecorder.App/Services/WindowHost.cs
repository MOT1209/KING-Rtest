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

    /// <summary>The application icon file next to the executable.</summary>
    public static string IconPath => System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "KingRecorder.ico");

    /// <summary>Sets the KING icon on a window's title bar and taskbar button (ignored if the file is missing).</summary>
    public static void ApplyIcon(Window window)
    {
        if (System.IO.File.Exists(IconPath))
        {
            AppWindowOf(window).SetIcon(IconPath);
        }
    }

    public static AppWindow AppWindowOf(Window window) =>
        AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(WindowNative.GetWindowHandle(window)));
}
