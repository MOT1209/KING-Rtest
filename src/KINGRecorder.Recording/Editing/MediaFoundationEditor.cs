using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Vortice.MediaFoundation;
using KINGRecorder.Core.Exceptions;
using KINGRecorder.Core.Interfaces;
using KINGRecorder.Core.Media;

namespace KINGRecorder.Recording.Editing;

/// <summary>
/// Trimming (compressed samples copied, no re-encoding) and GIF export (decoded with the source reader) of MP4 files.
/// </summary>
public sealed class MediaFoundationEditor : IMediaEditor
{
    private readonly ILogger<MediaFoundationEditor> _logger;

    public MediaFoundationEditor(ILogger<MediaFoundationEditor> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public Task<string> TrimAsync(string sourcePath, TimeSpan start, TimeSpan end, CancellationToken ct = default)
    {
        Validate(sourcePath, start, end);
        var output = UniquePath(sourcePath, $"_trim_{start:mm\\.ss}-{end:mm\\.ss}", ".mp4");
        return Task.Run(() => RunWithMediaFoundation(() => Trim(sourcePath, output, start, end, ct)), ct);
    }

    public Task<string> ExportGifAsync(string sourcePath, TimeSpan start, TimeSpan end, GifExportSettings settings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Validate(sourcePath, start, end);
        if (end - start > TimeSpan.FromSeconds(settings.MaxDurationSeconds))
        {
            end = start + TimeSpan.FromSeconds(settings.MaxDurationSeconds);
        }

        var output = UniquePath(sourcePath, $"_{start:mm\\.ss}-{end:mm\\.ss}", ".gif");
        return Task.Run(() => RunWithMediaFoundation(() =>
        {
            var tempOutput = $"{output}.{Guid.NewGuid():N}.tmp";
            try
            {
                ExportGif(sourcePath, tempOutput, start, end, settings, ct);
                ct.ThrowIfCancellationRequested();
                File.Move(tempOutput, output);
                _logger.LogInformation("Exported GIF from {Source} to {Output}.", sourcePath, output);
                return output;
            }
            catch
            {
                TryDelete(tempOutput);
                throw;
            }
        }), ct);
    }

    private static void Validate(string sourcePath, TimeSpan start, TimeSpan end)
    {
        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("The recording no longer exists.", sourcePath);
        }

        if (start < TimeSpan.Zero || end <= start)
        {
            throw new ArgumentException("The end must be after the start, and the start cannot be negative.");
        }
    }

