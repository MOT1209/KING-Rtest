using System;
using System.IO;
using KINGRecorder.Recording.Editing;
using Xunit;

namespace KINGRecorder.Recording.Tests.Pipeline;

public class TrimTimelineTests
{
    private static long S(double seconds) => TimeSpan.FromSeconds(seconds).Ticks;

    [Fact]
    public void FirstVideoSample_BecomesTheOrigin()
    {
        var timeline = new TrimTimeline(TimeSpan.FromSeconds(20));

        Assert.True(timeline.TryMap(S(8), isVideo: true, out var first, out _));
        Assert.Equal(0, first);
        Assert.True(timeline.TryMap(S(9.5), isVideo: false, out var audio, out _));
        Assert.Equal(S(1.5), audio);
    }

    [Fact]
    public void AudioBeforeTheFirstVideoSample_IsHeldThenPlacedOrDropped()
    {
        var timeline = new TrimTimeline(TimeSpan.FromSeconds(20));

        Assert.False(timeline.TryMap(S(7.9), isVideo: false, out _, out var pending));
        Assert.True(pending);

        timeline.TryMap(S(8), isVideo: true, out _, out _);

        Assert.False(timeline.TryMap(S(7.9), isVideo: false, out _, out var stillPending));
        Assert.False(stillPending);
        Assert.True(timeline.TryMap(S(8.1), isVideo: false, out var placed, out _));
        Assert.Equal(S(0.1), placed);
    }

    [Fact]
    public void SamplesAfterTheEnd_AreDropped()
    {
        var timeline = new TrimTimeline(TimeSpan.FromSeconds(10));
        timeline.TryMap(S(5), isVideo: true, out _, out _);

        Assert.False(timeline.TryMap(S(10.1), isVideo: true, out _, out _));
        Assert.True(timeline.IsPastEnd(S(10.1)));
    }

    [Fact]
    public void UniquePath_AddsASuffixAndAvoidsCollisions()
    {
        var directory = Path.Combine(Path.GetTempPath(), "king_rec_trim_tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var source = Path.Combine(directory, "KING_Recording.mp4");
            var first = MediaFoundationEditor.UniquePath(source, "_trim", ".mp4");
            Assert.Equal(Path.Combine(directory, "KING_Recording_trim.mp4"), first);

            File.WriteAllText(first, "x");
            Assert.Equal(Path.Combine(directory, "KING_Recording_trim (2).mp4"), MediaFoundationEditor.UniquePath(source, "_trim", ".mp4"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
