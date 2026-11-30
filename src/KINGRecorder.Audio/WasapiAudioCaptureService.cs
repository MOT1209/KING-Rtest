using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using KINGRecorder.Audio.Processing;
using KINGRecorder.Core.Exceptions;
using KINGRecorder.Core.Interfaces;
using KINGRecorder.Core.Models;
using KINGRecorder.Core.Timing;

namespace KINGRecorder.Audio;

/// <summary>
/// WASAPI system (loopback) and microphone capture, mixed into one 16-bit PCM, 48 kHz, stereo stream.
/// </summary>
/// <remarks>
/// Each device delivers its own mix format (usually 32-bit float, 44.1 or 48 kHz, two or more channels). Every
/// buffer is converted to stereo float, resampled to 48 kHz and queued per source. A timer pumps a
/// <see cref="ClockedAudioMixer"/> that emits a continuous track on the <see cref="SystemClock"/> time base, so
/// silence on the loopback device and drift between devices cannot stop or desynchronise the audio track.
/// </remarks>
public sealed class WasapiAudioCaptureService : IAudioCaptureService
{
    private static readonly Guid IeeeFloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");

    /// <summary>How far behind real time the mix runs; absorbs device delivery jitter.</summary>
    private static readonly TimeSpan MixLatency = TimeSpan.FromMilliseconds(100);

    private static readonly TimeSpan PumpInterval = TimeSpan.FromMilliseconds(20);

    private readonly ILogger<WasapiAudioCaptureService> _logger;
    private readonly object _sync = new();

    private WasapiLoopbackCapture? _systemLoopback;
    private WasapiCapture? _micCapture;
    private SourcePipeline? _systemPipeline;
    private SourcePipeline? _micPipeline;
    private ClockedAudioMixer? _mixer;
    private Timer? _pumpTimer;

    private float _micGain = 0.85f;
    private float _sysGain = 0.90f;
    private bool _disposed;

    public event EventHandler<AudioDataEventArgs>? AudioDataAvailable;

    public event EventHandler<AudioLevelsEventArgs>? LevelsUpdated;

    public bool IsCapturing { get; private set; }

    public WasapiAudioCaptureService(ILogger<WasapiAudioCaptureService> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public Task<IReadOnlyList<AudioDeviceInfo>> GetMicrophonesAsync(CancellationToken ct = default)
    {
        var devices = new List<AudioDeviceInfo>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);

            string? defaultEndpointId = null;
            try
            {
                using var defaultEndpoint = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
                defaultEndpointId = defaultEndpoint.ID;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "No default capture endpoint is available; no microphone will be reported as default.");
            }

            foreach (var ep in endpoints)
            {
                bool isDefault = defaultEndpointId is not null
                    && string.Equals(ep.ID, defaultEndpointId, StringComparison.OrdinalIgnoreCase);

                devices.Add(new AudioDeviceInfo(ep.ID, ep.FriendlyName, isDefault, true));
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not enumerate WASAPI capture devices.");
        }

