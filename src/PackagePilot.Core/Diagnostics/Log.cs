// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging;

namespace PackagePilot.Core.Diagnostics;

/// <summary>Source-generated, allocation-free log messages for the core library.</summary>
internal static partial class Log
{
    [LoggerMessage(1000, LogLevel.Information, "Downloading the Content Prep Tool {Version} from {Uri}")]
    public static partial void ToolDownloadStarted(ILogger logger, string version, Uri uri);

    [LoggerMessage(1001, LogLevel.Warning, "Downloaded tool hash {Hash} does not match the pinned hash")]
    public static partial void ToolHashMismatch(ILogger logger, string? hash);

    [LoggerMessage(1002, LogLevel.Information, "Content Prep Tool installed to {Path}")]
    public static partial void ToolInstalled(ILogger logger, string path);

    [LoggerMessage(1003, LogLevel.Information, "Imported the Content Prep Tool from {Source}")]
    public static partial void ToolImported(ILogger logger, string source);

    [LoggerMessage(1004, LogLevel.Warning, "Rejected tool with signature status: {Message}")]
    public static partial void ToolRejected(ILogger logger, string message);

    [LoggerMessage(2000, LogLevel.Information, "Building package {Name} in {WorkDirectory}")]
    public static partial void BuildStarted(ILogger logger, string name, string workDirectory);

    [LoggerMessage(2001, LogLevel.Debug, "IntuneWinAppUtil: {Line}")]
    public static partial void ToolOutput(ILogger logger, string line);

    [LoggerMessage(2002, LogLevel.Error, "Content Prep Tool failed with exit code {ExitCode}. Output: {Output}")]
    public static partial void ToolFailed(ILogger logger, int exitCode, string output);

    [LoggerMessage(2003, LogLevel.Information, "Built {PackageFile} ({Files} files) in {Elapsed}")]
    public static partial void BuildCompleted(ILogger logger, string packageFile, int files, TimeSpan elapsed);

    [LoggerMessage(2004, LogLevel.Information, "Build of {Name} cancelled")]
    public static partial void BuildCancelled(ILogger logger, string name);

    [LoggerMessage(2005, LogLevel.Error, "Build of {Name} failed")]
    public static partial void BuildFailed(ILogger logger, Exception exception, string name);

    [LoggerMessage(2100, LogLevel.Information, "Extracting {Package} to {Destination}")]
    public static partial void ExtractionStarted(ILogger logger, string package, string destination);

    [LoggerMessage(2101, LogLevel.Information, "Extracted {Files} files to {Destination} in {Elapsed}")]
    public static partial void ExtractionCompleted(ILogger logger, string destination, int files, TimeSpan elapsed);

    [LoggerMessage(2102, LogLevel.Error, "Extraction of {Package} failed")]
    public static partial void ExtractionFailed(ILogger logger, Exception exception, string package);

    [LoggerMessage(3000, LogLevel.Warning, "Settings file is unexpectedly large; using defaults")]
    public static partial void SettingsTooLarge(ILogger logger);

    [LoggerMessage(3001, LogLevel.Warning, "Settings could not be read; using defaults")]
    public static partial void SettingsUnreadable(ILogger logger, Exception exception);
}
