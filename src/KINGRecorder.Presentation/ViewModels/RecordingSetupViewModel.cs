using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using KINGRecorder.Core.Enums;
using KINGRecorder.Core.Input;
using KINGRecorder.Core.Interfaces;
using KINGRecorder.Core.Models;
using KINGRecorder.Presentation.Dispatching;
using KINGRecorder.Presentation.Services;

namespace KINGRecorder.Presentation.ViewModels;

/// <summary>
/// The recording setup panel: what to capture, audio sources and volumes, video settings, webcam overlay,
/// countdown and language. Every change is turned into <see cref="RecordingOptions"/>, handed to the
/// <see cref="MainViewModel"/> and persisted.
/// </summary>
public sealed partial class RecordingSetupViewModel : ObservableObject, IDisposable
{
    /// <summary>Countdown choices offered by the combo box, in seconds.</summary>
    public static readonly IReadOnlyList<int> CountdownChoices = new[] { 0, 3, 5, 10 };

    private static readonly HashSet<string> NonOptionProperties = new()
    {
        nameof(MicrophoneLevel),
        nameof(SystemLevel),
        nameof(IsWindowMode),
        nameof(IsCustomAreaMode),
        nameof(IsDisplayMode),
        nameof(ErrorMessage),
        nameof(HotkeysHint),
        nameof(HotkeyError),
    };

    private readonly IScreenCaptureService _screenCapture;
    private readonly IAudioCaptureService _audioCapture;
    private readonly IWebcamService _webcam;
    private readonly MainViewModel _main;
    private readonly IUiDispatcher _dispatcher;
    private readonly IAreaSelector _areaSelector;
    private readonly IFolderPicker _folderPicker;
    private readonly ILogger<RecordingSetupViewModel> _logger;
    private readonly SemaphoreSlim _saveGate = new(1, 1);

    private readonly List<DisplayInfo> _displays = new();
    private readonly List<WindowInfo> _windows = new();
    private readonly List<AudioDeviceInfo> _microphones = new();
    private readonly List<CameraInfo> _cameras = new();

    private bool _loading;
    private int _disposed;

    [ObservableProperty] private int _modeIndex;
    [ObservableProperty] private int _displayIndex;
    [ObservableProperty] private int _windowIndex;
    [ObservableProperty] private double _areaX = 100;
    [ObservableProperty] private double _areaY = 100;
    [ObservableProperty] private double _areaWidth = 1280;
    [ObservableProperty] private double _areaHeight = 720;

    [ObservableProperty] private bool _captureSystemAudio;
    [ObservableProperty] private double _systemVolume;
    [ObservableProperty] private bool _captureMicrophone;
    [ObservableProperty] private int _microphoneIndex;
    [ObservableProperty] private double _microphoneVolume;

    [ObservableProperty] private int _frameRateIndex;
    [ObservableProperty] private int _qualityIndex;
    [ObservableProperty] private bool _captureCursor;
    [ObservableProperty] private bool _useGpuEncoding;
    [ObservableProperty] private bool _highlightClicks;
    [ObservableProperty] private bool _hideAppFromCapture;
    [ObservableProperty] private string _hotkeyRecord = string.Empty;
    [ObservableProperty] private string _hotkeyPause = string.Empty;
    [ObservableProperty] private string _hotkeyScreenshot = string.Empty;
    [ObservableProperty] private string? _hotkeyError;
    [ObservableProperty] private int _countdownIndex;
    [ObservableProperty] private string _outputDirectory = string.Empty;

    [ObservableProperty] private bool _webcamEnabled;
    [ObservableProperty] private int _cameraIndex;
    [ObservableProperty] private int _cornerIndex;
    [ObservableProperty] private int _shapeIndex;
    [ObservableProperty] private double _webcamSize;

    [ObservableProperty] private int _languageIndex;

    [ObservableProperty] private double _microphoneLevel;
    [ObservableProperty] private double _systemLevel;
    [ObservableProperty] private string? _errorMessage;

