using System;
using System.IO;
using Microsoft.Extensions.Logging;
using KINGRecorder.Infrastructure.Logging;
using Xunit;

namespace KINGRecorder.Infrastructure.Tests.Logging;

public sealed class FileLoggerProviderTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "king_rec_log_tests", Guid.NewGuid().ToString("N"));
    private static readonly DateTime Now = new(2026, 11, 30, 14, 5, 6);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Entries_AreWrittenToTheDailyFile_WithLevelCategoryAndException()
    {
        using (var provider = new FileLoggerProvider(_directory, LogLevel.Information, () => Now))
        {
            var logger = provider.CreateLogger("KINGRecorder.Test");
            logger.LogDebug("hidden debug entry");
            logger.LogWarning("Disk is {Percent}% full", 93);
            logger.LogError(new InvalidOperationException("boom"), "Encoder failed");
            provider.Flush(TimeSpan.FromSeconds(5));
        }

        var text = File.ReadAllText(Path.Combine(_directory, "king-20261130.log"));
        Assert.Contains("2026-11-30 14:05:06.000 [WRN] KINGRecorder.Test: Disk is 93% full", text);
        Assert.Contains("[ERR] KINGRecorder.Test: Encoder failed", text);
        Assert.Contains("System.InvalidOperationException: boom", text);
        Assert.DoesNotContain("hidden debug entry", text);
    }

    [Fact]
    public void OnlyTheMostRecentFiles_AreKept()
    {
        Directory.CreateDirectory(_directory);
        for (var day = 1; day <= 10; day++)
        {
            File.WriteAllText(Path.Combine(_directory, $"king-202611{day:00}.log"), "old");
        }

        File.WriteAllText(Path.Combine(_directory, "unrelated.txt"), "keep");

        using var provider = new FileLoggerProvider(_directory);

        var remaining = Directory.GetFiles(_directory, "king-*.log");
        Assert.Equal(FileLoggerProvider.RetainedFiles - 1, remaining.Length);
        Assert.True(File.Exists(Path.Combine(_directory, "king-20261110.log")));
        Assert.False(File.Exists(Path.Combine(_directory, "king-20261101.log")));
        Assert.True(File.Exists(Path.Combine(_directory, "unrelated.txt")));
    }
}
