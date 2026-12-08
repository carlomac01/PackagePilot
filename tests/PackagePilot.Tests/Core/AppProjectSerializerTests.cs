// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using PackagePilot.Core.Installation;
using PackagePilot.Core.Models;
using PackagePilot.Core.Projects;

namespace PackagePilot.Tests.Core;

public sealed class AppProjectSerializerTests
{
    private static AppInstallDefinition Full(TempDirectory temp) => AppInstallValidatorTests.Valid(temp) with
    {
        Publisher = "Fabrikam Software",
        LicenseKey = "NEVER-ON-DISK-123", // Made-up test value, not a secret. gitleaks:allow
        InstallerArguments = "/S /KEY={LicenseKey}",
        SupportingItems = [ContentItem.FromPath(temp.CreateFile("src\\config.json", "{}"))],
        BeforeSteps =
        [
            new InstallStep { Kind = InstallStepKind.StopProcesses, Names = "fabrikam*\nfabrikam-worker" },
            new InstallStep { Kind = InstallStepKind.RunUninstaller, Path = "%ProgramFiles%\\Fabrikam\\uninstall.exe", Arguments = "/S /ClearConfig", ContinueOnError = true },
        ],
        AfterSteps =
        [
            new InstallStep { Kind = InstallStepKind.RunCommand, Path = "%ProgramFiles%\\Fabrikam\\fabrikam-cli.exe", Arguments = "config import \"{Package}\\config.json\"", OnlyIfExists = false },
            new InstallStep { Kind = InstallStepKind.Wait, Seconds = 7 },
            new InstallStep { Kind = InstallStepKind.RunCommand, Path = "cmd.exe", Arguments = "/c exit 7", SuccessExitCodes = "0, 7" },
            new InstallStep { Kind = InstallStepKind.CopyFiles, Path = InstallStep.EntirePackage, Destination = "%PUBLIC%\\Adobe", CopyContents = true },
            new InstallStep { Kind = InstallStepKind.StartServices, Names = "*Adobe*" },
        ],
        SuccessExitCodes = "0, 3010",
        RestartBehavior = RestartBehavior.ForceRestart,
        WriteInstallerLog = false,
        Detection = new AppDetection { Kind = DetectionKind.File, FilePath = "%ProgramFiles%\\Fabrikam\\fabrikam-service.exe", MinimumVersion = "4.10" },
        Uninstall = new AppUninstall { Kind = UninstallKind.RunUninstaller, Path = "%ProgramFiles%\\Fabrikam\\uninstall.exe", Arguments = "/S", StopProcesses = "fabrikam*" },
    };

    [Fact]
    public async Task SaveAndLoad_RoundTripsEverythingExceptTheLicenceKey()
    {
        using var temp = new TempDirectory();
        var definition = Full(temp);
        var path = temp.Combine("Fabrikam.pkgapp");

        await AppProjectSerializer.SaveAsync(path, definition, TestContext.Current.CancellationToken);
        var text = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
        var loaded = await AppProjectSerializer.LoadAsync(path, TestContext.Current.CancellationToken);

        Assert.DoesNotContain("NEVER-ON-DISK", text, StringComparison.Ordinal);
        Assert.Contains("\"UsesLicenseKey\": true", text, StringComparison.Ordinal);
        Assert.True(loaded.UsesLicenseKey);
        Assert.Contains(loaded.Warnings, w => w.Contains("licence key", StringComparison.Ordinal));

        var actual = loaded.Definition;
        Assert.Equal(string.Empty, actual.LicenseKey);
        Assert.Equal(definition.Name, actual.Name);
        Assert.Equal(definition.Version, actual.Version);
        Assert.Equal(definition.Publisher, actual.Publisher);
        Assert.Equal(definition.InstallerPath, actual.InstallerPath);
        Assert.Equal(definition.InstallerKind, actual.InstallerKind);
        Assert.Equal(definition.InstallerArguments, actual.InstallerArguments);
        Assert.Equal(definition.SupportingItems.Select(i => i.SourcePath), actual.SupportingItems.Select(i => i.SourcePath));
        Assert.Equal(definition.BeforeSteps, actual.BeforeSteps);
        Assert.Equal(definition.AfterSteps, actual.AfterSteps);
        Assert.Equal(definition.SuccessExitCodes, actual.SuccessExitCodes);
        Assert.Equal(definition.RestartBehavior, actual.RestartBehavior);
        Assert.Equal(definition.WriteInstallerLog, actual.WriteInstallerLog);
        Assert.Equal(definition.Detection, actual.Detection);
        Assert.Equal(definition.Uninstall, actual.Uninstall);
    }