    public RecordingSetupViewModel(
        IScreenCaptureService screenCapture,
        IAudioCaptureService audioCapture,
        IWebcamService webcam,
        MainViewModel main,
        IUiDispatcher dispatcher,
        IAreaSelector areaSelector,
        IFolderPicker folderPicker,
        ILogger<RecordingSetupViewModel> logger)
    {
        _screenCapture = screenCapture ?? throw new ArgumentNullException(nameof(screenCapture));
        _audioCapture = audioCapture ?? throw new ArgumentNullException(nameof(audioCapture));
        _webcam = webcam ?? throw new ArgumentNullException(nameof(webcam));
        _main = main ?? throw new ArgumentNullException(nameof(main));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _areaSelector = areaSelector ?? throw new ArgumentNullException(nameof(areaSelector));
        _folderPicker = folderPicker ?? throw new ArgumentNullException(nameof(folderPicker));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _audioCapture.LevelsUpdated += OnLevelsUpdated;
        LoadFrom(_main.CurrentOptions);
    }

    public ObservableCollection<string> Displays { get; } = new();

    public ObservableCollection<string> Windows { get; } = new();

    /// <summary>Microphone names; index 0 is always the system default microphone.</summary>
    public ObservableCollection<string> Microphones { get; } = new();

    /// <summary>Camera names; index 0 is always the first available camera.</summary>
    public ObservableCollection<string> Cameras { get; } = new();

    public bool IsDisplayMode => ModeIndex != 1;

    public bool IsWindowMode => ModeIndex == 1;

    public bool IsCustomAreaMode => ModeIndex == 2;

