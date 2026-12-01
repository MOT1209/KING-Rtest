using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using WinRT.Interop;
using KINGRecorder.App.Services;
using KINGRecorder.Presentation.ViewModels;

namespace KINGRecorder.App;

/// <summary>
/// A small always-on-top bar shown while recording: elapsed time, pause/resume and stop. It is excluded from
/// capture, so it never appears in the recording.
/// </summary>
public sealed partial class MiniToolbarWindow : Window
{
    public MainViewModel ViewModel { get; }

    public MiniToolbarWindow(MainViewModel viewModel)
    {
        ViewModel = viewModel;
        this.InitializeComponent();

        var appWindow = WindowHost.AppWindowOf(this);
        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.SetBorderAndTitleBar(true, false);
        }

        appWindow.IsShownInSwitchers = false;
        WindowHost.ApplyIcon(this);

        // Top centre of the primary display's work area.
        var area = DisplayArea.Primary.WorkArea;
        const int width = 420;
        const int height = 52;
        appWindow.MoveAndResize(new Windows.Graphics.RectInt32(area.X + ((area.Width - width) / 2), area.Y + 8, width, height));

        CaptureExclusion.Apply(WindowNative.GetWindowHandle(this), exclude: true);
        RootGrid.FlowDirection = ViewModel.Strings.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    }
}
