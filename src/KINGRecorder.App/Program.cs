using System;
using System.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using KINGRecorder.App.Services;
using KINGRecorder.Audio;
using KINGRecorder.Capture;
using KINGRecorder.Core.Interfaces;
using KINGRecorder.Infrastructure;
using KINGRecorder.Presentation.Dispatching;
using KINGRecorder.Presentation.ViewModels;
using KINGRecorder.Recording;

namespace KINGRecorder.App;

public static class Program
{
    public static IServiceProvider Services { get; private set; } = null!;

    [STAThread]
    public static void Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();

        var serviceCollection = new ServiceCollection();
        ConfigureServices(serviceCollection);

        Services = serviceCollection.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });

        RegisterCrashLogging(Services);

        try
        {
            Application.Start((p) =>
            {
                var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(context);
                _ = new App();
            });
        }
        finally
        {
            // The engine must finish cleaning up its session *before* the container disposes the capture,
            // audio and encoder services it collaborates with. Application.Start has already returned, so
            // the XAML message loop no longer needs this thread, and every engine await uses
            // ConfigureAwait(false), which is why blocking on the shutdown here cannot deadlock.
            if (ShutDownRecordingEngine(Services))
            {
                // The composition root owns every disposable service, including the capture/audio/encoder
                // instances that RecordingEngine collaborates with. Release them only after shutdown completed.
                (Services as IDisposable)?.Dispose();
            }
            else
            {
                // The process is exiting. Leaking these services is safer than disposing one that a failed
                // shutdown may still be using from an in-flight pipeline operation.
                Services.GetService<ILoggerFactory>()
                    ?.CreateLogger("KINGRecorder.App.Program")
                    .LogCritical("DI container disposal was skipped because recording-engine shutdown did not complete.");
            }
        }
    }

    /// <summary>Writes unhandled exceptions to the log before the process goes down.</summary>
    private static void RegisterCrashLogging(IServiceProvider services)
    {
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("KINGRecorder.App.Crash");

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            logger.LogCritical(e.ExceptionObject as Exception, "Unhandled exception (terminating: {Terminating}).", e.IsTerminating);

        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            logger.LogError(e.Exception, "Unobserved task exception.");
            e.SetObserved();
        };

        logger.LogInformation(
            "KING RECORDER starting. Version={Version}, OS={OS}, Runtime={Runtime}",
            typeof(Program).Assembly.GetName().Version,
            Environment.OSVersion,
            Environment.Version);
    }

    private static bool ShutDownRecordingEngine(IServiceProvider services)
    {
        try
        {
            // Construction only creates managed service wrappers; devices are not opened until a recording starts.
            if (services.GetService<IRecordingEngine>() is not { } engine)
            {
                return true;
            }

            engine.ShutdownAsync().GetAwaiter().GetResult();
            return true;
        }
        catch (Exception ex)
        {
            // Do not dispose the container after a failed shutdown: an in-flight operation may still use its services.
            services.GetService<ILoggerFactory>()
                ?.CreateLogger("KINGRecorder.App.Program")
                .LogError(ex, "Recording engine shutdown did not complete cleanly.");
            return false;
        }
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        services.AddLogging(builder =>
        {
            builder.AddConsole();
            builder.SetMinimumLevel(LogLevel.Debug);

            // A WinExe has no console: the daily log files are what users can send when something goes wrong.
            builder.AddProvider(new KINGRecorder.Infrastructure.Logging.FileLoggerProvider(
                KINGRecorder.Infrastructure.Logging.FileLoggerProvider.DefaultDirectory,
                LogLevel.Debug));
        });

        // Layer registrations live next to their implementations so they can be verified by unit tests.
        services.AddKingRecorderInfrastructure();
        services.AddKingRecorderCapture();
        services.AddKingRecorderAudio();

        // Desktop-wide click capture for click highlighting; registered before the recording layer's fallback.
        services.AddSingleton<LowLevelMouseHook>();
        services.AddSingleton<IMouseClickSource>(static provider => provider.GetRequiredService<LowLevelMouseHook>());
        services.AddKingRecorderRecording();

        // UI thread access for the ViewModel. The WinUI DispatcherQueue only exists once the XAML thread is
        // running, and this factory is resolved from OnLaunched on that thread, so it captures the real UI
        // queue instead of relying on a global static.
        services.AddSingleton<IUiDispatcher>(static provider =>
        {
            var dispatcherQueue = DispatcherQueue.GetForCurrentThread();
            if (dispatcherQueue is null)
            {
                throw new InvalidOperationException(
                    "No UI thread DispatcherQueue is available; MainViewModel must be resolved from the XAML thread.");
            }

            return new DispatcherQueueUiDispatcher(
                dispatcherQueue,
                provider.GetRequiredService<ILogger<DispatcherQueueUiDispatcher>>());
        });

        // Presentation
        services.AddSingleton<KINGRecorder.Presentation.Services.IFileLauncher, ShellFileLauncher>();
        services.AddSingleton<WindowHost>();
        services.AddSingleton<KINGRecorder.Presentation.Services.IThumbnailService, ShellThumbnailService>();
        services.AddSingleton<AreaSelector>();
        services.AddSingleton<KINGRecorder.Presentation.Services.IAreaSelector>(static provider => provider.GetRequiredService<AreaSelector>());
        services.AddSingleton<KINGRecorder.Presentation.Services.IFolderPicker, FolderPickerService>();
        services.AddTransient<MainViewModel>();
    }
}