    /// <summary>Loads the saved options and enumerates the sources. Call after <see cref="MainViewModel.InitializeAsync"/>.</summary>
    public async Task InitializeAsync()
    {
        LoadFrom(_main.CurrentOptions);
        await RefreshSourcesAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    public async Task RefreshSourcesAsync()
    {
        ErrorMessage = null;
        var options = _main.CurrentOptions;
        _loading = true;
        try
        {
            await Fill(_displays, Displays, () => _screenCapture.GetDisplaysAsync(), d => d.DisplayName).ConfigureAwait(true);
            await Fill(_windows, Windows, () => _screenCapture.GetOpenWindowsAsync(), w => $"{w.Title} ({w.ProcessName})").ConfigureAwait(true);
            await Fill(_microphones, Microphones, () => _audioCapture.GetMicrophonesAsync(), m => m.Name, _main.Strings.DefaultMicrophone).ConfigureAwait(true);
            await Fill(_cameras, Cameras, () => _webcam.GetAvailableCamerasAsync(), c => c.Name, _main.Strings.WebcamCamera).ConfigureAwait(true);

            DisplayIndex = IndexOr(_displays.FindIndex(d => d.DeviceId == options.TargetDisplay?.DeviceId), _displays.FindIndex(d => d.IsPrimary));
            WindowIndex = IndexOr(_windows.FindIndex(w => w.Handle == options.TargetWindow?.Handle), 0, _windows.Count);
            MicrophoneIndex = options.MicrophoneDeviceId is null ? 0 : _microphones.FindIndex(m => m.Id == options.MicrophoneDeviceId) + 1;
            CameraIndex = options.WebcamSettings.DeviceId is null ? 0 : _cameras.FindIndex(c => c.Id == options.WebcamSettings.DeviceId) + 1;
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>Lets the user drag the custom area on the selected display, then switches to custom-area mode.</summary>
    [RelayCommand]
    private async Task SelectAreaAsync()
    {
        ErrorMessage = null;
        var display = DisplayIndex >= 0 && DisplayIndex < _displays.Count ? _displays[DisplayIndex] : null;
        try
        {
            var region = await _areaSelector.SelectAsync(display).ConfigureAwait(true);
            if (region is null)
            {
                return;
            }

            _loading = true;
            try
            {
                AreaX = region.X;
                AreaY = region.Y;
                AreaWidth = region.Width;
                AreaHeight = region.Height;
            }
            finally
            {
                _loading = false;
            }

            if (ModeIndex == 2)
            {
                await ApplyAsync().ConfigureAwait(true);
            }
            else
            {
                ModeIndex = 2;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Selecting the capture area failed.");
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    private async Task BrowseOutputFolderAsync()
    {
        ErrorMessage = null;
        try
        {
            if (await _folderPicker.PickFolderAsync().ConfigureAwait(true) is { } folder)
            {
                OutputDirectory = folder;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Choosing the output folder failed.");
            ErrorMessage = ex.Message;
        }
    }

    private async Task Fill<T>(List<T> store, ObservableCollection<string> names, Func<Task<IReadOnlyList<T>>> source, Func<T, string> name, string? firstEntry = null)
    {
        IReadOnlyList<T> items;
        try
        {
            items = await source().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // An unavailable source (no camera service, no audio endpoint) leaves its list with the default entry.
            _logger.LogDebug(ex, "Enumerating {Type} failed.", typeof(T).Name);
            items = Array.Empty<T>();
        }

        store.Clear();
        store.AddRange(items);
        names.Clear();
        if (firstEntry is not null)
        {
            names.Add(firstEntry);
        }

        foreach (var item in items)
        {
            names.Add(name(item));
        }
    }

    private static int IndexOr(int index, int fallback, int count = int.MaxValue) =>
        index >= 0 ? index : (fallback >= 0 && fallback < count ? fallback : (count == 0 ? -1 : 0));

    private void LoadFrom(RecordingOptions options)
    {
        _loading = true;
        try
        {
            ModeIndex = (int)options.Mode;
            if (options.CustomRegion is { } region)
            {
                AreaX = region.X;
                AreaY = region.Y;
                AreaWidth = region.Width;
                AreaHeight = region.Height;
            }

            CaptureSystemAudio = options.CaptureSystemAudio;
            SystemVolume = Math.Round(options.SystemAudioVolume * 100);
            CaptureMicrophone = options.CaptureMicrophone;
            MicrophoneVolume = Math.Round(options.MicrophoneVolume * 100);
            FrameRateIndex = options.FrameRate == VideoFrameRate.Fps30 ? 0 : 1;
            QualityIndex = (int)options.Quality;
            CaptureCursor = options.CaptureCursor;
            UseGpuEncoding = options.UseGpuEncoding;
            HighlightClicks = options.HighlightClicks;
            HideAppFromCapture = options.HideAppFromCapture;
            HotkeyRecord = options.HotkeyRecord;
            HotkeyPause = options.HotkeyPause;
            HotkeyScreenshot = options.HotkeyScreenshot;
            CountdownIndex = Math.Max(0, CountdownChoices.ToList().IndexOf(options.CountdownSeconds));
            OutputDirectory = options.OutputDirectory;

            var webcam = options.WebcamSettings;
            WebcamEnabled = webcam.IsEnabled;
            CornerIndex = webcam.Corner == CornerPlacement.Custom ? (int)CornerPlacement.BottomRight : (int)webcam.Corner;
            ShapeIndex = (int)webcam.Shape;
            WebcamSize = webcam.SizePercent;

            LanguageIndex = options.Language == "ar" ? 1 : 0;
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>Builds the options the current selections describe.</summary>
    public RecordingOptions BuildOptions()
    {
        var current = _main.CurrentOptions;
        var mode = ModeIndex switch
        {
            1 => CaptureMode.Window,
            2 => CaptureMode.CustomArea,
            _ => CaptureMode.FullScreen,
        };

        var display = DisplayIndex >= 0 && DisplayIndex < _displays.Count ? _displays[DisplayIndex] : current.TargetDisplay;
        var window = WindowIndex >= 0 && WindowIndex < _windows.Count ? _windows[WindowIndex] : current.TargetWindow;
        var microphone = MicrophoneIndex > 0 && MicrophoneIndex - 1 < _microphones.Count ? _microphones[MicrophoneIndex - 1].Id : null;
        var camera = CameraIndex > 0 && CameraIndex - 1 < _cameras.Count ? _cameras[CameraIndex - 1].Id : null;

        var region = mode == CaptureMode.CustomArea
            ? new CaptureRegion(
                (int)Math.Max(0, AreaX),
                (int)Math.Max(0, AreaY),
                (int)Math.Max(16, AreaWidth),
                (int)Math.Max(16, AreaHeight),
                display is { DpiScale: > 0 } target ? target.DpiScale : 1.0)
            : current.CustomRegion;

        var webcam = current.WebcamSettings with
        {
            IsEnabled = WebcamEnabled,
            Corner = (CornerPlacement)Math.Clamp(CornerIndex, 0, 3),
            Shape = (WebcamShape)Math.Clamp(ShapeIndex, 0, 1),
            SizePercent = (int)Math.Clamp(WebcamSize, 10, 50),
            DeviceId = camera,
        };

        return current with
        {
            Mode = mode,
            TargetDisplay = display,
            TargetWindow = window,
            CustomRegion = region,
            CaptureSystemAudio = CaptureSystemAudio,
            SystemAudioVolume = (float)Math.Clamp(SystemVolume / 100.0, 0, 1),
            CaptureMicrophone = CaptureMicrophone,
            MicrophoneDeviceId = microphone,
            MicrophoneVolume = (float)Math.Clamp(MicrophoneVolume / 100.0, 0, 1),
            FrameRate = FrameRateIndex == 0 ? VideoFrameRate.Fps30 : VideoFrameRate.Fps60,
            Quality = (VideoQuality)Math.Clamp(QualityIndex, 0, 2),
            CaptureCursor = CaptureCursor,
            UseGpuEncoding = UseGpuEncoding,
            HighlightClicks = HighlightClicks,
            HideAppFromCapture = HideAppFromCapture,
            HotkeyRecord = ValidHotkey(HotkeyRecord, current.HotkeyRecord),
            HotkeyPause = ValidHotkey(HotkeyPause, current.HotkeyPause),
            HotkeyScreenshot = ValidHotkey(HotkeyScreenshot, current.HotkeyScreenshot),
            CountdownSeconds = CountdownChoices[Math.Clamp(CountdownIndex, 0, CountdownChoices.Count - 1)],
            OutputDirectory = string.IsNullOrWhiteSpace(OutputDirectory) ? current.OutputDirectory : OutputDirectory.Trim(),
            WebcamSettings = webcam,
            Language = LanguageIndex == 1 ? "ar" : "en",
        };
    }

    /// <summary>"Ctrl+Shift+R start/stop • …" for the current shortcuts, in the UI language.</summary>
    public string HotkeysHint =>
        string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _main.Strings.HotkeysHintFormat,
            _main.CurrentOptions.HotkeyRecord,
            _main.CurrentOptions.HotkeyPause,
            _main.CurrentOptions.HotkeyScreenshot);

    /// <summary>Normalizes a typed shortcut, keeps <paramref name="fallback"/> while the text is invalid.</summary>
    private string ValidHotkey(string text, string fallback)
    {
        if (HotkeyGesture.TryParse(text, out var gesture, out var error))
        {
            return gesture.ToString();
        }

        HotkeyError = $"{text}: {error}";
        return fallback;
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        if (e.PropertyName == nameof(ModeIndex))
        {
            OnPropertyChanged(nameof(IsDisplayMode));
            OnPropertyChanged(nameof(IsWindowMode));
            OnPropertyChanged(nameof(IsCustomAreaMode));
        }

        if (_loading || e.PropertyName is null || NonOptionProperties.Contains(e.PropertyName))
        {
            return;
        }

        if (e.PropertyName == nameof(MicrophoneVolume) || e.PropertyName == nameof(SystemVolume))
        {
            // Volume changes apply to a running recording immediately.
            _audioCapture.UpdateVolumes((float)(MicrophoneVolume / 100.0), (float)(SystemVolume / 100.0));
        }

        _ = ApplyAsync();
    }

    private async Task ApplyAsync()
    {
        RecordingOptions options;
        try
        {
            HotkeyError = null;
            options = BuildOptions();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return;
        }

        await _saveGate.WaitAsync().ConfigureAwait(true);
        try
        {
            await _main.SaveOptionsAsync(options).ConfigureAwait(true);
            OnPropertyChanged(nameof(HotkeysHint));
        }
        finally
        {
            _saveGate.Release();
        }
    }

    private void OnLevelsUpdated(object? sender, AudioLevelsEventArgs e)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _dispatcher.TryEnqueue(() =>
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            MicrophoneLevel = e.MicrophonePeak * 100;
            SystemLevel = e.SystemPeak * 100;
        });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _audioCapture.LevelsUpdated -= OnLevelsUpdated;
        _saveGate.Dispose();
    }
}
