using System;
using System.Collections.Generic;

namespace KINGRecorder.Audio.Processing;

/// <summary>
/// Streaming linear-interpolation resampler for interleaved stereo float audio. It keeps the last input frame
/// and the fractional read position between calls, so consecutive buffers join without clicks.
/// </summary>
/// <remarks>
/// Linear interpolation is adequate for screen-recording commentary and system sound; a windowed-sinc
/// resampler can replace it later without changing callers.
/// </remarks>
public sealed class StereoLinearResampler
{
    private readonly double _step;
    private double _position;
    private float _previousLeft;
    private float _previousRight;
    private bool _hasPrevious;

    public StereoLinearResampler(int inputRate, int outputRate)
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
    }

    public int InputRate { get; }

    public int OutputRate { get; }

    /// <summary>True when input and output rates match and samples pass through unchanged.</summary>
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

        // Frame index -1 is the last frame of the previous buffer, so interpolation spans buffer boundaries.
        if (!_hasPrevious)
        {
            _previousLeft = input[0];
            _previousRight = input[1];
            _hasPrevious = true;
        }

        while (_position < inputFrames - 1)
        {
            var index = (int)Math.Floor(_position);
            var fraction = (float)(_position - index);

            float l0, r0;
            if (index < 0)
            {
                l0 = _previousLeft;
                r0 = _previousRight;
            }
            else
            {
                l0 = input[index * 2];
                r0 = input[(index * 2) + 1];
            }

            var next = index + 1;
            var l1 = input[next * 2];
            var r1 = input[(next * 2) + 1];

            output.Add(l0 + ((l1 - l0) * fraction));
            output.Add(r0 + ((r1 - r0) * fraction));
            _position += _step;
        }

        _previousLeft = input[(inputFrames - 1) * 2];
        _previousRight = input[((inputFrames - 1) * 2) + 1];
        _position -= inputFrames;
    }
}
