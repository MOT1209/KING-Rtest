using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace KINGRecorder.App.Services;

/// <summary>
/// System-wide hotkeys (they work while another application has focus), delivered as WM_HOTKEY to the main
/// window through a window subclass, so the actions run on the UI thread.
/// </summary>
public sealed class GlobalHotkeys : IDisposable
{
    private const uint ModNoRepeat = 0x4000;
    private const uint WmHotkey = 0x0312;
    private const nuint SubclassId = 0x4B494E47; // "KING"

    private readonly IntPtr _hwnd;
    private readonly ILogger _logger;
    private readonly Dictionary<int, Action> _actions = new();
    private readonly SubclassProc _subclassProc;
    private bool _disposed;
    private int _nextId = 1;

    public GlobalHotkeys(IntPtr hwnd, ILogger logger)
    {
        _hwnd = hwnd;
        _logger = logger;

        // The delegate must stay referenced for as long as the subclass is installed.
        _subclassProc = OnWindowMessage;
        if (!SetWindowSubclass(_hwnd, _subclassProc, SubclassId, 0))
        {
            _logger.LogWarning("Installing the hotkey window subclass failed; global hotkeys are unavailable.");
        }
    }

    /// <summary>Registers <paramref name="gesture"/>. Returns false when another application owns the combination.</summary>
    public bool Register(KINGRecorder.Core.Input.HotkeyGesture gesture, Action action)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var id = _nextId++;
        if (!RegisterHotKey(_hwnd, id, (uint)gesture.Modifiers | ModNoRepeat, gesture.VirtualKey))
        {
            _logger.LogWarning("{Gesture} is already used by another application; the hotkey was not registered.", gesture);
            return false;
        }

        _actions[id] = action;
        return true;
    }

    /// <summary>Releases every registered hotkey (before registering a changed set).</summary>
    public void UnregisterAll()
    {
        foreach (var id in _actions.Keys)
        {
            UnregisterHotKey(_hwnd, id);
        }

        _actions.Clear();
    }

    private IntPtr OnWindowMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, nuint id, nuint refData)
    {
        if (message == WmHotkey && _actions.TryGetValue(wParam.ToInt32(), out var action))
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "A hotkey action failed.");
            }

            return IntPtr.Zero;
        }

        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var id in _actions.Keys)
        {
            UnregisterHotKey(_hwnd, id);
        }

        _actions.Clear();
        RemoveWindowSubclass(_hwnd, _subclassProc, SubclassId);
    }

    private delegate IntPtr SubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, nuint id, nuint refData);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, nuint uIdSubclass, nuint dwRefData);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, nuint uIdSubclass);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);
}
