using System;
using System.Collections.Generic;

namespace KINGRecorder.Audio.Processing;

/// <summary>
/// Streaming band-limited (windowed-sinc) resampler for interleaved stereo float audio.
/// </summary>
/// <remarks>
/// Each output sample is the input convolved with a Blackman-windowed sinc kernel of <see cref="HalfWidth"/> taps on
/// each side, evaluated at the fractional input position. When downsampling, the kernel cut-off follows the output
/// Nyquist frequency, which removes aliasing. The kernel is tabulated once and linearly interpolated, so the cost is
/// one multiply-add per tap and channel. Consecutive buffers are joined through a kept history, so there are no
/// clicks at buffer boundaries.
/// </remarks>
public sealed class StereoSincResampler
{
    /// <summary>Kernel taps on each side of the output position.</summary>
    public const int HalfWidth = 16;

    private const int TableResolution = 512;

    private readonly double _step;
    private readonly double _cutoff;
    private readonly float[] _kernel;
    private readonly List<float> _buffer = new();
    private double _position;

    public StereoSincResampler(int inputRate, int outputRate)
    {
        if (inputRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(inputRate));
        }

        if (outputRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(outputRate));
        }

        InputRate = inputRate;
        OutputRate = outputRate;
        _step = (double)inputRate / outputRate;
        _cutoff = Math.Min(1.0, (double)outputRate / inputRate);
        _kernel = BuildKernel(_cutoff);

        // HalfWidth frames of silent history (two floats each): the first output sample lines up with input frame 0.
        for (var i = 0; i < HalfWidth * 2; i++)
        {
            _buffer.Add(0f);
        }

        _position = HalfWidth;
    }

    public int InputRate { get; }

    public int OutputRate { get; }

    public bool IsPassThrough => InputRate == OutputRate;

    /// <summary>Resamples <paramref name="input"/> (interleaved stereo) and appends the result to <paramref name="output"/>.</summary>
    public void Process(ReadOnlySpan<float> input, List<float> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var inputFrames = input.Length / 2;
        if (inputFrames == 0)
        {
            return;
        }

        if (IsPassThrough)
        {
            for (var i = 0; i < inputFrames * 2; i++)
            {
                output.Add(input[i]);
            }

            return;
        }

        for (var i = 0; i < inputFrames * 2; i++)
        {
            _buffer.Add(input[i]);
        }

        var bufferFrames = _buffer.Count / 2;
        while (_position + HalfWidth < bufferFrames)
        {
            var centre = (int)Math.Floor(_position);
            var fraction = _position - centre;
            double left = 0;
            double right = 0;

            for (var tap = -HalfWidth + 1; tap <= HalfWidth; tap++)
            {
                var weight = Kernel(tap - fraction);
                var index = (centre + tap) * 2;
                left += _buffer[index] * weight;
                right += _buffer[index + 1] * weight;
            }

            output.Add((float)(left * _cutoff));
            output.Add((float)(right * _cutoff));
            _position += _step;
        }

        // Keep only the history the next call can still reach.
        var keepFrom = Math.Max(0, (int)Math.Floor(_position) - HalfWidth);
        if (keepFrom > 0)
        {
            _buffer.RemoveRange(0, keepFrom * 2);
            _position -= keepFrom;
        }
    }

    /// <summary>Kernel value at a distance of <paramref name="x"/> input frames (table lookup with interpolation).</summary>
    private float Kernel(double x)
    {
        var scaled = Math.Abs(x) * TableResolution;
        var index = (int)scaled;
        if (index >= _kernel.Length - 1)
        {
            return 0f;
        }

        var fraction = (float)(scaled - index);
        return _kernel[index] + ((_kernel[index + 1] - _kernel[index]) * fraction);
    }

    private static float[] BuildKernel(double cutoff)
    {
        var table = new float[(HalfWidth * TableResolution) + 2];
        for (var i = 0; i < table.Length; i++)
        {
            var x = (double)i / TableResolution;
            if (x >= HalfWidth)
            {
                table[i] = 0f;
                continue;
            }

            var sincArgument = Math.PI * x * cutoff;
            var sinc = x == 0 ? 1.0 : Math.Sin(sincArgument) / sincArgument;

            // Blackman window over [-HalfWidth, HalfWidth].
            var n = (x / HalfWidth * 0.5) + 0.5;
            var window = 0.42 - (0.5 * Math.Cos(2 * Math.PI * n)) + (0.08 * Math.Cos(4 * Math.PI * n));
            table[i] = (float)(sinc * window);
        }

        return table;
    }
}
