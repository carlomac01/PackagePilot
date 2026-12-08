// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using PackagePilot.Core.Installation;
using PackagePilot.Core.Models;
using PackagePilot.Core.Validation;

namespace PackagePilot.Tests.Core;

public sealed class AppInstallValidatorTests
{
    internal static AppInstallDefinition Valid(TempDirectory temp, string installer = "setup.exe") => new()
    {
        Name = "Fabrikam",
        Version = "4.10.0.0",
        InstallerPath = temp.CreateFile("src\\" + installer, "MZ"),
        InstallerKind = InstallerInspector.KindFromPath(installer)!.Value,
        InstallerArguments = "/S /NoDesktopIcon",
        Detection = new AppDetection { Kind = DetectionKind.InstalledApp, DisplayName = "Fabrikam", MinimumVersion = "4.10.0.0" },
        Uninstall = new AppUninstall { Kind = UninstallKind.InstalledApp, DisplayName = "Fabrikam", Arguments = "/S" },
    };

    private static List<ValidationIssue> Errors(AppInstallDefinition definition) =>
        AppInstallValidator.Validate(definition).Where(i => i.Severity == ValidationSeverity.Error).ToList();

    [Fact]
    public void ValidDefinition_HasNoIssues()
    {
        using var temp = new TempDirectory();
        Assert.Empty(AppInstallValidator.Validate(Valid(temp)));
    }

    [Fact]
    public void MissingOrUnsupportedInstaller_IsAnError()
    {
        using var temp = new TempDirectory();
        Assert.Contains(Errors(Valid(temp) with { InstallerPath = string.Empty }), i => i.Field == PackageField.Installer);
        Assert.Contains(Errors(Valid(temp) with { InstallerPath = temp.CreateFile("readme.txt") }), i => i.Field == PackageField.Installer);
        Assert.Contains(Errors(Valid(temp) with { InstallerPath = temp.Combine("gone.exe") }), i => i.Field == PackageField.Installer);
    }

    [Theory]
    [InlineData("C:\\Program Files")]
    [InlineData("C:\\Program Files (x86)")]
    [InlineData("C:\\ProgramData")]
    [InlineData("C:\\Users")]
    [InlineData("C:\\Users\\Public")]
    [InlineData("C:\\Windows\\Temp")]
    [InlineData("%SystemDrive%\\Windows\\System32")]
    [InlineData("%ProgramFiles%")]
    [InlineData("C:\\")]
    [InlineData("\\\\server\\share\\x")]
    [InlineData("relative\\folder")]
    public void RemoveFolders_RejectsProtectedFolders(string folder) =>
        Assert.NotNull(AppInstallValidator.ValidateRemovableFolder(folder));

    [Theory]
    [InlineData("C:\\Program Files\\Fabrikam")]
    [InlineData("%ProgramFiles%\\Fabrikam")]
    [InlineData("%ProgramData%\\Fabrikam")]
    [InlineData("C:\\DeveloperTools\\Fabrikam")]
    [InlineData("C:\\Users\\Public\\Fabrikam")]
    public void RemoveFolders_AllowsAppFolders(string folder) =>
        Assert.Null(AppInstallValidator.ValidateRemovableFolder(folder));

    [Theory]
    [InlineData("{Unknown}\\x")]
    [InlineData("{package}\\x")]
    public void UnknownTokens_AreRejected(string path) =>
        Assert.NotNull(AppInstallValidator.ValidateDevicePath(path, "x"));

