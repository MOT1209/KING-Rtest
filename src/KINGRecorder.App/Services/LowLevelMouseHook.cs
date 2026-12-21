using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Extensions.Logging;
using KINGRecorder.Core.Interfaces;
using KINGRecorder.Core.Models;
using KINGRecorder.Core.Timing;

namespace KINGRecorder.App.Services;

/// <summary>
/// Records mouse clicks anywhere on the desktop with a low-level mouse hook, for click highlighting. The hook is
/// installed on the UI thread (it needs that thread's message loop) and only reads button-down events.
/// </summary>
public sealed class LowLevelMouseHook : IMouseClickSource, IDisposable
{
    private const int WhMouseLl = 14;
    private const int WmLButtonDown = 0x0201;
    private const int WmRButtonDown = 0x0204;
    private const int MaxClicks = 32;

    private readonly ILogger<LowLevelMouseHook> _logger;
    private readonly object _sync = new();
    private readonly LinkedList<MouseClick> _clicks = new();
    private readonly HookProc _proc;
    private IntPtr _hook;
    private int _captureEnabled;

    public LowLevelMouseHook(ILogger<LowLevelMouseHook> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        // The delegate must stay referenced while the hook is installed.
        _proc = OnMouse;
    }

    /// <summary>Installs the hook. Call on the UI thread; calling again does nothing.</summary>
    public void Install()
    {
        if (_hook != IntPtr.Zero)
        {
            return;
        }

        _hook = SetWindowsHookEx(WhMouseLl, _proc, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
        {
            _logger.LogWarning("Installing the mouse hook failed (Win32 error {Error}); clicks will not be highlighted.", Marshal.GetLastWin32Error());
        }
    }

    public IReadOnlyList<MouseClick> ClicksSince(TimeSpan since)
    {
        lock (_sync)
        {
            var result = new List<MouseClick>();
            foreach (var click in _clicks)
            {
                if (click.Time >= since)
                {
                    result.Add(click);
                }
            }

            return result;
        }
    }

    /// <summary>Controls whether click coordinates are retained; disabling also erases buffered locations.</summary>
    public void SetCaptureEnabled(bool enabled)
    {
        lock (_sync)
        {
            Volatile.Write(ref _captureEnabled, enabled ? 1 : 0);
            if (!enabled)
            {
                _clicks.Clear();
            }
        }
    }

    private IntPtr OnMouse(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0 && Volatile.Read(ref _captureEnabled) != 0)
        {
            var kind = message.ToInt32();
            if (kind is WmLButtonDown or WmRButtonDown)
            {
                var info = Marshal.PtrToStructure<MsLlHookStruct>(data);
                lock (_sync)
                {
                    // Re-check after taking the lock so disabling collection cannot leave a late click buffered.
                    if (Volatile.Read(ref _captureEnabled) != 0)
                    {
                        _clicks.AddLast(new MouseClick(new Point(info.X, info.Y), SystemClock.Now, kind == WmRButtonDown));
                        while (_clicks.Count > MaxClicks)
                        {
                            _clicks.RemoveFirst();
                        }
                    }
                }
            }
        }

        return CallNextHookEx(_hook, code, message, data);
    }

    public void Dispose()
    {
        SetCaptureEnabled(false);
        if (_hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MsLlHookStruct
    {
        public int X;
        public int Y;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);
}
