using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Logging;
using KINGRecorder.Core.Models;

namespace KINGRecorder.Infrastructure.Library;

/// <summary>
/// The recordings and screenshots in an output directory: listing (newest first), metadata and deletion.
/// </summary>
public sealed class RecordingLibrary
{
    private static readonly string[] VideoExtensions = { ".mp4" };
    private static readonly string[] ImageExtensions = { ".png", ".gif" };

    private readonly ILogger<RecordingLibrary> _logger;

    public RecordingLibrary(ILogger<RecordingLibrary> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Lists recordings and screenshots in <paramref name="directory"/>, newest first.</summary>
    public IReadOnlyList<RecordingItem> List(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return Array.Empty<RecordingItem>();
        }

        var items = new List<RecordingItem>();
        foreach (var path in Directory.EnumerateFiles(directory))
        {
            var extension = Path.GetExtension(path);
            var isVideo = VideoExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
            var isImage = ImageExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
            if (!isVideo && !isImage)
            {
                continue;
            }

            try
            {
                var info = new FileInfo(path);
                if (info.Length == 0)
                {
                    continue;
                }

                var duration = isVideo ? Mp4DurationReader.TryRead(path) : null;
                if (isVideo && duration is null)
                {
                    // No moov/mvhd: a recording still being written or one that was never finalized.
                    continue;
                }

                items.Add(new RecordingItem(
                    Id: Guid.NewGuid(),
                    Title: Path.GetFileNameWithoutExtension(info.Name),
                    Filename: info.Name,
                    FilePath: info.FullName,
                    Duration: duration ?? TimeSpan.Zero,
                    FileSizeBytes: info.Length,
                    CreatedAtUtc: info.CreationTimeUtc,
                    Resolution: string.Empty,
                    Fps: 0,
                    IsScreenshot: isImage));
            }
            catch (IOException ex)
            {
                _logger.LogDebug(ex, "Skipping {Path}: it could not be read.", path);
            }
        }

        return items.OrderByDescending(item => item.CreatedAtUtc).ToList();
    }

    /// <summary>Deletes a library file only when its normalized path remains inside the configured library directory.</summary>
    public void Delete(RecordingItem item, string libraryDirectory)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentException.ThrowIfNullOrWhiteSpace(libraryDirectory);

        var extension = Path.GetExtension(item.FilePath);
        if (!VideoExtensions.Concat(ImageExtensions).Contains(extension, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Refusing to delete {item.FilePath}: it is not a recording or screenshot.");
        }

        var root = Path.GetFullPath(libraryDirectory);
        var target = Path.GetFullPath(item.FilePath);
        var rootWithSeparator = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!target.StartsWith(rootWithSeparator, comparison))
        {
            throw new InvalidOperationException($"Refusing to delete {target}: it is outside library directory {root}.");
        }

        File.Delete(target);
        _logger.LogInformation("Deleted library item {Path}.", target);
    }

    /// <summary>Human-readable size, e.g. "12.4 MB".</summary>
    public static string FormatSize(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} B" : $"{value:0.#} {units[unit]}";
    }
}