        return Task.FromResult<IReadOnlyList<AudioDeviceInfo>>(devices);
    }

    public Task StartAsync(bool captureMic, string? micId, float micVol, bool captureSystem, float sysVol, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);

        _micGain = Math.Clamp(micVol, 0f, 1f);
        _sysGain = Math.Clamp(sysVol, 0f, 1f);

        if (!captureMic && !captureSystem)
        {
            _logger.LogInformation("No audio sources requested; audio capture remains idle.");
            IsCapturing = false;
            return Task.CompletedTask;
        }

        // Release anything a previous session left behind before opening the devices again.
        StopAsync(CancellationToken.None).GetAwaiter().GetResult();

        try
        {
            lock (_sync)
            {
                _mixer = new ClockedAudioMixer(
                    SystemClock.Now,
                    MixLatency,
                    maxQueued: TimeSpan.FromMilliseconds(500),
                    maxBlock: TimeSpan.FromSeconds(1));
            }

            if (captureSystem)
            {
                StartSystemLoopback();
            }

            if (captureMic)
            {
                StartMicrophone(micId);
            }

            if (_systemLoopback is null && _micCapture is null)
            {
                // The user asked for audio and no device could deliver it: fail loudly instead of producing a
                // recording that silently lacks the requested sound.
                throw new AudioCaptureException("None of the requested audio sources could be opened.");
            }

            _pumpTimer = new Timer(static state => ((WasapiAudioCaptureService)state!).Pump(), this, PumpInterval, PumpInterval);
            IsCapturing = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start WASAPI audio capture.");
            try
            {
                StopAsync(CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (Exception stopEx)
            {
                _logger.LogWarning(stopEx, "Audio cleanup after a failed start also failed.");
            }

            if (ex is AudioCaptureException)
            {
                throw;
            }

            throw new AudioCaptureException("WASAPI audio capture failed to start.", ex);
        }

        return Task.CompletedTask;
    }

    private void StartSystemLoopback()
    {
        using var enumerator = new MMDeviceEnumerator();
        MMDevice renderDevice;
        try
        {
            renderDevice = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No default render endpoint is available for system (loopback) capture.");
            return;
        }

        var capture = new WasapiLoopbackCapture(renderDevice);
        var pipeline = CreatePipeline(capture.WaveFormat, _sysGain);
        lock (_sync)
        {
            _systemPipeline = pipeline;
        }

        capture.DataAvailable += OnSystemDataAvailable;
        capture.RecordingStopped += OnRecordingStopped;
        _systemLoopback = capture;
        capture.StartRecording();
        _logger.LogInformation(
            "WASAPI loopback capture started on {Device} ({Format}).",
            renderDevice.FriendlyName,
            capture.WaveFormat);
    }

    private void StartMicrophone(string? micId)
    {
        using var enumerator = new MMDeviceEnumerator();
        MMDevice? micDevice = null;
        if (!string.IsNullOrWhiteSpace(micId))
        {
            try
            {
                micDevice = enumerator.GetDevice(micId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Requested microphone {MicId} could not be opened; falling back to the default microphone.", micId);
            }
        }

        if (micDevice is null)
        {
            try
            {
                micDevice = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "No default capture endpoint is available for microphone capture.");
                return;
            }
        }

        var capture = new WasapiCapture(micDevice);
        var pipeline = CreatePipeline(capture.WaveFormat, _micGain);
        lock (_sync)
        {
            _micPipeline = pipeline;
        }

        capture.DataAvailable += OnMicDataAvailable;
        capture.RecordingStopped += OnRecordingStopped;
        _micCapture = capture;
        capture.StartRecording();
        _logger.LogInformation(
            "WASAPI microphone capture started on {Device} ({Format}).",
            micDevice.FriendlyName,
            capture.WaveFormat);
    }

    private SourcePipeline CreatePipeline(WaveFormat waveFormat, float gain)
    {
        var format = Describe(waveFormat);
        var resampler = new StereoLinearResampler(format.SampleRate, AudioDataEventArgs.SampleRate);
        int index;
        lock (_sync)
        {
            index = _mixer!.AddSource(gain);
        }

        return new SourcePipeline(index, format, resampler);
    }

    /// <summary>Maps an NAudio wave format (including WAVE_FORMAT_EXTENSIBLE) to the converter's description.</summary>
    internal static SourceAudioFormat Describe(WaveFormat waveFormat)
    {
        var isFloat = waveFormat.Encoding == WaveFormatEncoding.IeeeFloat
            || (waveFormat is WaveFormatExtensible extensible && extensible.SubFormat == IeeeFloatSubFormat);

        return new SourceAudioFormat(waveFormat.SampleRate, waveFormat.Channels, waveFormat.BitsPerSample, isFloat);
    }

    public void UpdateVolumes(float micVol, float sysVol)
    {
        _micGain = Math.Clamp(micVol, 0f, 1f);
        _sysGain = Math.Clamp(sysVol, 0f, 1f);

        lock (_sync)
        {
            if (_mixer is null)
            {
                return;
            }

            if (_micPipeline is not null)
            {
                _mixer.SetGain(_micPipeline.MixerIndex, _micGain);
            }

            if (_systemPipeline is not null)
            {
                _mixer.SetGain(_systemPipeline.MixerIndex, _sysGain);
            }
        }
    }

    public Task StopAsync(CancellationToken ct = default)
    {
        IsCapturing = false;

        var timer = Interlocked.Exchange(ref _pumpTimer, null);
        if (timer is not null)
        {
            // Wait for an in-flight pump so no AudioDataAvailable is raised after StopAsync returns.
            using var drained = new ManualResetEvent(false);
            if (timer.Dispose(drained))
            {
                drained.WaitOne(TimeSpan.FromSeconds(2));
            }
        }

        var loopback = Interlocked.Exchange(ref _systemLoopback, null);
        if (loopback is not null)
        {
            StopDevice(loopback, OnSystemDataAvailable, "loopback");
        }

        var mic = Interlocked.Exchange(ref _micCapture, null);
        if (mic is not null)
        {
            StopDevice(mic, OnMicDataAvailable, "microphone");
        }

        lock (_sync)
        {
            _systemPipeline = null;
            _micPipeline = null;
            _mixer = null;
        }

        return Task.CompletedTask;
    }

    private void StopDevice(WasapiCapture capture, EventHandler<WaveInEventArgs> dataHandler, string name)
    {
        try
        {
            capture.DataAvailable -= dataHandler;
            capture.RecordingStopped -= OnRecordingStopped;
            capture.StopRecording();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error while stopping the WASAPI {Name} capture client.", name);
        }

        try
        {
            capture.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error while disposing the WASAPI {Name} capture client.", name);
        }
    }

    private void OnSystemDataAvailable(object? sender, WaveInEventArgs e) => Enqueue(_systemPipeline, e);

    private void OnMicDataAvailable(object? sender, WaveInEventArgs e) => Enqueue(_micPipeline, e);

    private void Enqueue(SourcePipeline? pipeline, WaveInEventArgs e)
    {
        if (pipeline is null || e.BytesRecorded <= 0)
        {
            return;
        }

        try
        {
            var frames = AudioSampleConverter.FrameCount(e.BytesRecorded, pipeline.Format);
            if (frames == 0)
            {
                return;
            }

            var stereo = new float[frames * 2];
            AudioSampleConverter.ToStereoFloat(e.Buffer.AsSpan(0, e.BytesRecorded), pipeline.Format, stereo);

            var resampled = new List<float>((int)(stereo.Length * 1.2) + 4);
            pipeline.Resampler.Process(stereo, resampled);

            var peak = 0f;
            foreach (var sample in stereo)
            {
                peak = Math.Max(peak, Math.Abs(sample));
            }

            pipeline.ReportPeak(peak);

            lock (_sync)
            {
                // A buffer that arrives after StopAsync (or from a previous session) is ignored.
                if (_mixer is not null && (ReferenceEquals(pipeline, _systemPipeline) || ReferenceEquals(pipeline, _micPipeline)))
                {
                    _mixer.Push(pipeline.MixerIndex, resampled);
                }
            }
        }
        catch (Exception ex)
        {
            // A malformed buffer must never take the device callback thread down.
            _logger.LogWarning(ex, "Dropped an audio buffer that could not be converted.");
        }
    }

    private void Pump()
    {
        MixedAudioBlock? block;
        float micPeak, systemPeak;
        lock (_sync)
        {
            block = _mixer?.Pump(SystemClock.Now);
            micPeak = Math.Min(1f, (_micPipeline?.TakePeak() ?? 0f) * _micGain);
            systemPeak = Math.Min(1f, (_systemPipeline?.TakePeak() ?? 0f) * _sysGain);
        }

        try
        {
            LevelsUpdated?.Invoke(this, new AudioLevelsEventArgs(micPeak, systemPeak));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "A LevelsUpdated subscriber threw.");
        }

        if (block is not { } mixed)
        {
            return;
        }

        var handler = AudioDataAvailable;
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(this, new AudioDataEventArgs(mixed.Buffer, mixed.Length, mixed.Timestamp));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "An AudioDataAvailable subscriber threw; the audio block was dropped.");
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null)
        {
            _logger.LogError(e.Exception, "WASAPI capture stopped with an error (device removed or format changed).");
        }
        else
        {
            _logger.LogInformation("WASAPI capture stopped.");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            StopAsync(CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "WASAPI audio capture disposal failed.");
        }
    }

    private sealed record SourcePipeline(int MixerIndex, SourceAudioFormat Format, StereoLinearResampler Resampler)
    {
        private int _peakBits;

        /// <summary>Keeps the highest peak since the last <see cref="TakePeak"/> (called from the device thread).</summary>
        public void ReportPeak(float peak)
        {
            int current;
            do
            {
                current = Volatile.Read(ref _peakBits);
                if (BitConverter.Int32BitsToSingle(current) >= peak)
                {
                    return;
                }
            }
            while (Interlocked.CompareExchange(ref _peakBits, BitConverter.SingleToInt32Bits(peak), current) != current);
        }

        public float TakePeak() => BitConverter.Int32BitsToSingle(Interlocked.Exchange(ref _peakBits, 0));
    }
}
