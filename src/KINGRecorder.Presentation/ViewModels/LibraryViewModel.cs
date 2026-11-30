using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using KINGRecorder.Core.Models;
using KINGRecorder.Infrastructure.Library;
using KINGRecorder.Presentation.Services;

namespace KINGRecorder.Presentation.ViewModels;

/// <summary>One row of the recordings library.</summary>
public sealed record LibraryEntry(RecordingItem Item, string Title, string Details, string Kind);

/// <summary>Lists the recordings and screenshots of the output folder; open, reveal and delete them.</summary>
public sealed partial class LibraryViewModel : ObservableObject
{
    private readonly RecordingLibrary _library;
    private readonly IFileLauncher _launcher;
    private readonly MainViewModel _main;
    private readonly ILogger<LibraryViewModel> _logger;

    [ObservableProperty]
    private int _selectedIndex = -1;

    [ObservableProperty]
    private bool _isEmpty = true;

    [ObservableProperty]
    private string? _errorMessage;

    public LibraryViewModel(RecordingLibrary library, IFileLauncher launcher, MainViewModel main, ILogger<LibraryViewModel> logger)
    {
        _library = library ?? throw new ArgumentNullException(nameof(library));
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _main = main ?? throw new ArgumentNullException(nameof(main));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _main.ItemSaved += (_, _) => _ = RefreshAsync();
    }

    public ObservableCollection<LibraryEntry> Items { get; } = new();

    private LibraryEntry? Selected =>
        SelectedIndex >= 0 && SelectedIndex < Items.Count ? Items[SelectedIndex] : null;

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
        if (Run(() => _library.Delete(entry.Item)))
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
