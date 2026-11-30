using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.MediaFoundation;
using KINGRecorder.Core.Exceptions;
using KINGRecorder.Core.Interfaces;
using KINGRecorder.Core.Timing;
using KINGRecorder.Recording.Timeline;

namespace KINGRecorder.Recording;

/// <summary>
/// Media Foundation encoder: H.264 video and AAC audio into an MP4 container through the IMFSinkWriter.
/// </summary>
/// <remarks>
/// <para>
/// Video frames arrive as a capture-owned <c>ID3D11Texture2D</c> that is only valid during the call, so each frame
/// is copied (GPU copy of the source region into a staging texture, then one CPU read-back) into a system-memory
/// RGB32 buffer before it is handed to the sink writer. This avoids sharing the capture device with Media
/// Foundation threads; hardware encoder MFTs are still enabled and receive the frames after colour conversion.
/// A zero-copy GPU path is a later optimisation.
/// </para>
/// <para>
/// All timestamps are in the <see cref="SystemClock"/> time base and are rebased to the moment the encoder was
/// initialised, which keeps audio and video aligned. Every sink-writer access is serialised by one lock, so
/// frames, audio blocks and finalisation from different threads cannot race.
/// </para>
/// </remarks>
public sealed class MediaFoundationEncoderService : IEncoderService
{

    /// <summary>AAC encoder output: 128 kbit/s = 16000 bytes/s (one of the four rates the MFT accepts).</summary>
    private const int AacBytesPerSecond = 16000;

    private readonly ILogger<MediaFoundationEncoderService> _logger;
    private readonly IVideoCompositor _compositor;
    private readonly object _sync = new();

    private bool _mediaFoundationStarted;
    private bool _disposed;

    private IMFSinkWriter? _sinkWriter;
    private int _videoStreamIndex = -1;
    private int _audioStreamIndex = -1;
    private bool _writing;
    private bool _includeAudio;

    private int _width;
    private int _height;
    private long _frameDuration;
    private PauseTimeline? _timeline;
    private long _nextVideoTime;
    private long _videoFramesWritten;
    private long _videoFramesDropped;
    private long _audioBlocksWritten;
    private int _writeErrors;

    private ID3D11Texture2D? _staging;
    private IntPtr _stagingDevice;

