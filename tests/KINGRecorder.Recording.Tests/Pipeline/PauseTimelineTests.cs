using System;
using KINGRecorder.Recording.Timeline;
using Xunit;

namespace KINGRecorder.Recording.Tests.Pipeline;

public class PauseTimelineTests
{
    private static readonly TimeSpan Origin = TimeSpan.FromSeconds(100);

    private static TimeSpan At(double seconds) => Origin + TimeSpan.FromSeconds(seconds);

    [Fact]
    public void WithoutPauses_MapsRelativeToTheOrigin()
    {
        var timeline = new PauseTimeline(Origin);

        Assert.True(timeline.TryMap(At(2.5), out var fileTime));
        Assert.Equal(TimeSpan.FromSeconds(2.5), fileTime);
        Assert.False(timeline.TryMap(Origin - TimeSpan.FromMilliseconds(1), out _));
    }

    [Fact]
    public void SamplesInsideAPause_AreDropped_AndLaterSamplesAreShiftedBack()
    {
        var timeline = new PauseTimeline(Origin);
        timeline.Pause(At(10));
        timeline.Resume(At(14));

        Assert.True(timeline.TryMap(At(9.9), out var before));
        Assert.Equal(TimeSpan.FromSeconds(9.9), before);
        Assert.False(timeline.TryMap(At(12), out _));
        Assert.True(timeline.TryMap(At(15), out var after));
        Assert.Equal(TimeSpan.FromSeconds(11), after);
    }

    [Fact]
    public void WhilePaused_LateSamplesFromBeforeThePauseAreKept()
    {
        // The audio mixer delivers blocks ~100 ms late; a block captured before the pause must survive.
        var timeline = new PauseTimeline(Origin);
        timeline.Pause(At(10));

        Assert.True(timeline.IsPaused);
        Assert.True(timeline.TryMap(At(9.95), out _));
        Assert.False(timeline.TryMap(At(10.05), out _));
    }

    [Fact]
    public void MultiplePauses_Accumulate()
    {
        var timeline = new PauseTimeline(Origin);
        timeline.Pause(At(5));
        timeline.Resume(At(7));
        timeline.Pause(At(10));
        timeline.Resume(At(13));

        Assert.True(timeline.TryMap(At(20), out var fileTime));
        Assert.Equal(TimeSpan.FromSeconds(15), fileTime);
        Assert.Equal(TimeSpan.FromSeconds(5), timeline.PausedDuration(At(20)));
    }

    [Fact]
    public void InvalidTransitions_Throw()
    {
        var timeline = new PauseTimeline(Origin);

        Assert.Throws<InvalidOperationException>(() => timeline.Resume(At(1)));
        timeline.Pause(At(1));
        Assert.Throws<InvalidOperationException>(() => timeline.Pause(At(2)));
    }
}
