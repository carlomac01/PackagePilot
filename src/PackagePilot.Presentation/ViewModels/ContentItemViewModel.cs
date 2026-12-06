// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using PackagePilot.Core.Models;

namespace PackagePilot.Presentation.ViewModels;

/// <summary>A row in the content list.</summary>
public sealed class ContentItemViewModel(ContentItem item)
{
    public ContentItem Item { get; } = item;

    public string Name => Item.Name;

    public string SourcePath => Item.SourcePath;

    public bool IsDirectory => Item.IsDirectory;

    public string Kind => Item.IsDirectory ? "Folder" : "File";

    /// <summary>Segoe Fluent Icons glyph: folder or document.</summary>
    public string Glyph => Item.IsDirectory ? FolderGlyph : FileGlyph;

    private static readonly string FolderGlyph = char.ConvertFromUtf32(0xE8B7);
    private static readonly string FileGlyph = char.ConvertFromUtf32(0xE8A5);

    public string AutomationName => $"{Kind} {Name}, {SourcePath}";
}

/// <summary>A selectable option with a display label.</summary>
public sealed record Choice<T>(T Value, string Label, string? Description = null)
{
    public override string ToString() => Label;
}

/// <summary>Details of a successful build, shown on the package page.</summary>
public sealed record BuildResultViewModel(
    string PackageFile,
    string OutputFolder,
    string DetectionScript,
    string InstallCommand,
    string UninstallCommand,
    string InstallBehavior,
    string Summary);
