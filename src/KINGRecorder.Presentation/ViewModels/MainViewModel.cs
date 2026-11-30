using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using KINGRecorder.Core.Enums;
using KINGRecorder.Core.Interfaces;
using KINGRecorder.Core.Models;
using KINGRecorder.Infrastructure;
using KINGRecorder.Presentation.Dispatching;
using KINGRecorder.Presentation.Localization;

namespace KINGRecorder.Presentation.ViewModels;

/// <summary>
/// Screen state for the recording dashboard.
/// </summary>
/// <remarks>
/// <para>
/// The recording engine raises its events from whatever thread finishes the operation, which is a pool
/// thread whenever the caller awaited. WinUI bindings must only be touched on the UI thread, so every
/// engine notification is marshalled through the injected <see cref="IUiDispatcher"/> instead of being
/// applied inside the event handler.
/// </para>
/// <para>
/// Notifications are always queued (never applied inline) so the UI observes the same order the engine
/// raised them in. A rejected enqueue is logged and dropped; it can never crash the application or the
/// engine. Callbacks that run after <see cref="Dispose"/> are ignored, so a closed window cannot be
/// updated by work that was queued before shutdown.
/// </para>
/// </remarks>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly IRecordingEngine _recordingEngine;
    private readonly SettingsManager _settingsManager;
    private readonly IUiDispatcher _dispatcher;
    private readonly ILogger<MainViewModel> _logger;

    private int _disposed;

    [ObservableProperty]
    private RecordingState _currentState = RecordingState.Idle;

    [ObservableProperty]
    private string _durationText = "00:00:00";

    [ObservableProperty]
    private bool _isRecording;

    [ObservableProperty]
    private bool _isPaused;

    [ObservableProperty]
    private RecordingOptions _currentOptions;

    [ObservableProperty]
    private string? _errorMessage;

    /// <summary>Localized state name shown in the status line.</summary>
    [ObservableProperty]
    private string _statusText = string.Empty;

    /// <summary>Countdown text shown before a recording starts ("Starting in 3"); empty otherwise.</summary>
    [ObservableProperty]
    private string _countdownText = string.Empty;

    [ObservableProperty]
    private bool _isCountingDown;

    /// <summary>True while a session is recording or paused.</summary>
    [ObservableProperty]
    private bool _isSessionActive;

    /// <summary>True when a new recording can be started.</summary>
    [ObservableProperty]
    private bool _isIdle = true;

    /// <summary>Path of the last saved recording or screenshot.</summary>
    [ObservableProperty]
    private string? _lastSavedPath;

    private CancellationTokenSource? _countdownCts;

    /// <summary>All user-visible strings in the current language.</summary>
    public LocalizedStrings Strings { get; } = new();

    /// <summary>Raised on the UI thread after a recording or screenshot was saved (the library refreshes).</summary>
    public event EventHandler<string>? ItemSaved;

    public MainViewModel(
        IRecordingEngine recordingEngine,
        SettingsManager settingsManager,
        IUiDispatcher dispatcher,
        ILogger<MainViewModel> logger)
    {
        _recordingEngine = recordingEngine ?? throw new ArgumentNullException(nameof(recordingEngine));
        _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        // Default initial options using dynamic MyVideos folder path without blocking constructor
        _currentOptions = SettingsManager.GetDefaultOptions();
        _statusText = Strings.StateName(RecordingState.Idle);

        _recordingEngine.StateChanged += OnRecordingStateChanged;
        _recordingEngine.DurationUpdated += OnDurationUpdated;
    }

    /// <summary>True once the ViewModel stopped observing the engine.</summary>
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>
    /// Detaches from the engine exactly once. Callbacks that were already queued are still drained by the
    /// dispatcher but are ignored, so shutdown cannot race a binding update into a closed window.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _recordingEngine.StateChanged -= OnRecordingStateChanged;
        _recordingEngine.DurationUpdated -= OnDurationUpdated;
    }

    public async Task InitializeAsync()
    {
        if (IsDisposed)
        {
            return;
        }

        try
        {
            CurrentOptions = await _settingsManager.LoadSettingsAsync().ConfigureAwait(true);
            Strings.Language = CurrentOptions.Language == "ar" ? UiLanguage.Arabic : UiLanguage.English;
            StatusText = Strings.StateName(CurrentState);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to load settings: {ex.Message}";
        }
    }

    /// <summary>Engine notification entry point; runs on the engine's thread, never touches bindings.</summary>
    private void OnDurationUpdated(object? sender, TimeSpan elapsed)
    {
        if (IsDisposed)
        {
            return;
        }

        MarshalToUiThread(() => DurationText = elapsed.ToString(@"hh\:mm\:ss"));
    }

    /// <summary>Engine notification entry point; runs on the engine's thread, never touches bindings.</summary>
    private void OnRecordingStateChanged(object? sender, RecordingStateChangedEventArgs e)
    {
        if (IsDisposed)
        {
            return;
        }

        MarshalToUiThread(() =>
        {
            CurrentState = e.NewState;
            IsRecording = e.NewState == RecordingState.Recording;
            IsPaused = e.NewState == RecordingState.Paused;
            StatusText = Strings.StateName(e.NewState);
            IsSessionActive = e.NewState is RecordingState.Recording or RecordingState.Paused;
            IsIdle = e.NewState is RecordingState.Idle or RecordingState.Error;
            if (e.ErrorMessage is not null)
            {
                ErrorMessage = e.ErrorMessage;
            }
        });
    }

    private void MarshalToUiThread(Action update)
    {
        bool enqueued;
        try
        {
            enqueued = _dispatcher.TryEnqueue(() =>
            {
                // Disposal can happen between enqueueing and execution; the callback must then do nothing.
                if (IsDisposed)
                {
                    return;
                }

                update();
            });
        }
        catch (Exception ex)
        {
            // A dispatcher that is already torn down must not take the engine's thread down with it.
            _logger.LogError(ex, "The UI dispatcher threw while queueing a recording notification; the update was dropped.");
            return;
        }

        if (!enqueued)
        {
            _logger.LogWarning("The UI dispatcher rejected a recording notification; the update was dropped because the UI thread is shutting down.");
        }
    }

    /// <summary>Persists the current options (called by the setup screen after each change).</summary>
    public async Task SaveOptionsAsync(RecordingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        CurrentOptions = options;
        Strings.Language = options.Language == "ar" ? UiLanguage.Arabic : UiLanguage.English;
        StatusText = Strings.StateName(CurrentState);

        try
        {
            await _settingsManager.SaveSettingsAsync(options).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Saving the recording options failed.");
        }
    }

    [RelayCommand]
    private async Task StartRecordingAsync()
    {
        ErrorMessage = null;
        var options = CurrentOptions;

        if (options.CountdownSeconds > 0)
        {
            using var countdown = new CancellationTokenSource();
            _countdownCts = countdown;
            IsCountingDown = true;
            try
            {
                for (var remaining = options.CountdownSeconds; remaining > 0; remaining--)
                {
                    CountdownText = $"{Strings.StartsIn} {remaining}";
                    await Task.Delay(TimeSpan.FromSeconds(1), countdown.Token).ConfigureAwait(true);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                _countdownCts = null;
                IsCountingDown = false;
                CountdownText = string.Empty;
            }
        }

        try
        {
            await _recordingEngine.StartRecordingAsync(options);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    /// <summary>Start when idle, stop when recording or paused, abort a running countdown (hotkey Ctrl+Shift+R).</summary>
    [RelayCommand]
    private async Task ToggleRecordingAsync()
    {
        if (_countdownCts is { } countdown)
        {
            countdown.Cancel();
            return;
        }

        if (_recordingEngine.State is RecordingState.Recording or RecordingState.Paused)
        {
            await StopRecordingAsync();
        }
        else if (_recordingEngine.State is RecordingState.Idle or RecordingState.Error)
        {
            await StartRecordingAsync();
        }
    }

    /// <summary>Pause when recording, resume when paused (hotkey Ctrl+Shift+P).</summary>
    [RelayCommand]
    private async Task TogglePauseAsync()
    {
        if (_recordingEngine.State == RecordingState.Recording)
        {
            await PauseRecordingAsync();
        }
        else if (_recordingEngine.State == RecordingState.Paused)
        {
            await ResumeRecordingAsync();
        }
    }

    [RelayCommand]
    private async Task PauseRecordingAsync()
    {
        try
        {
            await _recordingEngine.PauseRecordingAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    private async Task ResumeRecordingAsync()
    {
        try
        {
            await _recordingEngine.ResumeRecordingAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    private async Task StopRecordingAsync()
    {
        try
        {
            var item = await _recordingEngine.StopRecordingAsync();
            OnItemSaved(item.FilePath);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    private async Task CancelRecordingAsync()
    {
        if (_countdownCts is { } countdown)
        {
            countdown.Cancel();
            return;
        }

        try
        {
            await _recordingEngine.CancelRecordingAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    private async Task CaptureScreenshotAsync()
    {
        ErrorMessage = null;
        try
        {
            var path = await _recordingEngine.CaptureScreenshotAsync(CurrentOptions);
            OnItemSaved(path);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    private void OnItemSaved(string path)
    {
        LastSavedPath = $"{Strings.SavedTo} {path}";
        try
        {
            ItemSaved?.Invoke(this, path);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "An ItemSaved subscriber threw.");
        }
    }
}
