// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

namespace PackagePilot.Core.Models;

/// <summary>Per-user folders that a package can deploy into. These always install in the user context.</summary>
public enum KnownUserFolder
{
    Desktop,
    Documents,
    Downloads,
    Pictures,
    Music,
    Videos,
    LocalAppData,
    RoamingAppData,
    UserProfile,
}

/// <summary>
/// Where the packaged content is copied on the target device. Every package installs with the Intune install
/// behavior "System": standard users are commonly blocked from running PowerShell, so scripts never run as the user.
/// </summary>
public enum DestinationKind
{
    /// <summary>A folder in the profile of the user signed in at install time, resolved by the script as SYSTEM.</summary>
    UserFolder,

    /// <summary>A fixed, device-wide location such as Program Files.</summary>
    FixedPath,
}

/// <summary>How the generated detection script decides whether the package is installed.</summary>
public enum DetectionMode
{
    /// <summary>Every deployed file exists.</summary>
    FilePresence,

    /// <summary>Every deployed file exists and its SHA-256 hash matches the packaged content.</summary>
    FileHash,
}

/// <summary>Deployment destination for the package content.</summary>
public sealed record PackageDestination
{
    public DestinationKind Kind { get; init; } = DestinationKind.UserFolder;

    public KnownUserFolder UserFolder { get; init; } = KnownUserFolder.Desktop;

    /// <summary>Optional sub-folder below <see cref="UserFolder"/> (relative path).</summary>
    public string SubPath { get; init; } = string.Empty;

    /// <summary>Absolute device path, optionally starting with an allowed environment variable such as %ProgramFiles%.</summary>
    public string FixedPath { get; init; } = string.Empty;
}

/// <summary>A file or folder selected by the user for inclusion in the package.</summary>
public sealed record ContentItem(string SourcePath, bool IsDirectory)
{
    /// <summary>The name the item will have inside the package and on the target device.</summary>
    public string Name => Path.GetFileName(Path.TrimEndingDirectorySeparator(SourcePath));

    public static ContentItem FromPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var full = Path.GetFullPath(path);
        return new ContentItem(full, Directory.Exists(full));
    }
}

/// <summary>Everything required to build a Win32 package.</summary>
public sealed record PackageDefinition
{
    public string Name { get; init; } = string.Empty;

    public string Version { get; init; } = string.Empty;

    public string Publisher { get; init; } = string.Empty;

    public IReadOnlyList<ContentItem> Items { get; init; } = [];

    public PackageDestination Destination { get; init; } = new();

    public DetectionMode DetectionMode { get; init; } = DetectionMode.FilePresence;
}
