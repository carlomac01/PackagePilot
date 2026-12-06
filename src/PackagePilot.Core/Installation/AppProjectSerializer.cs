// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization;
using PackagePilot.Core.Models;
using PackagePilot.Core.Projects;

namespace PackagePilot.Core.Installation;

/// <summary>
/// On-disk representation of a saved install-app definition (*.pkgapp, JSON). The licence key is deliberately not
/// part of it: only <see cref="UsesLicenseKey"/> records that one was entered, so it can be asked for again.
/// </summary>
public sealed class AppProjectDocument
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public string Name { get; set; } = string.Empty;

    public string Version { get; set; } = string.Empty;

    public string Publisher { get; set; } = string.Empty;

    public string InstallerPath { get; set; } = string.Empty;

    public string InstallerArguments { get; set; } = string.Empty;

    public List<ProjectItem> SupportingItems { get; set; } = [];

    public List<AppProjectStep> BeforeSteps { get; set; } = [];

    public List<AppProjectStep> AfterSteps { get; set; } = [];

    public string SuccessExitCodes { get; set; } = "0, 3010, 1641";

    public RestartBehavior RestartBehavior { get; set; } = RestartBehavior.FollowInstaller;

    public bool WriteInstallerLog { get; set; } = true;

    public bool UsesLicenseKey { get; set; }

    public AppProjectDetection Detection { get; set; } = new();

    public AppProjectUninstall Uninstall { get; set; } = new();
}

public sealed class AppProjectStep
{
    public InstallStepKind Kind { get; set; }

    public string Names { get; set; } = string.Empty;

    public string Path { get; set; } = string.Empty;

    public string Arguments { get; set; } = string.Empty;

    public string Destination { get; set; } = string.Empty;

    public int Seconds { get; set; } = 3;

    public bool ContinueOnError { get; set; }

    public bool OnlyIfExists { get; set; } = true;

    public string SuccessExitCodes { get; set; } = string.Empty;

    public bool CopyContents { get; set; }
}

public sealed class AppProjectDetection
{
    public DetectionKind Kind { get; set; }

    public string DisplayName { get; set; } = string.Empty;

    public string MinimumVersion { get; set; } = string.Empty;

    public string FilePath { get; set; } = string.Empty;

    public string ProductCode { get; set; } = string.Empty;
}

public sealed class AppProjectUninstall
{
    public UninstallKind Kind { get; set; }

    public string DisplayName { get; set; } = string.Empty;

    public string Arguments { get; set; } = string.Empty;

    public string Path { get; set; } = string.Empty;

    public string ProductCode { get; set; } = string.Empty;

    public string StopProcesses { get; set; } = string.Empty;
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppProjectDocument))]
internal sealed partial class AppProjectJsonContext : JsonSerializerContext;

/// <param name="Definition">The loaded definition (licence key always empty).</param>
/// <param name="UsesLicenseKey">The saved definition had a licence key, which must be entered again.</param>
public sealed record AppProjectLoadResult(AppInstallDefinition Definition, bool UsesLicenseKey, IReadOnlyList<string> Warnings);

/// <summary>
/// Saves and loads install-app definitions. Loading treats the file as untrusted input: size and counts are capped,
/// only known types are materialised, enums are range-checked and file paths must be fully qualified. The loaded
/// values are validated again (by <see cref="AppInstallValidator"/>) before anything is generated.
/// </summary>
public static class AppProjectSerializer
{
    public const long MaxFileBytes = 1024 * 1024;
    public const int MaxSteps = 100;
    public const int MaxItems = 500;

    public static async Task SaveAsync(string path, AppInstallDefinition definition, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(definition);

        var document = ToDocument(definition);
        var temporary = path + ".tmp";
        var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None);
        await using (stream.ConfigureAwait(false))
        {
            await JsonSerializer.SerializeAsync(stream, document, AppProjectJsonContext.Default.AppProjectDocument, cancellationToken).ConfigureAwait(false);
        }

