using System;
using System.Collections.Generic;
using KINGRecorder.Core.Interfaces;

namespace KINGRecorder.Audio.Processing;

/// <summary>One block of mixed audio in the canonical encoder format (16-bit PCM, 48 kHz, stereo).</summary>
public readonly record struct MixedAudioBlock(byte[] Buffer, int Length, int Frames, TimeSpan Timestamp);

/// <summary>
/// Mixes any number of stereo float sources against a wall clock instead of against one another.
/// </summary>
/// <remarks>
/// <para>
/// WASAPI loopback delivers nothing while no application plays sound, and the microphone and render devices
/// deliver buffers on independent schedules. Driving the mix from one source therefore loses audio or stops the
/// track. Here every call to <see cref="Pump"/> emits exactly the number of frames the clock says are due,
/// taking what each source has queued and filling any shortfall with silence. The output is a continuous track
/// whose timestamps follow the shared clock.
/// </para>
/// <para>
/// The mix runs <c>latency</c> behind real time so the queues hold a little audio when the pump runs, which
/// absorbs the delivery jitter of the devices. The class is not thread-safe; the owner serializes calls.
/// </para>
/// </remarks>
public sealed class ClockedAudioMixer
{
    private const int Channels = AudioDataEventArgs.Channels;

    private readonly TimeSpan _startTime;
    private readonly TimeSpan _latency;
    private readonly int _maxQueuedSamples;
    private readonly int _maxBlockFrames;
    private readonly List<Source> _sources = new();
    private long _emittedFrames;

    public ClockedAudioMixer(TimeSpan startTime, TimeSpan latency, TimeSpan maxQueued, TimeSpan maxBlock)
    {
        _startTime = startTime;
        _latency = latency < TimeSpan.Zero ? TimeSpan.Zero : latency;
        _maxQueuedSamples = (int)Math.Max(Channels, AudioSampleConverter.FramesFor(maxQueued) * Channels);
        _maxBlockFrames = (int)Math.Max(1, AudioSampleConverter.FramesFor(maxBlock));
    }

    /// <summary>Total frames emitted so far.</summary>
    public long EmittedFrames => _emittedFrames;

    /// <summary>Registers a source and returns its index.</summary>
    public int AddSource(float gain)
    {
        _sources.Add(new Source { Gain = gain });
        return _sources.Count - 1;
    }

    public void SetGain(int source, float gain) => _sources[source].Gain = gain;

    /// <summary>Frames currently waiting in the queue of <paramref name="source"/>.</summary>
    public int QueuedFrames(int source) => _sources[source].Queue.Count / Channels;

    /// <summary>
    /// Appends interleaved stereo samples (canonical sample rate) to a source queue. The oldest samples are dropped
    /// when a queue exceeds its bound, which also absorbs slow drift between a device clock and the system clock.
    /// </summary>
    public void Push(int source, IReadOnlyList<float> stereoSamples)
    {
        ArgumentNullException.ThrowIfNull(stereoSamples);
        var queue = _sources[source].Queue;
        for (var i = 0; i < stereoSamples.Count; i++)
        {
            queue.Add(stereoSamples[i]);
        }

        var overflow = queue.Count - _maxQueuedSamples;
        if (overflow > 0)
        {
            overflow += overflow % Channels;
            queue.RemoveRange(0, Math.Min(overflow, queue.Count));
        }
    }

    /// <summary>
    /// Emits the frames that are due at <paramref name="now"/>, or <c>null</c> when nothing is due yet.
    /// </summary>
    public MixedAudioBlock? Pump(TimeSpan now)
    {
        var dueFrames = AudioSampleConverter.FramesFor(now - _startTime - _latency);
        var pending = dueFrames - _emittedFrames;
        if (pending <= 0)
        {
            return null;
        }

        if (pending > _maxBlockFrames)
        {
            // The pump stalled (for example the process was suspended). Skip ahead instead of emitting a huge
            // block; the timestamps stay on the clock, so the track simply has a gap.
            _emittedFrames = dueFrames - _maxBlockFrames;
            pending = _maxBlockFrames;
        }

        var frames = (int)pending;
        var mix = new float[frames * Channels];
        foreach (var source in _sources)
        {
            var take = Math.Min(mix.Length, source.Queue.Count);
            if (take == 0)
            {
                continue;
            }

            var samples = source.Queue.GetRange(0, take).ToArray();
            AudioSampleConverter.MixInto(mix, samples, source.Gain);
            source.Queue.RemoveRange(0, take);
        }

        var pcm = new byte[mix.Length * 2];
        var length = AudioSampleConverter.ToPcm16(mix, pcm);
        var timestamp = _startTime + TimeSpan.FromTicks((long)(_emittedFrames * (double)TimeSpan.TicksPerSecond / AudioDataEventArgs.SampleRate));
        _emittedFrames += frames;

        return new MixedAudioBlock(pcm, length, frames, timestamp);
    }

    private sealed class Source
    {
        public float Gain { get; set; }

        public List<float> Queue { get; } = new();
    }
}
