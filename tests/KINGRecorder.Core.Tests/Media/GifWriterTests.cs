using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KINGRecorder.Core.Media;
using Xunit;

namespace KINGRecorder.Core.Tests.Media;

public class GifWriterTests
{
    [Fact]
    public void Lzw_RoundTripsThroughAReferenceDecoder()
    {
        var random = new Random(42);
        var data = Enumerable.Range(0, 20_000).Select(i => (byte)(i % 7 == 0 ? random.Next(256) : (i / 50) % 251)).ToArray();

        var encoded = GifWriter.LzwEncode(data, 8);

        Assert.Equal(data, LzwDecode(encoded, 8));
    }

    [Fact]
    public void Lzw_SingleSymbolAndEmptyInput()
    {
        Assert.Equal(new byte[] { 7 }, LzwDecode(GifWriter.LzwEncode(new byte[] { 7 }, 8), 8));
        Assert.Empty(LzwDecode(GifWriter.LzwEncode(Array.Empty<byte>(), 8), 8));
    }

    [Fact]
    public void Gif_HasHeaderLoopExtensionFramesAndTrailer()
    {
        using var stream = new MemoryStream();
        using (var gif = new GifWriter(stream, 4, 2, leaveOpen: true))
        {
            var frame = new CapturedImage(4, 2, Enumerable.Repeat((byte)128, 4 * 2 * 4).ToArray());
            gif.AddFrame(frame, TimeSpan.FromMilliseconds(100));
            gif.AddFrame(frame, TimeSpan.FromMilliseconds(100));
            Assert.Equal(2, gif.FrameCount);
        }

        var bytes = stream.ToArray();
        Assert.Equal("GIF89a", System.Text.Encoding.ASCII.GetString(bytes, 0, 6));
        Assert.Equal(4, bytes[6] | (bytes[7] << 8));
        Assert.Equal(2, bytes[8] | (bytes[9] << 8));
        Assert.Contains("NETSCAPE2.0", System.Text.Encoding.ASCII.GetString(bytes));
        Assert.Equal(0x3B, bytes[^1]);
        Assert.Equal(2, CountSequence(bytes, new byte[] { 0x21, 0xF9, 0x04, 0x00, 10, 0 }));
    }

    [Fact]
    public void Quantize_MapsPrimaryColoursToTheirPaletteEntries()
    {
        var frame = new CapturedImage(2, 1, new byte[] { 0, 0, 255, 255, 255, 255, 255, 255 });

        var indices = GifWriter.Quantize(frame);

        Assert.Equal((255, 0, 0), GifWriter.PaletteColor(indices[0]));
        Assert.Equal((255, 255, 255), GifWriter.PaletteColor(indices[1]));
    }

    [Fact]
    public void AddFrame_WithTheWrongSize_Throws()
    {
        using var gif = new GifWriter(new MemoryStream(), 4, 4);

        Assert.Throws<ArgumentException>(() => gif.AddFrame(new CapturedImage(2, 2, new byte[16]), TimeSpan.FromMilliseconds(100)));
    }

    private static int CountSequence(byte[] data, byte[] sequence)
    {
        var count = 0;
        for (var i = 0; i <= data.Length - sequence.Length; i++)
        {
            if (data.AsSpan(i, sequence.Length).SequenceEqual(sequence))
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>Straightforward GIF LZW decoder used only to verify the encoder.</summary>
    private static byte[] LzwDecode(byte[] data, int minimumCodeSize)
    {
        var clear = 1 << minimumCodeSize;
        var end = clear + 1;
        var output = new List<byte>();
        var table = new List<byte[]>();
        var codeSize = minimumCodeSize + 1;
        var bitBuffer = 0;
        var bitCount = 0;
        var position = 0;
        byte[]? previous = null;

        void Reset()
        {
            table.Clear();
            for (var i = 0; i < clear; i++)
            {
                table.Add(new[] { (byte)i });
            }

            table.Add(Array.Empty<byte>());
            table.Add(Array.Empty<byte>());
            codeSize = minimumCodeSize + 1;
            previous = null;
        }

        Reset();
        while (true)
        {
            while (bitCount < codeSize && position < data.Length)
            {
                bitBuffer |= data[position++] << bitCount;
                bitCount += 8;
            }

            if (bitCount < codeSize)
            {
                break;
            }

            var code = bitBuffer & ((1 << codeSize) - 1);
            bitBuffer >>= codeSize;
            bitCount -= codeSize;

            if (code == clear)
            {
                Reset();
                continue;
            }

            if (code == end)
            {
                break;
            }

            byte[] entry;
            if (code < table.Count)
            {
                entry = table[code];
            }
            else
            {
                entry = previous!.Concat(new[] { previous![0] }).ToArray();
            }

            output.AddRange(entry);
            if (previous is not null && table.Count < 4096)
            {
                table.Add(previous.Concat(new[] { entry[0] }).ToArray());
                if (table.Count == (1 << codeSize) && codeSize < 12)
                {
                    codeSize++;
                }
            }

            previous = entry;
        }

        return output.ToArray();
    }
}

public class ImageScalerTests
{
    [Fact]
    public void FitWidth_KeepsAspect()
    {
        Assert.Equal((640, 360), ImageScaler.FitWidth(1920, 1080, 640));
        Assert.Equal((320, 200), ImageScaler.FitWidth(320, 200, 640));
    }

    [Fact]
    public void Resize_AveragesTheCoveredPixels()
    {
        // 2x1: black and white -> 1x1 grey.
        var source = new CapturedImage(2, 1, new byte[] { 0, 0, 0, 255, 255, 255, 255, 255 });

        var result = ImageScaler.Resize(source, 1, 1);

        Assert.Equal(new byte[] { 127, 127, 127, 255 }, result.Bgra);
    }
}
