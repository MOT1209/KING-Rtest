using System;
using System.Buffers.Binary;
using System.IO;

namespace KINGRecorder.Infrastructure.Library;

/// <summary>
/// Reads the presentation duration of an MP4 file from its <c>moov/mvhd</c> box without decoding anything.
/// </summary>
public static class Mp4DurationReader
{
    /// <summary>Returns the duration, or <c>null</c> when the file has no readable <c>mvhd</c> (incomplete or not MP4).</summary>
    public static TimeSpan? TryRead(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return TryRead(stream);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static TimeSpan? TryRead(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var moov = FindBox(stream, 0, stream.Length, "moov");
        if (moov is not { } moovBox)
        {
            return null;
        }

        var mvhd = FindBox(stream, moovBox.BodyStart, moovBox.End, "mvhd");
        if (mvhd is not { } mvhdBox)
        {
            return null;
        }

        stream.Position = mvhdBox.BodyStart;
        Span<byte> header = stackalloc byte[32];
        if (stream.Read(header) < 20)
        {
            return null;
        }

        var version = header[0];
        uint timescale;
        ulong duration;
        if (version == 1)
        {
            // version(1) flags(3) creation(8) modification(8) timescale(4) duration(8)
            timescale = BinaryPrimitives.ReadUInt32BigEndian(header[20..]);
            duration = BinaryPrimitives.ReadUInt64BigEndian(header[24..]);
        }
        else
        {
            // version(1) flags(3) creation(4) modification(4) timescale(4) duration(4)
            timescale = BinaryPrimitives.ReadUInt32BigEndian(header[12..]);
            duration = BinaryPrimitives.ReadUInt32BigEndian(header[16..]);
        }

        if (timescale == 0)
        {
            return null;
        }

        return TimeSpan.FromSeconds((double)duration / timescale);
    }

    private static (long BodyStart, long End)? FindBox(Stream stream, long start, long end, string type)
    {
        Span<byte> header = stackalloc byte[16];
        var position = start;
        while (position + 8 <= end)
        {
            stream.Position = position;
            if (stream.Read(header[..8]) < 8)
            {
                return null;
            }

            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            var headerLength = 8;
            if (size == 1)
            {
                if (stream.Read(header.Slice(8, 8)) < 8)
                {
                    return null;
                }

                size = (long)BinaryPrimitives.ReadUInt64BigEndian(header[8..]);
                headerLength = 16;
            }
            else if (size == 0)
            {
                size = end - position;
            }

            if (size < headerLength || position + size > end)
            {
                return null;
            }

            if (header[4] == type[0] && header[5] == type[1] && header[6] == type[2] && header[7] == type[3])
            {
                return (position + headerLength, position + size);
            }

            position += size;
        }

        return null;
    }
}
