using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using KINGRecorder.Core.Enums;
using KINGRecorder.Core.Input;
using KINGRecorder.Core.Models;

namespace KINGRecorder.Infrastructure;

public sealed class SettingsManager
{
    private const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions SettingsJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly ILogger<SettingsManager> _logger;
    private readonly string _settingsFilePath;
    private readonly SemaphoreSlim _saveGate = new(1, 1);

    public SettingsManager(ILogger<SettingsManager> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var dir = Path.Combine(appData, "KINGRecorder");
        Directory.CreateDirectory(dir);
        _settingsFilePath = Path.Combine(dir, "settings.json");
    }

    public SettingsManager(ILogger<SettingsManager> logger, string customSettingsFilePath)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        ArgumentException.ThrowIfNullOrWhiteSpace(customSettingsFilePath);
        _settingsFilePath = Path.GetFullPath(customSettingsFilePath);
        var dir = Path.GetDirectoryName(_settingsFilePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }

    public async Task<RecordingOptions> LoadSettingsAsync(CancellationToken ct = default)
    {
        try
        {
            if (File.Exists(_settingsFilePath))
            {
                var json = await File.ReadAllTextAsync(_settingsFilePath, ct).ConfigureAwait(false);
                using var document = JsonDocument.Parse(json);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    throw new JsonException("The settings file must contain a JSON object.");
                }

                RecordingOptions? options;
                if (TryGetProperty(root, "SchemaVersion", out var versionElement)
                    || TryGetProperty(root, "schemaVersion", out versionElement))
                {
                    if (!versionElement.TryGetInt32(out var schemaVersion) || schemaVersion != CurrentSchemaVersion)
                    {
                        throw new JsonException($"Unsupported settings schema version: {versionElement}.");
                    }

                    if (!TryGetProperty(root, "Options", out var optionsElement)
                        && !TryGetProperty(root, "options", out optionsElement))
                    {
                        throw new JsonException("The versioned settings document is missing its options object.");
                    }

                    options = optionsElement.Deserialize<RecordingOptions>(SettingsJsonOptions);
                }
                else
                {
                    // Migrate the original unversioned settings file on the next save.
                    options = root.Deserialize<RecordingOptions>(SettingsJsonOptions);
                }

                if (options is not null)
                {
                    ValidateOptions(options);
                    return options;
                }

                throw new JsonException("The settings file did not contain recording options.");
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load settings file from {Path}; falling back to defaults.", _settingsFilePath);
        }

        return GetDefaultOptions();
    }

    public async Task SaveSettingsAsync(RecordingOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ValidateOptions(options);

        await _saveGate.WaitAsync(ct).ConfigureAwait(false);
        string? tempPath = null;
        try
        {
            var json = JsonSerializer.Serialize(
                new SettingsDocument(CurrentSchemaVersion, options),
                SettingsJsonOptions);

            var directory = Path.GetDirectoryName(_settingsFilePath)!;
            Directory.CreateDirectory(directory);
            tempPath = Path.Combine(
                directory,
                $".{Path.GetFileName(_settingsFilePath)}.{Guid.NewGuid():N}.tmp");

            await File.WriteAllTextAsync(tempPath, json, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            // The unique temporary sibling keeps concurrent writers independent; the same-directory rename
            // prevents readers from ever observing a partially written JSON file.
            File.Move(tempPath, _settingsFilePath, overwrite: true);
            tempPath = null;

            _logger.LogInformation("Settings saved atomically to {Path}.", _settingsFilePath);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save settings file to {Path}.", _settingsFilePath);
            throw;
        }
        finally
        {
            if (tempPath is not null)
            {
                TryDeleteTemporaryFile(tempPath);
            }

            _saveGate.Release();
        }
    }

    public static RecordingOptions GetDefaultOptions()
    {
        var defaultVideos = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "KING Recorder");
        Directory.CreateDirectory(defaultVideos);

        return new RecordingOptions(
            Mode: CaptureMode.FullScreen,
            TargetDisplay: null,
            TargetWindow: null,
            CustomRegion: null,
            WebcamSettings: new WebcamOverlaySettings(
                IsEnabled: false,
                Shape: WebcamShape.RoundedRectangle,
                Corner: CornerPlacement.BottomRight,
                CustomPosition: null,
                SizePercent: 24,
                BorderWidth: 2,
                BorderColor: "#D4AF37"
            ),
            CaptureMicrophone: false,
            MicrophoneDeviceId: null,
            MicrophoneVolume: 0.85f,
            CaptureSystemAudio: false,
            SystemAudioVolume: 0.90f,
            FrameRate: VideoFrameRate.Fps60,
            Quality: VideoQuality.High,
            OutputDirectory: defaultVideos
        );
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.TryGetProperty(name, out value))
        {
            return true;
        }

