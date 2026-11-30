using System;
using System.Buffers.Binary;
using KINGRecorder.Audio.Processing;
using Xunit;

namespace KINGRecorder.Recording.Tests.AudioProcessing;

public class AudioSampleConverterTests
{
    [Fact]
    public void ToStereoFloat_Float32Stereo_PassesSamplesThrough()
    {
        var format = new SourceAudioFormat(48000, 2, 32, IsFloat: true);
        var bytes = new byte[16];
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(0), 0.5f);
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(4), -0.25f);
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(8), 1f);
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(12), -1f);

        var output = new float[4];
        var frames = AudioSampleConverter.ToStereoFloat(bytes, format, output);

        Assert.Equal(2, frames);
        Assert.Equal(new[] { 0.5f, -0.25f, 1f, -1f }, output);
    }

    [Fact]
    public void ToStereoFloat_Pcm16Mono_DuplicatesToBothChannels()
    {
        var format = new SourceAudioFormat(44100, 1, 16, IsFloat: false);
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(0), 16384);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(2), -32768);

        var output = new float[4];
        var frames = AudioSampleConverter.ToStereoFloat(bytes, format, output);

        Assert.Equal(2, frames);
        Assert.Equal(new[] { 0.5f, 0.5f, -1f, -1f }, output);
    }

    [Fact]
    public void ToStereoFloat_Float32Surround_KeepsFrontLeftAndRight()
    {
        var format = new SourceAudioFormat(48000, 6, 32, IsFloat: true);
        var bytes = new byte[24];
        for (var channel = 0; channel < 6; channel++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(channel * 4), (channel + 1) / 10f);
        }

        var output = new float[2];
        var frames = AudioSampleConverter.ToStereoFloat(bytes, format, output);

        Assert.Equal(1, frames);
        Assert.Equal(0.1f, output[0], 6);
        Assert.Equal(0.2f, output[1], 6);
    }

    [Fact]
    public void ToStereoFloat_Pcm24_DecodesSignedSamples()
    {
        var format = new SourceAudioFormat(48000, 2, 24, IsFloat: false);

        // 0x400000 = +0.5, 0xC00000 = -0.5 in 24-bit two's complement, little-endian.
        var bytes = new byte[] { 0x00, 0x00, 0x40, 0x00, 0x00, 0xC0 };
        var output = new float[2];

        AudioSampleConverter.ToStereoFloat(bytes, format, output);

        Assert.Equal(0.5f, output[0], 6);
        Assert.Equal(-0.5f, output[1], 6);
    }

    [Fact]
    public void ToPcm16_ClampsAndScales()
    {
        var output = new byte[8];
        var written = AudioSampleConverter.ToPcm16(new[] { 0f, 1f, -1f, 2.5f }, output);

        Assert.Equal(8, written);
        Assert.Equal(0, BinaryPrimitives.ReadInt16LittleEndian(output.AsSpan(0)));
        Assert.Equal(short.MaxValue, BinaryPrimitives.ReadInt16LittleEndian(output.AsSpan(2)));
        Assert.Equal(-short.MaxValue, BinaryPrimitives.ReadInt16LittleEndian(output.AsSpan(4)));
        Assert.Equal(short.MaxValue, BinaryPrimitives.ReadInt16LittleEndian(output.AsSpan(6)));
    }

    [Fact]
    public void MixInto_AddsScaledSamples()
    {
        var accumulator = new[] { 0.25f, -0.25f };

        AudioSampleConverter.MixInto(accumulator, new[] { 0.5f, 0.5f }, 0.5f);

        Assert.Equal(new[] { 0.5f, 0f }, accumulator);
    }

    [Fact]
    public void FramesFor_ConvertsDurationAtFortyEightKilohertz()
    {
        Assert.Equal(48000, AudioSampleConverter.FramesFor(TimeSpan.FromSeconds(1)));
        Assert.Equal(480, AudioSampleConverter.FramesFor(TimeSpan.FromMilliseconds(10)));
        Assert.Equal(0, AudioSampleConverter.FramesFor(TimeSpan.FromSeconds(-1)));
    }
}
