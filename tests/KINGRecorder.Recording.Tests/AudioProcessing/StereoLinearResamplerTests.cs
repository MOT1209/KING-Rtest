using System;
using System.Collections.Generic;
using KINGRecorder.Audio.Processing;
using Xunit;

namespace KINGRecorder.Recording.Tests.AudioProcessing;

public class StereoLinearResamplerTests
{
    [Fact]
    public void SameRate_PassesSamplesThrough()
    {
        var resampler = new StereoLinearResampler(48000, 48000);
        var output = new List<float>();

        resampler.Process(new[] { 0.1f, 0.2f, 0.3f, 0.4f }, output);

        Assert.True(resampler.IsPassThrough);
        Assert.Equal(new[] { 0.1f, 0.2f, 0.3f, 0.4f }, output);
    }

    [Fact]
    public void Upsampling_ProducesProportionallyMoreFramesAcrossBuffers()
    {
        var resampler = new StereoLinearResampler(44100, 48000);
        var output = new List<float>();

        // One second of 44.1 kHz audio delivered in 10 ms buffers, like a WASAPI client does.
        for (var buffer = 0; buffer < 100; buffer++)
        {
            resampler.Process(new float[441 * 2], output);
        }

        var frames = output.Count / 2;
        Assert.InRange(frames, 47990, 48010);
    }

    [Fact]
    public void Downsampling_InterpolatesARampLinearly()
    {
        var resampler = new StereoLinearResampler(96000, 48000);
        var input = new float[200];
        for (var frame = 0; frame < 100; frame++)
        {
            input[frame * 2] = frame;
            input[(frame * 2) + 1] = -frame;
        }

        var output = new List<float>();
        resampler.Process(input, output);

        // Every second input frame is kept: 0, 2, 4, ...
        for (var frame = 0; frame < output.Count / 2; frame++)
        {
            Assert.Equal(frame * 2f, output[frame * 2], 3);
            Assert.Equal(-frame * 2f, output[(frame * 2) + 1], 3);
        }
    }

    [Fact]
    public void Interpolation_IsContinuousAcrossBufferBoundaries()
    {
        var resampler = new StereoLinearResampler(32000, 48000);
        var output = new List<float>();

        // A ramp split over two buffers must come out as one monotonic ramp.
        resampler.Process(new[] { 0f, 0f, 1f, 1f, 2f, 2f }, output);
        resampler.Process(new[] { 3f, 3f, 4f, 4f, 5f, 5f }, output);

        for (var i = 2; i < output.Count; i += 2)
        {
            Assert.True(output[i] >= output[i - 2], $"Sample {i / 2} ({output[i]}) is below the previous one ({output[i - 2]}).");
        }
    }

    [Fact]
    public void InvalidRates_Throw()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StereoLinearResampler(0, 48000));
        Assert.Throws<ArgumentOutOfRangeException>(() => new StereoLinearResampler(48000, -1));
    }
}
