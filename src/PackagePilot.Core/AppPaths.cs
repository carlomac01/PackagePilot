// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;

namespace PackagePilot.Core;

/// <summary>
/// Per-user application folders. Everything lives under %LOCALAPPDATA%\PackagePilot, which only the signed-in user
/// (and administrators) can write to. A shared folder such as C:\Users\Public would let any local user plant an
/// executable to be run by the next user who built a package.
/// </summary>
public sealed class AppPaths
{
    /// <summary>Environment variable that relocates the data folder (used for isolated UI tests).</summary>
    public const string DataDirectoryVariable = "PACKAGEPILOT_DATA_DIR";

    public AppPaths(string? root = null)
    {
        Root = root ?? ResolveDefaultRoot();
    }

    private static string ResolveDefaultRoot()
    {
        var overridden = Environment.GetEnvironmentVariable(DataDirectoryVariable);
        return !string.IsNullOrWhiteSpace(overridden) && Path.IsPathFullyQualified(overridden)
            ? Path.GetFullPath(overridden)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PackagePilot");
    }

    public string Root { get; }

    public string ToolsDirectory => Path.Combine(Root, "Tools");

    public string WorkDirectory => Path.Combine(Root, "Work");

    public string LogsDirectory => Path.Combine(Root, "Logs");

    public string SettingsFile => Path.Combine(Root, "settings.json");

    public string ContentPrepToolPath => Path.Combine(ToolsDirectory, ContentPrepToolInfo.ExecutableName);

    public static string DefaultOutputDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PackagePilot");
}

/// <summary>Product information.</summary>
public static class AppInfo
{
    public const string ProductName = "PackagePilot";
    public const string ProjectFileExtension = ".pkgpilot";

    /// <summary>Saved install-app definitions (the licence key is never stored in them).</summary>
    public const string AppProjectFileExtension = ".pkgapp";

    public static string Version { get; } = GetVersion();

    private static string GetVersion()
    {
        var version = typeof(AppInfo).Assembly.GetName().Version ?? new Version(0, 0, 0);
        return version.ToString(3);
    }

    public static string? InformationalVersion =>
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
}

/// <summary>
/// Facts about the Microsoft Win32 Content Prep Tool. PackagePilot does not redistribute this proprietary tool: its
/// licence (section 4e) does not permit sharing or publishing it. Each user downloads it from Microsoft's
/// repository and accepts Microsoft's licence terms.
/// </summary>
public static class ContentPrepToolInfo
{
    public const string ExecutableName = "IntuneWinAppUtil.exe";
    public const string PinnedVersion = "1.8.7";
    public const string PinnedSha256 = "C1BA45B5CB939E84AF064BB7FF4B38FB3DFE33C8DC1078FD9B157672EAE671F6";
    public const long MaxDownloadBytes = 10 * 1024 * 1024;

    public static readonly Uri DownloadUri =
        new("https://github.com/microsoft/Microsoft-Win32-Content-Prep-Tool/raw/v1.8.7/IntuneWinAppUtil.exe");

    public static readonly Uri LicenceUri =
        new("https://github.com/microsoft/Microsoft-Win32-Content-Prep-Tool/blob/v1.8.7/Microsoft%20License%20Terms%20For%20Win32%20Content%20Prep%20Tool.pdf");

    public static readonly Uri RepositoryUri = new("https://github.com/microsoft/Microsoft-Win32-Content-Prep-Tool");
}