        File.Move(temporary, path, overwrite: true);
    }

    public static async Task<AppProjectLoadResult> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new ProjectFormatException("The file does not exist.");
        }

        if (info.Length > MaxFileBytes)
        {
            throw new ProjectFormatException("The file is too large.");
        }

        AppProjectDocument? document;
        try
        {
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            await using (stream.ConfigureAwait(false))
            {
                document = await JsonSerializer.DeserializeAsync(stream, AppProjectJsonContext.Default.AppProjectDocument, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (JsonException ex)
        {
            throw new ProjectFormatException("The file is not a valid PackagePilot app definition.", ex);
        }

        return FromDocument(document ?? throw new ProjectFormatException("The file is empty."));
    }

    internal static AppProjectDocument ToDocument(AppInstallDefinition definition) => new()
    {
        Name = definition.Name,
        Version = definition.Version,
        Publisher = definition.Publisher,
        InstallerPath = definition.InstallerPath,
        InstallerArguments = definition.InstallerArguments,
        SupportingItems = definition.SupportingItems.Select(i => new ProjectItem { Path = i.SourcePath }).ToList(),
        BeforeSteps = definition.BeforeSteps.Select(ToDocument).ToList(),
        AfterSteps = definition.AfterSteps.Select(ToDocument).ToList(),
        SuccessExitCodes = definition.SuccessExitCodes,
        RestartBehavior = definition.RestartBehavior,
        WriteInstallerLog = definition.WriteInstallerLog,
        UsesLicenseKey = definition.LicenseKey.Length > 0,
        Detection = new AppProjectDetection
        {
            Kind = definition.Detection.Kind,
            DisplayName = definition.Detection.DisplayName,
            MinimumVersion = definition.Detection.MinimumVersion,
            FilePath = definition.Detection.FilePath,
            ProductCode = definition.Detection.ProductCode,
        },
        Uninstall = new AppProjectUninstall
        {
            Kind = definition.Uninstall.Kind,
            DisplayName = definition.Uninstall.DisplayName,
            Arguments = definition.Uninstall.Arguments,
            Path = definition.Uninstall.Path,
            ProductCode = definition.Uninstall.ProductCode,
            StopProcesses = definition.Uninstall.StopProcesses,
        },
    };

    private static AppProjectStep ToDocument(InstallStep step) => new()
    {
        Kind = step.Kind,
        Names = step.Names,
        Path = step.Path,
        Arguments = step.Arguments,
        Destination = step.Destination,
        Seconds = step.Seconds,
        ContinueOnError = step.ContinueOnError,
        OnlyIfExists = step.OnlyIfExists,
        SuccessExitCodes = step.SuccessExitCodes,
        CopyContents = step.CopyContents,
    };

    internal static AppProjectLoadResult FromDocument(AppProjectDocument document)
    {
        if (document.SchemaVersion is < 1 or > AppProjectDocument.CurrentSchemaVersion)
        {
            throw new ProjectFormatException(
                $"This app definition was saved by a newer version of PackagePilot (schema {document.SchemaVersion}).");
        }

        var detection = document.Detection ?? new AppProjectDetection();
        var uninstall = document.Uninstall ?? new AppProjectUninstall();
        var before = document.BeforeSteps ?? [];
        var after = document.AfterSteps ?? [];
        if (!Enum.IsDefined(document.RestartBehavior) || !Enum.IsDefined(detection.Kind) || !Enum.IsDefined(uninstall.Kind)
            || before.Concat(after).Any(s => s is null || !Enum.IsDefined(s.Kind)))
        {
            throw new ProjectFormatException("The file contains an unknown setting.");
        }

        if (before.Count + after.Count > MaxSteps || (document.SupportingItems?.Count ?? 0) > MaxItems)
        {
            throw new ProjectFormatException("The file contains too many steps or files.");
        }

        var warnings = new List<string>();
        var installer = string.Empty;
        if (!string.IsNullOrWhiteSpace(document.InstallerPath))
        {
            if (!Path.IsPathFullyQualified(document.InstallerPath) || InstallerInspector.KindFromPath(document.InstallerPath) is null)
            {
                warnings.Add($"Ignored the installer path '{Truncate(document.InstallerPath, 260)}' because it is not valid.");
            }
            else if (!File.Exists(document.InstallerPath))
            {
                warnings.Add($"The installer '{Truncate(document.InstallerPath, 260)}' was not found. Choose it again.");
            }
            else
            {
                installer = Path.GetFullPath(document.InstallerPath);
            }
        }

        var items = new List<ContentItem>();
        foreach (var item in document.SupportingItems ?? [])
        {
            if (string.IsNullOrWhiteSpace(item?.Path) || !Path.IsPathFullyQualified(item.Path))
            {
                warnings.Add($"Ignored a supporting file with an invalid path: '{Truncate(item?.Path, 260)}'.");
                continue;
            }

            var full = Path.GetFullPath(item.Path);
            if (!File.Exists(full) && !Directory.Exists(full))
            {
                warnings.Add($"'{full}' was not found and has been removed from the supporting files.");
                continue;
            }

            items.Add(ContentItem.FromPath(full));
        }

        var definition = new AppInstallDefinition
        {
            Name = Truncate(document.Name, 256),
            Version = Truncate(document.Version, 256),
            Publisher = Truncate(document.Publisher, 512),
            InstallerPath = installer,
            InstallerKind = InstallerInspector.KindFromPath(installer) ?? InstallerKind.Exe,
            InstallerArguments = Truncate(document.InstallerArguments, 4096),
            SupportingItems = items,
            BeforeSteps = before.Select(FromDocument).ToList(),
            AfterSteps = after.Select(FromDocument).ToList(),
            SuccessExitCodes = Truncate(document.SuccessExitCodes, 256),
            RestartBehavior = document.RestartBehavior,
            WriteInstallerLog = document.WriteInstallerLog,
            Detection = new AppDetection
            {
                Kind = detection.Kind,
                DisplayName = Truncate(detection.DisplayName, 512),
                MinimumVersion = Truncate(detection.MinimumVersion, 64),
                FilePath = Truncate(detection.FilePath, 1024),
                ProductCode = Truncate(detection.ProductCode, 64),
            },
            Uninstall = new AppUninstall
            {
                Kind = uninstall.Kind,
                DisplayName = Truncate(uninstall.DisplayName, 512),
                Arguments = Truncate(uninstall.Arguments, 4096),
                Path = Truncate(uninstall.Path, 1024),
                ProductCode = Truncate(uninstall.ProductCode, 64),
                StopProcesses = Truncate(uninstall.StopProcesses, 4096),
            },
        };

        if (document.UsesLicenseKey)
        {
            warnings.Add("This app uses a licence key. Licence keys are never saved, so enter it again before building.");
        }

        return new AppProjectLoadResult(definition, document.UsesLicenseKey, warnings);
    }

    private static InstallStep FromDocument(AppProjectStep step) => new()
    {
        Kind = step.Kind,
        Names = Truncate(step.Names, 4096),
        Path = Truncate(step.Path, 1024),
        Arguments = Truncate(step.Arguments, 4096),
        Destination = Truncate(step.Destination, 1024),
        Seconds = Math.Clamp(step.Seconds, 1, 600),
        ContinueOnError = step.ContinueOnError,
        OnlyIfExists = step.OnlyIfExists,
        SuccessExitCodes = Truncate(step.SuccessExitCodes, 256),
        CopyContents = step.CopyContents,
    };

    private static string Truncate(string? value, int max) =>
        string.IsNullOrEmpty(value) ? string.Empty : value.Length <= max ? value : value[..max];
}
