// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using PackagePilot.Core.Content;
using PackagePilot.Core.Models;
using PackagePilot.Core.Scripts;

namespace PackagePilot.Tests.Core;

/// <summary>
/// Executes the generated scripts with Windows PowerShell 5.1 (the version Intune uses) against real folders.
/// </summary>
public sealed class ScriptExecutionTests
{
    private sealed class Fixture : IDisposable
    {
        public TempDirectory Temp { get; } = new();

        public string SourceDirectory => Temp.Combine("package");

        public PayloadManifest Manifest { get; private set; } = null!;

        public GeneratedScripts Scripts { get; private set; } = null!;

        public async Task BuildAsync(PackageDefinition definition)
        {
            var manifest = await PayloadStager.StageAsync(
                definition.Items,
                Path.Combine(SourceDirectory, IntuneCommands.PayloadFolderName),
                definition.DetectionMode == DetectionMode.FileHash,
                null,
                TestContext.Current.CancellationToken);
            Manifest = manifest;
            Scripts = ScriptGenerator.Generate(definition, manifest, "1.0.0");
            File.WriteAllText(Path.Combine(SourceDirectory, "Install.ps1"), Scripts.Install, ScriptGenerator.ScriptEncoding);
            File.WriteAllText(Path.Combine(SourceDirectory, "Uninstall.ps1"), Scripts.Uninstall, ScriptGenerator.ScriptEncoding);
            File.WriteAllText(Path.Combine(SourceDirectory, "Detect.ps1"), Scripts.Detection, ScriptGenerator.ScriptEncoding);
        }

        public PowerShellResult Run(string script) => PowerShellHost.RunFile(Path.Combine(SourceDirectory, script));

        public void Dispose() => Temp.Dispose();
    }

    private static List<ContentItem> CreateContent(TempDirectory temp)
    {
        var tools = temp.CreateDirectory("source\\Tools [x64]");
        temp.CreateFile("source\\Tools [x64]\\app's config.json", "{ }");
        temp.CreateFile("source\\Tools [x64]\\nested\\deep\\Ünïcödé.txt", "unicode");
        temp.CreateDirectory("source\\Tools [x64]\\empty");
        var readme = temp.CreateFile("source\\Read me.txt", "readme");
        return [ContentItem.FromPath(tools), ContentItem.FromPath(readme)];
    }

    [Fact]
    public async Task FixedPath_InstallDetectUninstall_RoundTrip()
    {
        using var fixture = new Fixture();
        var destination = fixture.Temp.Combine("device", "Program Files", "Contoso [Tools]");
        var definition = new PackageDefinition
        {
            Name = "Contoso Tools",
            Version = "1.0",
            Items = CreateContent(fixture.Temp),
            DetectionMode = DetectionMode.FileHash,
            Destination = new PackageDestination { Kind = DestinationKind.FixedPath, FixedPath = destination },
        };
        await fixture.BuildAsync(definition);

        // Not installed yet.
        var detect = fixture.Run("Detect.ps1");
        Assert.Equal(1, detect.ExitCode);
        Assert.Equal(string.Empty, detect.StandardOutput.Trim());

        // Install (twice, to prove it is idempotent / supports reinstall).
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var install = fixture.Run("Install.ps1");
            Assert.True(install.ExitCode == 0, install.StandardOutput + install.StandardError);
        }

        Assert.True(File.Exists(Path.Combine(destination, "Read me.txt")));
        Assert.Equal("{ }", File.ReadAllText(Path.Combine(destination, "Tools [x64]", "app's config.json")));
        Assert.True(File.Exists(Path.Combine(destination, "Tools [x64]", "nested", "deep", "Ünïcödé.txt")));
        Assert.True(Directory.Exists(Path.Combine(destination, "Tools [x64]", "empty")));
        Assert.False(Directory.Exists(Path.Combine(destination, "Tools [x64]", "Tools [x64]")), "Folders must not be nested on reinstall.");

        detect = fixture.Run("Detect.ps1");
        Assert.True(detect.ExitCode == 0, detect.StandardError);
        Assert.Contains("is installed", detect.StandardOutput, StringComparison.Ordinal);

        // A modified file is reported as not installed in hash mode.
        File.WriteAllText(Path.Combine(destination, "Read me.txt"), "tampered");
        Assert.Equal(1, fixture.Run("Detect.ps1").ExitCode);
        Assert.Equal(0, fixture.Run("Install.ps1").ExitCode);
        Assert.Equal(0, fixture.Run("Detect.ps1").ExitCode);

        // Uninstall keeps files the package did not deploy.
        var userFile = Path.Combine(destination, "Tools [x64]", "user-notes.txt");
        File.WriteAllText(userFile, "keep me");
        var uninstall = fixture.Run("Uninstall.ps1");
        Assert.True(uninstall.ExitCode == 0, uninstall.StandardOutput + uninstall.StandardError);
        Assert.True(File.Exists(userFile));
        Assert.False(File.Exists(Path.Combine(destination, "Read me.txt")));
        Assert.False(Directory.Exists(Path.Combine(destination, "Tools [x64]", "nested")));
        Assert.Equal(1, fixture.Run("Detect.ps1").ExitCode);

