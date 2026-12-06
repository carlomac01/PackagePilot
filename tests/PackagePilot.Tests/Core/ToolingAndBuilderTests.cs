// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.IO.Compression;
using System.Net;
using PackagePilot.Core;
using PackagePilot.Core.Models;
using PackagePilot.Core.Packaging;
using PackagePilot.Core.Tooling;

namespace PackagePilot.Tests.Core;

public sealed class AuthenticodeVerifierTests
{
    [Fact]
    public void MicrosoftSignedExecutable_IsTrusted()
    {
        // dotnet.exe carries an embedded Microsoft Corporation Authenticode signature.
        var dotnet = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
        Assert.SkipUnless(File.Exists(dotnet), "dotnet.exe is not installed in Program Files.");

        var result = new AuthenticodeVerifier().Verify(dotnet);

        Assert.True(result.IsValid, result.Message);
        Assert.True(result.IsTrustedMicrosoftSignature);
    }

    [Fact]
    public void UnsignedFile_IsNotTrusted()
    {
        using var temp = new TempDirectory();
        var file = temp.CreateFile("fake.exe", "MZ not really an executable");

        var result = new AuthenticodeVerifier().Verify(file);

        Assert.False(result.IsValid);
        Assert.False(result.IsTrustedMicrosoftSignature);
    }

    [Fact]
    public void MissingFile_IsNotTrusted() =>
        Assert.False(new AuthenticodeVerifier().Verify("C:\\does\\not\\exist.exe").IsValid);

    [Fact]
    public void SignatureFromAnotherOrganisation_IsNotTrustedMicrosoft() =>
        Assert.False(new SignatureCheckResult(true, "CN=Contoso, O=Contoso", "Contoso", "ok").IsTrustedMicrosoftSignature);

    [Theory]
    [InlineData("CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US", "Microsoft Corporation")]
    [InlineData("CN=Evil, O=Microsoft Corporation Fake, C=US", "Microsoft Corporation Fake")]
    [InlineData("CN=No Organisation", null)]
    public void GetRdnValue_ReadsOrganisation(string subject, string? expected) =>
        Assert.Equal(expected, AuthenticodeVerifier.GetRdnValue(subject, "O"));
}

