// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text;
using Microsoft.Win32;
using PackagePilot.Core.Content;
using PackagePilot.Core.Installation;
using PackagePilot.Core.Models;
using PackagePilot.Core.Scripts;

namespace PackagePilot.Tests.Core;

/// <summary>
/// Runs generated install-app scripts with Windows PowerShell 5.1 against a fake installer (a PowerShell script that
/// registers itself under HKCU) and a fake uninstaller (a batch file), so the whole flow is exercised without admin
/// rights: uninstall of the previous version, folder clean-up, installer exit codes, licence key, steps after the
/// installer, detection and uninstall.
/// </summary>
public sealed class AppInstallExecutionTests : IDisposable
{
    private const string LicenseKey = "TEST-KEY-9F3A-7Q";
    private readonly TempDirectory _temp = new();
    private readonly string _id = Guid.NewGuid().ToString("N")[..12];

    private string KeyName => "PackagePilotTest_" + _id;

    private string DisplayName => "PackagePilot Test App " + _id;

    private string Device => _temp.Combine("device");

    private string Target => Path.Combine(Device, "App");

    private string PackageFolder => _temp.Combine("package");

    private Dictionary<string, string> Environment => new() { ["TEMP"] = _temp.Combine("tmp"), ["TMP"] = _temp.Combine("tmp") };

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + KeyName, throwOnMissingSubKey: false);
        _temp.Dispose();
    }

    private AppInstallDefinition CreateDefinition()
    {
        Directory.CreateDirectory(_temp.Combine("tmp"));
        var installer = _temp.CreateFile("src\\setup.ps1", """
            param([string]$Target, [int]$Code = 0, [string]$Key = '')
            [void](New-Item -ItemType Directory -Force -Path $Target)
            Set-Content -LiteralPath (Join-Path $Target 'app.txt') -Value $Key
            Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'uninstall.cmd') -Destination $Target -Force
            $k = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\KEYNAME'
            [void](New-Item -Path $k -Force)
            [void](New-ItemProperty -Path $k -Name DisplayName -Value 'DISPLAYNAME' -Force)
            [void](New-ItemProperty -Path $k -Name DisplayVersion -Value '2.5.0' -Force)
            [void](New-ItemProperty -Path $k -Name UninstallString -Value ('"{0}"' -f (Join-Path $Target 'uninstall.cmd')) -Force)
            exit $Code
            """.Replace("KEYNAME", KeyName, StringComparison.Ordinal).Replace("DISPLAYNAME", DisplayName, StringComparison.Ordinal));
        var uninstaller = _temp.Combine("src", "uninstall.cmd");
        File.WriteAllText(uninstaller,
            "@echo off\r\n" +
            "echo %*> \"%~dp0uninstall-args.txt\"\r\n" +
            "del /q \"%~dp0app.txt\"\r\n" +
            $"reg delete \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\{KeyName}\" /f >nul\r\n" +
            "exit /b 0\r\n",
            Encoding.ASCII);
        var config = _temp.CreateFile("src\\config.json", "{ \"setting\": true }");
        _temp.CreateFile("src\\assets\\logo.txt", "logo");
        _temp.CreateFile("src\\assets\\nested\\deep.txt", "deep");
        var assets = _temp.Combine("src", "assets");

        return new AppInstallDefinition
        {
            Name = "PackagePilot Test App",
            Version = "2.5.0",
            InstallerPath = installer,
            InstallerKind = InstallerKind.PowerShell,
            InstallerArguments = $"-Target \"{Target}\" -Code 3010 -Key \"{{LicenseKey}}\"",
            LicenseKey = LicenseKey,
            SuccessExitCodes = "0, 3010",
            RestartBehavior = RestartBehavior.FollowInstaller,
            SupportingItems = [ContentItem.FromPath(uninstaller), ContentItem.FromPath(config), ContentItem.FromPath(assets)],
            BeforeSteps =
            [
                new InstallStep { Kind = InstallStepKind.StopProcesses, Names = "PackagePilotNoSuchProcess*" },
                new InstallStep { Kind = InstallStepKind.UninstallByName, Names = DisplayName, Arguments = "/S" },
                new InstallStep { Kind = InstallStepKind.RemoveFolders, Names = Path.Combine(Device, "Leftovers") },
                new InstallStep { Kind = InstallStepKind.Wait, Seconds = 1 },
            ],
            AfterSteps =
            [
                new InstallStep { Kind = InstallStepKind.CopyFiles, Path = "config.json", Destination = Path.Combine(Device, "Config") },
                new InstallStep { Kind = InstallStepKind.RunCommand, Path = Path.Combine(Device, "missing.exe"), OnlyIfExists = true },
                new InstallStep { Kind = InstallStepKind.RunCommand, Path = "cmd.exe", Arguments = "/c exit 5", ContinueOnError = true },
                new InstallStep { Kind = InstallStepKind.RunCommand, Path = "cmd.exe", Arguments = $"/c echo {{LicenseKey}}> \"{Path.Combine(Device, "fromcmd.txt")}\"" },
                new InstallStep { Kind = InstallStepKind.RunCommand, Path = "cmd.exe", Arguments = "/c exit 7", SuccessExitCodes = "0, 7" },
                new InstallStep { Kind = InstallStepKind.CopyFiles, Path = InstallStep.EntirePackage, Destination = Path.Combine(Device, "Everything") },
                new InstallStep { Kind = InstallStepKind.CopyFiles, Path = "assets", Destination = Path.Combine(Device, "Assets"), CopyContents = true },
                new InstallStep { Kind = InstallStepKind.StartServices, Names = "PackagePilotNoSuchService*\nWinmgmt" },
            ],
            Detection = new AppDetection { Kind = DetectionKind.InstalledApp, DisplayName = DisplayName, MinimumVersion = "2.0" },
            Uninstall = new AppUninstall { Kind = UninstallKind.InstalledApp, DisplayName = DisplayName, Arguments = "/S" },
        };
    }

    private async Task<GeneratedScripts> BuildPackageAsync(AppInstallDefinition definition)
    {
        var files = Path.Combine(PackageFolder, AppInstallScriptGenerator.FilesFolderName);
        await PayloadStager.StageAsync(definition.SupportingItems, files, false, null, TestContext.Current.CancellationToken);
        File.Copy(definition.InstallerPath, Path.Combine(files, definition.InstallerFileName));
        var scripts = AppInstallScriptGenerator.Generate(definition, "1.0.0");
        File.WriteAllText(Path.Combine(PackageFolder, "Install.ps1"), scripts.Install, ScriptGenerator.ScriptEncoding);
        File.WriteAllText(Path.Combine(PackageFolder, "Uninstall.ps1"), scripts.Uninstall, ScriptGenerator.ScriptEncoding);
        File.WriteAllText(Path.Combine(PackageFolder, "Detect.ps1"), scripts.Detection, ScriptGenerator.ScriptEncoding);
        return scripts;
    }

    private PowerShellResult Run(string script) => PowerShellHost.RunFile(Path.Combine(PackageFolder, script), Environment);

    private string ReadLog(string action)
    {
        var name = $"PackagePilot_PackagePilot_Test_App_{action}.log";
        var candidates = new[]
        {
            Path.Combine(_temp.Combine("tmp"), "PackagePilot", name),
            Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonApplicationData), "Microsoft", "IntuneManagementExtension", "Logs", name),
        };
        var log = candidates.FirstOrDefault(File.Exists);
        Assert.NotNull(log);
        return File.ReadAllText(log);
    }

    [Fact]
    public async Task InstallDetectReinstallUninstall_RoundTrip()
    {
        var definition = CreateDefinition();

        // Leftovers of an old version, including a junction that must be removed without touching its target.
        var outside = _temp.CreateFile("outside\\keep.txt", "keep");
        _temp.CreateFile("device\\Leftovers\\old.txt", "old");
        File.SetAttributes(_temp.CreateFile("device\\Leftovers\\readonly.txt", "ro"), FileAttributes.ReadOnly);
        CreateJunction(Path.Combine(Device, "Leftovers", "link"), Path.GetDirectoryName(outside)!);

        await BuildPackageAsync(definition);

        var detect = Run("Detect.ps1");
        Assert.Equal(1, detect.ExitCode);
        Assert.Equal(string.Empty, detect.StandardOutput.Trim());

        // First install: the installer asks for a restart (3010), which is passed on.
        var install = Run("Install.ps1");
        Assert.True(install.ExitCode == 3010, install.StandardOutput + install.StandardError);
        Assert.Equal(LicenseKey, File.ReadAllText(Path.Combine(Target, "app.txt")).Trim());
        Assert.Equal(LicenseKey, File.ReadAllText(Path.Combine(Device, "fromcmd.txt")).Trim());
        Assert.True(File.Exists(Path.Combine(Device, "Config", "config.json")));
        Assert.False(Directory.Exists(Path.Combine(Device, "Leftovers")));
        Assert.True(File.Exists(outside), "The junction target was deleted.");

        // Copy steps: everything in the package, and a folder's contents without the folder itself.
        foreach (var file in new[] { "setup.ps1", "uninstall.cmd", "config.json", "assets\\logo.txt", "assets\\nested\\deep.txt" })
        {
            Assert.True(File.Exists(Path.Combine(Device, "Everything", file)), $"Everything\\{file} was not copied.");
        }

        Assert.True(File.Exists(Path.Combine(Device, "Assets", "logo.txt")));
        Assert.True(File.Exists(Path.Combine(Device, "Assets", "nested", "deep.txt")));
        Assert.False(Directory.Exists(Path.Combine(Device, "Assets", "assets")));

        var log = ReadLog("Install");
        Assert.Contains("cmd.exe finished with exit code 7.", log, StringComparison.Ordinal);
        Assert.Contains("No service matches PackagePilotNoSuchService*.", log, StringComparison.Ordinal);
        Assert.Contains("Winmgmt is already running.", log, StringComparison.Ordinal);
        Assert.Contains("Step: Force-close processes", log, StringComparison.Ordinal);
        Assert.Contains("was not found, so this step is skipped", log, StringComparison.Ordinal);
        Assert.Contains("The step failed and was skipped", log, StringComparison.Ordinal);
        Assert.Contains("********", log, StringComparison.Ordinal);
        Assert.DoesNotContain(LicenseKey, log, StringComparison.Ordinal);
        Assert.DoesNotContain(LicenseKey, install.StandardOutput, StringComparison.Ordinal);

        detect = Run("Detect.ps1");
        Assert.Equal(0, detect.ExitCode);
        Assert.Contains("is installed", detect.StandardOutput, StringComparison.Ordinal);

        // Reinstall: the previous version is uninstalled first with its registered uninstaller plus /S.
        install = Run("Install.ps1");
        Assert.True(install.ExitCode == 3010, install.StandardOutput + install.StandardError);
        Assert.Equal("/S", File.ReadAllText(Path.Combine(Target, "uninstall-args.txt")).Trim());

        // A higher minimum version is not detected.
        var higher = AppInstallScriptGenerator.Generate(definition with { Detection = definition.Detection with { MinimumVersion = "3.0" } }, "1.0.0");
        File.WriteAllText(Path.Combine(PackageFolder, "Detect-higher.ps1"), higher.Detection, ScriptGenerator.ScriptEncoding);
        Assert.Equal(1, Run("Detect-higher.ps1").ExitCode);

        var uninstall = Run("Uninstall.ps1");
        Assert.True(uninstall.ExitCode == 0, uninstall.StandardOutput + uninstall.StandardError);
        Assert.False(File.Exists(Path.Combine(Target, "app.txt")));
        Assert.Equal(1, Run("Detect.ps1").ExitCode);

        // Uninstalling again finds nothing and still succeeds.
        Assert.Equal(0, Run("Uninstall.ps1").ExitCode);
    }

    /// <summary>
    /// Service steps decide per service (no admin rights needed: Get-Service, Start-Service and Restart-Service are
    /// replaced by fakes): running and disabled services are left alone, one failure does not stop the others, and the
    /// step reports every failure at the end.
    /// </summary>
    [Fact]
    public async Task ServiceSteps_HandleEachServiceOnItsOwn()
    {
        await BuildPackageAsync(CreateDefinition());
        const string body = """
            $script:Started = @()
            $script:Restarted = @()
            $fake = @(
                [pscustomobject]@{ Name = 'AdobeRunning'; Status = 'Running'; StartType = 'Automatic' },
                [pscustomobject]@{ Name = 'AdobeDisabled'; Status = 'Stopped'; StartType = 'Disabled' },
                [pscustomobject]@{ Name = 'AdobeBroken'; Status = 'Stopped'; StartType = 'Manual' },
                [pscustomobject]@{ Name = 'AdobeStopped'; Status = 'Stopped'; StartType = 'Automatic' }
            )
            function Get-Service { [CmdletBinding()] param([string]$Name) $fake | Where-Object { $_.Name -like $Name } }
            function Start-Service { [CmdletBinding()] param($InputObject) if ($InputObject.Name -eq 'AdobeBroken') { throw 'Cannot start' }; $script:Started += $InputObject.Name }
            function Restart-Service { [CmdletBinding()] param($InputObject, [switch]$Force) $script:Restarted += $InputObject.Name }
            function Write-PackageLog { param([string]$Message, [string]$Level = 'Info') Write-Output "LOG $Level $Message" }

            try { Start-PackageServices -Names @('Adobe*', 'Missing*'); Write-Output 'NO ERROR' } catch { Write-Output "THROWN $($_.Exception.Message)" }
            Write-Output ('STARTED ' + ($script:Started -join ','))
            $script:Started = @()
            try { Restart-PackageServices -Names @('Adobe*'); Write-Output 'NO ERROR' } catch { Write-Output "THROWN $($_.Exception.Message)" }
            Write-Output ('STARTED AGAIN ' + ($script:Started -join ','))
            Write-Output ('RESTARTED ' + ($script:Restarted -join ','))
            """;

        var output = PowerShellHost.RunWithFunctions(Path.Combine(PackageFolder, "Install.ps1"), body);

        Assert.Contains("LOG Info AdobeRunning is already running.", output, StringComparison.Ordinal);
        Assert.Contains("LOG Info AdobeDisabled is disabled, so it is not started.", output, StringComparison.Ordinal);
        Assert.Contains("LOG Error Could not start AdobeBroken: Cannot start", output, StringComparison.Ordinal);
        Assert.Contains("LOG Info No service matches Missing*.", output, StringComparison.Ordinal);
        Assert.Contains("THROWN These services did not start: AdobeBroken", output, StringComparison.Ordinal);
        Assert.Contains("STARTED AdobeStopped" + System.Environment.NewLine, output, StringComparison.Ordinal);

        Assert.Contains("THROWN These services could not be restarted: AdobeBroken", output, StringComparison.Ordinal);
        Assert.Contains("STARTED AGAIN AdobeStopped" + System.Environment.NewLine, output, StringComparison.Ordinal);
        Assert.Contains("RESTARTED AdobeRunning" + System.Environment.NewLine, output, StringComparison.Ordinal);
        Assert.Contains("LOG Info AdobeDisabled is disabled, so it is left alone.", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FailingInstaller_FailsTheInstall_AndRestartBehaviourIsApplied()
    {
        var definition = CreateDefinition() with { BeforeSteps = [], AfterSteps = [] };
        await BuildPackageAsync(definition with { InstallerArguments = $"-Target \"{Target}\" -Code 1603" });
        var failed = Run("Install.ps1");
        Assert.Equal(1, failed.ExitCode);
        Assert.Contains("failed with exit code 1603", ReadLog("Install"), StringComparison.Ordinal);

        Directory.Delete(PackageFolder, recursive: true);
        await BuildPackageAsync(definition with { RestartBehavior = RestartBehavior.None });
        Assert.Equal(0, Run("Install.ps1").ExitCode);

        Directory.Delete(PackageFolder, recursive: true);
        await BuildPackageAsync(definition with { InstallerArguments = $"-Target \"{Target}\" -Code 0", RestartBehavior = RestartBehavior.ForceRestart });
        Assert.Equal(1641, Run("Install.ps1").ExitCode);
    }

    /// <summary>
    /// A program Windows refuses to start (here a copy of a system program whose permissions deny running it, which
    /// fails the same way as a Defender or App Control block) fails the install with a log line that names the likely
    /// causes; a missing program says it could not be started.
    /// </summary>
    [Fact]
    public async Task BlockedProgram_FailsTheInstall_AndTheLogExplainsWhy()
    {
        var blocked = _temp.Combine("device", "blocked-setup.exe");
        Directory.CreateDirectory(Device);
        File.Copy(Path.Combine(System.Environment.SystemDirectory, "whoami.exe"), blocked);
        var security = new FileInfo(blocked).GetAccessControl();
        security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
            System.Security.Principal.WindowsIdentity.GetCurrent().User!,
            System.Security.AccessControl.FileSystemRights.ExecuteFile,
            System.Security.AccessControl.AccessControlType.Deny));
        new FileInfo(blocked).SetAccessControl(security);

        try
        {
            var definition = CreateDefinition() with
            {
                BeforeSteps = [],
                AfterSteps = [new InstallStep { Kind = InstallStepKind.RunCommand, Path = blocked, OnlyIfExists = false }],
            };
            await BuildPackageAsync(definition);
            var result = Run("Install.ps1");
            Assert.True(result.ExitCode == 1, result.StandardOutput + result.StandardError);
            var log = ReadLog("Install");
            Assert.Contains("Windows refused to start \"" + blocked + "\"", log, StringComparison.Ordinal);
            Assert.Contains("error 5)", log, StringComparison.Ordinal);
            Assert.Contains("attack surface reduction", log, StringComparison.Ordinal);

            Directory.Delete(PackageFolder, recursive: true);
            var missing = Path.Combine(Device, "missing-setup.exe");
            await BuildPackageAsync(definition with { AfterSteps = [new InstallStep { Kind = InstallStepKind.RunCommand, Path = missing, OnlyIfExists = false }] });
            Assert.Equal(1, Run("Install.ps1").ExitCode);
            Assert.Contains("could not be started: \"" + missing + "\"", ReadLog("Install"), StringComparison.Ordinal);
        }
        finally
        {
            // Remove the deny rule so the temporary folder can be deleted.
            var cleanup = new FileInfo(blocked).GetAccessControl();
            cleanup.RemoveAccessRuleAll(new System.Security.AccessControl.FileSystemAccessRule(
                System.Security.Principal.WindowsIdentity.GetCurrent().User!,
                System.Security.AccessControl.FileSystemRights.ExecuteFile,
                System.Security.AccessControl.AccessControlType.Deny));
            new FileInfo(blocked).SetAccessControl(cleanup);
        }
    }

    [Fact]
    public async Task FileAndProductCodeDetection_Work()
    {
        var dll = _temp.Combine("device", "kernel32.dll");
        Directory.CreateDirectory(Device);
        File.Copy(Path.Combine(System.Environment.SystemDirectory, "kernel32.dll"), dll);
        var definition = CreateDefinition();

        foreach (var (detection, expected) in new[]
        {
            (new AppDetection { Kind = DetectionKind.File, FilePath = dll }, 0),
            (new AppDetection { Kind = DetectionKind.File, FilePath = dll, MinimumVersion = "6.0" }, 0),
            (new AppDetection { Kind = DetectionKind.File, FilePath = dll, MinimumVersion = "999.0" }, 1),
            (new AppDetection { Kind = DetectionKind.File, FilePath = Path.Combine(Device, "missing.dll") }, 1),
            (new AppDetection { Kind = DetectionKind.MsiProductCode, ProductCode = "{" + Guid.NewGuid().ToString().ToUpperInvariant() + "}" }, 1),
        })
        {
            var scripts = AppInstallScriptGenerator.Generate(definition with { Detection = detection }, "1.0.0");
            var path = _temp.Combine("detect-" + Guid.NewGuid().ToString("N")[..6] + ".ps1");
            File.WriteAllText(path, scripts.Detection, ScriptGenerator.ScriptEncoding);
            var result = PowerShellHost.RunFile(path);
            Assert.True(result.ExitCode == expected, $"{detection}: {result.StandardOutput}{result.StandardError}");
        }
    }

    private static void CreateJunction(string link, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        var info = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { "/c", "mklink", "/J", link, target })
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)!;
        process.WaitForExit();
        Assert.True(Directory.Exists(link), "Could not create the junction.");
    }
}