        // Once the user's file is gone, uninstall removes the now-empty destination folders it created.
        File.Delete(userFile);
        Assert.Equal(0, fixture.Run("Uninstall.ps1").ExitCode);
        Assert.False(Directory.Exists(destination));
    }

    [Fact]
    public async Task PresenceDetection_IgnoresContentChanges_ButDetectsMissingFiles()
    {
        using var fixture = new Fixture();
        var destination = fixture.Temp.Combine("device", "Tools");
        var definition = new PackageDefinition
        {
            Name = "Contoso",
            Items = CreateContent(fixture.Temp),
            DetectionMode = DetectionMode.FilePresence,
            Destination = new PackageDestination { Kind = DestinationKind.FixedPath, FixedPath = destination },
        };
        await fixture.BuildAsync(definition);

        Assert.Equal(0, fixture.Run("Install.ps1").ExitCode);
        File.WriteAllText(Path.Combine(destination, "Read me.txt"), "changed");
        Assert.Equal(0, fixture.Run("Detect.ps1").ExitCode);

        File.Delete(Path.Combine(destination, "Tools [x64]", "nested", "deep", "Ünïcödé.txt"));
        Assert.Equal(1, fixture.Run("Detect.ps1").ExitCode);
    }

    [Fact]
    public async Task UserFolder_InstallDetectUninstall_InCurrentUserContext()
    {
        using var fixture = new Fixture();
        var subPath = "PackagePilotTests\\" + Guid.NewGuid().ToString("N")[..8];
        var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), subPath);
        try
        {
            var definition = new PackageDefinition
            {
                Name = "Contoso",
                Items = CreateContent(fixture.Temp),
                Destination = new PackageDestination { Kind = DestinationKind.UserFolder, UserFolder = KnownUserFolder.LocalAppData, SubPath = subPath },
            };
            await fixture.BuildAsync(definition);

            var install = fixture.Run("Install.ps1");
            Assert.True(install.ExitCode == 0, install.StandardOutput + install.StandardError);
            Assert.True(File.Exists(Path.Combine(expected, "Read me.txt")));
            Assert.Equal(0, fixture.Run("Detect.ps1").ExitCode);

            Assert.Equal(0, fixture.Run("Uninstall.ps1").ExitCode);
            Assert.False(Directory.Exists(expected));
            Assert.False(Directory.Exists(Path.GetDirectoryName(expected)), "The empty parent folder created for the package is removed.");
            Assert.True(Directory.Exists(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));
        }
        finally
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PackagePilotTests");
            if (Directory.Exists(expected))
            {
                Directory.Delete(expected, true);
            }

            if (Directory.Exists(root) && !Directory.EnumerateFileSystemEntries(root).Any())
            {
                Directory.Delete(root);
            }
        }
    }

    /// <summary>
    /// Runs the generated user-folder resolution (the code that runs as SYSTEM on devices) with real PowerShell and
    /// compares it with the folder Windows reports for the signed-in user, including any OneDrive redirection.
    /// </summary>
    [Theory]
    [InlineData(KnownUserFolder.Desktop, Environment.SpecialFolder.Desktop)]
    [InlineData(KnownUserFolder.Documents, Environment.SpecialFolder.MyDocuments)]
    [InlineData(KnownUserFolder.Pictures, Environment.SpecialFolder.MyPictures)]
    [InlineData(KnownUserFolder.Music, Environment.SpecialFolder.MyMusic)]
    [InlineData(KnownUserFolder.Videos, Environment.SpecialFolder.MyVideos)]
    [InlineData(KnownUserFolder.LocalAppData, Environment.SpecialFolder.LocalApplicationData)]
    [InlineData(KnownUserFolder.RoamingAppData, Environment.SpecialFolder.ApplicationData)]
    [InlineData(KnownUserFolder.UserProfile, Environment.SpecialFolder.UserProfile)]
    public void UserFolder_ResolvesToSignedInUsersKnownFolder(KnownUserFolder folder, Environment.SpecialFolder expected)
    {
        using var temp = new TempDirectory();
        var script = WriteDetectionScript(temp, folder, "Sub\\Folder");

        var resolved = PowerShellHost.ResolveDestination(script);

        Assert.Equal(Path.Combine(Environment.GetFolderPath(expected), "Sub", "Folder"), resolved, ignoreCase: true);
    }

    [Fact]
    public void Downloads_ResolvesToAnExistingFolderInTheUsersProfile()
    {
        using var temp = new TempDirectory();
        var resolved = PowerShellHost.ResolveDestination(WriteDetectionScript(temp, KnownUserFolder.Downloads, string.Empty));

        Assert.True(Directory.Exists(resolved), resolved);
        Assert.EndsWith("Downloads", resolved, StringComparison.OrdinalIgnoreCase);
    }

    private static string WriteDetectionScript(TempDirectory temp, KnownUserFolder folder, string subPath)
    {
        var definition = new PackageDefinition
        {
            Name = "Probe",
            Destination = new PackageDestination { Kind = DestinationKind.UserFolder, UserFolder = folder, SubPath = subPath },
        };
        var manifest = new PayloadManifest(["a.txt"], [new PayloadFile("a.txt", 1, null)], [], []);
        var path = temp.Combine("Detect.ps1");
        File.WriteAllText(path, ScriptGenerator.Generate(definition, manifest, "1.0.0").Detection, ScriptGenerator.ScriptEncoding);
        return path;
    }

    [Fact]
    public async Task Install_FailsWithExitCode1_WhenPayloadIsMissing()
    {
        using var fixture = new Fixture();
        var definition = new PackageDefinition
        {
            Name = "Contoso",
            Items = CreateContent(fixture.Temp),
            Destination = new PackageDestination { Kind = DestinationKind.FixedPath, FixedPath = fixture.Temp.Combine("device", "Tools") },
        };
        await fixture.BuildAsync(definition);
        Directory.Delete(Path.Combine(fixture.SourceDirectory, IntuneCommands.PayloadFolderName), true);

        var result = fixture.Run("Install.ps1");
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("payload folder was not found", result.StandardOutput, StringComparison.Ordinal);
    }
}
