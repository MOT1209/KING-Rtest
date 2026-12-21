using System;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Logging.Abstractions;
using KINGRecorder.Infrastructure.Library;
using Xunit;

namespace KINGRecorder.Infrastructure.Tests.Library;

public sealed class RecordingLibraryTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "king_rec_library_tests", Guid.NewGuid().ToString("N"));
    private readonly RecordingLibrary _library = new(NullLogger<RecordingLibrary>.Instance);

    public RecordingLibraryTests()
    {
        Directory.CreateDirectory(_directory);
    }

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
    public void List_ReturnsFinishedRecordingsAndScreenshots_NewestFirst()
    {
        var video = Path.Combine(_directory, "KING_Recording_1.mp4");
        File.WriteAllBytes(video, Mp4DurationReaderTests.BuildMp4(1000, 5000));
        File.SetCreationTimeUtc(video, DateTime.UtcNow.AddMinutes(-5));

        var image = Path.Combine(_directory, "KING_Screenshot_1.png");
        File.WriteAllBytes(image, new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        File.SetCreationTimeUtc(image, DateTime.UtcNow);

        File.WriteAllBytes(Path.Combine(_directory, "unfinished.mp4"), new byte[] { 0, 0, 0, 8, (byte)'f', (byte)'r', (byte)'e', (byte)'e' });
        File.WriteAllText(Path.Combine(_directory, "notes.txt"), "ignored");

        var items = _library.List(_directory);

        Assert.Equal(new[] { "KING_Screenshot_1", "KING_Recording_1" }, items.Select(i => i.Title));
        Assert.True(items[0].IsScreenshot);
        Assert.Equal(TimeSpan.FromSeconds(5), items[1].Duration);
    }

    [Fact]
    public void List_MissingDirectory_IsEmpty()
    {
        Assert.Empty(_library.List(Path.Combine(_directory, "missing")));
    }

    [Fact]
    public void Delete_RemovesTheFile_ButRefusesOtherFileTypes()
    {
        var image = Path.Combine(_directory, "shot.png");
        File.WriteAllBytes(image, new byte[] { 1 });
        var item = _library.List(_directory).Single();

        _library.Delete(item, _directory);
        Assert.False(File.Exists(image));

        var text = Path.Combine(_directory, "keep.txt");
        File.WriteAllText(text, "x");
        Assert.Throws<InvalidOperationException>(() => _library.Delete(item with { FilePath = text }, _directory));
        Assert.True(File.Exists(text));
    }

    [Fact]
    public void Delete_RefusesLibraryExtensionsOutsideTheConfiguredDirectory()
    {
        var outside = Path.Combine(Path.GetTempPath(), $"king_rec_outside_{Guid.NewGuid():N}.png");
        File.WriteAllBytes(outside, new byte[] { 1 });

        try
        {
            var item = new RecordingItem(
                Guid.NewGuid(),
                "outside",
                Path.GetFileName(outside),
                outside,
                TimeSpan.Zero,
                1,
                DateTime.UtcNow,
                string.Empty,
                0,
                IsScreenshot: true);

            Assert.Throws<InvalidOperationException>(() => _library.Delete(item, _directory));
            Assert.True(File.Exists(outside));
        }
        finally
        {
            File.Delete(outside);
        }
    }

    [Theory]
    [InlineData(512, "512 B")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(10_485_760, "10 MB")]
    public void FormatSize_UsesBinaryUnits(long bytes, string expected)
    {
        Assert.Equal(expected, RecordingLibrary.FormatSize(bytes));
    }
}
