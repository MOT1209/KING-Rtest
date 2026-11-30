using System;
using System.Collections.Generic;
using System.IO;

namespace KINGRecorder.Core.Media;

/// <summary>
/// Dependency-free animated GIF89a encoder. Frames are BGRA images of equal size; colours are mapped to a fixed
/// 6×7×6 palette with 4×4 ordered dithering, which needs no per-frame analysis and keeps gradients smooth.
/// </summary>
public sealed class GifWriter : IDisposable
{
    private static readonly byte[] Palette = BuildPalette();
    private static readonly int[,] Bayer =
    {
        { 0, 8, 2, 10 },
        { 12, 4, 14, 6 },
        { 3, 11, 1, 9 },
        { 15, 7, 13, 5 },
    };

    private readonly Stream _output;
    private readonly bool _leaveOpen;
    private bool _headerWritten;
    private bool _finished;

    public GifWriter(Stream output, int width, int height, bool leaveOpen = false)
    {
        _output = output ?? throw new ArgumentNullException(nameof(output));
        if (width <= 0 || width > ushort.MaxValue || height <= 0 || height > ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "GIF dimensions must be between 1 and 65535.");
        }

        Width = width;
        Height = height;
        _leaveOpen = leaveOpen;
    }

    public int Width { get; }

    public int Height { get; }

    public int FrameCount { get; private set; }

    /// <summary>Adds a frame shown for <paramref name="delay"/> (GIF resolution is 10 ms).</summary>
    public void AddFrame(CapturedImage frame, TimeSpan delay)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.Width != Width || frame.Height != Height)
        {
            throw new ArgumentException($"Frames must be {Width}x{Height}.", nameof(frame));
        }

        if (_finished)
        {
            throw new InvalidOperationException("The GIF is already finished.");
        }

        if (!_headerWritten)
        {
            WriteHeader();
            _headerWritten = true;
        }

        // Graphic control extension: frame delay in hundredths of a second.
        var hundredths = (ushort)Math.Clamp((int)Math.Round(delay.TotalMilliseconds / 10), 2, ushort.MaxValue);
        _output.Write(new byte[] { 0x21, 0xF9, 0x04, 0x00, (byte)(hundredths & 0xFF), (byte)(hundredths >> 8), 0x00, 0x00 });

        // Image descriptor: full frame, no local palette.
        _output.WriteByte(0x2C);
        WriteUInt16(0);
        WriteUInt16(0);
        WriteUInt16((ushort)Width);
        WriteUInt16((ushort)Height);
        _output.WriteByte(0x00);

        var indices = Quantize(frame);
        _output.WriteByte(8); // LZW minimum code size
        WriteSubBlocks(LzwEncode(indices, 8));
        FrameCount++;
    }

    /// <summary>Writes the trailer. Called by <see cref="Dispose"/> when not called explicitly.</summary>
    public void Finish()
    {
        if (_finished)
        {
            return;
        }

        if (!_headerWritten)
        {
            WriteHeader();
            _headerWritten = true;
        }

        _output.WriteByte(0x3B);
        _output.Flush();
        _finished = true;
    }

    public void Dispose()
    {
        Finish();
        if (!_leaveOpen)
        {
            _output.Dispose();
        }
    }

    /// <summary>Maps BGRA pixels to palette indices with ordered dithering.</summary>
    public static byte[] Quantize(CapturedImage frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var indices = new byte[frame.Width * frame.Height];
        for (var y = 0; y < frame.Height; y++)
        {
            for (var x = 0; x < frame.Width; x++)
            {
                var offset = (y * frame.Stride) + (x * 4);
                var threshold = (Bayer[y & 3, x & 3] / 16.0) - 0.5;
                var r = Level(frame.Bgra[offset + 2], 6, threshold);
                var g = Level(frame.Bgra[offset + 1], 7, threshold);
                var b = Level(frame.Bgra[offset], 6, threshold);
                indices[(y * frame.Width) + x] = (byte)((r * 42) + (g * 6) + b);
            }
        }

        return indices;
    }

    private static int Level(byte value, int levels, double threshold)
    {
        var scaled = (value / 255.0 * (levels - 1)) + (threshold * 0.9);
        return Math.Clamp((int)Math.Round(scaled), 0, levels - 1);
    }

    private static byte[] BuildPalette()
    {
        var palette = new byte[256 * 3];
        for (var r = 0; r < 6; r++)
        {
            for (var g = 0; g < 7; g++)
            {
                for (var b = 0; b < 6; b++)
                {
                    var index = ((r * 42) + (g * 6) + b) * 3;
                    palette[index] = (byte)Math.Round(r * 255.0 / 5);
                    palette[index + 1] = (byte)Math.Round(g * 255.0 / 6);
                    palette[index + 2] = (byte)Math.Round(b * 255.0 / 5);
                }
            }
        }

        return palette;
    }

    /// <summary>The RGB triple of palette entry <paramref name="index"/>.</summary>
    public static (byte R, byte G, byte B) PaletteColor(int index) =>
        (Palette[index * 3], Palette[(index * 3) + 1], Palette[(index * 3) + 2]);

    private void WriteHeader()
    {
        _output.Write("GIF89a"u8);
        WriteUInt16((ushort)Width);
        WriteUInt16((ushort)Height);
        _output.WriteByte(0xF7); // global palette, 8 bits colour resolution, 256 entries
        _output.WriteByte(0x00); // background colour
        _output.WriteByte(0x00); // pixel aspect
        _output.Write(Palette);

        // NETSCAPE2.0: loop forever.
        _output.Write(new byte[] { 0x21, 0xFF, 0x0B });
        _output.Write("NETSCAPE2.0"u8);
        _output.Write(new byte[] { 0x03, 0x01, 0x00, 0x00, 0x00 });
    }

    private void WriteUInt16(ushort value)
    {
        _output.WriteByte((byte)(value & 0xFF));
        _output.WriteByte((byte)(value >> 8));
    }

    private void WriteSubBlocks(byte[] data)
    {
        for (var offset = 0; offset < data.Length; offset += 255)
        {
            var length = Math.Min(255, data.Length - offset);
            _output.WriteByte((byte)length);
            _output.Write(data, offset, length);
        }

        _output.WriteByte(0x00);
    }

    /// <summary>GIF variable-length LZW compression (codes up to 12 bits, clear code on a full table).</summary>
    public static byte[] LzwEncode(byte[] indices, int minimumCodeSize)
    {
        ArgumentNullException.ThrowIfNull(indices);
        var clearCode = 1 << minimumCodeSize;
        var endCode = clearCode + 1;
        var output = new List<byte>(indices.Length / 2);
        var bitBuffer = 0;
        var bitCount = 0;
        var codeSize = minimumCodeSize + 1;
        var nextCode = endCode + 1;
        var table = new Dictionary<int, int>();

        void Emit(int code)
        {
            bitBuffer |= code << bitCount;
            bitCount += codeSize;
            while (bitCount >= 8)
            {
                output.Add((byte)(bitBuffer & 0xFF));
                bitBuffer >>= 8;
                bitCount -= 8;
            }
        }

        Emit(clearCode);
        if (indices.Length == 0)
        {
            Emit(endCode);
            if (bitCount > 0)
            {
                output.Add((byte)(bitBuffer & 0xFF));
            }

            return output.ToArray();
        }

        var prefix = (int)indices[0];
        for (var i = 1; i < indices.Length; i++)
        {
            var symbol = indices[i];
            var key = (prefix << 8) | symbol;
            if (table.TryGetValue(key, out var existing))
            {
                prefix = existing;
                continue;
            }

            Emit(prefix);
            if (nextCode < 4096)
            {
                table[key] = nextCode++;
                if (nextCode > (1 << codeSize) && codeSize < 12)
                {
                    codeSize++;
                }
            }
            else
            {
                Emit(clearCode);
                table.Clear();
                codeSize = minimumCodeSize + 1;
                nextCode = endCode + 1;
            }

            prefix = symbol;
        }

        Emit(prefix);
        Emit(endCode);
        if (bitCount > 0)
        {
            output.Add((byte)(bitBuffer & 0xFF));
        }

        return output.ToArray();
    }
}
