using System;
using System.Diagnostics;
using KINGRecorder.Core.Timing;
using Xunit;

namespace KINGRecorder.Core.Tests.Timing;

public class SystemClockTests
{
    [Fact]
    public void FromTimestamp_OneFrequencyOfTicks_IsOneSecond()
    {
        Assert.Equal(TimeSpan.FromSeconds(1), SystemClock.FromTimestamp(Stopwatch.Frequency));
    }

    [Fact]
    public void Now_IsMonotonicAndMatchesStopwatchBase()
    {
        var before = SystemClock.FromTimestamp(Stopwatch.GetTimestamp());
        var now = SystemClock.Now;
        var after = SystemClock.FromTimestamp(Stopwatch.GetTimestamp());

        Assert.True(before <= now);
        Assert.True(now <= after);
    }
}
