using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using KINGRecorder.Infrastructure.Library;
using Xunit;

namespace KINGRecorder.Infrastructure.Tests.Library;

public class Mp4DurationReaderTests
{
    /// <summary>Builds ftyp + moov(mvhd) with the given timescale and duration (mvhd version 0).</summary>
    internal static byte[] BuildMp4(uint timescale, uint duration, bool includeMvhd = true)
    {
        using var stream = new MemoryStream();
        WriteBox(stream, "ftyp", Encoding.ASCII.GetBytes("isom\0\0\0\0isomiso2"));

        var mvhd = new byte[100];
        BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(12), timescale);
        BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(16), duration);

        using var moovBody = new MemoryStream();
        WriteBox(moovBody, includeMvhd ? "mvhd" : "free", mvhd);
        WriteBox(stream, "moov", moovBody.ToArray());
        return stream.ToArray();
    }

    private static void WriteBox(Stream stream, string type, byte[] body)
    {
        Span<byte> header = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)(body.Length + 8));
        Encoding.ASCII.GetBytes(type).CopyTo(header[4..]);
        stream.Write(header);
        stream.Write(body);
    }

    [Fact]
    public void TryRead_ReturnsTheMovieHeaderDuration()
    {
        using var stream = new MemoryStream(BuildMp4(timescale: 1000, duration: 83_500));

        Assert.Equal(TimeSpan.FromSeconds(83.5), Mp4DurationReader.TryRead(stream));
    }

    [Fact]
    public void TryRead_WithoutMovieHeader_ReturnsNull()
    {
        using var stream = new MemoryStream(BuildMp4(1000, 1000, includeMvhd: false));

        Assert.Null(Mp4DurationReader.TryRead(stream));
    }

    [Fact]
    public void TryRead_NotAnMp4_ReturnsNull()
    {
        using var stream = new MemoryStream(Encoding.ASCII.GetBytes("this is not a video file at all"));

        Assert.Null(Mp4DurationReader.TryRead(stream));
    }
}
