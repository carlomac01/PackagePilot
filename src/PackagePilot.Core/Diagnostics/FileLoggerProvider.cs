// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;

namespace PackagePilot.Core.Diagnostics;

/// <summary>
/// Minimal daily-rolling file logger (one file per day, kept for <see cref="RetentionDays"/> days). Logs stay on
/// the local computer and contain file paths and error details only; never credentials or file contents.
/// </summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    public const int RetentionDays = 14;
    private readonly string _directory;
    private readonly LogLevel _minimumLevel;
    private readonly Lock _gate = new();

    public FileLoggerProvider(string directory, LogLevel minimumLevel = LogLevel.Information)
    {
        _directory = directory;
        _minimumLevel = minimumLevel;
        try
        {
            Directory.CreateDirectory(directory);
            PurgeOldLogs(DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Logging must never prevent the application from starting.
        }
    }

    public string CurrentLogFile => Path.Combine(_directory, $"PackagePilot-{DateTime.Now:yyyyMMdd}.log");

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose()
    {
        // Nothing to release: each write opens and closes the file so logs survive crashes.
    }

    private void Write(LogLevel level, string category, string message, Exception? exception)
    {
        var builder = new StringBuilder();
        builder.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture))
            .Append(" [").Append(level.ToString().ToUpperInvariant()[..Math.Min(4, level.ToString().Length)]).Append("] ")
            .Append(category).Append(": ").Append(message);
        if (exception is not null)
        {
            builder.AppendLine().Append(exception);
        }

        builder.AppendLine();

        lock (_gate)
        {
            try
            {
                File.AppendAllText(CurrentLogFile, builder.ToString(), Encoding.UTF8);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Swallow: a full disk or locked file must not crash the UI.
            }
        }
    }

    private void PurgeOldLogs(DateTime utcNow)
    {
        foreach (var file in Directory.EnumerateFiles(_directory, "PackagePilot-*.log"))
        {
            if (utcNow - File.GetLastWriteTimeUtc(file) > TimeSpan.FromDays(RetentionDays))
            {
                File.Delete(file);
            }
        }
    }

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None && logLevel >= provider._minimumLevel;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            if (!IsEnabled(logLevel))
            {
                return;
            }

            provider.Write(logLevel, category, formatter(state, exception), exception);
        }
    }
}
