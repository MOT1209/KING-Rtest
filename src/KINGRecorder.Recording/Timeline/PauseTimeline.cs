using System;
using System.Collections.Generic;

namespace KINGRecorder.Recording.Timeline;

/// <summary>
/// Maps capture timestamps onto the timeline of the output file, removing paused intervals.
/// </summary>
/// <remarks>
/// Samples are stamped when they were captured, but some arrive late (the audio mixer runs ~100 ms behind real
/// time). Mapping by timestamp instead of by arrival keeps the audio captured just before a pause, drops whatever
/// was captured while paused, and shifts everything after a resume back by the paused duration, so the file
/// has no gap. The class is not thread-safe; the encoder calls it under its lock.
/// </remarks>
public sealed class PauseTimeline
{
    private readonly List<(TimeSpan Start, TimeSpan End)> _closedPauses = new();
    private TimeSpan? _openPauseStart;

    public PauseTimeline(TimeSpan origin)
    {
        Origin = origin;
    }

    /// <summary>The capture time that maps to zero in the file.</summary>
    public TimeSpan Origin { get; }

    public bool IsPaused => _openPauseStart is not null;

    /// <summary>Total paused time so far, including an open pause up to <paramref name="now"/>.</summary>
    public TimeSpan PausedDuration(TimeSpan now)
    {
        var total = TimeSpan.Zero;
        foreach (var (start, end) in _closedPauses)
        {
            total += end - start;
        }

        if (_openPauseStart is { } open && now > open)
        {
            total += now - open;
        }

        return total;
    }

    public void Pause(TimeSpan at)
    {
        if (_openPauseStart is not null)
        {
            throw new InvalidOperationException("The timeline is already paused.");
        }

        _openPauseStart = at;
    }

    public void Resume(TimeSpan at)
    {
        if (_openPauseStart is not { } start)
        {
            throw new InvalidOperationException("The timeline is not paused.");
        }

        _closedPauses.Add((start, at < start ? start : at));
        _openPauseStart = null;
    }

    /// <summary>
    /// Maps a capture timestamp to file time. Returns false for samples captured before the origin or inside a pause.
    /// </summary>
    public bool TryMap(TimeSpan captureTime, out TimeSpan fileTime)
    {
        fileTime = TimeSpan.Zero;
        if (captureTime < Origin)
        {
            return false;
        }

        if (_openPauseStart is { } open && captureTime >= open)
        {
            return false;
        }

        var shift = TimeSpan.Zero;
        foreach (var (start, end) in _closedPauses)
        {
            if (captureTime >= end)
            {
                shift += end - start;
            }
            else if (captureTime >= start)
            {
                return false;
            }
        }

        fileTime = captureTime - Origin - shift;
        return true;
    }
}
