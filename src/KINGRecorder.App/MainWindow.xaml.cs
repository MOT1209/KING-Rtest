using System.ComponentModel;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using WinRT.Interop;
using KINGRecorder.App.Services;
using KINGRecorder.Presentation.ViewModels;

namespace KINGRecorder.App;

public sealed partial class MainWindow : Window
{
    private readonly GlobalHotkeys _hotkeys;
    private readonly TrayIcon _tray;
    private readonly AreaSelector _areaSelector;
    private readonly ILogger<MainWindow> _logger;
    private readonly IntPtr _hwnd;
    private MiniToolbarWindow? _miniToolbar;

    public MainViewModel ViewModel { get; }

    public RecordingSetupViewModel Setup { get; }

    public LibraryViewModel Library { get; }

    public MainWindow(MainViewModel viewModel, RecordingSetupViewModel setup, LibraryViewModel library, AreaSelector areaSelector, ILogger<MainWindow> logger)
    {
        ViewModel = viewModel;
        Setup = setup;
        Library = library;
        _areaSelector = areaSelector;
        _logger = logger;
        this.InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        _hwnd = WindowNative.GetWindowHandle(this);
        var appWindow = WindowHost.AppWindowOf(this);
        appWindow.Title = "KING RECORDER — Professional Screen Recording Studio";
        appWindow.Resize(new Windows.Graphics.SizeInt32(1280, 860));
        WindowHost.ApplyIcon(this);

        // Language: text, right-to-left layout and the texts used outside XAML.
        ApplyLanguage();
        ViewModel.Strings.PropertyChanged += OnStringsChanged;

        // System-wide hotkeys: they work while the recorded application has focus.
        _hotkeys = new GlobalHotkeys(_hwnd, logger);
        RegisterHotkeys();

        _tray = new TrayIcon(_hwnd, "KING RECORDER", logger) { LeftClick = ShowMainWindow };
        UpdateTrayMenu();

        ApplyCaptureExclusion();
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.ItemSaved += OnItemSaved;

        Closed += (_, _) =>
        {
            ViewModel.Strings.PropertyChanged -= OnStringsChanged;
            ViewModel.PropertyChanged -= OnViewModelChanged;
            ViewModel.ItemSaved -= OnItemSaved;
            _miniToolbar?.Close();
            _miniToolbar = null;
            _hotkeys.Dispose();
            _tray.Dispose();
        };
    }

    /// <summary>x:Bind function for library thumbnails (a file path to an image source).</summary>
    public static Microsoft.UI.Xaml.Media.ImageSource? ToImage(string? path) =>
        string.IsNullOrEmpty(path) ? null : new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(path));

    private void OnStringsChanged(object? sender, PropertyChangedEventArgs e) => ApplyLanguage();

    private void ApplyLanguage()
    {
        RootGrid.FlowDirection = ViewModel.Strings.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        _areaSelector.Hint = ViewModel.Strings.SelectAreaHint;
        if (_tray is not null)
        {
            UpdateTrayMenu();
        }
    }

    private void UpdateTrayMenu()
    {
        var strings = ViewModel.Strings;
        _tray.SetMenu(new (string, Action)[]
        {
            (strings.ShowWindow, () => ShowMainWindow()),
            ($"{strings.Start} / {strings.Stop}", () => ViewModel.ToggleRecordingCommand.Execute(null)),
            ($"{strings.Pause} / {strings.Resume}", () => ViewModel.TogglePauseCommand.Execute(null)),
            (strings.Screenshot, () => ViewModel.CaptureScreenshotCommand.Execute(null)),
            (string.Empty, () => { }),
            (strings.Exit, () => Close()),
        });
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.IsSessionActive):
                UpdateMiniToolbar();
                break;
            case nameof(MainViewModel.CurrentOptions):
                ApplyCaptureExclusion();
                RegisterHotkeys();
                break;
        }
    }

    /// <summary>While recording, the main window steps aside and the small always-on-top toolbar takes over.</summary>
    private void UpdateMiniToolbar()
    {
        if (ViewModel.IsSessionActive)
        {
            if (_miniToolbar is null)
            {
                _miniToolbar = new MiniToolbarWindow(ViewModel);
                _miniToolbar.Activate();
            }

            if (WindowHost.AppWindowOf(this).Presenter is OverlappedPresenter presenter)
            {
                presenter.Minimize();
            }
        }
        else if (_miniToolbar is not null)
        {
            _miniToolbar.Close();
            _miniToolbar = null;
            ShowMainWindow();
        }
    }

    private void ShowMainWindow()
    {
        var appWindow = WindowHost.AppWindowOf(this);
        appWindow.Show();
        if (appWindow.Presenter is OverlappedPresenter presenter && presenter.State == OverlappedPresenterState.Minimized)
        {
            presenter.Restore();
        }

        Activate();
    }

    private string? _registeredHotkeys;

    /// <summary>(Re)registers the configured shortcuts when they changed.</summary>
    private void RegisterHotkeys()
    {
        var options = ViewModel.CurrentOptions;
        var key = $"{options.HotkeyRecord}|{options.HotkeyPause}|{options.HotkeyScreenshot}";
        if (key == _registeredHotkeys)
        {
            return;
        }

        _registeredHotkeys = key;
        _hotkeys.UnregisterAll();
        Register(options.HotkeyRecord, () => ViewModel.ToggleRecordingCommand.Execute(null));
        Register(options.HotkeyPause, () => ViewModel.TogglePauseCommand.Execute(null));
        Register(options.HotkeyScreenshot, () => ViewModel.CaptureScreenshotCommand.Execute(null));

        void Register(string text, Action action)
        {
            if (KINGRecorder.Core.Input.HotkeyGesture.TryParse(text, out var gesture, out var error))
            {
                _hotkeys.Register(gesture, action);
            }
            else
            {
                _logger.LogWarning("Ignoring the shortcut '{Text}': {Error}", text, error);
            }
        }
    }

    private void ApplyCaptureExclusion()
    {
        var exclude = ViewModel.CurrentOptions.HideAppFromCapture;
        if (!CaptureExclusion.Apply(_hwnd, exclude))
        {
            _logger.LogDebug("SetWindowDisplayAffinity was refused; the window may appear in recordings.");
        }
    }

    private void OnItemSaved(object? sender, string path) =>
        _tray.Notify("KING RECORDER", $"{ViewModel.Strings.SavedTo} {System.IO.Path.GetFileName(path)}");
}
