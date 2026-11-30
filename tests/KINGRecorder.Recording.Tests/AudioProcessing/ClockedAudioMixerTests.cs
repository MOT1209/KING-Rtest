using System;
using System.Buffers.Binary;
using System.Linq;
using KINGRecorder.Audio.Processing;
using Xunit;

namespace KINGRecorder.Recording.Tests.AudioProcessing;

public class ClockedAudioMixerTests
{
    private static readonly TimeSpan Start = TimeSpan.FromHours(3);

    private static ClockedAudioMixer CreateMixer(TimeSpan? latency = null) =>
        new(Start, latency ?? TimeSpan.Zero, maxQueued: TimeSpan.FromMilliseconds(500), maxBlock: TimeSpan.FromSeconds(1));

    [Fact]
    public void Pump_BeforeLatencyElapsed_EmitsNothing()
    {
        var mixer = CreateMixer(TimeSpan.FromMilliseconds(100));
        mixer.AddSource(1f);

        Assert.Null(mixer.Pump(Start + TimeSpan.FromMilliseconds(50)));
    }

    [Fact]
    public void Pump_WithSilentSources_EmitsContinuousSilenceOnTheClock()
    {
        // Loopback capture delivers nothing while no application plays sound; the track must still continue.
        var mixer = CreateMixer();
        mixer.AddSource(1f);

        var first = mixer.Pump(Start + TimeSpan.FromMilliseconds(10));
        var second = mixer.Pump(Start + TimeSpan.FromMilliseconds(30));

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(480, first.Value.Frames);
        Assert.Equal(960, second.Value.Frames);
        Assert.Equal(Start, first.Value.Timestamp);
        Assert.Equal(Start + TimeSpan.FromMilliseconds(10), second.Value.Timestamp);
        Assert.All(first.Value.Buffer, b => Assert.Equal((byte)0, b));
        Assert.Equal(first.Value.Frames * 4, first.Value.Length);
    }

    [Fact]
    public void Pump_MixesSourcesWithTheirGains()
    {
        var mixer = CreateMixer();
        var system = mixer.AddSource(0.5f);
        var microphone = mixer.AddSource(1f);

        mixer.Push(system, Enumerable.Repeat(0.5f, 480 * 2).ToList());
        mixer.Push(microphone, Enumerable.Repeat(0.25f, 480 * 2).ToList());

        var block = mixer.Pump(Start + TimeSpan.FromMilliseconds(10));

        Assert.NotNull(block);
        var expected = (short)Math.Round(0.5f * short.MaxValue); // 0.5*0.5 + 0.25*1
        Assert.Equal(expected, BinaryPrimitives.ReadInt16LittleEndian(block.Value.Buffer.AsSpan(0)));
        Assert.Equal(0, mixer.QueuedFrames(system));
        Assert.Equal(0, mixer.QueuedFrames(microphone));
    }

    [Fact]
    public void Pump_ShortSource_IsPaddedWithSilenceAndKeepsTheRest()
    {
        var mixer = CreateMixer();
        var source = mixer.AddSource(1f);
        mixer.Push(source, Enumerable.Repeat(1f, 100 * 2).ToList());

        var block = mixer.Pump(Start + TimeSpan.FromMilliseconds(10));

        Assert.NotNull(block);
        Assert.Equal(short.MaxValue, BinaryPrimitives.ReadInt16LittleEndian(block.Value.Buffer.AsSpan(99 * 4)));
        Assert.Equal(0, BinaryPrimitives.ReadInt16LittleEndian(block.Value.Buffer.AsSpan(100 * 4)));
    }

    [Fact]
    public void Push_BeyondTheQueueBound_DropsTheOldestSamples()
    {
        var mixer = CreateMixer();
        var source = mixer.AddSource(1f);

        mixer.Push(source, new float[48000 * 2]); // one second, bound is 500 ms

        Assert.Equal(24000, mixer.QueuedFrames(source));
    }

    [Fact]
    public void Pump_AfterAStall_SkipsAheadInsteadOfEmittingAHugeBlock()
    {
        var mixer = CreateMixer();
        mixer.AddSource(1f);

        var block = mixer.Pump(Start + TimeSpan.FromSeconds(5));

        Assert.NotNull(block);
        Assert.Equal(48000, block.Value.Frames);
        Assert.Equal(Start + TimeSpan.FromSeconds(4), block.Value.Timestamp);
        Assert.Equal(5 * 48000, mixer.EmittedFrames);
    }
}
