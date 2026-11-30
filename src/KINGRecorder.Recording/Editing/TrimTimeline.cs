using System;

namespace KINGRecorder.Recording.Editing;

/// <summary>
/// Decides which compressed samples a trim keeps and where they land in the new file.
/// </summary>
/// <remarks>
/// Without re-encoding, video can only start on a key frame, so the cut begins at the first video sample after the
/// seek (the key frame at or before the requested start). That sample's time becomes zero; audio before it is
/// dropped, and every stream stops at the requested end.
/// </remarks>
public sealed class TrimTimeline
{
    private readonly long _end;

    public TrimTimeline(TimeSpan end)
    {
        _end = end.Ticks;
    }

    /// <summary>The source time that maps to zero, once the first video sample was seen.</summary>
    public long? Origin { get; private set; }

    /// <summary>
    /// Maps a sample. Returns false when it must be dropped; <paramref name="pending"/> is true when the sample comes
    /// before the origin is known (audio read ahead of the first video frame) and should be retried later.
    /// </summary>
    public bool TryMap(long sourceTime, bool isVideo, out long fileTime, out bool pending)
    {
        fileTime = 0;
        pending = false;

        if (Origin is null)
        {
            if (!isVideo)
            {
                pending = true;
                return false;
            }

            Origin = sourceTime;
        }

        if (sourceTime < Origin.Value || sourceTime > _end)
        {
            return false;
        }

        fileTime = sourceTime - Origin.Value;
        return true;
    }

    /// <summary>True once <paramref name="sourceTime"/> is past the end of the cut.</summary>
    public bool IsPastEnd(long sourceTime) => sourceTime > _end;
}