    [Fact]
    public void Steps_AreValidatedByKind()
    {
        using var temp = new TempDirectory();
        var definition = Valid(temp) with { SupportingItems = [ContentItem.FromPath(temp.CreateFile("src\\config.json", "{}"))] };

        Assert.Null(AppInstallValidator.ValidateStep(new InstallStep { Kind = InstallStepKind.StopProcesses, Names = "fabrikam*\r\nfabrikam-worker.exe" }, definition));
        Assert.NotNull(AppInstallValidator.ValidateStep(new InstallStep { Kind = InstallStepKind.StopProcesses, Names = "C:\\bad\\path" }, definition));
        Assert.NotNull(AppInstallValidator.ValidateStep(new InstallStep { Kind = InstallStepKind.StopServices }, definition));
        Assert.Null(AppInstallValidator.ValidateStep(new InstallStep { Kind = InstallStepKind.StartServices, Names = "*Adobe*\n*Acrobat*" }, definition));
        Assert.NotNull(AppInstallValidator.ValidateStep(new InstallStep { Kind = InstallStepKind.StartServices, Names = "bad\\name" }, definition));
        Assert.Null(AppInstallValidator.ValidateStep(new InstallStep { Kind = InstallStepKind.RunCommand, Path = "cmd.exe", SuccessExitCodes = "0, 3010" }, definition));
        Assert.NotNull(AppInstallValidator.ValidateStep(new InstallStep { Kind = InstallStepKind.RunCommand, Path = "cmd.exe", SuccessExitCodes = "0, maybe" }, definition));
        Assert.NotNull(AppInstallValidator.ValidateStep(new InstallStep { Kind = InstallStepKind.RunUninstaller, Path = "%ProgramFiles%\\X\\u.exe", SuccessExitCodes = "x" }, definition));
        Assert.Null(AppInstallValidator.ValidateStep(new InstallStep { Kind = InstallStepKind.CopyFiles, Path = InstallStep.EntirePackage, Destination = "%PUBLIC%\\Adobe" }, definition));
        Assert.Null(AppInstallValidator.ValidateStep(new InstallStep { Kind = InstallStepKind.RunCommand, Path = "%ProgramFiles%\\Fabrikam\\fabrikam-cli.exe", Arguments = "config import \"{Package}\\config.json\"" }, definition));
        Assert.Null(AppInstallValidator.ValidateStep(new InstallStep { Kind = InstallStepKind.RunCommand, Path = "msiexec.exe" }, definition));
        Assert.NotNull(AppInstallValidator.ValidateStep(new InstallStep { Kind = InstallStepKind.RunCommand, Path = "notepad.exe" }, definition));
        Assert.NotNull(AppInstallValidator.ValidateStep(new InstallStep { Kind = InstallStepKind.RunCommand, Path = "C:\\Windows\\System32\\cmd.exe" }, definition));
        Assert.NotNull(AppInstallValidator.ValidateStep(new InstallStep { Kind = InstallStepKind.RunCommand, Path = "cmd.exe", Arguments = "a\r\nb" }, definition));
        Assert.Null(AppInstallValidator.ValidateStep(new InstallStep { Kind = InstallStepKind.CopyFiles, Path = "config.json", Destination = "C:\\DeveloperTools\\Fabrikam" }, definition));
        Assert.NotNull(AppInstallValidator.ValidateStep(new InstallStep { Kind = InstallStepKind.CopyFiles, Path = "other.json", Destination = "C:\\DeveloperTools\\Fabrikam" }, definition));
        Assert.NotNull(AppInstallValidator.ValidateStep(new InstallStep { Kind = InstallStepKind.Wait, Seconds = 0 }, definition));
        Assert.NotNull(AppInstallValidator.ValidateStep(new InstallStep { Kind = InstallStepKind.RemoveFolders, Names = "%ProgramFiles%\\Fabrikam\nC:\\Windows" }, definition));
    }

    [Theory]
    [InlineData("0", true)]
    [InlineData("0, 3010, 1641", true)]
    [InlineData("-1, 0", true)]
    [InlineData("", false)]
    [InlineData("0, x", false)]
    public void ExitCodes_AreParsed(string codes, bool valid) =>
        Assert.Equal(valid, AppInstallValidator.ValidateExitCodes(codes) is null);

    [Fact]
    public void Detection_And_Uninstall_AreValidated()
    {
        Assert.NotNull(AppInstallValidator.ValidateDetection(new AppDetection { Kind = DetectionKind.InstalledApp }));
        Assert.NotNull(AppInstallValidator.ValidateDetection(new AppDetection { Kind = DetectionKind.InstalledApp, DisplayName = "Fabrikam", MinimumVersion = "four" }));
        Assert.NotNull(AppInstallValidator.ValidateDetection(new AppDetection { Kind = DetectionKind.File, FilePath = "{Package}\\x.exe" }));
        Assert.Null(AppInstallValidator.ValidateDetection(new AppDetection { Kind = DetectionKind.File, FilePath = "%ProgramFiles%\\Fabrikam\\fabrikam-service.exe", MinimumVersion = "4.10" }));
        Assert.Null(AppInstallValidator.ValidateDetection(new AppDetection { Kind = DetectionKind.MsiProductCode, ProductCode = "{12345678-1234-1234-1234-123456789ABC}" }));
        Assert.NotNull(AppInstallValidator.ValidateDetection(new AppDetection { Kind = DetectionKind.MsiProductCode, ProductCode = "12345678" }));
        Assert.Null(AppInstallValidator.ValidateUninstall(new AppUninstall { Kind = UninstallKind.RunUninstaller, Path = "%ProgramFiles%\\Fabrikam\\uninstall.exe", Arguments = "/S /ClearConfig" }));
        Assert.NotNull(AppInstallValidator.ValidateUninstall(new AppUninstall { Kind = UninstallKind.InstalledApp, DisplayName = "Fabrikam", StopProcesses = "bad\\name" }));
    }

