// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using PackagePilot.Core;
using PackagePilot.Core.Extraction;
using PackagePilot.Core.Models;
using PackagePilot.Core.Packaging;
using PackagePilot.Core.Tooling;

namespace PackagePilot.Tests.Core;

public sealed class IntunewinExtractorTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly IntunewinExtractor _extractor;

    public IntunewinExtractorTests()
    {
        _extractor = new IntunewinExtractor(TestPaths.Create(_temp), TimeProvider.System, TestPaths.Logger<IntunewinExtractor>());
    }

    private static readonly Dictionary<string, string> SampleEntries = new()
    {
        ["Install.ps1"] = "exit 0",
        ["Payload\\Read me.txt"] = "readme",
        ["Payload\\Tools [x64]\\app's config.json"] = "{ }",
        ["Payload\\Ünïcödé\\deep.txt"] = "unicode",
        ["Payload\\empty\\"] = string.Empty,
    };

    private string Package(Dictionary<string, string>? entries = null, TestPackageWriter.Options? options = null, string name = "Contoso Tools.intunewin") =>
        TestPackageWriter.Write(_temp.Combine(name), entries ?? SampleEntries, options);

    private string WorkDirectory => TestPaths.Create(_temp).WorkDirectory;

    [Fact]
    public void ReadInfo_ReturnsMetadata()
    {
        var info = _extractor.ReadInfo(Package());

        Assert.Equal("Install.ps1", info.SetupFile);
        Assert.Equal("1.8.7.0", info.ToolVersion);
        Assert.True(info.UnencryptedContentSize > 0);
        Assert.True(info.EncryptedContentSize > info.UnencryptedContentSize);
    }

    [Fact]
    public async Task Extract_RestoresEveryFileIntoPackageSubfolder()
    {
        var output = _temp.Combine("out");

        var result = await _extractor.ExtractAsync(new ExtractionRequest(Package(), output, CreateSubfolder: true, false), null, TestContext.Current.CancellationToken);

        var folder = Path.Combine(output, "Contoso Tools");
        Assert.Equal(folder, result.DestinationFolder);
        Assert.Equal(4, result.FileCount);
        Assert.Equal("exit 0", await File.ReadAllTextAsync(Path.Combine(folder, "Install.ps1"), TestContext.Current.CancellationToken));
        Assert.Equal("{ }", await File.ReadAllTextAsync(Path.Combine(folder, "Payload", "Tools [x64]", "app's config.json"), TestContext.Current.CancellationToken));
        Assert.True(File.Exists(Path.Combine(folder, "Payload", "Ünïcödé", "deep.txt")));
        Assert.True(Directory.Exists(Path.Combine(folder, "Payload", "empty")));
        Assert.Empty(Directory.EnumerateDirectories(output, "*.partial-*"));
        Assert.Empty(Directory.EnumerateDirectories(WorkDirectory));
    }

    [Fact]
    public async Task Extract_ReportsProgressToCompletion()
    {
        var reports = new List<ExtractionProgress>();

        await _extractor.ExtractAsync(new ExtractionRequest(Package(), _temp.Combine("out"), true, false), new SynchronousProgress(reports.Add), TestContext.Current.CancellationToken);

        Assert.Equal(1, reports[^1].Fraction);
        Assert.True(reports.Select(r => r.Fraction).SequenceEqual(reports.Select(r => r.Fraction).Order()));
    }

    [Fact]
    public async Task Extract_RefusesNonEmptyDestinationUnlessOverwriteAllowed()
    {
        var output = _temp.Combine("out");
        Directory.CreateDirectory(output);
        await File.WriteAllTextAsync(Path.Combine(output, "keep.txt"), "mine", TestContext.Current.CancellationToken);
        var package = Package();

        await Assert.ThrowsAsync<ExtractionDestinationNotEmptyException>(() =>
            _extractor.ExtractAsync(new ExtractionRequest(package, output, false, false), null, TestContext.Current.CancellationToken));

        await _extractor.ExtractAsync(new ExtractionRequest(package, output, false, true), null, TestContext.Current.CancellationToken);
        Assert.Equal("mine", await File.ReadAllTextAsync(Path.Combine(output, "keep.txt"), TestContext.Current.CancellationToken));
        Assert.True(File.Exists(Path.Combine(output, "Install.ps1")));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Extract_RejectsTamperedPackagesWithoutWritingFiles(bool corruptCiphertext, bool wrongDigest)
    {
        var output = _temp.Combine("out");
        var package = Package(options: new TestPackageWriter.Options { CorruptCiphertext = corruptCiphertext, WrongDigest = wrongDigest });

        var error = await Assert.ThrowsAsync<IntunewinFormatException>(() =>
            _extractor.ExtractAsync(new ExtractionRequest(package, output, true, false), null, TestContext.Current.CancellationToken));

        Assert.Contains(corruptCiphertext ? "integrity" : "digest", error.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(output, "Contoso Tools")));
        Assert.Empty(Directory.EnumerateDirectories(WorkDirectory));
    }

    [Theory]
    [InlineData("..\\evil.txt")]
    [InlineData("Payload\\..\\..\\evil.txt")]
    [InlineData("../evil.txt")]
    [InlineData("C:\\Windows\\evil.txt")]
    [InlineData("\\rooted.txt")]
    [InlineData("Payload\\CON\\x.txt")]
    public async Task Extract_RejectsPathsThatEscapeTheDestination(string maliciousName)
    {
        var output = _temp.Combine("out");
        var package = Package(new Dictionary<string, string> { ["Install.ps1"] = "exit 0", [maliciousName] = "pwned" });

        await Assert.ThrowsAsync<IntunewinFormatException>(() =>
            _extractor.ExtractAsync(new ExtractionRequest(package, output, true, false), null, TestContext.Current.CancellationToken));

        Assert.False(File.Exists(_temp.Combine("evil.txt")));
        Assert.False(Directory.Exists(Path.Combine(output, "Contoso Tools")), "Nothing is written when any path is unsafe.");
    }

    [Fact]
    public async Task Extract_RefusesToWriteThroughJunctionInDestination()
    {
        var output = _temp.Combine("out");
        Directory.CreateDirectory(output);
        var elsewhere = _temp.CreateDirectory("elsewhere");
        CreateJunction(Path.Combine(output, "Payload"), elsewhere);

        await Assert.ThrowsAsync<IntunewinFormatException>(() =>
            _extractor.ExtractAsync(new ExtractionRequest(Package(), output, false, true), null, TestContext.Current.CancellationToken));

        Assert.Empty(Directory.EnumerateFileSystemEntries(elsewhere));
    }

    [Fact]
    public void ReadInfo_RejectsNonPackages()
    {
        var text = _temp.CreateFile("notes.intunewin", "not a zip");
        Assert.Throws<IntunewinFormatException>(() => _extractor.ReadInfo(text));

        var zip = _temp.Combine("plain.intunewin");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            archive.CreateEntry("something.txt");
        }

        Assert.Throws<IntunewinFormatException>(() => _extractor.ReadInfo(zip));
        Assert.Throws<IntunewinFormatException>(() => _extractor.ReadInfo(_temp.Combine("missing.intunewin")));
    }

    [Fact]
    public void ReadInfo_RejectsUnknownProfile() =>
        Assert.Throws<IntunewinFormatException>(() => _extractor.ReadInfo(Package(options: new TestPackageWriter.Options { Profile = "ProfileVersion9" })));

    [Fact]
    public void ReadInfo_RejectsDtdInMetadata()
    {
        const string xxe = """
            <?xml version="1.0"?>
            <!DOCTYPE ApplicationInfo [ <!ENTITY xxe SYSTEM "file:///C:/Windows/win.ini"> ]>
            <ApplicationInfo><Name>&xxe;</Name></ApplicationInfo>
            """;

        var error = Assert.Throws<IntunewinFormatException>(() =>
            _extractor.ReadInfo(Package(options: new TestPackageWriter.Options { MetadataOverride = xxe })));
        Assert.Contains("not valid", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Extract_CleansUpWhenCancelled()
    {
        var output = _temp.Combine("out");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _extractor.ExtractAsync(new ExtractionRequest(Package(), output, true, false), null, cts.Token));

        Assert.False(Directory.Exists(Path.Combine(output, "Contoso Tools")));
        Assert.Empty(Directory.EnumerateDirectories(WorkDirectory));
    }

    [Theory]
    [InlineData("C:\\p\\Contoso Tools.intunewin", "Contoso Tools")]
    [InlineData("C:\\p\\CON.intunewin", "Package")]
    [InlineData("C:\\p\\trailing..intunewin", "trailing")]
    public void SubfolderName_IsSafe(string path, string expected) => Assert.Equal(expected, IntunewinExtractor.SubfolderName(path));

    [Fact]
    public void GetDestinationFolder_RequiresFullLocalPath()
    {
        Assert.Throws<IntunewinFormatException>(() => _extractor.GetDestinationFolder(new ExtractionRequest("a.intunewin", "relative", true, false)));
        Assert.Throws<IntunewinFormatException>(() => _extractor.GetDestinationFolder(new ExtractionRequest("a.intunewin", "\\\\server\\share", true, false)));
    }

    /// <summary>Round trip with the genuine Microsoft tool: build a package, then extract it and compare every file.</summary>
    [Fact]
    public async Task Extract_PackageBuiltByGenuineContentPrepTool_RestoresContent()
    {
        var real = TestPaths.RealToolPath();
        Assert.SkipWhen(real is null, "Set PACKAGEPILOT_TEST_TOOL to a genuine IntuneWinAppUtil.exe to run this test.");

        var paths = TestPaths.Create(_temp);
        Directory.CreateDirectory(paths.ToolsDirectory);
        File.Copy(real!, paths.ContentPrepToolPath);
        var builder = new PackageBuilder(
            new ContentPrepToolService(new HttpClient(), paths, new AuthenticodeVerifier(), TestPaths.Logger<ContentPrepToolService>()),
            new ProcessRunner(), paths, TimeProvider.System, TestPaths.Logger<PackageBuilder>());
        var source = _temp.CreateDirectory("content\\Templates");
        _temp.CreateFile("content\\Templates\\Letter.dotx", "letter");
        _temp.CreateFile("content\\Templates\\Logos\\logo.svg", "<svg/>");
        var big = _temp.Combine("content\\big.bin");
        await File.WriteAllBytesAsync(big, RandomNumberGenerator.GetBytes(3 * 1024 * 1024), TestContext.Current.CancellationToken);

        var built = await builder.BuildAsync(new PackageBuildRequest(new PackageDefinition
        {
            Name = "Round Trip",
            Items = [ContentItem.FromPath(source), ContentItem.FromPath(big)],
            Destination = new PackageDestination { Kind = DestinationKind.UserFolder, UserFolder = KnownUserFolder.Documents },
        }, _temp.Combine("built"), false), null, TestContext.Current.CancellationToken);

        var result = await _extractor.ExtractAsync(new ExtractionRequest(built.Paths.PackageFile, _temp.Combine("extracted"), true, false), null, TestContext.Current.CancellationToken);

        var root = result.DestinationFolder;
        Assert.Equal("Install.ps1", result.Package.SetupFile);
        Assert.True(File.Exists(Path.Combine(root, "Install.ps1")));
        Assert.True(File.Exists(Path.Combine(root, "Uninstall.ps1")));
        Assert.Equal("letter", await File.ReadAllTextAsync(Path.Combine(root, "Payload", "Templates", "Letter.dotx"), TestContext.Current.CancellationToken));
        Assert.Equal("<svg/>", await File.ReadAllTextAsync(Path.Combine(root, "Payload", "Templates", "Logos", "logo.svg"), TestContext.Current.CancellationToken));
        Assert.Equal(SHA256.HashData(await File.ReadAllBytesAsync(big, TestContext.Current.CancellationToken)),
            SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(root, "Payload", "big.bin"), TestContext.Current.CancellationToken)));
    }

    private static void CreateJunction(string link, string target)
    {
        var info = new System.Diagnostics.ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var argument in new[] { "/c", "mklink", "/J", link, target })
        {
            info.ArgumentList.Add(argument);
        }

        using var process = System.Diagnostics.Process.Start(info)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private sealed class SynchronousProgress(Action<ExtractionProgress> report) : IProgress<ExtractionProgress>
    {
        public void Report(ExtractionProgress value) => report(value);
    }

    public void Dispose() => _temp.Dispose();
}
