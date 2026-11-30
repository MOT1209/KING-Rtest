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

    public MainViewModel ViewModel { get; }

    public RecordingSetupViewModel Setup { get; }

    public LibraryViewModel Library { get; }

    public MainWindow(MainViewModel viewModel, RecordingSetupViewModel setup, LibraryViewModel library, ILogger<MainWindow> logger)
    {
        ViewModel = viewModel;
        Setup = setup;
        Library = library;
        this.InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        var hWnd = WindowNative.GetWindowHandle(this);
        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hWnd);
        var appWindow = AppWindow.GetFromWindowId(windowId);
        appWindow.Title = "KING RECORDER — Professional Screen Recording Studio";
        appWindow.Resize(new Windows.Graphics.SizeInt32(1280, 860));

        // Right-to-left languages mirror the whole layout.
        ApplyFlowDirection();
        ViewModel.Strings.PropertyChanged += OnStringsChanged;

        // System-wide hotkeys: they work while the recorded application has focus.
        _hotkeys = new GlobalHotkeys(hWnd, logger);
        _hotkeys.RegisterCtrlShift('R', () => ViewModel.ToggleRecordingCommand.Execute(null));
        _hotkeys.RegisterCtrlShift('P', () => ViewModel.TogglePauseCommand.Execute(null));
        _hotkeys.RegisterCtrlShift('S', () => ViewModel.CaptureScreenshotCommand.Execute(null));

        Closed += (_, _) =>
        {
            ViewModel.Strings.PropertyChanged -= OnStringsChanged;
            _hotkeys.Dispose();
        };
    }

    private void OnStringsChanged(object? sender, PropertyChangedEventArgs e) => ApplyFlowDirection();

    private void ApplyFlowDirection()
    {
        RootGrid.FlowDirection = ViewModel.Strings.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    }
}
