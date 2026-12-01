using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Foundation;
using WinRT;
using Microsoft.Extensions.Logging;
using KINGRecorder.Capture.Interop;
using KINGRecorder.Core.Enums;
using KINGRecorder.Core.Exceptions;
using KINGRecorder.Core.Interfaces;
using KINGRecorder.Core.Media;
using KINGRecorder.Core.Models;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Size = System.Drawing.Size;

namespace KINGRecorder.Capture.ScreenCapture;

public sealed class Direct3D11CaptureEngine : IScreenCaptureService, IAsyncDisposable
{
    private readonly ILogger<Direct3D11CaptureEngine> _logger;
    private readonly object _syncLock = new();
    private Direct3D11CaptureFramePool? _framePool;
    private GraphicsCaptureSession? _session;
    private ID3D11Device? _d3dDevice;
    private IDirect3DDevice? _winRtDevice;
    private bool _disposed;

    // Phase 1: real Windows.Graphics.Capture frame pool + capture session state.
    private GraphicsCaptureItem? _captureItem;
    private SizeInt32 _lastSize;
    private long _capturedFramesCount;
    private long _droppedFramesCount;
    private CaptureRegion? _captureRegion;
    private Rectangle? _cropRegion;
    private long _frameErrorCount;

    // Declared by IScreenCaptureService; raised by the Phase 1 frame pool when frames arrive.
    public event EventHandler<FrameArrivedEventArgs>? FrameArrived;

    /// <inheritdoc />
    public event EventHandler? CaptureSourceClosed;

    public bool IsCapturing { get; private set; }

    /// <summary>Total frames delivered by the frame pool since capture started.</summary>
    public long CapturedFramesCount => Interlocked.Read(ref _capturedFramesCount);

    /// <summary>Frames that could not be retrieved (null from TryGetNextFrame) since capture started.</summary>
    public long DroppedFramesCount => Interlocked.Read(ref _droppedFramesCount);

    /// <summary>
    /// Region (in logical DIP coordinates) requested for custom-area capture. Null for full-screen/window modes.
    /// The frame pool captures the whole display; frames are delivered with this region (in pixels) as their source region.
    /// </summary>
    public CaptureRegion? CaptureRegion => _captureRegion;

    public Direct3D11CaptureEngine(ILogger<Direct3D11CaptureEngine> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Translates a capture region expressed in logical (DIP) coordinates into physical
    /// pixel bounds using the region's DPI scale. Pure, side-effect-free helper used by
    /// the custom-area (selection rectangle) capture path (Phase 1 task 4).
    /// </summary>
    public static Rectangle TranslateCaptureRegionToPixels(CaptureRegion region)
    {
        ArgumentNullException.ThrowIfNull(region);
        if (region.DpiScale <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(region), region.DpiScale, "DPI scale must be positive.");
        }

        return new Rectangle(
            (int)Math.Round(region.X * region.DpiScale),
            (int)Math.Round(region.Y * region.DpiScale),
            (int)Math.Round(region.Width * region.DpiScale),
            (int)Math.Round(region.Height * region.DpiScale));
    }

