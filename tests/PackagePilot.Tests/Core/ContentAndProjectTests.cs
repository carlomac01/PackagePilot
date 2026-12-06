// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using PackagePilot.Core.Content;
using PackagePilot.Core.Models;
using PackagePilot.Core.Projects;
using PackagePilot.Core.Settings;

namespace PackagePilot.Tests.Core;

public sealed class PayloadStagerTests
{
    [Fact]
    public async Task StageAsync_CopiesTreeAndRecordsManifest()
    {
        using var temp = new TempDirectory();
        var folder = temp.CreateDirectory("src\\App");
        temp.CreateFile("src\\App\\a.txt", "alpha");
        temp.CreateFile("src\\App\\sub\\b.txt", "bravo");
        var single = temp.CreateFile("src\\single.txt", "single");
        var progress = new List<double>();

        var manifest = await PayloadStager.StageAsync(
            [ContentItem.FromPath(folder), ContentItem.FromPath(single)],
            temp.Combine("payload"),
            computeHashes: true,
            new SynchronousProgress(progress.Add),
            TestContext.Current.CancellationToken);

        Assert.Equal(["App", "single.txt"], manifest.TopLevelItems);
        Assert.Equal(["App\\a.txt", "App\\sub\\b.txt", "single.txt"], manifest.Files.Select(f => f.RelativePath).Order(StringComparer.Ordinal));
        Assert.Equal(["App", "App\\sub"], manifest.Directories);
        Assert.Equal("bravo", File.ReadAllText(temp.Combine("payload", "App", "sub", "b.txt")));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("alpha"))), manifest.Files.Single(f => f.RelativePath == "App\\a.txt").Sha256);
        Assert.Equal(1, progress[^1]);
        Assert.Equal(16, manifest.TotalBytes);
    }

    [Fact]
    public async Task StageAsync_SkipsJunctions()
    {
        using var temp = new TempDirectory();
        var folder = temp.CreateDirectory("src\\App");
        temp.CreateFile("src\\App\\a.txt");
        var target = temp.CreateDirectory("elsewhere");
        temp.CreateFile("elsewhere\\secret.txt");
        CreateJunction(Path.Combine(folder, "link"), target);

        var manifest = await PayloadStager.StageAsync([ContentItem.FromPath(folder)], temp.Combine("payload"), false, null, TestContext.Current.CancellationToken);

        Assert.Equal(["App\\link"], manifest.SkippedLinks);
        Assert.DoesNotContain(manifest.Files, f => f.RelativePath.Contains("secret", StringComparison.Ordinal));
        Assert.False(Directory.Exists(temp.Combine("payload", "App", "link")));
        Assert.Equal(1, PayloadStager.Summarise([ContentItem.FromPath(folder)], TestContext.Current.CancellationToken).SkippedLinks);
    }

    [Fact]
    public async Task StageAsync_HonoursCancellation()
    {
        using var temp = new TempDirectory();
        var file = temp.CreateFile("a.txt");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            PayloadStager.StageAsync([ContentItem.FromPath(file)], temp.Combine("payload"), false, null, cts.Token));
    }

    [Fact]
    public void Summarise_CountsFilesFoldersAndBytes()
    {
        using var temp = new TempDirectory();
        var folder = temp.CreateDirectory("App");
        temp.CreateFile("App\\a.txt", "12345");
        temp.CreateFile("App\\b\\c.txt", "123");

        var summary = PayloadStager.Summarise([ContentItem.FromPath(folder)], TestContext.Current.CancellationToken);

        Assert.Equal(2, summary.FileCount);
        Assert.Equal(2, summary.FolderCount);
        Assert.Equal(8, summary.TotalBytes);
    }

    private static void CreateJunction(string link, string target)
    {
        var info = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var argument in new[] { "/c", "mklink", "/J", link, target })
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private sealed class SynchronousProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}

