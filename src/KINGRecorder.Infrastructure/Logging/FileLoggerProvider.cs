using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace KINGRecorder.Infrastructure.Logging;

/// <summary>
/// Writes log entries to one file per day (<c>king-yyyyMMdd.log</c>) in a log folder and keeps the most recent
/// <see cref="RetainedFiles"/> files. A WinExe has no console, so this is how users can send diagnostics.
/// </summary>
/// <remarks>
/// Logging never blocks the caller on disk I/O: entries are queued and written by one background thread, which
/// flushes after each batch so a crash loses at most the entries still in the queue.
/// </remarks>
public sealed class FileLoggerProvider : ILoggerProvider
{
    public const int RetainedFiles = 7;

    private readonly BlockingCollection<string> _queue = new(boundedCapacity: 10_000);
    private readonly Thread _writer;
    private readonly Func<DateTime> _clock;
    private readonly LogLevel _minimumLevel;
    private string? _activeFilePath;
    private int _disposed;

    public FileLoggerProvider(string directory, LogLevel minimumLevel = LogLevel.Information, Func<DateTime>? clock = null)
    {
        Directory = directory ?? throw new ArgumentNullException(nameof(directory));
        _minimumLevel = minimumLevel;
        _clock = clock ?? (() => DateTime.Now);
        System.IO.Directory.CreateDirectory(directory);
        DeleteOldFiles(_clock());

        _writer = new Thread(WriteLoop) { IsBackground = true, Name = "KING file logger" };
        _writer.Start();
    }

    /// <summary>The folder that holds the log files.</summary>
    public string Directory { get; }

    /// <summary>The default log folder: %LocalAppData%\KINGRecorder\logs.</summary>
    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KINGRecorder", "logs");

    /// <summary>The file entries written at <paramref name="time"/> go to.</summary>
    public string FileFor(DateTime time) => Path.Combine(Directory, $"king-{time:yyyyMMdd}.log");

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    internal bool IsEnabled(LogLevel level) => level != LogLevel.None && level >= _minimumLevel && Volatile.Read(ref _disposed) == 0;

    internal void Enqueue(LogLevel level, string category, string message, Exception? exception)
    {
        var builder = new StringBuilder(256);
        builder.Append(_clock().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture))
            .Append(" [").Append(Abbreviate(level)).Append("] ")
            .Append(category).Append(": ")
            .Append(message);
        if (exception is not null)
        {
            builder.AppendLine().Append(exception);
        }

        // A full queue drops the entry rather than stalling the capture or audio threads.
        _queue.TryAdd(builder.ToString());
    }

    /// <summary>Blocks until everything queued so far is on disk (for tests and shutdown).</summary>
    public void Flush(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (_queue.Count > 0 && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(10);
        }

        // Give the writer a moment to finish the batch it already took.
        Thread.Sleep(50);
    }

    private void WriteLoop()
    {
        foreach (var first in _queue.GetConsumingEnumerable())
        {
            try
            {
                var writeTime = _clock();
                var path = FileFor(writeTime);
                if (!string.Equals(path, _activeFilePath, StringComparison.OrdinalIgnoreCase))
                {
                    // Reapply retention when a long-running app crosses into a new daily log file.
                    DeleteOldFiles(writeTime);
                    _activeFilePath = path;
                }

                using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                writer.WriteLine(first);
                while (_queue.TryTake(out var next))
                {
                    writer.WriteLine(next);
                }
            }
            catch (IOException)
            {
                // The disk is full or the file is locked: logging must never take the application down.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private void DeleteOldFiles(DateTime currentTime)
    {
        try
        {
            var files = new DirectoryInfo(Directory).GetFiles("king-*.log");
            var currentFileName = Path.GetFileName(FileFor(currentTime));
            var currentFileAlreadyExists = files.Any(file => string.Equals(file.Name, currentFileName, StringComparison.OrdinalIgnoreCase));
            var filesToKeep = currentFileAlreadyExists ? RetainedFiles : RetainedFiles - 1;
            var old = files
                .OrderByDescending(file => file.Name, StringComparer.Ordinal)
                .Skip(filesToKeep);
            foreach (var file in old)
            {
                file.Delete();
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string Abbreviate(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRC",
        LogLevel.Debug => "DBG",
        LogLevel.Information => "INF",
        LogLevel.Warning => "WRN",
        LogLevel.Error => "ERR",
        LogLevel.Critical => "CRT",
        _ => "???",
    };

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _queue.CompleteAdding();
        _writer.Join(TimeSpan.FromSeconds(2));
        _queue.Dispose();
    }

    private sealed class FileLogger : ILogger
    {
        private readonly FileLoggerProvider _provider;
        private readonly string _category;

        public FileLogger(FileLoggerProvider provider, string category)
        {
            _provider = provider;
            _category = category;
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => _provider.IsEnabled(logLevel);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            _provider.Enqueue(logLevel, _category, formatter(state, exception), exception);
        }
    }
}
