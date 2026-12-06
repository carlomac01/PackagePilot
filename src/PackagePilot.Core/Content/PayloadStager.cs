// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using PackagePilot.Core.Models;

namespace PackagePilot.Core.Content;

/// <summary>A file that will be deployed, relative to the destination folder (for example "Tools\app.exe").</summary>
public sealed record PayloadFile(string RelativePath, long Length, string? Sha256);

/// <summary>The exact set of files and folders that a package deploys.</summary>
public sealed record PayloadManifest(
    IReadOnlyList<string> TopLevelItems,
    IReadOnlyList<PayloadFile> Files,
    IReadOnlyList<string> Directories,
    IReadOnlyList<string> SkippedLinks)
{
    public long TotalBytes => Files.Sum(f => f.Length);
}

/// <summary>Size information shown in the UI before a package is built.</summary>
public sealed record ContentSummary(int FileCount, int FolderCount, long TotalBytes, int SkippedLinks);

/// <summary>
/// Copies the selected content into a private staging folder and records exactly what was copied. Links and
/// junctions are never followed: they could point outside the selected content or create cycles.
/// </summary>
public static class PayloadStager
{
    private const int BufferSize = 1024 * 128;

    /// <summary>Counts files and bytes without copying anything.</summary>
    public static ContentSummary Summarise(IEnumerable<ContentItem> items, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        int files = 0, folders = 0, skipped = 0;
        long bytes = 0;

        foreach (var item in items)
        {
            foreach (var entry in Walk(item))
            {
                cancellationToken.ThrowIfCancellationRequested();
                switch (entry.Kind)
                {
                    case EntryKind.File:
                        files++;
                        bytes += entry.Length;
                        break;
                    case EntryKind.Directory:
                        folders++;
                        break;
                    case EntryKind.Link:
                        skipped++;
                        break;
                }
            }
        }

        return new ContentSummary(files, folders, bytes, skipped);
    }

    /// <summary>Copies every item into <paramref name="payloadDirectory"/> and returns the manifest of copied content.</summary>
    public static async Task<PayloadManifest> StageAsync(
        IReadOnlyList<ContentItem> items,
        string payloadDirectory,
        bool computeHashes,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadDirectory);

        var entries = items.SelectMany(Walk).ToList();
        var totalBytes = Math.Max(1, entries.Where(e => e.Kind == EntryKind.File).Sum(e => e.Length));
        long copiedBytes = 0;

        Directory.CreateDirectory(payloadDirectory);
        var files = new List<PayloadFile>();
        var directories = new List<string>();
        var skipped = new List<string>();
        var buffer = new byte[BufferSize];

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var destination = Path.Combine(payloadDirectory, entry.RelativePath);

            switch (entry.Kind)
            {
                case EntryKind.Link:
                    skipped.Add(entry.RelativePath);
                    break;

                case EntryKind.Directory:
                    Directory.CreateDirectory(destination);
                    directories.Add(entry.RelativePath);
                    break;

                case EntryKind.File:
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    var hash = await CopyFileAsync(entry.SourcePath, destination, computeHashes, buffer, bytes =>
                    {
                        copiedBytes += bytes;
                        progress?.Report((double)copiedBytes / totalBytes);
                    }, cancellationToken).ConfigureAwait(false);
                    files.Add(new PayloadFile(entry.RelativePath, entry.Length, hash));
                    break;
            }
        }

        progress?.Report(1);
        var topLevel = items.Select(i => i.Name).ToList();
        return new PayloadManifest(topLevel, files, directories, skipped);
    }

    private static async Task<string?> CopyFileAsync(
        string source,
        string destination,
        bool computeHash,
        byte[] buffer,
        Action<int> onBytesCopied,
        CancellationToken cancellationToken)
    {
        using var hasher = computeHash ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;

        var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using (input.ConfigureAwait(false))
        {
            var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, FileOptions.Asynchronous);
            await using (output.ConfigureAwait(false))
            {
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    hasher?.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    onBytesCopied(read);
                }
            }
        }

        File.SetLastWriteTimeUtc(destination, File.GetLastWriteTimeUtc(source));
        return hasher is null ? null : Convert.ToHexString(hasher.GetHashAndReset());
    }

    private enum EntryKind
    {
        File,
        Directory,
        Link,
    }

    private readonly record struct Entry(EntryKind Kind, string SourcePath, string RelativePath, long Length);

    /// <summary>Enumerates an item depth-first, in a stable order, without following links.</summary>
    private static IEnumerable<Entry> Walk(ContentItem item)
    {
        var root = Path.TrimEndingDirectorySeparator(item.SourcePath);
        var name = item.Name;

        if (!item.IsDirectory)
        {
            var info = new FileInfo(root);
            yield return info.Attributes.HasFlag(FileAttributes.ReparsePoint)
                ? new Entry(EntryKind.Link, root, name, 0)
                : new Entry(EntryKind.File, root, name, info.Length);
            yield break;
        }

        var pending = new Stack<(DirectoryInfo Directory, string Relative)>();
        pending.Push((new DirectoryInfo(root), name));

        while (pending.Count > 0)
        {
            var (directory, relative) = pending.Pop();
            yield return new Entry(EntryKind.Directory, directory.FullName, relative, 0);

            var children = directory.EnumerateFileSystemInfos("*", new EnumerationOptions
            {
                RecurseSubdirectories = false,
                AttributesToSkip = 0,
                IgnoreInaccessible = false,
                ReturnSpecialDirectories = false,
            }).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();

            // Files first, then sub-directories (pushed in reverse so they pop in order).
            foreach (var child in children)
            {
                var childRelative = Path.Combine(relative, child.Name);
                if (child.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    yield return new Entry(EntryKind.Link, child.FullName, childRelative, 0);
                }
                else if (child is FileInfo file)
                {
                    yield return new Entry(EntryKind.File, file.FullName, childRelative, file.Length);
                }
            }

            foreach (var child in children.OfType<DirectoryInfo>().Where(d => !d.Attributes.HasFlag(FileAttributes.ReparsePoint)).Reverse())
            {
                pending.Push((child, Path.Combine(relative, child.Name)));
            }
        }
    }
}