    public MediaFoundationEncoderService(ILogger<MediaFoundationEncoderService> logger, IVideoCompositor compositor)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _compositor = compositor ?? throw new ArgumentNullException(nameof(compositor));
    }

    public Task InitializeAsync(string outputPath, int width, int height, int fps, int bitrateBps, bool includeAudio, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            throw new ArgumentException("An output path is required.", nameof(outputPath));
        }

        if (width <= 0 || height <= 0 || (width & 1) != 0 || (height & 1) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), $"H.264 needs positive, even frame dimensions; got {width}x{height}.");
        }

        if (fps <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(fps), fps, "The frame rate must be positive.");
        }

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_sinkWriter is not null)
            {
                throw new InvalidOperationException("The encoder is already initialized.");
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);

                if (!_mediaFoundationStarted)
                {
                    MediaFactory.MFStartup().CheckError();
                    _mediaFoundationStarted = true;
                }

                _width = width;
                _height = height;
                _includeAudio = includeAudio;
                _frameDuration = TimeSpan.TicksPerSecond / fps;
                _nextVideoTime = 0;
                _videoFramesWritten = 0;
                _videoFramesDropped = 0;
                _audioBlocksWritten = 0;
                _writeErrors = 0;

                using (var attributes = MediaFactory.MFCreateAttributes(1))
                {
                    attributes.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, 1u);
                    _sinkWriter = MediaFactory.MFCreateSinkWriterFromURL(outputPath, null, attributes);
                }

                using (var videoOut = MediaFactory.MFCreateMediaType())
                {
                    videoOut.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                    videoOut.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.H264);
                    videoOut.Set(MediaTypeAttributeKeys.AvgBitrate, (uint)(bitrateBps > 0 ? bitrateBps : 10_000_000));
                    videoOut.Set(MediaTypeAttributeKeys.InterlaceMode, 2u); // MFVideoInterlace_Progressive
                    videoOut.Set(MediaTypeAttributeKeys.FrameSize, Pack(_width, _height));
                    videoOut.Set(MediaTypeAttributeKeys.FrameRate, Pack(fps, 1));
                    videoOut.Set(MediaTypeAttributeKeys.PixelAspectRatio, Pack(1, 1));
                    _videoStreamIndex = _sinkWriter.AddStream(videoOut);
                }

                using (var videoIn = MediaFactory.MFCreateMediaType())
                {
                    videoIn.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                    videoIn.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Rgb32);
                    videoIn.Set(MediaTypeAttributeKeys.InterlaceMode, 2u);
                    videoIn.Set(MediaTypeAttributeKeys.FrameSize, Pack(_width, _height));
                    videoIn.Set(MediaTypeAttributeKeys.FrameRate, Pack(fps, 1));
                    videoIn.Set(MediaTypeAttributeKeys.PixelAspectRatio, Pack(1, 1));

                    // Positive stride = top-down rows. Without it RGB input is treated as bottom-up and the
                    // recording comes out upside down.
                    videoIn.Set(MediaTypeAttributeKeys.DefaultStride, (uint)(_width * 4));
                    _sinkWriter.SetInputMediaType(_videoStreamIndex, videoIn, null);
                }

                if (includeAudio)
                {
                    using (var audioOut = MediaFactory.MFCreateMediaType())
                    {
                        audioOut.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
                        audioOut.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Aac);
                        audioOut.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)AudioDataEventArgs.SampleRate);
                        audioOut.Set(MediaTypeAttributeKeys.AudioNumChannels, (uint)AudioDataEventArgs.Channels);
                        audioOut.Set(MediaTypeAttributeKeys.AudioBitsPerSample, (uint)AudioDataEventArgs.BitsPerSample);
                        audioOut.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)AacBytesPerSecond);
                        _audioStreamIndex = _sinkWriter.AddStream(audioOut);
                    }

                    using (var audioIn = MediaFactory.MFCreateMediaType())
                    {
                        audioIn.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio);
                        audioIn.Set(MediaTypeAttributeKeys.Subtype, AudioFormatGuids.Pcm);
                        audioIn.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)AudioDataEventArgs.SampleRate);
                        audioIn.Set(MediaTypeAttributeKeys.AudioNumChannels, (uint)AudioDataEventArgs.Channels);
                        audioIn.Set(MediaTypeAttributeKeys.AudioBitsPerSample, (uint)AudioDataEventArgs.BitsPerSample);
                        audioIn.Set(MediaTypeAttributeKeys.AudioBlockAlignment, (uint)AudioDataEventArgs.BlockAlign);
                        audioIn.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)AudioDataEventArgs.BytesPerSecond);
                        _sinkWriter.SetInputMediaType(_audioStreamIndex, audioIn, null);
                    }
                }

                _sinkWriter.BeginWriting();

                // Everything captured from now on lands at a non-negative time in the file.
                _timeline = new PauseTimeline(SystemClock.Now);
                _writing = true;

                _logger.LogInformation(
                    "Media Foundation encoder initialized: {Path} ({Width}x{Height} @ {Fps} fps, {Bitrate} bit/s, audio={Audio}).",
                    outputPath,
                    _width,
                    _height,
                    fps,
                    bitrateBps,
                    includeAudio);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to initialize the Media Foundation encoder for {Path}.", outputPath);
                ReleaseSession();
                throw new VideoEncoderException("Media Foundation encoder initialization failed.", ex);
            }
        }

        return Task.CompletedTask;
    }

    public void WriteVideoSample(IntPtr texturePointer, Rectangle sourceRegion, TimeSpan timestamp)
    {
        if (texturePointer == IntPtr.Zero || sourceRegion.Width <= 0 || sourceRegion.Height <= 0)
        {
            return;
        }

        lock (_sync)
        {
            if (!_writing || _sinkWriter is null || _timeline is null || !_timeline.TryMap(timestamp, out var fileTime))
            {
                return;
            }

            var time = fileTime.Ticks;

            // The capture rate can exceed the configured frame rate (a 144 Hz display); keep at most one frame per slot.
            if (_videoFramesWritten > 0 && time < _nextVideoTime - (_frameDuration / 2))
            {
                _videoFramesDropped++;
                return;
            }

            try
            {
                EncodeFrame(texturePointer, sourceRegion, time);
                _videoFramesWritten++;
                _nextVideoTime = time + _frameDuration;
            }
            catch (Exception ex)
            {
                _videoFramesDropped++;
                ReportWriteError(ex, "video frame");
            }
        }
    }

    public void WriteAudioSample(byte[] audioBuffer, int length, TimeSpan timestamp)
    {
        if (audioBuffer is null || length <= 0)
        {
            return;
        }

        lock (_sync)
        {
            if (!_writing || _sinkWriter is null || !_includeAudio || _timeline is null || !_timeline.TryMap(timestamp, out var fileTime))
            {
                return;
            }

            var time = fileTime.Ticks;

            try
            {
                WriteAudioBuffer(audioBuffer, Math.Min(length, audioBuffer.Length), time);
                _audioBlocksWritten++;
            }
            catch (Exception ex)
            {
                ReportWriteError(ex, "audio block");
            }
        }
    }

    public void Pause()
    {
        lock (_sync)
        {
            if (_writing && _timeline is { IsPaused: false } timeline)
            {
                timeline.Pause(SystemClock.Now);
                _logger.LogInformation("Encoder timeline paused.");
            }
        }
    }

    public void Resume()
    {
        lock (_sync)
        {
            if (_writing && _timeline is { IsPaused: true } timeline)
            {
                timeline.Resume(SystemClock.Now);
                _logger.LogInformation("Encoder timeline resumed.");
            }
        }
    }

    public Task FinalizeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_sync)
        {
            if (_sinkWriter is null || !_writing)
            {
                return Task.CompletedTask;
            }

            try
            {
                if (_includeAudio && _audioBlocksWritten == 0)
                {
                    // An AAC stream without any sample makes Finalize fail; a short silence keeps the file valid.
                    var silence = new byte[AudioDataEventArgs.BytesPerSecond / 10];
                    WriteAudioBuffer(silence, silence.Length, 0);
                }

                _writing = false;
                _sinkWriter.Finalize();
                _logger.LogInformation(
                    "Media Foundation encoder finalized. VideoFrames={Frames}, DroppedFrames={Dropped}, AudioBlocks={Audio}.",
                    _videoFramesWritten,
                    _videoFramesDropped,
                    _audioBlocksWritten);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to finalize the Media Foundation encoder.");
                throw new VideoEncoderException(
                    _videoFramesWritten == 0
                        ? "Media Foundation encoder finalization failed: no video frame was captured."
                        : "Media Foundation encoder finalization failed.",
                    ex);
            }
            finally
            {
                ReleaseSession();
            }
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            // Disposal never finalizes: a file that was not finalized through FinalizeAsync is incomplete and is
            // removed by the recording engine; writing its trailer here would make it look valid.
            ReleaseSession();

            if (_mediaFoundationStarted)
            {
                try
                {
                    MediaFactory.MFShutdown();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Media Foundation shutdown failed.");
                }

                _mediaFoundationStarted = false;
            }
        }
    }

    private unsafe void EncodeFrame(IntPtr texturePointer, Rectangle sourceRegion, long time)
    {
        // The pointer belongs to the capture frame; take our own reference for the lifetime of the wrapper.
        Marshal.AddRef(texturePointer);
        using var source = new ID3D11Texture2D(texturePointer);
        using var device = source.Device;
        using var context = device.ImmediateContext;

        EnsureStagingTexture(device);

        var sourceDescription = source.Description;
        var copyWidth = Math.Min(Math.Min(sourceRegion.Width, _width), (int)sourceDescription.Width - sourceRegion.X);
        var copyHeight = Math.Min(Math.Min(sourceRegion.Height, _height), (int)sourceDescription.Height - sourceRegion.Y);
        if (copyWidth <= 0 || copyHeight <= 0)
        {
            throw new InvalidOperationException($"The frame region {sourceRegion} lies outside the {sourceDescription.Width}x{sourceDescription.Height} texture.");
        }

        context.CopySubresourceRegion(
            _staging!,
            0,
            0,
            0,
            0,
            source,
            0,
            new Vortice.Mathematics.Box(sourceRegion.X, sourceRegion.Y, 0, sourceRegion.X + copyWidth, sourceRegion.Y + copyHeight, 1));

        var stride = _width * 4;
        var bufferLength = stride * _height;
        using var buffer = MediaFactory.MFCreateMemoryBuffer(bufferLength);
        buffer.Lock(out var destination, out _, out _);
        var mapped = context.Map(_staging!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            var rowBytes = copyWidth * 4;
            for (var y = 0; y < _height; y++)
            {
                var destinationRow = new Span<byte>((byte*)destination + ((long)y * stride), stride);
                if (y < copyHeight)
                {
                    var sourceRow = new ReadOnlySpan<byte>((byte*)mapped.DataPointer + ((long)y * mapped.RowPitch), rowBytes);
                    sourceRow.CopyTo(destinationRow);
                    destinationRow[rowBytes..].Clear();
                }
                else
                {
                    // A window that shrank below the encoded size is padded with black.
                    destinationRow.Clear();
                }
            }
        }
        finally
        {
            context.Unmap(_staging!, 0);
        }

        try
        {
            // Overlays (the webcam picture-in-picture) are drawn on the system-memory copy of the frame.
            _compositor.ComposeInto(new Span<byte>((byte*)destination, bufferLength), _width, _height, stride);
        }
        finally
        {
            buffer.Unlock();
        }

        buffer.CurrentLength = bufferLength;

        using var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        sample.SampleTime = time;
        sample.SampleDuration = _frameDuration;
        _sinkWriter!.WriteSample(_videoStreamIndex, sample);
    }

    private void EnsureStagingTexture(ID3D11Device device)
    {
        if (_staging is not null && _stagingDevice == device.NativePointer)
        {
            return;
        }

        _staging?.Dispose();
        _staging = device.CreateTexture2D(
            format: Format.B8G8R8A8_UNorm,
            width: (uint)_width,
            height: (uint)_height,
            arraySize: 1,
            mipLevels: 1,
            initialData: null,
            bindFlags: BindFlags.None,
            miscFlags: ResourceOptionFlags.None,
            usage: ResourceUsage.Staging,
            cpuAccessFlags: CpuAccessFlags.Read);
        _stagingDevice = device.NativePointer;
    }

    private void WriteAudioBuffer(byte[] audioBuffer, int length, long time)
    {
        using var buffer = MediaFactory.MFCreateMemoryBuffer(length);
        buffer.Lock(out var destination, out _, out _);
        try
        {
            Marshal.Copy(audioBuffer, 0, destination, length);
        }
        finally
        {
            buffer.Unlock();
        }

        buffer.CurrentLength = length;

        using var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        sample.SampleTime = time;
        sample.SampleDuration = (long)((double)length / AudioDataEventArgs.BytesPerSecond * TimeSpan.TicksPerSecond);
        _sinkWriter!.WriteSample(_audioStreamIndex, sample);
    }

    private void ReportWriteError(Exception ex, string what)
    {
        _writeErrors++;
        if (_writeErrors == 1)
        {
            _logger.LogError(ex, "Writing a {What} failed; further write failures in this session are counted but not logged.", what);
        }
    }

    /// <summary>Releases the per-recording objects. Must be called under <see cref="_sync"/>.</summary>
    private void ReleaseSession()
    {
        _writing = false;

        try
        {
            _sinkWriter?.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Releasing the sink writer failed.");
        }

        _sinkWriter = null;
        _videoStreamIndex = -1;
        _audioStreamIndex = -1;

        _staging?.Dispose();
        _staging = null;
        _stagingDevice = IntPtr.Zero;
        _timeline = null;
    }

    private static ulong Pack(int high, int low) => ((ulong)(uint)high << 32) | (uint)low;
}
