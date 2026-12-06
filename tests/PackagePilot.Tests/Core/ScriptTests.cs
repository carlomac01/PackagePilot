// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using PackagePilot.Core.Content;
using PackagePilot.Core.Models;
using PackagePilot.Core.Scripts;

namespace PackagePilot.Tests.Core;

public sealed class ScriptGeneratorTests
{
    private static PayloadManifest Manifest(params string[] files) => new(
        files.Select(f => f.Split('\\')[0]).Distinct().ToList(),
        files.Select(f => new PayloadFile(f, 1, new string('A', 64))).ToList(),
        files.Where(f => f.Contains('\\')).Select(f => f[..f.LastIndexOf('\\')]).Distinct().ToList(),
        []);

    [Fact]
    public void UserFolderPackage_RunsAsSystemAndResolvesSignedInUser()
    {
        var definition = new PackageDefinition
        {
            Name = "Contoso",
            Destination = new PackageDestination { Kind = DestinationKind.UserFolder, UserFolder = KnownUserFolder.Documents, SubPath = "Tools/Contoso" },
        };

        var scripts = ScriptGenerator.Generate(definition, Manifest("a.txt"), "1.0.0");

        foreach (var script in new[] { scripts.Install, scripts.Uninstall, scripts.Detection })
        {
            Assert.Contains("GetOwnerSid", script, StringComparison.Ordinal);
            Assert.Contains("ProfileList", script, StringComparison.Ordinal);
            Assert.Contains("User Shell Folders", script, StringComparison.Ordinal);
            Assert.Contains("-ValueName 'Personal'", script, StringComparison.Ordinal);
            Assert.DoesNotContain("GetFolderPath", script, StringComparison.Ordinal);
            Assert.DoesNotContain("S-1-5-18", script, StringComparison.Ordinal);
        }

        Assert.Contains("'Tools\\Contoso'", scripts.Install, StringComparison.Ordinal);
        Assert.Contains("exit $RetryExitCode", scripts.Install, StringComparison.Ordinal);
        Assert.Contains("exit $RetryExitCode", scripts.Uninstall, StringComparison.Ordinal);
        Assert.Contains("$RetryExitCode = 1618", scripts.Install, StringComparison.Ordinal);
        Assert.Contains("IntuneManagementExtension\\Logs", scripts.Install, StringComparison.Ordinal);
    }

    [Fact]
    public void FixedPathPackage_ExpandsEnvironmentVariableAndLogsToIntuneFolder()
    {
        var definition = new PackageDefinition
        {
            Name = "Contoso",
            Destination = new PackageDestination { Kind = DestinationKind.FixedPath, FixedPath = "%ProgramFiles%\\Contoso\\" },
        };

        var scripts = ScriptGenerator.Generate(definition, Manifest("a.txt"), "1.0.0");

        Assert.Contains("ExpandEnvironmentVariables('%ProgramFiles%\\Contoso')", scripts.Install, StringComparison.Ordinal);
        Assert.Contains("IntuneManagementExtension\\Logs", scripts.Install, StringComparison.Ordinal);
        Assert.DoesNotContain("Get-SignedInUser", scripts.Install, StringComparison.Ordinal);
        Assert.DoesNotContain("1618", scripts.Install, StringComparison.Ordinal);
    }

    [Fact]
    public void DownloadsFolder_UsesKnownFolderRegistryValue()
    {
        var definition = new PackageDefinition
        {
            Name = "Contoso",
            Destination = new PackageDestination { Kind = DestinationKind.UserFolder, UserFolder = KnownUserFolder.Downloads },
        };

        var scripts = ScriptGenerator.Generate(definition, Manifest("a.txt"), "1.0.0");
        Assert.Contains("{374DE290-123F-4565-9164-39C4925E467B}", scripts.Detection, StringComparison.Ordinal);
    }

