using System;
using System.Collections.Generic;
using KINGRecorder.Audio.Processing;
using Xunit;

namespace KINGRecorder.Recording.Tests.AudioProcessing;

public class StereoSincResamplerTests
{
    [Fact]
    public void Upsampling_ProducesTheExpectedFrameCountAcrossBuffers()
    {
        var resampler = new StereoSincResampler(44100, 48000);
        var output = new List<float>();

        for (var buffer = 0; buffer < 100; buffer++)
        {
            resampler.Process(new float[441 * 2], output);
        }

        // All but the look-ahead (HalfWidth input frames) of one second of input is produced.
        Assert.InRange(output.Count / 2, 48000 - 40, 48000 + 2);
    }

    [Theory]
    [InlineData(44100, 48000)]
    [InlineData(96000, 48000)]
    [InlineData(16000, 48000)]
    public void SineWave_IsReproducedAccurately(int inputRate, int outputRate)
    {
        const double frequency = 1000;
        var resampler = new StereoSincResampler(inputRate, outputRate);
        var output = new List<float>();

        // Half a second of a 1 kHz sine, in 10 ms buffers.
        var framesPerBuffer = inputRate / 100;
        for (var buffer = 0; buffer < 50; buffer++)
        {
            var input = new float[framesPerBuffer * 2];
            for (var frame = 0; frame < framesPerBuffer; frame++)
            {
                var t = (double)((buffer * framesPerBuffer) + frame) / inputRate;
                input[frame * 2] = (float)(0.5 * Math.Sin(2 * Math.PI * frequency * t));
                input[(frame * 2) + 1] = -input[frame * 2];
            }

            resampler.Process(input, output);
        }

        var maxError = 0.0;
        for (var n = 200; n < (output.Count / 2) - 200; n++)
        {
            var expected = 0.5 * Math.Sin(2 * Math.PI * frequency * n / outputRate);
            maxError = Math.Max(maxError, Math.Abs(output[n * 2] - expected));
            maxError = Math.Max(maxError, Math.Abs(output[(n * 2) + 1] + expected));
        }

        Assert.True(maxError < 0.01, $"Max error {maxError:F5} is too large.");
    }

    [Fact]
    public void SameRate_PassesSamplesThrough()
    {
        var resampler = new StereoSincResampler(48000, 48000);
        var output = new List<float>();

        resampler.Process(new[] { 0.1f, 0.2f }, output);

        Assert.Equal(new[] { 0.1f, 0.2f }, output);
    }
}