public sealed class ContentPrepToolServiceTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            var response = respond(request);
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }

    private static ContentPrepToolService Create(TempDirectory temp, HttpMessageHandler handler, IAuthenticodeVerifier verifier) =>
        new(new HttpClient(handler), TestPaths.Create(temp), verifier, TestPaths.Logger<ContentPrepToolService>());

    [Fact]
    public void GetStatus_ReportsMissingTool()
    {
        using var temp = new TempDirectory();
        var service = Create(temp, new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)), new FakeVerifier(true));

        var status = service.GetStatus();

        Assert.False(status.Exists);
        Assert.False(status.IsReady);
    }

    [Fact]
    public async Task Download_RejectsContentThatDoesNotMatchPinnedHash()
    {
        using var temp = new TempDirectory();
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent("tampered"u8.ToArray()) });
        var service = Create(temp, handler, new FakeVerifier(true));

        var error = await Assert.ThrowsAsync<ToolVerificationException>(() => service.DownloadAsync(null, TestContext.Current.CancellationToken));

        Assert.Contains("SHA-256", error.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(service.ToolPath));
        Assert.False(File.Exists(service.ToolPath + ".download"));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Download_RejectsOversizedResponses()
    {
        using var temp = new TempDirectory();
        var content = new ByteArrayContent(new byte[16]);
        content.Headers.ContentLength = ContentPrepToolInfo.MaxDownloadBytes + 1;
        var service = Create(temp, new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = content }), new FakeVerifier(true));

        await Assert.ThrowsAsync<ToolVerificationException>(() => service.DownloadAsync(null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Download_PropagatesHttpErrors()
    {
        using var temp = new TempDirectory();
        var service = Create(temp, new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)), new FakeVerifier(true));

        await Assert.ThrowsAsync<HttpRequestException>(() => service.DownloadAsync(null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Download_AcceptsGenuineRelease()
    {
        var real = TestPaths.RealToolPath();
        Assert.SkipWhen(real is null, "Set PACKAGEPILOT_TEST_TOOL to a genuine IntuneWinAppUtil.exe 1.8.7 to run this test.");
        var bytes = await File.ReadAllBytesAsync(real!, TestContext.Current.CancellationToken);
        Assert.SkipUnless(ContentPrepToolService.ComputeSha256(real!) == ContentPrepToolInfo.PinnedSha256, "The available tool is not the pinned release.");

        using var temp = new TempDirectory();
        var service = Create(temp, new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }), new AuthenticodeVerifier());

        var status = await service.DownloadAsync(null, TestContext.Current.CancellationToken);

        Assert.True(status.IsReady, status.Signature?.Message);
        Assert.True(status.IsPinnedVersion);
    }

    [Fact]
    public async Task Import_RejectsUnsignedFiles()
    {
        using var temp = new TempDirectory();
        var fake = temp.CreateFile("IntuneWinAppUtil.exe", "MZ fake");
        var service = Create(temp, new StubHandler(_ => throw new InvalidOperationException()), new AuthenticodeVerifier());

        await Assert.ThrowsAsync<ToolVerificationException>(() => service.ImportAsync(fake, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(service.ToolPath));
    }

    [Fact]
    public async Task Import_RejectsFilesSignedByOthers()
    {
        using var temp = new TempDirectory();
        var file = temp.CreateFile("IntuneWinAppUtil.exe", "MZ");
        var service = Create(temp, new StubHandler(_ => throw new InvalidOperationException()), new FakeVerifier(true, "Contoso"));

        var error = await Assert.ThrowsAsync<ToolVerificationException>(() => service.ImportAsync(file, TestContext.Current.CancellationToken));
        Assert.Contains("Contoso", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Import_CopiesVerifiedTool()
    {
        using var temp = new TempDirectory();
        var file = temp.CreateFile("source\\IntuneWinAppUtil.exe", "MZ");
        var service = Create(temp, new StubHandler(_ => throw new InvalidOperationException()), new FakeVerifier(true));

        var status = await service.ImportAsync(file, TestContext.Current.CancellationToken);

        Assert.True(status.IsReady);
        Assert.True(File.Exists(service.ToolPath));
    }
}

public sealed class PackageBuilderTests
{
    /// <summary>Simulates IntuneWinAppUtil.exe by writing a minimal package to the -o folder.</summary>
    private sealed class FakeProcessRunner(int exitCode = 0, bool writeValidPackage = true) : IProcessRunner
    {
        public IReadOnlyList<string>? Arguments { get; private set; }

        public Task<int> RunAsync(string fileName, IReadOnlyList<string> arguments, string workingDirectory, Action<string>? onOutput, CancellationToken cancellationToken)
        {
            Arguments = arguments;
            cancellationToken.ThrowIfCancellationRequested();
            var source = arguments[1];
            Assert.True(File.Exists(Path.Combine(source, "Install.ps1")));
            Assert.True(File.Exists(Path.Combine(source, "Uninstall.ps1")));
            Assert.True(Directory.Exists(Path.Combine(source, "Payload")));

            var output = arguments[5];
            using var archive = ZipFile.Open(Path.Combine(output, "Install.intunewin"), ZipArchiveMode.Create);
            archive.CreateEntry(writeValidPackage ? "IntuneWinPackage/Metadata/Detection.xml" : "something.else");
            onOutput?.Invoke("INFO   Done!!!");
            return Task.FromResult(exitCode);
        }
    }

    private static PackageBuilder Create(TempDirectory temp, IProcessRunner runner, bool toolReady = true) =>
        new(new FakeToolService(toolReady), runner, TestPaths.Create(temp), TimeProvider.System, TestPaths.Logger<PackageBuilder>());

    private static PackageDefinition Definition(TempDirectory temp) => new()
    {
        Name = "Contoso Tools",
        Version = "1.0",
        Items = [ContentItem.FromPath(temp.CreateFile("content\\a.txt")), ContentItem.FromPath(temp.CreateDirectory("content\\Folder"))],
        Destination = new PackageDestination { Kind = DestinationKind.UserFolder, UserFolder = KnownUserFolder.Desktop },
    };

    [Fact]
    public async Task Build_ProducesPackageScriptsAndSummary()
    {
        using var temp = new TempDirectory();
        temp.CreateFile("content\\Folder\\b.txt");
        var runner = new FakeProcessRunner();
        var builder = Create(temp, runner);
        var stages = new List<BuildStage>();

        var result = await builder.BuildAsync(
            new PackageBuildRequest(Definition(temp), temp.Combine("out"), false),
            new SynchronousProgress(p => stages.Add(p.Stage)),
            TestContext.Current.CancellationToken);

        Assert.True(File.Exists(result.Paths.PackageFile));
        Assert.EndsWith("Contoso Tools.intunewin", result.Paths.PackageFile, StringComparison.Ordinal);
        Assert.True(File.Exists(result.Paths.DetectionScript));
        Assert.True(File.Exists(Path.Combine(result.Paths.ScriptsFolder, "Install.ps1")));
        Assert.True(File.Exists(Path.Combine(result.Paths.ScriptsFolder, "Uninstall.ps1")));
        var summary = await File.ReadAllTextAsync(result.Paths.SummaryFile, TestContext.Current.CancellationToken);
        Assert.Contains(result.InstallCommand, summary, StringComparison.Ordinal);
        Assert.Contains("Install behavior:   System", summary, StringComparison.Ordinal);
        Assert.Contains("1618 = Retry", summary, StringComparison.Ordinal);
        Assert.Equal(2, result.FileCount);
        Assert.Equal(["-c", "-s", "-o", "-q"], runner.Arguments!.Where(a => a.StartsWith('-')));
        Assert.Contains(BuildStage.Packaging, stages);
        Assert.Empty(Directory.EnumerateDirectories(TestPaths.Create(temp).WorkDirectory));

        // The scripts start with a UTF-8 byte order mark for Windows PowerShell 5.1.
        var bytes = await File.ReadAllBytesAsync(result.Paths.DetectionScript, TestContext.Current.CancellationToken);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
    }

    [Fact]
    public async Task Build_RefusesToOverwriteWithoutPermission()
    {
        using var temp = new TempDirectory();
        var builder = Create(temp, new FakeProcessRunner());
        var definition = Definition(temp);
        var request = new PackageBuildRequest(definition, temp.Combine("out"), false);
        await builder.BuildAsync(request, null, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<PackageBuildException>(() => builder.BuildAsync(request, null, TestContext.Current.CancellationToken));
        await builder.BuildAsync(request with { OverwriteExisting = true }, null, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Build_FailsWhenToolIsNotReady()
    {
        using var temp = new TempDirectory();
        var builder = Create(temp, new FakeProcessRunner(), toolReady: false);

        var error = await Assert.ThrowsAsync<PackageBuildException>(() =>
            builder.BuildAsync(new PackageBuildRequest(Definition(temp), temp.Combine("out"), false), null, TestContext.Current.CancellationToken));
        Assert.Contains("Settings", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Build_FailsOnValidationErrors()
    {
        using var temp = new TempDirectory();
        var builder = Create(temp, new FakeProcessRunner());

        await Assert.ThrowsAsync<PackageBuildException>(() =>
            builder.BuildAsync(new PackageBuildRequest(new PackageDefinition(), temp.Combine("out"), false), null, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public async Task Build_FailsWhenToolFails(int exitCode, bool validPackage)
    {
        using var temp = new TempDirectory();
        var builder = Create(temp, new FakeProcessRunner(exitCode, validPackage));

        await Assert.ThrowsAsync<PackageBuildException>(() =>
            builder.BuildAsync(new PackageBuildRequest(Definition(temp), temp.Combine("out"), false), null, TestContext.Current.CancellationToken));
        Assert.Empty(Directory.EnumerateDirectories(TestPaths.Create(temp).WorkDirectory));
    }

    [Fact]
    public async Task Build_CleansUpWhenCancelled()
    {
        using var temp = new TempDirectory();
        var builder = Create(temp, new FakeProcessRunner());
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            builder.BuildAsync(new PackageBuildRequest(Definition(temp), temp.Combine("out"), false), null, cts.Token));
        Assert.False(File.Exists(builder.GetOutputPaths(Definition(temp), temp.Combine("out")).PackageFile));
    }

    [Fact]
    public void CleanupStaleWorkDirectories_RemovesOldFoldersOnly()
    {
        using var temp = new TempDirectory();
        var paths = TestPaths.Create(temp);
        var stale = Directory.CreateDirectory(Path.Combine(paths.WorkDirectory, "old"));
        stale.CreationTimeUtc = DateTime.UtcNow.AddDays(-3);
        var fresh = Directory.CreateDirectory(Path.Combine(paths.WorkDirectory, "new"));

        PackageBuilder.CleanupStaleWorkDirectories(paths, TimeSpan.FromDays(1), DateTimeOffset.UtcNow);

        Assert.False(stale.Exists);
        Assert.True(Directory.Exists(fresh.FullName));
    }

    [Theory]
    [InlineData(0, "0 bytes")]
    [InlineData(1023, "1,023 bytes")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(5L * 1024 * 1024 * 1024, "5.0 GB")]
    public void FormatBytes_UsesBinaryUnits(long bytes, string expected)
    {
        var previous = Thread.CurrentThread.CurrentCulture;
        Thread.CurrentThread.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("en-AU");
        try
        {
            Assert.Equal(expected, PackageBuilder.FormatBytes(bytes));
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previous;
        }
    }

    /// <summary>End-to-end with the genuine Microsoft tool, when one is available on this computer.</summary>
    [Fact]
    public async Task Build_WithGenuineContentPrepTool_ProducesValidPackage()
    {
        var real = TestPaths.RealToolPath();
        Assert.SkipWhen(real is null, "Set PACKAGEPILOT_TEST_TOOL to a genuine IntuneWinAppUtil.exe to run this test.");

        using var temp = new TempDirectory();
        var paths = TestPaths.Create(temp);
        Directory.CreateDirectory(paths.ToolsDirectory);
        File.Copy(real!, paths.ContentPrepToolPath);
        var toolService = new ContentPrepToolService(new HttpClient(), paths, new AuthenticodeVerifier(), TestPaths.Logger<ContentPrepToolService>());
        var builder = new PackageBuilder(toolService, new ProcessRunner(), paths, TimeProvider.System, TestPaths.Logger<PackageBuilder>());
        temp.CreateFile("content\\Folder\\nested\\b.txt", "nested");

        var result = await builder.BuildAsync(new PackageBuildRequest(Definition(temp), temp.Combine("out"), false), null, TestContext.Current.CancellationToken);

        using var archive = ZipFile.OpenRead(result.Paths.PackageFile);
        Assert.NotNull(archive.GetEntry("IntuneWinPackage/Metadata/Detection.xml"));
        Assert.NotNull(archive.GetEntry("IntuneWinPackage/Contents/IntunePackage.intunewin"));
        using var reader = new StreamReader(archive.GetEntry("IntuneWinPackage/Metadata/Detection.xml")!.Open());
        var metadata = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
        Assert.Contains("<SetupFile>Install.ps1</SetupFile>", metadata, StringComparison.Ordinal);
    }

    private sealed class SynchronousProgress(Action<PackageBuildProgress> report) : IProgress<PackageBuildProgress>
    {
        public void Report(PackageBuildProgress value) => report(value);
    }
}