    [Fact]
    public void UnusedLicenceKey_IsAWarning()
    {
        using var temp = new TempDirectory();
        var issues = AppInstallValidator.Validate(Valid(temp) with { LicenseKey = "ABCD-1234" });
        var issue = Assert.Single(issues);
        Assert.Equal(ValidationSeverity.Warning, issue.Severity);

        Assert.Empty(AppInstallValidator.Validate(Valid(temp) with { LicenseKey = "ABCD-1234", InstallerArguments = "/S /KEY={LicenseKey}" }));
    }

    [Fact]
    public void SupportingItemNamedLikeTheInstaller_IsAnError()
    {
        using var temp = new TempDirectory();
        var definition = Valid(temp) with { SupportingItems = [ContentItem.FromPath(temp.CreateFile("other\\setup.exe", "MZ"))] };
        Assert.Contains(Errors(definition), i => i.Field == PackageField.SupportingFiles);
    }
}

public sealed class AppInstallScriptGeneratorTests
{
    private static AppInstallDefinition Full(TempDirectory temp) => AppInstallValidatorTests.Valid(temp) with
    {
        LicenseKey = "SECRET-KEY-'1234",
        InstallerArguments = "/S /NoDesktopIcon /KEY=\"{LicenseKey}\"",
        SupportingItems = [ContentItem.FromPath(temp.CreateFile("src\\config.json", "{}"))],
        BeforeSteps =
        [
            new InstallStep { Kind = InstallStepKind.StopProcesses, Names = "fabrikam*\nfabrikam-worker.exe" },
            new InstallStep { Kind = InstallStepKind.StopServices, Names = "FabrikamService" },
            new InstallStep { Kind = InstallStepKind.UninstallByName, Names = "Fabrikam", Arguments = "/S" },
            new InstallStep { Kind = InstallStepKind.RunUninstaller, Path = "%ProgramFiles%\\Fabrikam\\uninstall.exe", Arguments = "/S /ClearConfig" },
            new InstallStep { Kind = InstallStepKind.RemoveFolders, Names = "%ProgramFiles%\\Fabrikam\n%ProgramData%\\Fabrikam" },
        ],
        AfterSteps =
        [
            new InstallStep { Kind = InstallStepKind.CopyFiles, Path = "config.json", Destination = "C:\\DeveloperTools\\Fabrikam" },
            new InstallStep { Kind = InstallStepKind.RunCommand, Path = "%ProgramFiles%\\Fabrikam\\fabrikam-cli.exe", Arguments = "config import \"{Package}\\config.json\"" },
            new InstallStep { Kind = InstallStepKind.RunCommand, Path = "sc.exe", Arguments = "config FabrikamService start= auto", ContinueOnError = true },
            new InstallStep { Kind = InstallStepKind.Wait, Seconds = 3 },
            new InstallStep { Kind = InstallStepKind.RestartServices, Names = "FabrikamService" },
            new InstallStep { Kind = InstallStepKind.StartServices, Names = "*Adobe*\n*Acrobat*" },
            new InstallStep { Kind = InstallStepKind.RunCommand, Path = "{Package}\\Adobe Acrobat\\Setup.exe", Arguments = "/sAll /rs /rps /msi EULA_ACCEPT=YES", SuccessExitCodes = "0, 3010" },
            new InstallStep { Kind = InstallStepKind.CopyFiles, Path = InstallStep.EntirePackage, Destination = "%PUBLIC%\\Adobe" },
            new InstallStep { Kind = InstallStepKind.CopyFiles, Path = "config.json", Destination = "%PUBLIC%\\Adobe", CopyContents = true },
        ],
    };

    private static string Write(TempDirectory temp, string name, string script)
    {
        var path = temp.Combine("scripts", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, script, new UTF8Encoding(true));
        return path;
    }

