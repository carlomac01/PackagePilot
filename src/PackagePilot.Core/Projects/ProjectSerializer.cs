// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization;
using PackagePilot.Core.Models;

namespace PackagePilot.Core.Projects;

/// <summary>On-disk representation of a saved package definition (*.pkgpilot, JSON).</summary>
public sealed class ProjectDocument
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public string Name { get; set; } = string.Empty;

    public string Version { get; set; } = string.Empty;

    public string Publisher { get; set; } = string.Empty;

    public List<ProjectItem> Items { get; set; } = [];

    public DestinationKind DestinationKind { get; set; }

    public KnownUserFolder UserFolder { get; set; }

    public string SubPath { get; set; } = string.Empty;

    public string FixedPath { get; set; } = string.Empty;

    public DetectionMode DetectionMode { get; set; }
}

public sealed class ProjectItem
{
    public string Path { get; set; } = string.Empty;
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(ProjectDocument))]
internal sealed partial class ProjectJsonContext : JsonSerializerContext;

public sealed class ProjectFormatException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record ProjectLoadResult(PackageDefinition Definition, IReadOnlyList<string> Warnings);

/// <summary>
/// Saves and loads package definitions. Loading treats the file as untrusted input: size is capped, the
/// source-generated serializer only materialises the known types, enum values are range-checked and item paths
/// must be fully qualified.
/// </summary>
public static class ProjectSerializer
{
    public const long MaxFileBytes = 1024 * 1024;

    public static async Task SaveAsync(string path, PackageDefinition definition, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(definition);

        var document = new ProjectDocument
        {
            Name = definition.Name,
            Version = definition.Version,
            Publisher = definition.Publisher,
            Items = definition.Items.Select(i => new ProjectItem { Path = i.SourcePath }).ToList(),
            DestinationKind = definition.Destination.Kind,
            UserFolder = definition.Destination.UserFolder,
            SubPath = definition.Destination.SubPath,
            FixedPath = definition.Destination.FixedPath,
            DetectionMode = definition.DetectionMode,
        };

        var temporary = path + ".tmp";
        var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None);
        await using (stream.ConfigureAwait(false))
        {
            await JsonSerializer.SerializeAsync(stream, document, ProjectJsonContext.Default.ProjectDocument, cancellationToken).ConfigureAwait(false);
        }

        File.Move(temporary, path, overwrite: true);
    }

    public static async Task<ProjectLoadResult> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new ProjectFormatException("The project file does not exist.");
        }

        if (info.Length > MaxFileBytes)
        {
            throw new ProjectFormatException("The project file is too large.");
        }

        ProjectDocument? document;
        try
        {
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            await using (stream.ConfigureAwait(false))
            {
                document = await JsonSerializer.DeserializeAsync(stream, ProjectJsonContext.Default.ProjectDocument, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (JsonException ex)
        {
            throw new ProjectFormatException("The file is not a valid PackagePilot project.", ex);
        }

        return FromDocument(document ?? throw new ProjectFormatException("The project file is empty."));
    }

    internal static ProjectLoadResult FromDocument(ProjectDocument document)
    {
        if (document.SchemaVersion is < 1 or > ProjectDocument.CurrentSchemaVersion)
        {
            throw new ProjectFormatException(
                $"This project was saved by a newer version of PackagePilot (schema {document.SchemaVersion}).");
        }

        if (!Enum.IsDefined(document.DestinationKind) || !Enum.IsDefined(document.UserFolder) || !Enum.IsDefined(document.DetectionMode))
        {
            throw new ProjectFormatException("The project file contains an unknown setting.");
        }

        var warnings = new List<string>();
        var items = new List<ContentItem>();
        foreach (var item in document.Items ?? [])
        {
            if (string.IsNullOrWhiteSpace(item?.Path) || !Path.IsPathFullyQualified(item.Path))
            {
                warnings.Add($"Ignored an item with an invalid path: '{item?.Path}'.");
                continue;
            }

            var full = Path.GetFullPath(item.Path);
            if (!File.Exists(full) && !Directory.Exists(full))
            {
                warnings.Add($"'{full}' was not found and has been removed from the list.");
                continue;
            }

            items.Add(ContentItem.FromPath(full));
        }

        var definition = new PackageDefinition
        {
            Name = Truncate(document.Name, 256),
            Version = Truncate(document.Version, 256),
            Publisher = Truncate(document.Publisher, 512),
            Items = items,
            Destination = new PackageDestination
            {
                Kind = document.DestinationKind,
                UserFolder = document.UserFolder,
                SubPath = Truncate(document.SubPath, 1024),
                FixedPath = Truncate(document.FixedPath, 1024),
            },
            DetectionMode = document.DetectionMode,
        };

        return new ProjectLoadResult(definition, warnings);
    }

    private static string Truncate(string? value, int max) =>
        string.IsNullOrEmpty(value) ? string.Empty : value.Length <= max ? value : value[..max];
}