        var camelCaseName = char.ToLowerInvariant(name[0]) + name[1..];
        return element.TryGetProperty(camelCaseName, out value);
    }

    private static void ValidateOptions(RecordingOptions options)
    {
        if (!Enum.IsDefined(options.Mode))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Capture mode is not supported.");
        }

        if (!Enum.IsDefined(options.FrameRate))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Frame rate is not supported.");
        }

        if (!Enum.IsDefined(options.Quality))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Video quality is not supported.");
        }

        if (options.WebcamSettings is null)
        {
            throw new ArgumentException("Webcam settings cannot be null.", nameof(options));
        }

        if (!Enum.IsDefined(options.WebcamSettings.Shape) || !Enum.IsDefined(options.WebcamSettings.Corner))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Webcam shape or placement is not supported.");
        }

        if (options.WebcamSettings.SizePercent is < 10 or > 50)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Webcam size must be between 10 and 50 percent.");
        }

        if (options.WebcamSettings.BorderWidth is < 0 or > 16)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Webcam border width must be between 0 and 16 pixels.");
        }

        if (float.IsNaN(options.MicrophoneVolume) || float.IsInfinity(options.MicrophoneVolume) || options.MicrophoneVolume is < 0f or > 1f)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Microphone volume must be a finite number between 0.0 and 1.0.");
        }

        if (float.IsNaN(options.SystemAudioVolume) || float.IsInfinity(options.SystemAudioVolume) || options.SystemAudioVolume is < 0f or > 1f)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "System audio volume must be a finite number between 0.0 and 1.0.");
        }

        if (string.IsNullOrWhiteSpace(options.OutputDirectory))
        {
            throw new ArgumentException("Output directory cannot be empty.", nameof(options));
        }

        if (options.CountdownSeconds is < 0 or > 30)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Countdown must be between 0 and 30 seconds.");
        }

        if (options.CustomRegion is { } region
            && (region.Width <= 0 || region.Height <= 0 || double.IsNaN(region.DpiScale) || double.IsInfinity(region.DpiScale) || region.DpiScale <= 0))
        {
            throw new ArgumentException("Custom capture region dimensions and DPI scale must be positive.", nameof(options));
        }

        if (string.IsNullOrWhiteSpace(options.Language) || (options.Language != "en" && options.Language != "ar"))
        {
            throw new ArgumentException("Language must be either 'en' or 'ar'.", nameof(options));
        }

        ValidateHotkey(options.HotkeyRecord, nameof(options.HotkeyRecord));
        ValidateHotkey(options.HotkeyPause, nameof(options.HotkeyPause));
        ValidateHotkey(options.HotkeyScreenshot, nameof(options.HotkeyScreenshot));
    }

    private static void ValidateHotkey(string? value, string parameterName)
    {
        if (!HotkeyGesture.TryParse(value, out _, out var error))
        {
            throw new ArgumentException($"Invalid global shortcut: {error}", parameterName);
        }
    }

    private void TryDeleteTemporaryFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "Could not remove temporary settings file {Path}.", path);
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "Could not remove temporary settings file {Path}.", path);
        }
    }

    private sealed record SettingsDocument(int SchemaVersion, RecordingOptions Options);
}