    /// <summary>
    /// Calculates DPI scale factor from raw DPI value.
    /// Baseline 96 DPI is 1.0 (100% scaling).
    /// </summary>
    /// <summary>
    /// The visible bounds (DWM extended frame, physical pixels) of a window right now; false when the window is gone
    /// or the query is unavailable.
    /// </summary>
    public static bool TryGetVisibleWindowBounds(IntPtr hwnd, out Rectangle bounds)
    {
        bounds = Rectangle.Empty;
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT visible, Marshal.SizeOf<RECT>()) != 0
                || visible.Right <= visible.Left
                || visible.Bottom <= visible.Top)
            {
                return false;
            }

            bounds = new Rectangle(visible.Left, visible.Top, visible.Right - visible.Left, visible.Bottom - visible.Top);
            return true;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    public static double CalculateDpiScale(uint dpi)
    {
        if (dpi == 0)
        {
            return 1.0;
        }

        return Math.Round((double)dpi / 96.0, 4);
    }

    public Task<IReadOnlyList<DisplayInfo>> GetDisplaysAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var displays = new List<DisplayInfo>();

        try
        {
            bool success = EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData) =>
            {
                if (ct.IsCancellationRequested)
                {
                    return false; // Stop enumeration immediately on cancellation
                }

                var mi = new MONITORINFOEX();
                mi.cbSize = (uint)Marshal.SizeOf<MONITORINFOEX>();

                if (GetMonitorInfo(hMonitor, ref mi))
                {
                    int width = mi.rcMonitor.Right - mi.rcMonitor.Left;
                    int height = mi.rcMonitor.Bottom - mi.rcMonitor.Top;
                    bool isPrimary = (mi.dwFlags & MONITORINFOF_PRIMARY) != 0;

                    string deviceName = string.IsNullOrWhiteSpace(mi.szDevice)
                        ? $"\\\\.\\DISPLAY{displays.Count + 1}"
                        : mi.szDevice.Trim();

                    int refreshRate = 0; // Default to 0 (unknown/unavailable) unless verified

                    // Query DEVMODE for actual display frequency
                    var devMode = new DEVMODE();
                    devMode.dmSize = (ushort)Marshal.SizeOf<DEVMODE>();
                    if (EnumDisplaySettings(deviceName, ENUM_CURRENT_SETTINGS, ref devMode))
                    {
                        if ((devMode.dmFields & DM_DISPLAYFREQUENCY) != 0 && devMode.dmDisplayFrequency > 0)
                        {
                            refreshRate = (int)devMode.dmDisplayFrequency;
                        }
                    }
                    else
                    {
                        int err = Marshal.GetLastWin32Error();
                        _logger.LogDebug("EnumDisplaySettings returned false for device {Device} (Win32 error: {Error})", deviceName, err);
                    }

                    // Query real monitor DPI via shcore GetDpiForMonitor / user32 GetDpiForSystem
                    double dpiScale = 1.0;
                    try
                    {
                        int hresult = GetDpiForMonitor(hMonitor, MDT_EFFECTIVE_DPI, out uint dpiX, out _);
                        if (hresult == 0 && dpiX > 0)
                        {
                            dpiScale = CalculateDpiScale(dpiX);
                        }
                        else
                        {
                            _logger.LogDebug("GetDpiForMonitor returned HRESULT 0x{HResult:X8} for hMonitor {Handle}. Falling back to system DPI.", hresult, hMonitor);
                            uint systemDpi = GetDpiForSystem();
                            if (systemDpi > 0)
                            {
                                dpiScale = CalculateDpiScale(systemDpi);
                            }
                            else
                            {
                                int systemDpiErr = Marshal.GetLastWin32Error();
                                _logger.LogDebug("GetDpiForSystem returned 0 (Win32 error: {Error}). Defaulting DPI scale to 1.0.", systemDpiErr);
                                dpiScale = 1.0;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "DPI query threw an exception for hMonitor {Handle}. Defaulting DPI scale to 1.0.", hMonitor);
                        dpiScale = 1.0;
                    }

                    displays.Add(new DisplayInfo(
                        DeviceId: deviceName,
                        DisplayName: $"Display {displays.Count + 1}{(isPrimary ? " (Primary)" : "")}",
                        Width: width,
                        Height: height,
                        RefreshRateHz: refreshRate,
                        DpiScale: dpiScale,
                        IsPrimary: isPrimary,
                        Bounds: new Rectangle(mi.rcMonitor.Left, mi.rcMonitor.Top, width, height)
                    ));
                }
                else
                {
                    int err = Marshal.GetLastWin32Error();
                    _logger.LogDebug("GetMonitorInfo failed for hMonitor {Handle} with Win32 error {Error}", hMonitor, err);
                }

                return !ct.IsCancellationRequested;
            }, IntPtr.Zero);

            ct.ThrowIfCancellationRequested();

            if (!success && displays.Count == 0)
            {
                int err = Marshal.GetLastWin32Error();
                _logger.LogWarning("EnumDisplayMonitors returned false with Win32 error {Error}. Returning empty list without fake fallbacks.", err);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "EnumDisplayMonitors failed or running in non-Windows environment.");
        }

        return Task.FromResult<IReadOnlyList<DisplayInfo>>(displays);
    }

    public Task<IReadOnlyList<WindowInfo>> GetOpenWindowsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var windows = new List<WindowInfo>();

        try
        {
            EnumWindows((hWnd, lParam) =>
            {
                if (ct.IsCancellationRequested)
                {
                    return false; // Stop enumeration immediately on cancellation
                }

                if (IsWindowVisible(hWnd) && GetWindowTextLength(hWnd) > 0)
                {
                    bool isMinimized = IsIconic(hWnd);

                    // Filter cloaked UWP windows (using 4-byte BOOL marshalling)
                    int dwmResult = DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out bool isCloaked, sizeof(int));
                    if (dwmResult == 0 && isCloaked)
                    {
                        return !ct.IsCancellationRequested;
                    }

                    var sb = new StringBuilder(256);
                    int textLen = GetWindowText(hWnd, sb, sb.Capacity);
                    if (textLen <= 0)
                    {
                        return !ct.IsCancellationRequested;
                    }

                    string title = sb.ToString().Trim();
                    if (string.IsNullOrEmpty(title))
                    {
                        return !ct.IsCancellationRequested;
                    }

                    // Explicitly check GetWindowRect return value
                    if (!GetWindowRect(hWnd, out RECT rect))
                    {
                        int err = Marshal.GetLastWin32Error();
                        _logger.LogDebug("GetWindowRect failed for hWnd {Handle} with Win32 error {Error}", hWnd, err);
                        return !ct.IsCancellationRequested;
                    }

                    // GetWindowRect includes the invisible resize borders of Windows 10/11; the DWM extended frame
                    // bounds are what is visible and what Windows.Graphics.Capture records.
                    if (DwmGetWindowAttribute(hWnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT visible, Marshal.SizeOf<RECT>()) == 0
                        && visible.Right > visible.Left && visible.Bottom > visible.Top)
                    {
                        rect = visible;
                    }

                    int width = rect.Right - rect.Left;
                    int height = rect.Bottom - rect.Top;

                    if (width > 50 && height > 50)
                    {
                        GetWindowThreadProcessId(hWnd, out uint processId);
                        string processName = "Unknown Process";

                        if (processId != 0)
                        {
                            try
                            {
                                using var proc = Process.GetProcessById((int)processId);
                                processName = proc.ProcessName + ".exe";
                            }
                            catch (ArgumentException ex)
                            {
                                _logger.LogDebug(ex, "Process ID {ProcessId} for hWnd {Handle} is no longer running.", processId, hWnd);
                            }
                            catch (InvalidOperationException ex)
                            {
                                _logger.LogDebug(ex, "Process ID {ProcessId} for hWnd {Handle} has terminated.", processId, hWnd);
                            }
                            catch (Win32Exception ex)
                            {
                                _logger.LogDebug(ex, "Access denied querying process ID {ProcessId} for hWnd {Handle}.", processId, hWnd);
                            }
                            catch (Exception ex)
                            {
                                _logger.LogDebug(ex, "Unexpected error retrieving process metadata for PID {ProcessId}.", processId);
                            }
                        }

                        windows.Add(new WindowInfo(
                            Handle: hWnd,
                            Title: title,
                            ProcessName: processName,
                            Bounds: new Rectangle(rect.Left, rect.Top, width, height),
                            IsMinimized: isMinimized
                        ));
                    }
                }

                return !ct.IsCancellationRequested;
            }, IntPtr.Zero);

            ct.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "EnumWindows failed or running in non-Windows environment.");
        }

        return Task.FromResult<IReadOnlyList<WindowInfo>>(windows);
    }

    /// <inheritdoc />
    public Size ResolveCaptureSize(RecordingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var item = CreateCaptureItem(options);
        var itemSize = item.Size;
        var crop = ResolveCropRegion(options, itemSize.Width, itemSize.Height);
        var size = crop is { } region ? region.Size : new Size(itemSize.Width, itemSize.Height);
        return VideoDimensions.AlignToEven(size);
    }

    public Task StartCaptureAsync(RecordingOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ct.ThrowIfCancellationRequested();

        lock (_syncLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            _logger.LogInformation("Initializing Direct3D 11 screen capture in mode {Mode}", options.Mode);

            // A previous session that was not stopped cleanly must not leak its device or keep raising frames.
            ReleaseCaptureResources();

            Interlocked.Exchange(ref _capturedFramesCount, 0);
            Interlocked.Exchange(ref _droppedFramesCount, 0);
            Interlocked.Exchange(ref _frameErrorCount, 0);
            _captureRegion = options.Mode == CaptureMode.CustomArea ? options.CustomRegion : null;

            try
            {
                var captureItem = CreateCaptureItem(options);
                _captureItem = captureItem;
                _lastSize = captureItem.Size;
                _cropRegion = ResolveCropRegion(options, _lastSize.Width, _lastSize.Height);

                _d3dDevice = CreateD3d11Device();
                _winRtDevice = CreateWinRtDevice(_d3dDevice);

                _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                    _winRtDevice,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized,
                    2,
                    _lastSize);

                _framePool.FrameArrived += OnFrameArrived;
                captureItem.Closed += OnCaptureItemClosed;

                _session = _framePool.CreateCaptureSession(captureItem);
                _session.IsCursorCaptureEnabled = options.CaptureCursor;
                _session.StartCapture();
                IsCapturing = true;

                _logger.LogInformation(
                    "Screen capture started. Item={Width}x{Height}, Crop={Crop}",
                    _lastSize.Width,
                    _lastSize.Height,
                    _cropRegion?.ToString() ?? "(none)");
            }
            catch
            {
                ReleaseCaptureResources();
                throw;
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task<CapturedImage> CaptureStillAsync(RecordingOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ct.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);

        // A dedicated item, device and pool: a still can be taken while a recording runs.
        var item = CreateCaptureItem(options);
        var itemSize = item.Size;
        var crop = ResolveCropRegion(options, itemSize.Width, itemSize.Height);

        using var device = CreateD3d11Device();
        using var winRtDevice = CreateWinRtDevice(device);
        using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(winRtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, itemSize);

        var result = new TaskCompletionSource<CapturedImage>(TaskCreationOptions.RunContinuationsAsynchronously);
        pool.FrameArrived += (sender, _) =>
        {
            if (result.Task.IsCompleted)
            {
                return;
            }

            try
            {
                using var frame = sender.TryGetNextFrame();
                if (frame?.Surface is null)
                {
                    return;
                }

                var region = ComputeSourceRegion(frame.ContentSize.Width, frame.ContentSize.Height, itemSize.Width, itemSize.Height, crop);
                if (region.IsEmpty)
                {
                    result.TrySetException(new InvalidOperationException("The captured frame contained no visible content."));
                    return;
                }

                var texture = CaptureInterop.GetTexture2D(((IWinRTObject)frame.Surface).NativeObject.ThisPtr);
                try
                {
                    result.TrySetResult(TextureReadback.Read(texture, region));
                }
                finally
                {
                    Marshal.Release(texture);
                }
            }
            catch (Exception ex)
            {
                result.TrySetException(ex);
            }
        };

        using var session = pool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled = options.CaptureCursor;
        session.StartCapture();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var image = await result.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
            _logger.LogInformation("Captured a {Width}x{Height} still in mode {Mode}.", image.Width, image.Height, options.Mode);
            return image;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new CaptureDeviceException("No frame arrived within 5 seconds; the screenshot could not be taken.");
        }
    }

    public Task StopCaptureAsync(CancellationToken ct = default)
    {
        lock (_syncLock)
        {
            _logger.LogInformation(
                "Stopping Direct3D 11 screen capture. Captured={Captured}, Dropped={Dropped}",
                CapturedFramesCount,
                DroppedFramesCount);
            ReleaseCaptureResources();
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        lock (_syncLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ReleaseCaptureResources();
        }

        GC.SuppressFinalize(this);
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Unsubscribes from and releases every per-session WinRT and Direct3D object. Must be called under
    /// <see cref="_syncLock"/>; safe to call when nothing was started.
    /// </summary>
    private void ReleaseCaptureResources()
    {
        IsCapturing = false;

        if (_framePool is not null)
        {
            _framePool.FrameArrived -= OnFrameArrived;
        }

        if (_captureItem is not null)
        {
            _captureItem.Closed -= OnCaptureItemClosed;
        }

        DisposeQuietly(_session, "capture session");
        _session = null;

        DisposeQuietly(_framePool, "frame pool");
        _framePool = null;

        _captureItem = null;
        _cropRegion = null;

        DisposeQuietly(_winRtDevice, "WinRT Direct3D device");
        _winRtDevice = null;

        DisposeQuietly(_d3dDevice, "Direct3D 11 device");
        _d3dDevice = null;
    }

    private void DisposeQuietly(IDisposable? disposable, string name)
    {
        try
        {
            disposable?.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to release the {Resource}.", name);
        }
    }

    /// <summary>
    /// Translates the custom-area selection into physical pixels clamped to the captured surface. Returns
    /// <c>null</c> for full-screen and window capture.
    /// </summary>
    public static Rectangle? ResolveCropRegion(RecordingOptions options, int surfaceWidth, int surfaceHeight)
    {
        if (options.Mode != CaptureMode.CustomArea)
        {
            return null;
        }

        if (options.CustomRegion is null)
        {
            throw new ArgumentException("Custom-area capture requires a selection region.", nameof(options));
        }

        var pixels = VideoDimensions.ClampToSurface(TranslateCaptureRegionToPixels(options.CustomRegion), surfaceWidth, surfaceHeight);
        if (pixels.IsEmpty)
        {
            throw new ArgumentException("The selected capture region lies outside the captured display.", nameof(options));
        }

        return pixels;
    }

    /// <summary>
    /// The part of a frame that holds the picture: the content area (which can be smaller than the pool texture
    /// while a window is being resized), intersected with the custom-area crop when one is active.
    /// </summary>
    public static Rectangle ComputeSourceRegion(int contentWidth, int contentHeight, int textureWidth, int textureHeight, Rectangle? crop)
    {
        var content = VideoDimensions.ClampToSurface(
            new Rectangle(0, 0, contentWidth, contentHeight),
            textureWidth,
            textureHeight);

        if (crop is not { } cropRegion || content.IsEmpty)
        {
            return content;
        }

        var cropped = Rectangle.Intersect(content, cropRegion);
        return cropped.Width <= 0 || cropped.Height <= 0 ? Rectangle.Empty : cropped;
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        lock (_syncLock)
        {
            // A frame that races StopCaptureAsync belongs to a pool that is already released.
            if (!ReferenceEquals(sender, _framePool))
            {
                return;
            }

            using var frame = sender.TryGetNextFrame();
            if (frame is null)
            {
                Interlocked.Increment(ref _droppedFramesCount);
                return;
            }

            Interlocked.Increment(ref _capturedFramesCount);

            var contentSize = frame.ContentSize;
            var handler = FrameArrived;
            if (handler is not null && frame.Surface is not null)
            {
                DeliverFrame(handler, frame, contentSize);
            }

            if (contentSize.Width != _lastSize.Width || contentSize.Height != _lastSize.Height)
            {
                // The window was resized: rebuild the pool so later frames carry the full new content.
                _lastSize = contentSize;
                try
                {
                    sender.Recreate(_winRtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, _lastSize);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to recreate the capture frame pool for the new content size {Width}x{Height}.", contentSize.Width, contentSize.Height);
                }
            }
        }
    }

    private void DeliverFrame(EventHandler<FrameArrivedEventArgs> handler, Direct3D11CaptureFrame frame, SizeInt32 contentSize)
    {
        var texture = IntPtr.Zero;
        try
        {
            var surface = ((IWinRTObject)frame.Surface).NativeObject.ThisPtr;
            texture = CaptureInterop.GetTexture2D(surface);

            // The pool texture keeps the size the pool was created with; content may be smaller or larger.
            var region = ComputeSourceRegion(contentSize.Width, contentSize.Height, _lastSize.Width, _lastSize.Height, _cropRegion);
            if (region.IsEmpty)
            {
                Interlocked.Increment(ref _droppedFramesCount);
                return;
            }

            // SystemRelativeTime is QPC based, the same time base as SystemClock, so audio and video align.
            handler(this, new FrameArrivedEventArgs(texture, region, frame.SystemRelativeTime));
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _droppedFramesCount);
            if (Interlocked.Increment(ref _frameErrorCount) == 1)
            {
                _logger.LogError(ex, "Delivering a captured frame failed; further failures in this session are counted but not logged.");
            }
        }
        finally
        {
            if (texture != IntPtr.Zero)
            {
                Marshal.Release(texture);
            }
        }
    }

    private void OnCaptureItemClosed(GraphicsCaptureItem sender, object args)
    {
        _logger.LogWarning("The captured window or display was closed; no further frames will arrive.");
        try
        {
            CaptureSourceClosed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "A CaptureSourceClosed subscriber threw.");
        }
    }

    private GraphicsCaptureItem CreateCaptureItem(RecordingOptions options)
    {
        switch (options.Mode)
        {
            case CaptureMode.Window:
            {
                if (options.TargetWindow is null)
                {
                    throw new ArgumentException("Window capture requires a target window.", nameof(options));
                }

                var windowId = new Windows.UI.WindowId { Value = (ulong)options.TargetWindow.Handle.ToInt64() };
                var item = GraphicsCaptureItem.TryCreateFromWindowId(windowId);
                if (item is null)
                {
                    throw new InvalidOperationException(
                        $"Windows.Graphics.Capture could not create a capture item for window handle {options.TargetWindow.Handle}.");
                }

                return item;
            }

            case CaptureMode.FullScreen:
            case CaptureMode.CustomArea:
            {
                var monitor = FindMonitor(options.TargetDisplay);
                return CaptureInterop.CreateItemForMonitor(monitor);
            }

            default:
                throw new NotSupportedException($"Capture mode {options.Mode} is not supported by the Windows.Graphics.Capture pipeline.");
        }
    }

    /// <summary>
    /// Finds the HMONITOR of <paramref name="display"/> by its device name (as reported by
    /// <see cref="GetDisplaysAsync"/>); falls back to the primary monitor when no display was chosen or it is gone.
    /// </summary>
    private IntPtr FindMonitor(DisplayInfo? display)
    {
        if (display is not null && !string.IsNullOrWhiteSpace(display.DeviceId))
        {
            var match = IntPtr.Zero;
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data) =>
            {
                var info = new MONITORINFOEX { cbSize = (uint)Marshal.SizeOf<MONITORINFOEX>() };
                if (GetMonitorInfo(hMonitor, ref info)
                    && string.Equals(info.szDevice?.Trim(), display.DeviceId, StringComparison.OrdinalIgnoreCase))
                {
                    match = hMonitor;
                    return false;
                }

                return true;
            }, IntPtr.Zero);

            if (match != IntPtr.Zero)
            {
                return match;
            }

            _logger.LogWarning("Display {DeviceId} is no longer connected; capturing the primary display instead.", display.DeviceId);
        }

        var primary = MonitorFromPoint(new POINT(), MONITOR_DEFAULTTOPRIMARY);
        if (primary == IntPtr.Zero)
        {
            throw new InvalidOperationException("No display is available for Windows.Graphics.Capture.");
        }

        return primary;
    }

    /// <summary>
    /// Creates the capture device. Video support and multithread protection let Media Foundation encode the
    /// captured surfaces directly on this device (zero-copy GPU mode); adapters without video support still work
    /// for capture and the CPU encoding path.
    /// </summary>
    private static ID3D11Device CreateD3d11Device()
    {
        var featureLevels = new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 };
        var result = D3D11.D3D11CreateDevice(
            IntPtr.Zero,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
            featureLevels,
            out var device);

        if (result.Failure || device is null)
        {
            D3D11.D3D11CreateDevice(
                IntPtr.Zero,
                DriverType.Hardware,
                DeviceCreationFlags.BgraSupport,
                featureLevels,
                out device).CheckError();
        }

        using (var multithread = device!.QueryInterfaceOrNull<ID3D11Multithread>())
        {
            multithread?.SetMultithreadProtected(true);
        }

        return device;
    }

    private static IDirect3DDevice CreateWinRtDevice(ID3D11Device d3dDevice)
    {
        using var dxgiDevice = d3dDevice.QueryInterface<IDXGIDevice>();
        int hr = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out IntPtr graphicsDevicePtr);
        if (hr < 0)
        {
            throw new System.ComponentModel.Win32Exception(hr);
        }

        try
        {
            return WinRT.MarshalInterface<Windows.Graphics.DirectX.Direct3D11.IDirect3DDevice>.FromAbi(graphicsDevicePtr);
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.Release(graphicsDevicePtr);
        }
    }

    // Native Constants & Interop Declarations
    [DllImport("d3d11.dll", EntryPoint = "CreateDirect3D11DeviceFromDXGIDevice", PreserveSig = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);
    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    private const uint MONITORINFOF_PRIMARY = 0x00000001;
    private const uint DWMWA_CLOAKED = 14;
    private const uint DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const uint DM_DISPLAYFREQUENCY = 0x00400000;
    private const int ENUM_CURRENT_SETTINGS = -1;
    private const int MDT_EFFECTIVE_DPI = 0;
    private const uint MONITOR_DEFAULTTOPRIMARY = 0x00000001;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool EnumDisplaySettings(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

    [DllImport("shcore.dll", SetLastError = true)]
    private static extern int GetDpiForMonitor(IntPtr hMonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("dwmapi.dll", SetLastError = true)]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, uint dwAttribute, [MarshalAs(UnmanagedType.Bool)] out bool pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, uint dwAttribute, out RECT pvAttribute, int cbAttribute);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MONITORINFOEX
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Explicit, CharSet = CharSet.Unicode)]
    public struct DEVMODE
    {
        [FieldOffset(0)]
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;

        [FieldOffset(64)]
        public ushort dmSpecVersion;

        [FieldOffset(66)]
        public ushort dmDriverVersion;

        [FieldOffset(68)]
        public ushort dmSize;

        [FieldOffset(70)]
        public ushort dmDriverExtra;

        [FieldOffset(72)]
        public uint dmFields;

        [FieldOffset(76)]
        public int dmPositionX;

        [FieldOffset(80)]
        public int dmPositionY;

        [FieldOffset(84)]
        public uint dmDisplayOrientation;

        [FieldOffset(88)]
        public uint dmDisplayFixedOutput;

        [FieldOffset(92)]
        public short dmColor;

        [FieldOffset(94)]
        public short dmDuplex;

        [FieldOffset(96)]
        public short dmYResolution;

        [FieldOffset(98)]
        public short dmTTOption;

        [FieldOffset(100)]
        public short dmCollate;

        // DEVMODEW holds dmFormName (WCHAR[32]) at 102..166. It is deliberately not projected: a reference
        // field at that unaligned explicit offset makes the CLR reject the whole type with TypeLoadException,
        // and display enumeration only needs dmFields and dmDisplayFrequency.

        [FieldOffset(166)]
        public ushort dmLogPixels;

        [FieldOffset(168)]
        public uint dmBitsPerPel;

        [FieldOffset(172)]
        public uint dmPelsWidth;

        [FieldOffset(176)]
        public uint dmPelsHeight;

        [FieldOffset(180)]
        public uint dmDisplayFlags;

        [FieldOffset(184)]
        public uint dmDisplayFrequency;

        [FieldOffset(188)]
        public uint dmICMMethod;

        [FieldOffset(192)]
        public uint dmICMIntent;

        [FieldOffset(196)]
        public uint dmMediaType;

        [FieldOffset(200)]
        public uint dmDTType;

        [FieldOffset(204)]
        public uint dmReserved1;

        [FieldOffset(208)]
        public uint dmReserved2;

        [FieldOffset(212)]
        public uint dmPanningWidth;

        [FieldOffset(216)]
        public uint dmPanningHeight;
    }
}
