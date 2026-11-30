using System.Diagnostics;

namespace KINGRecorder.Core.Timing;

/// <summary>
/// The single time base shared by every capture source.
/// </summary>
/// <remarks>
/// Windows.Graphics.Capture stamps frames with <c>SystemRelativeTime</c>, which is the
/// QueryPerformanceCounter value expressed in 100 ns ticks. <see cref="Stopwatch"/> reads the same counter, so
/// audio and video timestamps produced through this clock are directly comparable. The encoder subtracts the
/// session start time from them, which is what keeps the audio and video tracks in sync.
/// </remarks>
public static class SystemClock
{
    /// <summary>The current QPC time as a <see cref="TimeSpan"/> (same base as <c>SystemRelativeTime</c>).</summary>
    public static TimeSpan Now => FromTimestamp(Stopwatch.GetTimestamp());

    /// <summary>Converts a raw <see cref="Stopwatch.GetTimestamp"/> value into the shared time base.</summary>
    public static TimeSpan FromTimestamp(long timestamp) =>
        TimeSpan.FromTicks((long)((double)timestamp * TimeSpan.TicksPerSecond / Stopwatch.Frequency));
}
