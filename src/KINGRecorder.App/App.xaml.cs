using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using KINGRecorder.Presentation.ViewModels;

namespace KINGRecorder.App;

public partial class App : Application
{
    private Window? _mainWindow;

    public App()
    {
        this.InitializeComponent();
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        var services = Program.Services;
        var viewModel = services.GetRequiredService<MainViewModel>();

        // The setup and library screens work on the same MainViewModel instance as the window.
        var setup = ActivatorUtilities.CreateInstance<RecordingSetupViewModel>(services, viewModel);
        var library = ActivatorUtilities.CreateInstance<LibraryViewModel>(services, viewModel);
        var window = new MainWindow(viewModel, setup, library, services.GetRequiredService<ILogger<MainWindow>>());

        // Unsubscribe the ViewModels from engine and audio events when the window closes so they cannot keep
        // the singleton services alive after shutdown.
        window.Closed += (_, _) =>
        {
            setup.Dispose();
            viewModel.Dispose();
        };

        _mainWindow = window;
        window.Activate();

        try
        {
            await viewModel.InitializeAsync();
            await setup.InitializeAsync();
            await library.RefreshAsync();
        }
        catch (Exception ex)
        {
            services.GetService<ILogger<App>>()?.LogError(ex, "Initializing the main window failed.");
        }
    }
}