public sealed class ProjectSerializerTests
{
    [Fact]
    public async Task SaveAndLoad_RoundTrips()
    {
        using var temp = new TempDirectory();
        var file = temp.CreateFile("content\\a.txt");
        var folder = temp.CreateDirectory("content\\Folder");
        var definition = new PackageDefinition
        {
            Name = "Contoso",
            Version = "1.2",
            Publisher = "Contoso Ltd",
            Items = [ContentItem.FromPath(file), ContentItem.FromPath(folder)],
            Destination = new PackageDestination { Kind = DestinationKind.FixedPath, FixedPath = "%ProgramFiles%\\Contoso", UserFolder = KnownUserFolder.Music, SubPath = "x" },
            DetectionMode = DetectionMode.FileHash,
        };
        var path = temp.Combine("project.pkgpilot");

        await ProjectSerializer.SaveAsync(path, definition, TestContext.Current.CancellationToken);
        var loaded = await ProjectSerializer.LoadAsync(path, TestContext.Current.CancellationToken);

        Assert.Empty(loaded.Warnings);
        Assert.Equal(definition.Name, loaded.Definition.Name);
        Assert.Equal(definition.Version, loaded.Definition.Version);
        Assert.Equal(definition.Publisher, loaded.Definition.Publisher);
        Assert.Equal(definition.Destination, loaded.Definition.Destination);
        Assert.Equal(definition.DetectionMode, loaded.Definition.DetectionMode);
        Assert.Equal(definition.Items, loaded.Definition.Items);
        Assert.Contains("\"FixedPath\"", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Load_RemovesMissingAndRelativeItemsWithWarnings()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("p.pkgpilot");
        var missing = temp.Combine("missing.txt").Replace("\\", "\\\\", StringComparison.Ordinal);
        await File.WriteAllTextAsync(path, $$"""
            { "SchemaVersion": 1, "Name": "X", "Items": [ { "Path": "{{missing}}" }, { "Path": "relative.txt" } ],
              "DestinationKind": "UserFolder", "UserFolder": "Desktop", "DetectionMode": "FilePresence" }
            """, TestContext.Current.CancellationToken);

        var loaded = await ProjectSerializer.LoadAsync(path, TestContext.Current.CancellationToken);

        Assert.Empty(loaded.Definition.Items);
        Assert.Equal(2, loaded.Warnings.Count);
    }

    [Theory]
    [InlineData("""{ "SchemaVersion": 99 }""")]
    [InlineData("""{ "SchemaVersion": 1, "DestinationKind": 42 }""")]
    [InlineData("""{ "SchemaVersion": 1, "DestinationKind": "Nowhere" }""")]
    [InlineData("not json")]
    [InlineData("null")]
    public async Task Load_RejectsInvalidDocuments(string json)
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("p.pkgpilot");
        await File.WriteAllTextAsync(path, json, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<ProjectFormatException>(() => ProjectSerializer.LoadAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Load_RejectsOversizedFiles()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("big.pkgpilot");
        await File.WriteAllTextAsync(path, new string(' ', (int)ProjectSerializer.MaxFileBytes + 1), TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<ProjectFormatException>(() => ProjectSerializer.LoadAsync(path, TestContext.Current.CancellationToken));
    }
}

public sealed class SettingsStoreTests
{
    [Fact]
    public void Save_PersistsSettings()
    {
        using var temp = new TempDirectory();
        var paths = TestPaths.Create(temp);
        var store = new SettingsStore(paths, TestPaths.Logger<SettingsStore>());

        store.Save(new AppSettings { Theme = AppTheme.Dark, OutputFolder = "C:\\Out", AcceptedToolLicenceVersion = "1.8.7" });
        var reloaded = new SettingsStore(paths, TestPaths.Logger<SettingsStore>()).Current;

        Assert.Equal(AppTheme.Dark, reloaded.Theme);
        Assert.Equal("C:\\Out", reloaded.OutputFolder);
        Assert.Equal("1.8.7", reloaded.AcceptedToolLicenceVersion);
    }

    [Fact]
    public void CorruptFile_FallsBackToDefaults()
    {
        using var temp = new TempDirectory();
        var paths = TestPaths.Create(temp);
        Directory.CreateDirectory(paths.Root);
        File.WriteAllText(paths.SettingsFile, "{ corrupt");

        var store = new SettingsStore(paths, TestPaths.Logger<SettingsStore>());

        Assert.Equal(new AppSettings(), store.Current);
    }
}