    /// <summary>A free file name next to the source: name + suffix (+ " (2)", " (3)" …) + extension.</summary>
    public static string UniquePath(string sourcePath, string suffix, string extension)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(sourcePath))!;
        var name = Path.GetFileNameWithoutExtension(sourcePath) + suffix;
        var candidate = Path.Combine(directory, name + extension);
        for (var n = 2; File.Exists(candidate); n++)
        {
            candidate = Path.Combine(directory, $"{name} ({n}){extension}");
        }

        return candidate;
    }

    private string RunWithMediaFoundation(Func<string> work)
    {
        MediaFactory.MFStartup().CheckError();
        try
        {
            return work();
        }
        finally
        {
            MediaFactory.MFShutdown();
        }
    }

    private string Trim(string sourcePath, string outputPath, TimeSpan start, TimeSpan end, CancellationToken ct)
    {
        using var reader = MediaFactory.MFCreateSourceReaderFromURL(sourcePath, null);
        reader.SetStreamSelection(SourceReaderIndex.AllStreams, false);

        // Map source streams to sink streams with their native (compressed) types: the sink writer then remuxes.
        var map = new Dictionary<int, (int SinkIndex, bool IsVideo)>();
        IMFSinkWriter? writer = null;
        try
        {
            writer = MediaFactory.MFCreateSinkWriterFromURL(outputPath, null, null);
            AddPassThrough(reader, writer, SourceReaderIndex.FirstVideoStream, isVideo: true, map);
            AddPassThrough(reader, writer, SourceReaderIndex.FirstAudioStream, isVideo: false, map);
            if (!HasVideo(map))
            {
                throw new VideoEncoderException("The recording has no video stream.");
            }

            reader.SetCurrentPosition(start.Ticks);
            writer.BeginWriting();

            var timeline = new TrimTimeline(end);
            var pending = new List<(IMFSample Sample, int Stream, long Time)>();
            var finished = new HashSet<int>();
            var written = 0;

            while (finished.Count < map.Count)
            {
                ct.ThrowIfCancellationRequested();
                var sample = reader.ReadSample(SourceReaderIndex.AnyStream, SourceReaderControlFlag.None, out var stream, out var flags, out var time);
                if ((flags & SourceReaderFlag.EndOfStream) != 0 || (flags & SourceReaderFlag.Error) != 0)
                {
                    finished.Add(stream);
                }

                if (sample is null || !map.TryGetValue(stream, out var target))
                {
                    sample?.Dispose();
                    continue;
                }

                if (timeline.IsPastEnd(time))
                {
                    finished.Add(stream);
                    sample.Dispose();
                    continue;
                }

                if (!timeline.TryMap(time, target.IsVideo, out var fileTime, out var isPending))
                {
                    if (isPending)
                    {
                        pending.Add((sample, stream, time));
                    }
                    else
                    {
                        sample.Dispose();
                    }

                    continue;
                }

                // The first video sample fixed the origin: audio read ahead of it can be placed now.
                foreach (var held in pending)
                {
                    if (timeline.TryMap(held.Time, isVideo: false, out var heldTime, out _))
                    {
                        Write(writer, map[held.Stream].SinkIndex, held.Sample, heldTime);
                        written++;
                    }

                    held.Sample.Dispose();
                }

                pending.Clear();

                Write(writer, target.SinkIndex, sample, fileTime);
                sample.Dispose();
                written++;
            }

            foreach (var held in pending)
            {
                held.Sample.Dispose();
            }

            if (written == 0)
            {
                throw new VideoEncoderException("The selected range contains no samples.");
            }

            writer.Finalize();
            _logger.LogInformation("Trimmed {Source} ({Start}–{End}) to {Output}.", sourcePath, start, end, outputPath);
            return outputPath;
        }
        catch
        {
            writer?.Dispose();
            writer = null;
            TryDelete(outputPath);
            throw;
        }
        finally
        {
            writer?.Dispose();
        }
    }

    private static bool HasVideo(Dictionary<int, (int SinkIndex, bool IsVideo)> map)
    {
        foreach (var value in map.Values)
        {
            if (value.IsVideo)
            {
                return true;
            }
        }

        return false;
    }

    private static void AddPassThrough(IMFSourceReader reader, IMFSinkWriter writer, SourceReaderIndex index, bool isVideo, Dictionary<int, (int SinkIndex, bool IsVideo)> map)
    {
        IMFMediaType nativeType;
        try
        {
            nativeType = reader.GetNativeMediaType(index, 0);
        }
        catch (SharpGen.Runtime.SharpGenException)
        {
            return; // the file has no such stream (e.g. a recording without audio)
        }

        using (nativeType)
        {
            reader.SetStreamSelection(index, true);
            var sinkIndex = writer.AddStream(nativeType);
            var streamIndex = StreamNumber(reader, isVideo);
            map[streamIndex] = (sinkIndex, isVideo);
        }
    }

    /// <summary>The actual stream number of the first video or audio stream (ReadSample reports actual numbers).</summary>
    private static int StreamNumber(IMFSourceReader reader, bool isVideo)
    {
        for (var stream = 0; stream < 16; stream++)
        {
            try
            {
                using var type = reader.GetNativeMediaType(stream, 0);
                var major = type.GetGUID(MediaTypeAttributeKeys.MajorType);
                if (major == (isVideo ? MediaTypeGuids.Video : MediaTypeGuids.Audio))
                {
                    return stream;
                }
            }
            catch (SharpGen.Runtime.SharpGenException)
            {
                break;
            }
        }

        return isVideo ? 0 : 1;
    }

    private static void Write(IMFSinkWriter writer, int sinkIndex, IMFSample sample, long fileTime)
    {
        sample.SampleTime = fileTime;
        writer.WriteSample(sinkIndex, sample);
    }

    private string ExportGif(string sourcePath, string outputPath, TimeSpan start, TimeSpan end, GifExportSettings settings, CancellationToken ct)
    {
        using var attributes = MediaFactory.MFCreateAttributes(1);
        attributes.Set(SourceReaderAttributeKeys.EnableVideoProcessing, 1u);
        using var reader = MediaFactory.MFCreateSourceReaderFromURL(sourcePath, attributes);
        reader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
        reader.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);

        using (var rgb = MediaFactory.MFCreateMediaType())
        {
            rgb.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
            rgb.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Rgb32);
            reader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, rgb);
        }

        int width, height, stride;
        using (var current = reader.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream))
        {
            var size = current.GetUInt64(MediaTypeAttributeKeys.FrameSize);
            width = (int)(size >> 32);
            height = (int)(size & 0xFFFFFFFF);
            stride = current.GetUInt32(MediaTypeAttributeKeys.DefaultStride, out var rawStride).Success
                ? unchecked((int)rawStride)
                : width * 4;
        }

        var (gifWidth, gifHeight) = ImageScaler.FitWidth(width, height, settings.MaxWidth);
        var frameInterval = TimeSpan.FromSeconds(1.0 / Math.Max(1, settings.FramesPerSecond));

        reader.SetCurrentPosition(start.Ticks);
        try
        {
            using var file = File.Create(outputPath);
            using var gif = new GifWriter(file, gifWidth, gifHeight, leaveOpen: true);
            var nextFrame = start;

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                using var sample = reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var flags, out var time);
                if ((flags & SourceReaderFlag.EndOfStream) != 0 || time > end.Ticks)
                {
                    break;
                }

                if (sample is null || time < nextFrame.Ticks)
                {
                    continue;
                }

                var frame = ReadFrame(sample, width, height, stride);
                gif.AddFrame(ImageScaler.Resize(frame, gifWidth, gifHeight), frameInterval);
                nextFrame += frameInterval;
            }

            if (gif.FrameCount == 0)
            {
                throw new VideoEncoderException("The selected range contains no video frames.");
            }

            gif.Finish();
        }
        catch
        {
            TryDelete(outputPath);
            throw;
        }

        return outputPath;
    }

    /// <summary>Copies a decoded RGB32 sample into a top-down BGRA image (handles bottom-up, negative strides).</summary>
    private static CapturedImage ReadFrame(IMFSample sample, int width, int height, int stride)
    {
        using var buffer = sample.ConvertToContiguousBuffer();
        buffer.Lock(out var data, out _, out var length);
        try
        {
            var pixels = new byte[width * height * 4];
            var absStride = Math.Abs(stride);
            for (var y = 0; y < height; y++)
            {
                var sourceRow = stride >= 0 ? y : height - 1 - y;
                var offset = (long)sourceRow * absStride;
                if (offset + (width * 4) > length)
                {
                    break;
                }

                Marshal.Copy(data + (nint)offset, pixels, y * width * 4, width * 4);
            }

            return new CapturedImage(width, height, pixels);
        }
        finally
        {
            buffer.Unlock();
        }
    }

    private void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "Could not remove the incomplete output {Path}.", path);
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "Could not remove the incomplete output {Path}.", path);
        }
    }
}