    [Theory]
    [InlineData(DetectionKind.InstalledApp, UninstallKind.InstalledApp, RestartBehavior.FollowInstaller)]
    [InlineData(DetectionKind.File, UninstallKind.RunUninstaller, RestartBehavior.RequestRestart)]
    [InlineData(DetectionKind.MsiProductCode, UninstallKind.MsiProductCode, RestartBehavior.ForceRestart)]
    public void GeneratedScripts_ParseWithoutErrors(DetectionKind detection, UninstallKind uninstall, RestartBehavior restart)
    {
        using var temp = new TempDirectory();
        var definition = Full(temp) with
        {
            RestartBehavior = restart,
            Detection = new AppDetection
            {
                Kind = detection,
                DisplayName = "Fabrikam*",
                FilePath = "%ProgramFiles%\\Fabrikam\\fabrikam-service.exe",
                MinimumVersion = "4.10",
                ProductCode = "{12345678-1234-1234-1234-123456789abc}",
            },
            Uninstall = new AppUninstall
            {
                Kind = uninstall,
                DisplayName = "Fabrikam",
                Path = "%ProgramFiles%\\Fabrikam\\uninstall.exe",
                Arguments = "/S",
                ProductCode = "{12345678-1234-1234-1234-123456789abc}",
                StopProcesses = "fabrikam*",
            },
        };

        var scripts = AppInstallScriptGenerator.Generate(definition, "1.0.0");

        foreach (var (name, script) in new[] { ("Install.ps1", scripts.Install), ("Uninstall.ps1", scripts.Uninstall), ("Detect.ps1", scripts.Detection) })
        {
            Assert.Equal(string.Empty, PowerShellHost.ParseErrors(Write(temp, name, script)));
            Assert.DoesNotContain("Start-Transcript", script, StringComparison.Ordinal);
        }

        var expectedExit = restart switch
        {
            RestartBehavior.RequestRestart => "$exitCode = 3010",
            RestartBehavior.ForceRestart => "$exitCode = 1641",
            _ => "$exitCode = $script:RestartCode",
        };
        Assert.Contains(expectedExit, scripts.Install, StringComparison.Ordinal);
    }

    [Fact]
    public void LicenceKey_IsInThePackagedScriptOnly_AndQuotedSafely()
    {
        using var temp = new TempDirectory();
        var definition = Full(temp);

        var scripts = AppInstallScriptGenerator.Generate(definition, "1.0.0");
        var preview = AppInstallScriptGenerator.Preview(definition, "1.0.0");

        var constants = PowerShellHost.StringConstants(Write(temp, "Install.ps1", scripts.Install));
        Assert.Contains(definition.LicenseKey, constants);
        Assert.Single(constants, c => c.Contains("SECRET-KEY", StringComparison.Ordinal));
        Assert.DoesNotContain("SECRET-KEY", scripts.Uninstall, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-KEY", scripts.Detection, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-KEY", preview.Install, StringComparison.Ordinal);
        Assert.Contains(AppInstallScriptGenerator.HiddenLicenseKey, preview.Install, StringComparison.Ordinal);
    }

    [Fact]
    public void UserValues_CannotInjectScript()
    {
        using var temp = new TempDirectory();
        const string hostile = "x'; Write-Output 'pwned'; $a='";
        var definition = Full(temp) with
        {
            InstallerArguments = hostile + " ‘$(Get-Date)’",
            AfterSteps = [new InstallStep { Kind = InstallStepKind.RunCommand, Path = "cmd.exe", Arguments = hostile }],
        };

        var scripts = AppInstallScriptGenerator.Generate(definition, "1.0.0");
        var constants = PowerShellHost.StringConstants(Write(temp, "Install.ps1", scripts.Install));

        Assert.Contains(hostile + " ‘$(Get-Date)’", constants);
        Assert.Contains(hostile, constants);
        Assert.DoesNotContain("pwned", constants.Where(c => !c.Contains(hostile, StringComparison.Ordinal)));
    }

    [Fact]
    public void Generate_RejectsInvalidDefinitions_ButPreviewDoesNot()
    {
        using var temp = new TempDirectory();
        var invalid = Full(temp) with { InstallerPath = string.Empty, InstallerArguments = "line1\nline2" };

        Assert.Throws<ArgumentException>(() => AppInstallScriptGenerator.Generate(invalid, "1.0.0"));
        var preview = AppInstallScriptGenerator.Preview(invalid, "1.0.0");
        Assert.Equal(string.Empty, PowerShellHost.ParseErrors(Write(temp, "Install.ps1", preview.Install)));
    }

