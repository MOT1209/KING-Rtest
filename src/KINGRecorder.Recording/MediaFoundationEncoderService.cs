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

    private EncoderSettings? _settings;
    private IMFDXGIDeviceManager? _deviceManager;

    /// <summary>GPU mode requested and the sink writer not created yet (it needs the capture device of the first frame).</summary>
    private bool _awaitingGpuDevice;

    /// <summary>The sink writer was created with a DXGI device manager; frames are passed as GPU surfaces.</summary>
    private bool _gpuSurfaces;

    private static readonly Guid Id3D11Texture2DGuid = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");

    public MediaFoundationEncoderService(ILogger<MediaFoundationEncoderService> logger, IVideoCompositor compositor)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _compositor = compositor ?? throw new ArgumentNullException(nameof(compositor));
    }

    public Task InitializeAsync(EncoderSettings settings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(settings.OutputPath))
        {
            throw new ArgumentException("An output path is required.", nameof(settings));
        }

        if (settings.Width <= 0 || settings.Height <= 0 || (settings.Width & 1) != 0 || (settings.Height & 1) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), $"H.264 needs positive, even frame dimensions; got {settings.Width}x{settings.Height}.");
        }

        if (settings.Fps <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), settings.Fps, "The frame rate must be positive.");
        }

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_writing)
            {
                throw new InvalidOperationException("The encoder is already initialized.");
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(settings.OutputPath))!);

                if (!_mediaFoundationStarted)
                {
                    MediaFactory.MFStartup().CheckError();
                    _mediaFoundationStarted = true;
                }

                _settings = settings;
                _width = settings.Width;
                _height = settings.Height;
                _includeAudio = settings.IncludeAudio;
                _frameDuration = TimeSpan.TicksPerSecond / settings.Fps;
                _nextVideoTime = 0;
                _videoFramesWritten = 0;
                _videoFramesDropped = 0;
                _audioBlocksWritten = 0;
                _writeErrors = 0;
                _gpuSurfaces = false;

                if (settings.UseGpuSurfaces)
                {
                    // The DXGI device manager must wrap the device the frames live on, which is only known when
                    // the first frame arrives; the sink writer is created then.
                    _awaitingGpuDevice = true;
                }
                else
                {
                    _awaitingGpuDevice = false;
                    CreateSinkWriter(device: null);
                }

                // Everything captured from now on lands at a non-negative time in the file.
                _timeline = new PauseTimeline(SystemClock.Now);
                _writing = true;

                _logger.LogInformation(
                    "Media Foundation encoder initialized: {Path} ({Width}x{Height} @ {Fps} fps, {Bitrate} bit/s, audio={Audio}, gpuSurfaces={Gpu}).",
                    settings.OutputPath,
                    _width,
                    _height,
                    settings.Fps,
                    settings.BitrateBps,
                    settings.IncludeAudio,
                    settings.UseGpuSurfaces);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to initialize the Media Foundation encoder for {Path}.", settings.OutputPath);
                ReleaseSession();
                throw new VideoEncoderException("Media Foundation encoder initialization failed.", ex);
            }
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Creates the sink writer and its streams. With a <paramref name="device"/>, a DXGI device manager is attached
    /// so the encoder accepts GPU surfaces from that device. Must be called under <see cref="_sync"/>.
    /// </summary>
    private void CreateSinkWriter(ID3D11Device? device)
    {
        var settings = _settings ?? throw new InvalidOperationException("The encoder has no settings.");
        try
        {
            using (var attributes = MediaFactory.MFCreateAttributes(2))
            {
                attributes.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, 1u);
                if (device is not null)
                {
                    _deviceManager = MediaFactory.MFCreateDXGIDeviceManager();
                    _deviceManager.ResetDevice(device).CheckError();
                    attributes.Set(SinkWriterAttributeKeys.D3DManager, _deviceManager);
                }

                _sinkWriter = MediaFactory.MFCreateSinkWriterFromURL(settings.OutputPath, null, attributes);
            }

            using (var videoOut = MediaFactory.MFCreateMediaType())
            {
                videoOut.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                videoOut.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.H264);
                videoOut.Set(MediaTypeAttributeKeys.AvgBitrate, (uint)(settings.BitrateBps > 0 ? settings.BitrateBps : 10_000_000));
                videoOut.Set(MediaTypeAttributeKeys.InterlaceMode, 2u); // MFVideoInterlace_Progressive
                videoOut.Set(MediaTypeAttributeKeys.FrameSize, Pack(_width, _height));
                videoOut.Set(MediaTypeAttributeKeys.FrameRate, Pack(settings.Fps, 1));
                videoOut.Set(MediaTypeAttributeKeys.PixelAspectRatio, Pack(1, 1));
                _videoStreamIndex = _sinkWriter.AddStream(videoOut);
            }

            using (var videoIn = MediaFactory.MFCreateMediaType())
            {
                videoIn.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                videoIn.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Rgb32);
                videoIn.Set(MediaTypeAttributeKeys.InterlaceMode, 2u);
                videoIn.Set(MediaTypeAttributeKeys.FrameSize, Pack(_width, _height));
                videoIn.Set(MediaTypeAttributeKeys.FrameRate, Pack(settings.Fps, 1));
                videoIn.Set(MediaTypeAttributeKeys.PixelAspectRatio, Pack(1, 1));

                // Positive stride = top-down rows. Without it RGB input is treated as bottom-up and the
                // recording comes out upside down.
                videoIn.Set(MediaTypeAttributeKeys.DefaultStride, (uint)(_width * 4));
                _sinkWriter.SetInputMediaType(_videoStreamIndex, videoIn, null);
            }

            if (settings.IncludeAudio)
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
            _gpuSurfaces = device is not null;
        }
        catch
        {
            _sinkWriter?.Dispose();
            _sinkWriter = null;
            _deviceManager?.Dispose();
            _deviceManager = null;
            throw;
        }
    }

    /// <summary>
    /// GPU mode: creates the sink writer on the device of the first frame. When that fails (no hardware encoder that
    /// accepts DXGI surfaces, driver issues) the recording continues on the CPU path.
    /// </summary>
    private void EnsureWriterForFrame(IntPtr texturePointer)
    {
        if (!_awaitingGpuDevice)
        {
            return;
        }

        _awaitingGpuDevice = false;
        try
        {
            Marshal.AddRef(texturePointer);
            using var texture = new ID3D11Texture2D(texturePointer);
            using var device = texture.Device;
            CreateSinkWriter(device);
            _logger.LogInformation("Encoding GPU surfaces directly (zero-copy).");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The GPU surface encoder could not be set up; falling back to the CPU path.");
            CreateSinkWriter(device: null);
        }
    }

    public void WriteVideoSample(IntPtr texturePointer, Rectangle sourceRegion, TimeSpan timestamp)
    {
        if (texturePointer == IntPtr.Zero || sourceRegion.Width <= 0 || sourceRegion.Height <= 0)
        {
            return;
        }

        lock (_sync)
        {
            if (!_writing || _timeline is null || !_timeline.TryMap(timestamp, out var fileTime))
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
                EnsureWriterForFrame(texturePointer);
                if (_gpuSurfaces)
                {
                    EncodeGpuFrame(texturePointer, sourceRegion, time);
                }
                else
                {
                    EncodeFrame(texturePointer, sourceRegion, time);
                }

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
            if (!_writing)
            {
                return Task.CompletedTask;
            }

            if (_sinkWriter is null)
            {
                // GPU mode and not a single frame arrived: there is no file to finalize.
                ReleaseSession();
                throw new VideoEncoderException("Media Foundation encoder finalization failed: no video frame was captured.");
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

    /// <summary>
    /// GPU mode: copies the frame region into a fresh GPU texture (the capture frame is recycled after this call)
    /// and hands it to Media Foundation as a DXGI surface buffer. Colour conversion and encoding stay on the GPU.
    /// </summary>
    private void EncodeGpuFrame(IntPtr texturePointer, Rectangle sourceRegion, long time)
    {
        Marshal.AddRef(texturePointer);
        using var source = new ID3D11Texture2D(texturePointer);
        using var device = source.Device;
        using var context = device.ImmediateContext;

        var sourceDescription = source.Description;
        var copyWidth = Math.Min(Math.Min(sourceRegion.Width, _width), (int)sourceDescription.Width - sourceRegion.X);
        var copyHeight = Math.Min(Math.Min(sourceRegion.Height, _height), (int)sourceDescription.Height - sourceRegion.Y);
        if (copyWidth <= 0 || copyHeight <= 0)
        {
            throw new InvalidOperationException($"The frame region {sourceRegion} lies outside the {sourceDescription.Width}x{sourceDescription.Height} texture.");
        }

        // A new texture per frame: Media Foundation may still read the previous one asynchronously.
        using var target = device.CreateTexture2D(
            format: Format.B8G8R8A8_UNorm,
            width: (uint)_width,
            height: (uint)_height,
            arraySize: 1,
            mipLevels: 1,
            initialData: null,
            bindFlags: BindFlags.RenderTarget | BindFlags.ShaderResource,
            miscFlags: ResourceOptionFlags.None,
            usage: ResourceUsage.Default,
            cpuAccessFlags: CpuAccessFlags.None);

        if (copyWidth < _width || copyHeight < _height)
        {
            // Pad a smaller window with black instead of uninitialised texture memory.
            using var view = device.CreateRenderTargetView(target);
            context.ClearRenderTargetView(view, new Vortice.Mathematics.Color4(0f, 0f, 0f, 1f));
        }

        context.CopySubresourceRegion(
            target,
            0,
            0,
            0,
            0,
            source,
            0,
            new Vortice.Mathematics.Box(sourceRegion.X, sourceRegion.Y, 0, sourceRegion.X + copyWidth, sourceRegion.Y + copyHeight, 1));

        using var buffer = MediaFactory.MFCreateDXGISurfaceBuffer(Id3D11Texture2DGuid, target, 0, false);
        using (var buffer2D = buffer.QueryInterface<IMF2DBuffer>())
        {
            buffer.CurrentLength = buffer2D.ContiguousLength;
        }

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

        _deviceManager?.Dispose();
        _deviceManager = null;
        _awaitingGpuDevice = false;
        _gpuSurfaces = false;

        _staging?.Dispose();
        _staging = null;
        _stagingDevice = IntPtr.Zero;
        _timeline = null;
    }

    private static ulong Pack(int high, int low) => ((ulong)(uint)high << 32) | (uint)low;
}
