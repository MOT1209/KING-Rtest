using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using KINGRecorder.Core.Media;
using Xunit;

namespace KINGRecorder.Core.Tests.Media;

public class PngWriterTests
{
    [Fact]
    public void Crc32_MatchesTheReferenceValue()
    {
        Assert.Equal(0xCBF43926u, PngWriter.Crc32(Encoding.ASCII.GetBytes("123456789")));
    }

    [Fact]
    public void Write_ProducesAValidPngWhosePixelsRoundTrip()
    {
        // 2x1 BGRA: pure red, then pure blue.
        var image = new CapturedImage(2, 1, new byte[] { 0, 0, 255, 255, 255, 0, 0, 255 });
        using var stream = new MemoryStream();

        PngWriter.Write(stream, image);
        var png = stream.ToArray();

        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png[..8]);

        var offset = 8;
        byte[]? idat = null;
        var sawEnd = false;
        while (offset < png.Length)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(offset));
            var type = Encoding.ASCII.GetString(png, offset + 4, 4);
            var body = png.AsSpan(offset + 8, length);
            var crc = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset + 8 + length));
            Assert.Equal(PngWriter.Crc32(png.AsSpan(offset + 4, 4 + length)), crc);

            if (type == "IHDR")
            {
                Assert.Equal(2, BinaryPrimitives.ReadInt32BigEndian(body));
                Assert.Equal(1, BinaryPrimitives.ReadInt32BigEndian(body[4..]));
            }
            else if (type == "IDAT")
            {
                idat = body.ToArray();
            }
            else if (type == "IEND")
            {
                sawEnd = true;
            }

            offset += 12 + length;
        }

        Assert.True(sawEnd);
        Assert.NotNull(idat);

        using var zlib = new ZLibStream(new MemoryStream(idat!), CompressionMode.Decompress);
        using var raw = new MemoryStream();
        zlib.CopyTo(raw);
        Assert.Equal(new byte[] { 0, 255, 0, 0, 0, 0, 255 }, raw.ToArray());
    }

    [Fact]
    public void Write_RejectsATooSmallBuffer()
    {
        using var stream = new MemoryStream();

        Assert.Throws<ArgumentException>(() => PngWriter.Write(stream, new CapturedImage(4, 4, new byte[8])));
    }
}
