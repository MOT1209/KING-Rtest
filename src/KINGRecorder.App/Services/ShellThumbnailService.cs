using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Windows.Storage;
using Windows.Storage.FileProperties;
using KINGRecorder.Presentation.Services;

namespace KINGRecorder.App.Services;

/// <summary>
/// Thumbnails from the Windows shell (the same previews File Explorer shows), cached on disk by file path, size and
/// modification time so the library opens quickly the next time.
/// </summary>
public sealed class ShellThumbnailService : IThumbnailService
{
    private const uint RequestedSize = 160;

    private readonly ILogger<ShellThumbnailService> _logger;
    private readonly string _cacheDirectory;

    public ShellThumbnailService(ILogger<ShellThumbnailService> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _cacheDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KINGRecorder",
            "thumbnails");
    }

    public async Task<string?> GetThumbnailPathAsync(string filePath)
    {
        var info = new FileInfo(filePath);
        if (!info.Exists)
        {
            return null;
        }

        Directory.CreateDirectory(_cacheDirectory);
        var cached = Path.Combine(_cacheDirectory, CacheKey(info) + ".img");
        if (File.Exists(cached))
        {
            return cached;
        }

        try
        {
            var file = await StorageFile.GetFileFromPathAsync(info.FullName);
            var isImage = info.Extension.Equals(".png", StringComparison.OrdinalIgnoreCase) || info.Extension.Equals(".gif", StringComparison.OrdinalIgnoreCase);
            var mode = isImage ? ThumbnailMode.PicturesView : ThumbnailMode.VideosView;
            using var thumbnail = await file.GetThumbnailAsync(mode, RequestedSize, ThumbnailOptions.UseCurrentScale);
            if (thumbnail is null || thumbnail.Size == 0)
            {
                return null;
            }

            using var source = thumbnail.AsStreamForRead();
            var temporary = cached + ".tmp";
            await using (var target = File.Create(temporary))
            {
                await source.CopyToAsync(target);
            }

            File.Move(temporary, cached, overwrite: true);
            return cached;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "The shell could not make a thumbnail for {Path}.", filePath);
            return null;
        }
    }

    private static string CacheKey(FileInfo info)
    {
        var text = $"{info.FullName.ToUpperInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];
    }
}
