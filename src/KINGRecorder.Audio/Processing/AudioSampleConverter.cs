using System;
using System.Buffers.Binary;
using KINGRecorder.Core.Interfaces;

namespace KINGRecorder.Audio.Processing;

/// <summary>Describes the raw sample layout a WASAPI client delivers.</summary>
/// <param name="SampleRate">Frames per second.</param>
/// <param name="Channels">Interleaved channel count.</param>
/// <param name="BitsPerSample">Container bits per sample (16, 24 or 32).</param>
/// <param name="IsFloat">True for IEEE float samples, false for signed integer PCM.</param>
public readonly record struct SourceAudioFormat(int SampleRate, int Channels, int BitsPerSample, bool IsFloat)
{
    public int BlockAlign => Channels * (BitsPerSample / 8);
}

/// <summary>
/// Pure, allocation-free conversions between WASAPI buffers and the canonical stereo float / 16-bit PCM layouts.
/// </summary>
public static class AudioSampleConverter
{
    /// <summary>
    /// Decodes <paramref name="source"/> into interleaved stereo float frames written to <paramref name="destination"/>.
    /// Mono is duplicated to both channels; for more than two channels the first two (front left/right) are kept.
    /// Returns the number of frames written.
    /// </summary>
    public static int ToStereoFloat(ReadOnlySpan<byte> source, SourceAudioFormat format, Span<float> destination)
    {
        if (format.Channels <= 0 || format.BlockAlign <= 0)
        {
            return 0;
        }

        var bytesPerSample = format.BitsPerSample / 8;
        var frames = Math.Min(source.Length / format.BlockAlign, destination.Length / 2);

        for (var frame = 0; frame < frames; frame++)
        {
            var frameOffset = frame * format.BlockAlign;
            var left = ReadSample(source.Slice(frameOffset, bytesPerSample), format);
            var right = format.Channels > 1
                ? ReadSample(source.Slice(frameOffset + bytesPerSample, bytesPerSample), format)
                : left;

            destination[frame * 2] = left;
            destination[(frame * 2) + 1] = right;
        }

        return frames;
    }

    /// <summary>Number of stereo frames <see cref="ToStereoFloat"/> produces for <paramref name="byteCount"/> bytes.</summary>
    public static int FrameCount(int byteCount, SourceAudioFormat format) =>
        format.BlockAlign <= 0 ? 0 : byteCount / format.BlockAlign;

    /// <summary>
    /// Converts interleaved float samples to little-endian 16-bit PCM, clamping to [-1, 1]. Returns bytes written.
    /// </summary>
    public static int ToPcm16(ReadOnlySpan<float> samples, Span<byte> destination)
    {
        var count = Math.Min(samples.Length, destination.Length / 2);
        for (var i = 0; i < count; i++)
        {
            var clamped = Math.Clamp(samples[i], -1f, 1f);
            var value = (short)Math.Round(clamped * short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(destination.Slice(i * 2, 2), value);
        }

        return count * 2;
    }

    /// <summary>
    /// Mixes <paramref name="addend"/> scaled by <paramref name="gain"/> into <paramref name="accumulator"/>.
    /// No clamping happens here; <see cref="ToPcm16"/> clamps once at the end.
    /// </summary>
    public static void MixInto(Span<float> accumulator, ReadOnlySpan<float> addend, float gain)
    {
        var count = Math.Min(accumulator.Length, addend.Length);
        for (var i = 0; i < count; i++)
        {
            accumulator[i] += addend[i] * gain;
        }
    }

    /// <summary>Frames of canonical output (<see cref="AudioDataEventArgs.SampleRate"/>) covered by <paramref name="duration"/>.</summary>
    public static long FramesFor(TimeSpan duration) =>
        duration <= TimeSpan.Zero ? 0 : (long)(duration.Ticks * (double)AudioDataEventArgs.SampleRate / TimeSpan.TicksPerSecond);

    private static float ReadSample(ReadOnlySpan<byte> bytes, SourceAudioFormat format)
    {
        if (format.IsFloat)
        {
            return format.BitsPerSample == 64
                ? (float)BinaryPrimitives.ReadDoubleLittleEndian(bytes)
                : BinaryPrimitives.ReadSingleLittleEndian(bytes);
        }

        return format.BitsPerSample switch
        {
            16 => BinaryPrimitives.ReadInt16LittleEndian(bytes) / 32768f,
            24 => ((bytes[2] << 24) | (bytes[1] << 16) | (bytes[0] << 8)) / 2147483648f,
            32 => BinaryPrimitives.ReadInt32LittleEndian(bytes) / 2147483648f,
            8 => (bytes[0] - 128) / 128f,
            _ => 0f,
        };
    }
}
