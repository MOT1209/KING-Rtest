using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using KINGRecorder.Core.Interfaces;
using KINGRecorder.Core.Models;
using KINGRecorder.Infrastructure.Library;
using KINGRecorder.Presentation.Services;

namespace KINGRecorder.Presentation.ViewModels;

/// <summary>One row of the recordings library. The thumbnail is filled in after the list is shown.</summary>
public sealed partial class LibraryEntry : ObservableObject
{
    public LibraryEntry(RecordingItem item, string title, string details, string kind)
    {
        Item = item;
        Title = title;
        Details = details;
        Kind = kind;
    }

    public RecordingItem Item { get; }

    public string Title { get; }

    public string Details { get; }

    public string Kind { get; }

    /// <summary>Path of the preview image, or null until it is ready (or when none can be made).</summary>
    [ObservableProperty]
    private string? _thumbnailPath;
}

/// <summary>Lists the recordings and screenshots of the output folder; open, reveal and delete them.</summary>
public sealed partial class LibraryViewModel : ObservableObject
{
    private readonly RecordingLibrary _library;
    private readonly IFileLauncher _launcher;
    private readonly IThumbnailService _thumbnails;
    private readonly IMediaEditor _editor;
    private readonly MainViewModel _main;
    private readonly ILogger<LibraryViewModel> _logger;

    [ObservableProperty]
    private int _selectedIndex = -1;

    [ObservableProperty]
    private bool _isEmpty = true;

    [ObservableProperty]
    private string? _errorMessage;

    /// <summary>True when the selected item is a video (trim and GIF export apply).</summary>
    [ObservableProperty]
    private bool _isVideoSelected;

    /// <summary>Start of the range to trim or export, in seconds.</summary>
    [ObservableProperty]
    private double _rangeStart;

    /// <summary>End of the range to trim or export, in seconds.</summary>
    [ObservableProperty]
    private double _rangeEnd;

    /// <summary>Duration of the selected video in seconds (the range's upper bound).</summary>
    [ObservableProperty]
    private double _selectedDuration;

    [ObservableProperty]
    private bool _isBusy;

    public LibraryViewModel(RecordingLibrary library, IFileLauncher launcher, IThumbnailService thumbnails, IMediaEditor editor, MainViewModel main, ILogger<LibraryViewModel> logger)
    {
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        _thumbnails = thumbnails ?? throw new ArgumentNullException(nameof(thumbnails));
        _library = library ?? throw new ArgumentNullException(nameof(library));
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _main = main ?? throw new ArgumentNullException(nameof(main));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _main.ItemSaved += (_, _) => _ = RefreshAsync();
    }

    public ObservableCollection<LibraryEntry> Items { get; } = new();

    private LibraryEntry? Selected =>
        SelectedIndex >= 0 && SelectedIndex < Items.Count ? Items[SelectedIndex] : null;

    partial void OnSelectedIndexChanged(int value)
    {
        var entry = Selected;
        IsVideoSelected = entry is { Item.IsScreenshot: false };
        SelectedDuration = entry?.Item.Duration.TotalSeconds ?? 0;
        RangeStart = 0;
        RangeEnd = Math.Round(SelectedDuration, 1);
    }

    /// <summary>Copies the selected range into a new MP4 (no re-encoding; it starts at the nearest key frame).</summary>
    [RelayCommand]
    private Task TrimAsync() => EditAsync((entry, start, end) => _editor.TrimAsync(entry.Item.FilePath, start, end));

    /// <summary>Exports the selected range as an animated GIF (640 px wide, 10 fps, at most 30 s).</summary>
    [RelayCommand]
    private Task ExportGifAsync() =>
        EditAsync((entry, start, end) => _editor.ExportGifAsync(entry.Item.FilePath, start, end, new GifExportSettings()));

    private async Task EditAsync(Func<LibraryEntry, TimeSpan, TimeSpan, Task<string>> edit)
    {
        if (Selected is not { Item.IsScreenshot: false } entry || IsBusy)
        {
            return;
        }

        ErrorMessage = null;
        IsBusy = true;
        try
        {
            var start = TimeSpan.FromSeconds(Math.Max(0, RangeStart));
            var end = TimeSpan.FromSeconds(Math.Min(SelectedDuration, Math.Max(RangeStart + 0.1, RangeEnd)));
            var output = await edit(entry, start, end).ConfigureAwait(true);
            await RefreshAsync().ConfigureAwait(true);
            var index = Items.ToList().FindIndex(item => string.Equals(item.Item.FilePath, output, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                SelectedIndex = index;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Editing {Path} failed.", entry.Item.FilePath);
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        ErrorMessage = null;
        var directory = _main.CurrentOptions.OutputDirectory;
        IReadOnlyList<RecordingItem> items;
        try
        {
            items = await Task.Run(() => _library.List(directory)).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Listing the library in {Directory} failed.", directory);
            ErrorMessage = ex.Message;
            return;
        }

        Items.Clear();
        foreach (var item in items)
        {
            Items.Add(ToEntry(item));
        }

        IsEmpty = Items.Count == 0;
        SelectedIndex = Items.Count > 0 ? 0 : -1;

        await LoadThumbnailsAsync(Items.ToList()).ConfigureAwait(true);
    }

    /// <summary>Fills in thumbnails one by one; the list is usable while they load.</summary>
    private async Task LoadThumbnailsAsync(IReadOnlyList<LibraryEntry> entries)
    {
        foreach (var entry in entries)
        {
            try
            {
                entry.ThumbnailPath = await _thumbnails.GetThumbnailPathAsync(entry.Item.FilePath).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "No thumbnail for {Path}.", entry.Item.FilePath);
            }
        }
    }

    [RelayCommand]
    private void Open()
    {
        if (Selected is { } entry)
        {
            Run(() => _launcher.Open(entry.Item.FilePath));
        }
    }

    [RelayCommand]
    private void ShowInFolder()
    {
        if (Selected is { } entry)
        {
            Run(() => _launcher.ShowInFolder(entry.Item.FilePath));
        }
    }

    /// <summary>Opens the folder with the daily log files (to send them when reporting a problem).</summary>
    [RelayCommand]
    private void OpenLogsFolder() =>
        Run(() => _launcher.OpenFolder(KINGRecorder.Infrastructure.Logging.FileLoggerProvider.DefaultDirectory));

    [RelayCommand]
    private void OpenOutputFolder() => Run(() => _launcher.OpenFolder(_main.CurrentOptions.OutputDirectory));

    [RelayCommand]
    private void Delete()
    {
        if (Selected is not { } entry)
        {
            return;
        }

        var index = SelectedIndex;
        if (Run(() => _library.Delete(entry.Item, _main.CurrentOptions.OutputDirectory)))
        {
            Items.RemoveAt(index);
            IsEmpty = Items.Count == 0;
            SelectedIndex = Math.Min(index, Items.Count - 1);
        }
    }

    private bool Run(Action action)
    {
        ErrorMessage = null;
        try
        {
            action();
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "A library action failed.");
            ErrorMessage = ex.Message;
            return false;
        }
    }

    public static LibraryEntry ToEntry(RecordingItem item)
    {
        var created = item.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        var size = RecordingLibrary.FormatSize(item.FileSizeBytes);
        var details = item.IsScreenshot
            ? $"{created} • {size}"
            : $"{created} • {item.Duration:hh\\:mm\\:ss} • {size}";
        return new LibraryEntry(item, item.Title, details, item.IsScreenshot ? "🖼" : "🎬");
    }
}