    [Fact]
    public void HashDetection_EmbedsHashes()
    {
        var definition = new PackageDefinition
        {
            Name = "Contoso",
            DetectionMode = DetectionMode.FileHash,
            Destination = new PackageDestination { Kind = DestinationKind.FixedPath, FixedPath = "C:\\Tools" },
        };

        var scripts = ScriptGenerator.Generate(definition, Manifest("a.txt"), "1.0.0");
        Assert.Contains("Get-Sha256", scripts.Detection, StringComparison.Ordinal);
        Assert.Contains(new string('A', 64), scripts.Detection, StringComparison.Ordinal);
    }

    [Fact]
    public void HashDetection_RequiresHashes()
    {
        var definition = new PackageDefinition
        {
            Name = "Contoso",
            DetectionMode = DetectionMode.FileHash,
            Destination = new PackageDestination { Kind = DestinationKind.FixedPath, FixedPath = "C:\\Tools" },
        };
        var manifest = new PayloadManifest(["a.txt"], [new PayloadFile("a.txt", 1, null)], [], []);

        Assert.Throws<ArgumentException>(() => ScriptGenerator.Generate(definition, manifest, "1.0.0"));
    }

    [Fact]
    public void InvalidDestination_IsRejected()
    {
        var definition = new PackageDefinition
        {
            Name = "Contoso",
            Destination = new PackageDestination { Kind = DestinationKind.UserFolder, SubPath = "..\\..\\Windows" },
        };

        Assert.Throws<ArgumentException>(() => ScriptGenerator.Generate(definition, Manifest("a.txt"), "1.0.0"));
    }

    [Theory]
    [InlineData(DestinationKind.FixedPath, "C:\\Tools\\Contoso", new[] { "Tools", "Contoso" })]
    [InlineData(DestinationKind.FixedPath, "%ProgramFiles%\\Contoso", new[] { "Contoso" })]
    [InlineData(DestinationKind.UserFolder, "", new string[0])]
    public void CreatedDestinationFolders_ListsSegmentsBelowTheBase(DestinationKind kind, string path, string[] expected)
    {
        var destination = kind == DestinationKind.FixedPath
            ? new PackageDestination { Kind = kind, FixedPath = path }
            : new PackageDestination { Kind = kind, SubPath = path };

        Assert.Equal(expected, ScriptGenerator.CreatedDestinationFolders(destination));
    }

    [Fact]
    public void Scripts_ParseWithoutErrors_AndHostileNamesStayInsideLiterals()
    {
        // File names that would break out of a naive script template.
        string[] hostile =
        [
            "it's.txt",
            "\u2018smart\u2019 quotes.txt",
            "$(Start-Process calc).txt",
            "`backtick`.txt",
            "semi;colon & amp.txt",
            "[brackets] {braces}.txt",
            "Ünïcödé 文件.txt",
        ];

        var definition = new PackageDefinition
        {
            Name = "Contoso",
            Publisher = "Evil'; Remove-Item C:\\ -Recurse #>",
            DetectionMode = DetectionMode.FileHash,
            Destination = new PackageDestination { Kind = DestinationKind.FixedPath, FixedPath = "C:\\Tools\\It's [here]" },
        };

        var scripts = ScriptGenerator.Generate(definition, Manifest(hostile), "1.0.0");
        using var temp = new TempDirectory();

        foreach (var (name, content) in new[] { ("Install.ps1", scripts.Install), ("Uninstall.ps1", scripts.Uninstall), ("Detect.ps1", scripts.Detection) })
        {
            var path = temp.Combine(name);
            File.WriteAllText(path, content, ScriptGenerator.ScriptEncoding);

            Assert.Equal(string.Empty, PowerShellHost.ParseErrors(path));
            var constants = PowerShellHost.StringConstants(path);
            foreach (var file in hostile)
            {
                Assert.Contains(file, constants);
            }
        }

        // The publisher is never written into the scripts at all.
        Assert.DoesNotContain("Remove-Item C:\\ -Recurse", scripts.Install, StringComparison.Ordinal);
    }
}
