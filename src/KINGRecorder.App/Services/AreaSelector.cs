using System;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;
using KINGRecorder.Core.Enums;
using KINGRecorder.Core.Interfaces;
using KINGRecorder.Core.Media;
using KINGRecorder.Core.Models;
using KINGRecorder.Infrastructure;
using KINGRecorder.Presentation.Services;
using KINGRecorder.Presentation.ViewModels;

namespace KINGRecorder.App.Services;

/// <summary>
/// Area selection: the main window steps aside, the display is captured once, and the frozen image is shown
/// full screen on that display so the user can drag a rectangle over it.
/// </summary>
public sealed class AreaSelector : IAreaSelector
{
    private readonly IScreenCaptureService _capture;
    private readonly WindowHost _host;
    private readonly ILogger<AreaSelector> _logger;

    public AreaSelector(IScreenCaptureService capture, WindowHost host, ILogger<AreaSelector> logger)
    {
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Hint shown on the selection screen (set from the localized strings).</summary>
    public string Hint { get; set; } = "Drag to select the area • Right-click or Esc to cancel";

    public async Task<CaptureRegion?> SelectAsync(DisplayInfo? display)
    {
        var owner = _host.MainWindow is { } main ? WindowHost.AppWindowOf(main) : null;
        owner?.Hide();
        try
        {
            // Let the main window disappear before the display is captured.
            await Task.Delay(300);
            var options = SettingsManager.GetDefaultOptions() with
            {
                Mode = CaptureMode.FullScreen,
                TargetDisplay = display,
                CaptureCursor = false,
            };

            var image = await _capture.CaptureStillAsync(options);
            var window = new AreaSelectorWindow(image, display, Hint);
            var region = await window.SelectAsync();
            _logger.LogInformation("Area selected: {Region}", region?.ToString() ?? "(cancelled)");
            return region;
        }
        finally
        {
            owner?.Show();
        }
    }
}

/// <summary>Full-screen window showing a frozen display image with a draggable selection rectangle.</summary>
internal sealed class AreaSelectorWindow : Window
{
    private const double MinimumSide = 16;

    private readonly TaskCompletionSource<CaptureRegion?> _result = new();
    private readonly Canvas _canvas = new();
    private readonly Rectangle _selection;
    private Windows.Foundation.Point? _start;

    public AreaSelectorWindow(CapturedImage image, DisplayInfo? display, string hint)
    {
        var bitmap = new WriteableBitmap(image.Width, image.Height);
        var pixels = (byte[])image.Bgra.Clone();
        for (var i = 3; i < pixels.Length; i += 4)
        {
            pixels[i] = 255; // opaque, whatever alpha the capture delivered
        }

        using (var stream = bitmap.PixelBuffer.AsStream())
        {
            stream.Write(pixels, 0, pixels.Length);
        }

        bitmap.Invalidate();

        var gold = new SolidColorBrush(ColorHelper.FromArgb(255, 0xD4, 0xAF, 0x37));
        _selection = new Rectangle
        {
            Stroke = gold,
            StrokeThickness = 2,
            Fill = new SolidColorBrush(ColorHelper.FromArgb(40, 0xD4, 0xAF, 0x37)),
            Visibility = Visibility.Collapsed,
        };
        _canvas.Children.Add(_selection);
        _canvas.Background = new SolidColorBrush(ColorHelper.FromArgb(70, 0, 0, 0));

        var hintText = new TextBlock
        {
            Text = hint,
            Foreground = gold,
            FontSize = 16,
            Margin = new Thickness(24),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
        };

        var root = new Grid();
        root.Children.Add(new Image { Source = bitmap, Stretch = Stretch.Fill });
        root.Children.Add(_canvas);
        root.Children.Add(hintText);

        var escape = new KeyboardAccelerator { Key = VirtualKey.Escape };
        escape.Invoked += (_, e) =>
        {
            e.Handled = true;
            Finish(null);
        };
        root.KeyboardAccelerators.Add(escape);

        _canvas.PointerPressed += OnPointerPressed;
        _canvas.PointerMoved += OnPointerMoved;
        _canvas.PointerReleased += OnPointerReleased;
        Content = root;
        Closed += (_, _) => _result.TrySetResult(null);

        var appWindow = WindowHost.AppWindowOf(this);
        if (display is not null)
        {
            var bounds = display.Bounds;
            appWindow.MoveAndResize(new Windows.Graphics.RectInt32(bounds.X, bounds.Y, bounds.Width, bounds.Height));
        }

        appWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
    }

    public Task<CaptureRegion?> SelectAsync()
    {
        Activate();
        return _result.Task;
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(_canvas);
        if (point.Properties.IsRightButtonPressed)
        {
            Finish(null);
            return;
        }

        _start = point.Position;
        _canvas.CapturePointer(e.Pointer);
        UpdateSelection(point.Position);
        _selection.Visibility = Visibility.Visible;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_start is not null)
        {
            UpdateSelection(e.GetCurrentPoint(_canvas).Position);
        }
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_start is not { } start)
        {
            return;
        }

        _canvas.ReleasePointerCapture(e.Pointer);
        var end = e.GetCurrentPoint(_canvas).Position;
        _start = null;

        var width = Math.Abs(end.X - start.X);
        var height = Math.Abs(end.Y - start.Y);
        if (width < MinimumSide || height < MinimumSide)
        {
            // Too small to be intentional: let the user try again.
            _selection.Visibility = Visibility.Collapsed;
            return;
        }

        var scale = _canvas.XamlRoot?.RasterizationScale ?? 1.0;
        Finish(new CaptureRegion(
            (int)Math.Round(Math.Min(start.X, end.X)),
            (int)Math.Round(Math.Min(start.Y, end.Y)),
            (int)Math.Round(width),
            (int)Math.Round(height),
            scale));
    }

    private void UpdateSelection(Windows.Foundation.Point current)
    {
        if (_start is not { } start)
        {
            return;
        }

        Canvas.SetLeft(_selection, Math.Min(start.X, current.X));
        Canvas.SetTop(_selection, Math.Min(start.Y, current.Y));
        _selection.Width = Math.Abs(current.X - start.X);
        _selection.Height = Math.Abs(current.Y - start.Y);
    }

    private void Finish(CaptureRegion? region)
    {
        _result.TrySetResult(region);
        Close();
    }
}