    [Fact]
    public void NewStepOptions_AreGenerated()
    {
        using var temp = new TempDirectory();
        var definition = Full(temp);

        var install = AppInstallScriptGenerator.Generate(definition, "1.0.0").Install;
        var lines = AppInstallScriptGenerator.DescribeInstall(definition);

        Assert.Contains("Start-PackageServices -Names @('*Adobe*', '*Acrobat*')", install, StringComparison.Ordinal);
        Assert.Contains("-SuccessCodes @(0, 3010) -Description (Split-Path -Path $program -Leaf)", install, StringComparison.Ordinal);
        Assert.Contains("-SuccessCodes @(0) -Description (Split-Path -Path $program -Leaf)", install, StringComparison.Ordinal);
        Assert.Contains("Copy-PackageItem -Source $PackageFiles -Destination (Expand-PackageValue '%PUBLIC%\\Adobe') -ContentsOnly", install, StringComparison.Ordinal);
        Assert.Contains(lines, l => l.StartsWith("Start services that are stopped", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.EndsWith("(success exit codes: 0, 3010)", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("Copy everything in the package to %PUBLIC%\\Adobe", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("Copy what is inside config.json", StringComparison.Ordinal));
    }

    [Fact]
    public void ProcessNames_DropTheExeExtension() =>
        Assert.Equal(["fabrikam*", "fabrikam-worker", "app.helper"], AppInstallScriptGenerator.ProcessNames(["fabrikam*", "fabrikam-worker.exe", "app.helper"]));

    [Fact]
    public void DescribeInstall_ListsEveryStepInOrderWithTheKeyHidden()
    {
        using var temp = new TempDirectory();
        var definition = Full(temp);

        var lines = AppInstallScriptGenerator.DescribeInstall(definition);

        Assert.Equal(definition.BeforeSteps.Count + definition.AfterSteps.Count + 2, lines.Count);
        Assert.StartsWith("Force-close processes: fabrikam*, fabrikam-worker.exe", lines[0], StringComparison.Ordinal);
        Assert.Contains("Run the installer setup.exe", lines[5], StringComparison.Ordinal);
        Assert.DoesNotContain(lines, l => l.Contains("SECRET", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.EndsWith("carry on if this fails", StringComparison.Ordinal));
    }
}

public sealed class InstallerInspectorTests
{
    [Theory]
    [InlineData("Nullsoft Install System", InstallerFramework.Nsis)]
    [InlineData("xx Inno Setup Setup Data xx", InstallerFramework.InnoSetup)]
    [InlineData("....wixburn....", InstallerFramework.WixBurn)]
    [InlineData("InstallShield Setup Launcher", InstallerFramework.InstallShield)]
    [InlineData("plain program", InstallerFramework.Unknown)]
    public void DetectFramework_RecognisesSetupTechnologies(string marker, InstallerFramework expected)
    {
        using var temp = new TempDirectory();
        var path = temp.Combine("setup.exe");
        File.WriteAllBytes(path, [.. "MZ"u8, .. new byte[1000], .. Encoding.Latin1.GetBytes(marker), .. new byte[100]]);

        Assert.Equal(expected, InstallerInspector.DetectFramework(path));
        var info = InstallerInspector.Inspect(path);
        Assert.Equal(expected, info.Framework);
        Assert.Equal(InstallerInspector.SuggestedArguments(expected), info.SuggestedArguments);
    }

    [Theory]
    [InlineData("a.msi", InstallerKind.Msi)]
    [InlineData("a.EXE", InstallerKind.Exe)]
    [InlineData("a.ps1", InstallerKind.PowerShell)]
    [InlineData("a.cmd", InstallerKind.Batch)]
    [InlineData("a.bat", InstallerKind.Batch)]
    public void KindFromPath_MapsExtensions(string path, InstallerKind kind) =>
        Assert.Equal(kind, InstallerInspector.KindFromPath(path));

    [Fact]
    public void KindFromPath_RejectsOtherFiles() => Assert.Null(InstallerInspector.KindFromPath("a.zip"));

    [Fact]
    public void Inspect_ReadsMsiProperties()
    {
        // Windows keeps cached copies of installed MSI packages; reading one is read-only.
        var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Installer");
        string? msi = null;
        try
        {
            msi = Directory.EnumerateFiles(cache, "*.msi").FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            msi = null;
        }

        Assert.SkipWhen(msi is null, "No cached MSI package is readable on this computer.");
        var info = InstallerInspector.Inspect(msi!);

        Assert.Equal(InstallerFramework.Msi, info.Framework);
        Assert.False(string.IsNullOrWhiteSpace(info.ProductName));
        Assert.Matches("^\\{[0-9A-F-]{36}\\}$", info.MsiProductCode!);
        Assert.Equal("/qn /norestart", info.SuggestedArguments);
    }
}

public sealed class AppPackageBuilderTests
{
    [Fact]
    public async Task Build_RejectsInvalidDefinitions()
    {
        using var temp = new TempDirectory();
        var builder = new AppPackageBuilder(new FakeToolService(true), new PackagePilot.Core.Tooling.ProcessRunner(), TestPaths.Create(temp), TimeProvider.System, TestPaths.Logger<AppPackageBuilder>());
        var definition = AppInstallValidatorTests.Valid(temp) with { InstallerPath = string.Empty };

        await Assert.ThrowsAsync<PackagePilot.Core.Packaging.PackageBuildException>(() =>
            builder.BuildAsync(new AppPackageBuildRequest(definition, temp.Combine("out"), false), null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Build_RequiresTheTool()
    {
        using var temp = new TempDirectory();
        var builder = new AppPackageBuilder(new FakeToolService(false), new PackagePilot.Core.Tooling.ProcessRunner(), TestPaths.Create(temp), TimeProvider.System, TestPaths.Logger<AppPackageBuilder>());

        var error = await Assert.ThrowsAsync<PackagePilot.Core.Packaging.PackageBuildException>(() =>
            builder.BuildAsync(new AppPackageBuildRequest(AppInstallValidatorTests.Valid(temp), temp.Combine("out"), false), null, TestContext.Current.CancellationToken));
        Assert.Contains("Content Prep Tool", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Build_WithRealTool_ProducesPackageThatExtractsToTheExpectedLayout()
    {
        var real = TestPaths.RealToolPath();
        Assert.SkipWhen(real is null, "Set PACKAGEPILOT_TEST_TOOL to a genuine IntuneWinAppUtil.exe to run this test.");

        using var temp = new TempDirectory();
        var paths = TestPaths.Create(temp);
        Directory.CreateDirectory(paths.ToolsDirectory);
        File.Copy(real!, paths.ContentPrepToolPath);
        var toolService = new PackagePilot.Core.Tooling.ContentPrepToolService(new HttpClient(), paths, new PackagePilot.Core.Tooling.AuthenticodeVerifier(), TestPaths.Logger<PackagePilot.Core.Tooling.ContentPrepToolService>());
        var builder = new AppPackageBuilder(toolService, new PackagePilot.Core.Tooling.ProcessRunner(), paths, TimeProvider.System, TestPaths.Logger<AppPackageBuilder>());
        var definition = AppInstallValidatorTests.Valid(temp) with
        {
            LicenseKey = "BUILD-SECRET-42", // Made-up test value, not a secret. gitleaks:allow
            InstallerArguments = "/S /KEY={LicenseKey}",
            SupportingItems = [ContentItem.FromPath(temp.CreateFile("src\\config.json", "{}"))],
        };

        var result = await builder.BuildAsync(new AppPackageBuildRequest(definition, temp.Combine("out"), false), null, TestContext.Current.CancellationToken);

        Assert.Equal(2, result.FileCount);
        Assert.True(File.Exists(result.Paths.DetectionScript));
        Assert.DoesNotContain("BUILD-SECRET-42", File.ReadAllText(Path.Combine(result.Paths.ScriptsFolder, "Install.ps1")), StringComparison.Ordinal);
        var summary = File.ReadAllText(result.Paths.SummaryFile);
        Assert.Contains("Licence key", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("BUILD-SECRET-42", summary, StringComparison.Ordinal);

        // Round trip through PackagePilot's own extractor: the packaged Install.ps1 carries the key.
        var extracted = temp.Combine("extracted");
        await new PackagePilot.Core.Extraction.IntunewinExtractor(paths, TimeProvider.System, TestPaths.Logger<PackagePilot.Core.Extraction.IntunewinExtractor>())
            .ExtractAsync(new PackagePilot.Core.Extraction.ExtractionRequest(result.Paths.PackageFile, extracted, false, false), null, TestContext.Current.CancellationToken);
        var root = extracted;
        Assert.Contains("BUILD-SECRET-42", File.ReadAllText(Path.Combine(root, "Install.ps1")), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(root, "Uninstall.ps1")));
        Assert.True(File.Exists(Path.Combine(root, "Files", "setup.exe")));
        Assert.True(File.Exists(Path.Combine(root, "Files", "config.json")));
    }
}
