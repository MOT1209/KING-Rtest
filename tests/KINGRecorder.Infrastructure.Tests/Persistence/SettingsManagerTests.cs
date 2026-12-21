using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using KINGRecorder.Core.Enums;
using KINGRecorder.Core.Models;
using KINGRecorder.Infrastructure;

namespace KINGRecorder.Infrastructure.Tests.Persistence;

public class SettingsManagerTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), "king_rec_settings_tests", Guid.NewGuid().ToString("N"));
    private readonly string _tempFilePath;

    public SettingsManagerTests()
    {
        Directory.CreateDirectory(_tempDirectory);
        _tempFilePath = Path.Combine(_tempDirectory, "settings.json");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task LoadSettings_WhenFileMissing_ReturnsDefaultOptions()
    {
        var manager = new SettingsManager(NullLogger<SettingsManager>.Instance, _tempFilePath);
        var options = await manager.LoadSettingsAsync();

        Assert.NotNull(options);
        Assert.False(options.WebcamSettings.IsEnabled);
        Assert.False(options.CaptureMicrophone);
        Assert.False(options.CaptureSystemAudio);
        Assert.Equal(VideoFrameRate.Fps60, options.FrameRate);
    }

    [Fact]
    public async Task SaveAndLoadSettings_RoundtripsSuccessfully()
    {
        var manager = new SettingsManager(NullLogger<SettingsManager>.Instance, _tempFilePath);
        var original = await manager.LoadSettingsAsync();

        var modified = original with
        {
            FrameRate = VideoFrameRate.Fps30,
            MicrophoneVolume = 0.5f
        };

        await manager.SaveSettingsAsync(modified);
        var loaded = await manager.LoadSettingsAsync();

        Assert.Equal(VideoFrameRate.Fps30, loaded.FrameRate);
        Assert.Equal(0.5f, loaded.MicrophoneVolume);
    }

    [Fact]
    public async Task LoadSettings_UnversionedFile_MigratesThePreviousFormat()
    {
        var legacy = SettingsManager.GetDefaultOptions() with { CaptureMicrophone = true };
        var legacyJson = JsonSerializer.Serialize(legacy);
        await File.WriteAllTextAsync(_tempFilePath, legacyJson[..^1] + ",\"Resolution\":2,\"Acceleration\":0}");

        var manager = new SettingsManager(NullLogger<SettingsManager>.Instance, _tempFilePath);
        var loaded = await manager.LoadSettingsAsync();

        Assert.True(loaded.CaptureMicrophone);
        Assert.False(loaded.CaptureSystemAudio);
    }

    [Fact]
    public async Task SaveSettings_WritesVersionedJsonAndLeavesNoTemporaryFile()
    {
        var manager = new SettingsManager(NullLogger<SettingsManager>.Instance, _tempFilePath);
        var options = await manager.LoadSettingsAsync();

        await manager.SaveSettingsAsync(options);

        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(_tempFilePath));
        Assert.Equal(1, document.RootElement.GetProperty("SchemaVersion").GetInt32());
        Assert.True(document.RootElement.TryGetProperty("Options", out _));
        Assert.Empty(Directory.GetFiles(_tempDirectory, "*.tmp"));
    }

    [Fact]
    public async Task LoadSettings_WhenCancelled_PropagatesCancellation()
    {
        await File.WriteAllTextAsync(_tempFilePath, JsonSerializer.Serialize(SettingsManager.GetDefaultOptions()));
        var manager = new SettingsManager(NullLogger<SettingsManager>.Instance, _tempFilePath);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.LoadSettingsAsync(cancellation.Token));
    }

    [Fact]
    public async Task SaveSettings_WhenCancelled_PreservesTheCurrentFile()
    {
        var manager = new SettingsManager(NullLogger<SettingsManager>.Instance, _tempFilePath);
        var options = await manager.LoadSettingsAsync();
        await manager.SaveSettingsAsync(options);
        var before = await File.ReadAllTextAsync(_tempFilePath);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.SaveSettingsAsync(options, cancellation.Token));

        Assert.Equal(before, await File.ReadAllTextAsync(_tempFilePath));
        Assert.Empty(Directory.GetFiles(_tempDirectory, "*.tmp"));
    }

    [Fact]
    public async Task SaveSettings_WithInvalidVolume_ThrowsArgumentOutOfRange()
    {
        var manager = new SettingsManager(NullLogger<SettingsManager>.Instance, _tempFilePath);
        var options = await manager.LoadSettingsAsync();
        var invalid = options with { MicrophoneVolume = 1.5f };

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => manager.SaveSettingsAsync(invalid));
    }

    [Fact]
    public async Task SaveSettings_WithNanOrInfinityVolume_ThrowsArgumentOutOfRange()
    {
        var manager = new SettingsManager(NullLogger<SettingsManager>.Instance, _tempFilePath);
        var options = await manager.LoadSettingsAsync();
        var invalidNan = options with { SystemAudioVolume = float.NaN };
        var invalidInf = options with { MicrophoneVolume = float.PositiveInfinity };

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => manager.SaveSettingsAsync(invalidNan));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => manager.SaveSettingsAsync(invalidInf));
    }

    [Fact]
    public async Task SaveSettings_WithInvalidShortcut_ThrowsArgumentException()
    {
        var manager = new SettingsManager(NullLogger<SettingsManager>.Instance, _tempFilePath);
        var options = await manager.LoadSettingsAsync();

        await Assert.ThrowsAsync<ArgumentException>(() => manager.SaveSettingsAsync(options with { HotkeyRecord = "+++" }));
        Assert.False(File.Exists(_tempFilePath));
    }

    [Fact]
    public async Task LoadSettings_WithUnsupportedSchemaVersion_FallsBackToDefaults()
    {
        var invalid = SettingsManager.GetDefaultOptions() with { CaptureMicrophone = true };
        await File.WriteAllTextAsync(_tempFilePath, JsonSerializer.Serialize(new { SchemaVersion = 99, Options = invalid }));
        var manager = new SettingsManager(NullLogger<SettingsManager>.Instance, _tempFilePath);

        var loaded = await manager.LoadSettingsAsync();

        Assert.False(loaded.CaptureMicrophone);
    }
}