    [Fact]
    public async Task Load_ReportsMissingFiles_AndKeepsTheRest()
    {
        using var temp = new TempDirectory();
        var definition = Full(temp);
        var path = temp.Combine("Fabrikam.pkgapp");
        await AppProjectSerializer.SaveAsync(path, definition, TestContext.Current.CancellationToken);
        File.Delete(definition.InstallerPath);
        File.Delete(definition.SupportingItems[0].SourcePath);

        var loaded = await AppProjectSerializer.LoadAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(string.Empty, loaded.Definition.InstallerPath);
        Assert.Empty(loaded.Definition.SupportingItems);
        Assert.Equal(2, loaded.Definition.BeforeSteps.Count);
        Assert.Contains(loaded.Warnings, w => w.Contains("was not found. Choose it again", StringComparison.Ordinal));
        Assert.Contains(loaded.Warnings, w => w.Contains("removed from the supporting files", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{ \"SchemaVersion\": 99 }")]
    [InlineData("{ \"SchemaVersion\": 1, \"RestartBehavior\": 42 }")]
    [InlineData("{ \"SchemaVersion\": 1, \"BeforeSteps\": [ { \"Kind\": \"FormatDisk\" } ] }")]
    [InlineData("{ \"SchemaVersion\": 1, \"Detection\": { \"Kind\": 9 } }")]
    public async Task Load_RejectsInvalidFiles(string content)
    {
        using var temp = new TempDirectory();
        var path = temp.CreateFile("bad.pkgapp", content);

        await Assert.ThrowsAsync<ProjectFormatException>(() => AppProjectSerializer.LoadAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Load_RejectsOversizedFilesAndTooManySteps()
    {
        using var temp = new TempDirectory();
        var big = temp.CreateFile("big.pkgapp", new string(' ', (int)AppProjectSerializer.MaxFileBytes + 1));
        await Assert.ThrowsAsync<ProjectFormatException>(() => AppProjectSerializer.LoadAsync(big, TestContext.Current.CancellationToken));

        var steps = string.Join(",", Enumerable.Repeat("{ \"Kind\": \"Wait\" }", AppProjectSerializer.MaxSteps + 1));
        var many = temp.CreateFile("many.pkgapp", "{ \"SchemaVersion\": 1, \"BeforeSteps\": [" + steps + "] }");
        await Assert.ThrowsAsync<ProjectFormatException>(() => AppProjectSerializer.LoadAsync(many, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Load_IgnoresRelativeOrUnsupportedPaths_AndClampsValues()
    {
        using var temp = new TempDirectory();
        var path = temp.CreateFile("odd.pkgapp",
            "{ \"SchemaVersion\": 1, \"InstallerPath\": \"..\\\\setup.exe\", \"SupportingItems\": [ { \"Path\": \"relative.txt\" } ], " +
            "\"AfterSteps\": [ { \"Kind\": \"Wait\", \"Seconds\": 100000 } ] }");

        var loaded = await AppProjectSerializer.LoadAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(string.Empty, loaded.Definition.InstallerPath);
        Assert.Empty(loaded.Definition.SupportingItems);
        Assert.Equal(600, loaded.Definition.AfterSteps[0].Seconds);
        Assert.Equal(2, loaded.Warnings.Count);
    }
}
