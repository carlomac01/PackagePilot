// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using PackagePilot.Core.Scripts;
using PackagePilot.Core.Validation;

namespace PackagePilot.Core.Installation;

/// <summary>
/// Generates the Install, Uninstall and Detect scripts for an installer package. The scripts run as SYSTEM through
/// the Intune Management Extension. Every user value is written as a PowerShell single-quoted literal and expanded at
/// run time by <c>Expand-PackageValue</c> (tokens, then machine environment variables), so nothing the user typed is
/// ever evaluated as script.
/// </summary>
public static class AppInstallScriptGenerator
{
    /// <summary>Folder inside the package that holds the installer and the supporting files.</summary>
    public const string FilesFolderName = "Files";

    public const string HiddenLicenseKey = "<licence key hidden>";

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Generates the scripts that go into the package. Throws when the definition is not valid.</summary>
    public static GeneratedScripts Generate(AppInstallDefinition definition, string generatorVersion)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentException.ThrowIfNullOrWhiteSpace(generatorVersion);
        var issues = AppInstallValidator.Validate(definition);
        if (issues.HasErrors())
        {
            throw new ArgumentException("The app definition is not valid: " + issues.First(i => i.Severity == ValidationSeverity.Error).Message, nameof(definition));
        }

        return Build(new Writer(definition, generatorVersion, preview: false));
    }

    /// <summary>
    /// Generates scripts for display, without validation and with the licence key hidden. Never package the result.
    /// </summary>
    public static GeneratedScripts Preview(AppInstallDefinition definition, string generatorVersion)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return Build(new Writer(definition, generatorVersion, preview: true));
    }

    /// <summary>Plain-language description of what the install script does, in order.</summary>
    public static IReadOnlyList<string> DescribeInstall(AppInstallDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var lines = new List<string>();
        lines.AddRange(definition.BeforeSteps.Select(Describe));
        var arguments = definition.InstallerArguments.Trim();
        lines.Add($"Run the installer {definition.InstallerFileName}" + (arguments.Length > 0 ? $" with {MaskKey(definition, arguments)}" : " (no arguments)")
                  + (definition.InstallerKind == InstallerKind.Msi && definition.WriteInstallerLog ? ", writing a verbose installer log" : string.Empty));
        lines.AddRange(definition.AfterSteps.Select(Describe));
        lines.Add(definition.RestartBehavior switch
        {
            RestartBehavior.None => "Finish with exit code 0 (never ask for a restart)",
            RestartBehavior.FollowInstaller => "Finish with the installer's restart request (3010 or 1641), otherwise 0",
            RestartBehavior.RequestRestart => "Finish with 3010 so Intune restarts the device under the assignment's restart settings",
            RestartBehavior.ForceRestart => "Finish with 1641 so Intune restarts the device straight after installation",
            _ => "Finish",
        });
        return lines;

        string Describe(InstallStep step) => DescribeStep(step, definition);
    }

    public static string DescribeDetection(AppDetection detection)
    {
        ArgumentNullException.ThrowIfNull(detection);
        var version = detection.MinimumVersion.Trim();
        return detection.Kind switch
        {
            DetectionKind.InstalledApp => $"An installed app named '{detection.DisplayName.Trim()}'" + (version.Length > 0 ? $" at version {version} or later" : string.Empty),
            DetectionKind.File => $"The file {detection.FilePath.Trim()} exists" + (version.Length > 0 ? $" with file version {version} or later" : string.Empty),
            DetectionKind.MsiProductCode => $"The Windows Installer product {detection.ProductCode.Trim()} is installed",
            _ => "Unknown",
        };
    }

    public static string DescribeUninstall(AppUninstall uninstall)
    {
        ArgumentNullException.ThrowIfNull(uninstall);
        var stop = uninstall.StopProcesses.Split(['\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var prefix = stop.Length > 0 ? $"Stop {string.Join(", ", stop)}, then " : string.Empty;
        var arguments = uninstall.Arguments.Trim();
        return prefix + uninstall.Kind switch
        {
            UninstallKind.InstalledApp => $"uninstall apps named '{uninstall.DisplayName.Trim()}' with their registered uninstaller" + (arguments.Length > 0 ? $" (adding {arguments})" : string.Empty),
            UninstallKind.RunUninstaller => $"run {uninstall.Path.Trim()}" + (arguments.Length > 0 ? $" {arguments}" : string.Empty),
            UninstallKind.MsiProductCode => $"remove the Windows Installer product {uninstall.ProductCode.Trim()} silently",
            _ => "uninstall",
        };
    }

    public static string DescribeStep(InstallStep step, AppInstallDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(definition);
        var names = string.Join(", ", step.NameList);
        var arguments = MaskKey(definition, step.Arguments.Trim());
        var text = step.Kind switch
        {
            InstallStepKind.StopProcesses => $"Force-close processes: {names}",
            InstallStepKind.StopServices => $"Stop services (end their process if they do not stop): {names}",
            InstallStepKind.UninstallByName => $"Uninstall installed apps named {names}" + (arguments.Length > 0 ? $" (adding {arguments})" : string.Empty),
            InstallStepKind.RunUninstaller => $"Run the uninstaller {step.Path.Trim()}" + (arguments.Length > 0 ? $" {arguments}" : string.Empty) + " if it exists" + CustomCodes(step),
            InstallStepKind.RemoveFolders => $"Delete folders: {names}",
            InstallStepKind.RunCommand => $"Run {step.Path.Trim()}" + (arguments.Length > 0 ? $" {arguments}" : string.Empty) + (step.OnlyIfExists ? " (skipped if it does not exist)" : string.Empty) + CustomCodes(step),
            InstallStepKind.CopyFiles => step.Path.Trim() == InstallStep.EntirePackage
                ? $"Copy everything in the package to {step.Destination.Trim()}"
                : step.CopyContents
                    ? $"Copy what is inside {step.Path.Trim()} to {step.Destination.Trim()}"
                    : $"Copy {step.Path.Trim()} to {step.Destination.Trim()}",
            InstallStepKind.RestartServices => $"Restart (or start) services: {names}",
            InstallStepKind.StartServices => $"Start services that are stopped (disabled ones are skipped): {names}",
            InstallStepKind.Wait => $"Wait {step.Seconds.ToString(Invariant)} second(s)",
            _ => "Unknown step",
        };
        return step.ContinueOnError ? text + " — carry on if this fails" : text;
    }

    private static string CustomCodes(InstallStep step) =>
        string.IsNullOrWhiteSpace(step.SuccessExitCodes) ? string.Empty : $" (success exit codes: {step.SuccessExitCodes.Trim()})";

    /// <summary>A PowerShell array literal of exit codes; falls back to <paramref name="fallback"/> when the text is not valid.</summary>
    internal static string CodesLiteral(string codes, string fallback)
    {
        var text = AppInstallValidator.ValidateExitCodes(codes) is null ? codes : fallback;
        return "@(" + string.Join(", ", AppInstallValidator.ParseExitCodes(text).Select(c => c.ToString(Invariant))) + ")";
    }

    private static string MaskKey(AppInstallDefinition definition, string text) =>
        definition.LicenseKey.Length > 0 ? text.Replace(definition.LicenseKey, "********", StringComparison.Ordinal) : text;

    private static GeneratedScripts Build(Writer writer) =>
        new(writer.BuildInstall(), writer.BuildUninstall(), writer.BuildDetection());

    /// <summary>Process names without a trailing ".exe" (Get-Process matches on the name only).</summary>
    internal static IEnumerable<string> ProcessNames(IEnumerable<string> names) =>
        names.Select(n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n).Where(n => n.Length > 0);

    private sealed class Writer(AppInstallDefinition definition, string generatorVersion, bool preview)
    {
        private readonly AppInstallDefinition _d = definition;

        private string Q(string value)
        {
            if (preview)
            {
                value = new string(value.Select(c => char.IsControl(c) ? ' ' : c).ToArray());
            }

            return PowerShellLiteral.Quote(value);
        }

        private string QArray(IEnumerable<string> values) => "@(" + string.Join(", ", values.Select(Q)) + ")";

        private static string Path(string value) => value.Trim().Replace('/', '\\');

        private string LogBaseName => "PackagePilot_" + _d.Name.Trim().Replace(' ', '_');

        public string BuildInstall()
        {
            var s = new ScriptGenerator.ScriptWriter();
            ScriptGenerator.WritePreamble(s, "Install", "Runs the packaged installer with the configured steps before and after it.", generatorVersion);
            WriteVariables(s, "Install", includeLicenseKey: true);
            WriteCommonFunctions(s);
            WriteStepFunctions(s);

            s.Line("try {");
            s.Line("    Write-PackageLog \"Installing $PackageName $PackageVersion.\"");
            s.Line("    if (-not (Test-Path -LiteralPath $PackageFiles -PathType Container)) { throw \"The package files were not found: $PackageFiles\" }");
            s.Line();
            WriteSteps(s, _d.BeforeSteps, "Before the installer");

            s.Line("    # Installer");
            s.Line("    $installer = Join-Path -Path $PackageFiles -ChildPath " + Q(_d.InstallerFileName));
            s.Line("    $arguments = Expand-PackageValue " + Q(_d.InstallerArguments.Trim()));
            s.Line("    [void](Invoke-PackageProgram -Path $installer -Arguments $arguments -SuccessCodes $SuccessExitCodes -Description 'The installer'"
                   + (_d.InstallerKind == InstallerKind.Msi && _d.WriteInstallerLog ? " -MsiLog $true" : string.Empty) + ")");
            s.Line();
            WriteSteps(s, _d.AfterSteps, "After the installer");

            switch (_d.RestartBehavior)
            {
                case RestartBehavior.None:
                    s.Line("    $exitCode = 0");
                    break;
                case RestartBehavior.RequestRestart:
                    s.Line("    $exitCode = 3010  # Intune: soft reboot (restart under the assignment's restart settings)");
                    break;
                case RestartBehavior.ForceRestart:
                    s.Line("    $exitCode = 1641  # Intune: hard reboot (restart the device after installation)");
                    break;
                default:
                    s.Line("    $exitCode = $script:RestartCode  # 0, or the restart the installer asked for (3010 or 1641)");
                    break;
            }

            s.Line("    Write-PackageLog \"Installation finished. Exit code $exitCode.\"");
            s.Line("    exit $exitCode");
            s.Line("}");
            s.Line("catch {");
            s.Line("    Write-PackageLog (\"Installation failed: {0}\" -f (Protect-Text $_.Exception.Message)) -Level Error");
            s.Line("    exit 1");
            s.Line("}");
            return s.ToString();
        }

        public string BuildUninstall()
        {
            var s = new ScriptGenerator.ScriptWriter();
            ScriptGenerator.WritePreamble(s, "Uninstall", "Uninstalls the app.", generatorVersion);
            var u = _d.Uninstall;
            WriteVariables(s, "Uninstall", includeLicenseKey: u.Arguments.Contains("{LicenseKey}", StringComparison.Ordinal));
            WriteCommonFunctions(s);
            WriteStepFunctions(s);

            s.Line("try {");
            s.Line("    Write-PackageLog \"Uninstalling $PackageName $PackageVersion.\"");
            var stop = ProcessNames(u.StopProcesses.Split(['\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToList();
            if (stop.Count > 0)
            {
                s.Line("    Stop-PackageProcesses -Names " + QArray(stop));
            }

            switch (u.Kind)
            {
                case UninstallKind.RunUninstaller:
                    s.Line("    $uninstaller = Expand-PackageValue " + Q(Path(u.Path)));
                    s.Line("    if (Test-Path -LiteralPath $uninstaller -PathType Leaf) {");
                    s.Line("        [void](Invoke-PackageProgram -Path $uninstaller -Arguments (Expand-PackageValue " + Q(u.Arguments.Trim()) + ") -SuccessCodes @(0, 3010, 1641) -Description 'The uninstaller')");
                    s.Line("        Wait-UninstallerHelpers");
                    s.Line("    }");
                    s.Line("    else {");
                    s.Line("        Write-PackageLog \"The uninstaller '$uninstaller' was not found, so the app is already removed.\"");
                    s.Line("    }");
                    break;
                case UninstallKind.MsiProductCode:
                    s.Line("    Uninstall-PackageMsi -ProductCode " + Q(u.ProductCode.Trim().ToUpperInvariant()));
                    break;
                default:
                    s.Line("    Uninstall-PackageApps -Pattern " + Q(u.DisplayName.Trim()) + " -ExtraArguments (Expand-PackageValue " + Q(u.Arguments.Trim()) + ")");
                    break;
            }

            s.Line("    Write-PackageLog \"Uninstall finished. Exit code $script:RestartCode.\"");
            s.Line("    exit $script:RestartCode");
            s.Line("}");
            s.Line("catch {");
            s.Line("    Write-PackageLog (\"Uninstall failed: {0}\" -f (Protect-Text $_.Exception.Message)) -Level Error");
            s.Line("    exit 1");
            s.Line("}");
            return s.ToString();
        }

        public string BuildDetection()
        {
            var s = new ScriptGenerator.ScriptWriter();
            var detection = _d.Detection;
            ScriptGenerator.WritePreamble(s, "Detection", "Intune custom detection script. Detected when: " + DescribeDetection(detection) + ".", generatorVersion);
            s.Line("$PackageName = " + Q(_d.Name));
            s.Line("$MinimumVersion = " + Q(detection.MinimumVersion.Trim()));
            s.Line();
            WriteLines(s, VersionFunction);
            WriteLines(s, RegistryFunctions);

            s.Line("try {");
            switch (detection.Kind)
            {
                case DetectionKind.File:
                    s.Line("    $path = [Environment]::ExpandEnvironmentVariables(" + Q(Path(detection.FilePath)) + ")");
                    s.Line("    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { exit 1 }");
                    s.Line("    if ($MinimumVersion) {");
                    s.Line("        $info = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($path)");
                    s.Line("        $version = New-Object -TypeName System.Version -ArgumentList $info.FileMajorPart, $info.FileMinorPart, $info.FileBuildPart, $info.FilePrivatePart");
                    s.Line("        if ($version -lt (ConvertTo-PackageVersion $MinimumVersion)) { exit 1 }");
                    s.Line("    }");
                    break;
                case DetectionKind.MsiProductCode:
                    s.Line("    if (-not (Test-PackageMsiInstalled -ProductCode " + Q(detection.ProductCode.Trim().ToUpperInvariant()) + ")) { exit 1 }");
                    break;
                default:
                    s.Line("    $found = $false");
                    s.Line("    foreach ($app in @(Get-InstalledApps -Pattern " + Q(detection.DisplayName.Trim()) + ")) {");
                    s.Line("        if (-not $MinimumVersion) { $found = $true; break }");
                    s.Line("        $version = ConvertTo-PackageVersion $app.Version");
                    s.Line("        if ($version -and $version -ge (ConvertTo-PackageVersion $MinimumVersion)) { $found = $true; break }");
                    s.Line("    }");
                    s.Line("    if (-not $found) { exit 1 }");
                    break;
            }

            s.Line();
            s.Line("    # Intune treats exit code 0 plus output on STDOUT as \"installed\".");
            s.Line("    Write-Output \"$PackageName is installed.\"");
            s.Line("    exit 0");
            s.Line("}");
            s.Line("catch {");
            s.Line("    # Diagnostics go to STDERR only; anything on STDOUT could be read as a detection result.");
            s.Line("    [Console]::Error.WriteLine(\"Detection failed: $($_.Exception.Message)\")");
            s.Line("    exit 1");
            s.Line("}");
            return s.ToString();
        }

        private void WriteVariables(ScriptGenerator.ScriptWriter s, string action, bool includeLicenseKey)
        {
            s.Line("$PackageName = " + Q(_d.Name));
            s.Line("$PackageVersion = " + Q(_d.Version));
            s.Line("$LogDirectory = Join-Path -Path $env:ProgramData -ChildPath 'Microsoft\\IntuneManagementExtension\\Logs'");
            s.Line("$LogFileName = " + Q($"{LogBaseName}_{action}.log"));
            s.Line("$InstallerLog = Join-Path -Path $LogDirectory -ChildPath " + Q($"{LogBaseName}_Installer.log"));
            s.Line("$PackageFiles = Join-Path -Path $PSScriptRoot -ChildPath " + Q(FilesFolderName));
            s.Line("$PowerShellPath = Join-Path -Path $env:SystemRoot -ChildPath 'System32\\WindowsPowerShell\\v1.0\\powershell.exe'");
            var codes = AppInstallValidator.ValidateExitCodes(_d.SuccessExitCodes) is null
                ? AppInstallValidator.ParseExitCodes(_d.SuccessExitCodes)
                : [0];
            s.Line("$SuccessExitCodes = @(" + string.Join(", ", codes.Select(c => c.ToString(Invariant))) + ")");
            if (includeLicenseKey && _d.LicenseKey.Length > 0)
            {
                s.Line("# The licence key is stored in this package. It is masked in the logs this script writes.");
                s.Line("$LicenseKey = " + (preview ? Q(HiddenLicenseKey) : Q(_d.LicenseKey)));
            }
            else
            {
                s.Line("$LicenseKey = ''");
            }

            s.Line("$script:RestartCode = 0");
            s.Line();
            s.Line("try { [void][System.IO.Directory]::CreateDirectory($LogDirectory) } catch { $LogDirectory = Join-Path -Path $env:TEMP -ChildPath 'PackagePilot' }");
            s.Line();
        }

        private static void WriteCommonFunctions(ScriptGenerator.ScriptWriter s)
        {
            ScriptGenerator.WriteLogFunction(s);
            WriteLines(s, CommonFunctions);
            WriteLines(s, VersionFunction);
            WriteLines(s, RegistryFunctions);
        }

        private static void WriteStepFunctions(ScriptGenerator.ScriptWriter s) => WriteLines(s, StepFunctions);

        private void WriteSteps(ScriptGenerator.ScriptWriter s, IReadOnlyList<InstallStep> steps, string heading)
        {
            if (steps.Count == 0)
            {
                return;
            }

            s.Line("    # " + heading);
            foreach (var step in steps)
            {
                var name = DescribeStep(step, _d);
                s.Line("    Invoke-PackageStep -Name " + Q(name) + " -ContinueOnError $" + (step.ContinueOnError ? "true" : "false") + " -Action {");
                foreach (var line in StepBody(step))
                {
                    s.Line("        " + line);
                }

                s.Line("    }");
            }

            s.Line();
        }

        private IEnumerable<string> StepBody(InstallStep step)
        {
            var arguments = "(Expand-PackageValue " + Q(step.Arguments.Trim()) + ")";
            switch (step.Kind)
            {
                case InstallStepKind.StopProcesses:
                    yield return "Stop-PackageProcesses -Names " + QArray(ProcessNames(step.NameList));
                    break;
                case InstallStepKind.StopServices:
                    yield return "Stop-PackageServices -Names " + QArray(step.NameList);
                    break;
                case InstallStepKind.RestartServices:
                    yield return "Restart-PackageServices -Names " + QArray(step.NameList);
                    break;
                case InstallStepKind.StartServices:
                    yield return "Start-PackageServices -Names " + QArray(step.NameList);
                    break;
                case InstallStepKind.UninstallByName:
                    foreach (var pattern in step.NameList)
                    {
                        yield return "Uninstall-PackageApps -Pattern " + Q(pattern) + " -ExtraArguments " + arguments;
                    }

                    break;
                case InstallStepKind.RunUninstaller:
                    yield return "$program = Expand-PackageValue " + Q(Path(step.Path));
                    yield return "if (Test-Path -LiteralPath $program -PathType Leaf) {";
                    yield return "    [void](Invoke-PackageProgram -Path $program -Arguments " + arguments + " -SuccessCodes " + CodesLiteral(step.EffectiveSuccessExitCodes, InstallStep.DefaultSuccessExitCodes(step.Kind)) + " -Description 'The uninstaller')";
                    yield return "    Wait-UninstallerHelpers";
                    yield return "}";
                    yield return "else {";
                    yield return "    Write-PackageLog \"'$program' was not found, so there is nothing to uninstall.\"";
                    yield return "}";
                    break;
                case InstallStepKind.RemoveFolders:
                    yield return "Remove-PackageFolders -Paths " + QArray(step.NameList.Select(Path));
                    break;
                case InstallStepKind.RunCommand:
                    var program = step.Path.Trim();
                    yield return AppInstallValidator.AllowedProgramNames.Contains(program, StringComparer.OrdinalIgnoreCase)
                        ? "$program = Join-Path -Path $env:SystemRoot -ChildPath " + Q("System32\\" + program.ToLowerInvariant())
                        : "$program = Expand-PackageValue " + Q(Path(program));
                    if (step.OnlyIfExists)
                    {
                        yield return "if (-not (Test-Path -LiteralPath $program -PathType Leaf)) {";
                        yield return "    Write-PackageLog \"'$program' was not found, so this step is skipped.\"";
                        yield return "    return";
                        yield return "}";
                    }

                    yield return "[void](Invoke-PackageProgram -Path $program -Arguments " + arguments + " -SuccessCodes " + CodesLiteral(step.EffectiveSuccessExitCodes, InstallStep.DefaultSuccessExitCodes(step.Kind)) + " -Description (Split-Path -Path $program -Leaf))";
                    break;
                case InstallStepKind.CopyFiles:
                    var entire = step.Path.Trim() == InstallStep.EntirePackage;
                    yield return "Copy-PackageItem -Source "
                        + (entire ? "$PackageFiles" : "(Join-Path -Path $PackageFiles -ChildPath " + Q(step.Path.Trim()) + ")")
                        + " -Destination (Expand-PackageValue " + Q(Path(step.Destination)) + ")"
                        + (entire || step.CopyContents ? " -ContentsOnly" : string.Empty);
                    break;
                case InstallStepKind.Wait:
                    yield return "Start-Sleep -Seconds " + Math.Clamp(step.Seconds, 1, 600).ToString(Invariant);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(step), step.Kind, "Unknown step.");
            }
        }

        private static void WriteLines(ScriptGenerator.ScriptWriter s, string block)
        {
            foreach (var line in block.Split('\n'))
            {
                s.Line(line.TrimEnd('\r'));
            }

            s.Line();
        }
    }

    private const string CommonFunctions = """
        # Removes the licence key from text before it is logged.
        function Protect-Text {
            param([string]$Text)
            if ($LicenseKey -and $Text) { return $Text.Replace($LicenseKey, '********') }
            return $Text
        }

        # Replaces {Package}, {LogFolder}, {InstallerLog} and {LicenseKey}, then machine environment variables.
        function Expand-PackageValue {
            param([string]$Value)
            if (-not $Value) { return '' }
            $result = $Value.Replace('{Package}', $PackageFiles).Replace('{LogFolder}', $LogDirectory).Replace('{InstallerLog}', $InstallerLog)
            $result = [Environment]::ExpandEnvironmentVariables($result)
            return $result.Replace('{LicenseKey}', $LicenseKey)
        }

        # Runs a program and waits for it. .msi files run with msiexec and .ps1 files with Windows PowerShell.
        function Invoke-PackageProgram {
            param(
                [Parameter(Mandatory = $true)][string]$Path,
                [string]$Arguments = '',
                [int[]]$SuccessCodes = @(0),
                [string]$Description = 'The program',
                [bool]$MsiLog = $false
            )
            $file = $Path
            $commandArguments = $Arguments
            switch ([System.IO.Path]::GetExtension($Path).ToLowerInvariant()) {
                '.msi' {
                    $file = Join-Path -Path $env:SystemRoot -ChildPath 'System32\msiexec.exe'
                    $commandArguments = ('/i "{0}" {1}' -f $Path, $Arguments).Trim()
                    if ($MsiLog) { $commandArguments += (' /l*v "{0}"' -f $InstallerLog) }
                }
                '.ps1' {
                    $file = $PowerShellPath
                    $commandArguments = ('-NoProfile -ExecutionPolicy Bypass -File "{0}" {1}' -f $Path, $Arguments).Trim()
                }
            }

            Write-PackageLog ('{0}: "{1}" {2}' -f $Description, $file, (Protect-Text $commandArguments))
            $startInfo = New-Object -TypeName System.Diagnostics.ProcessStartInfo
            $startInfo.FileName = $file
            $startInfo.Arguments = $commandArguments
            $startInfo.UseShellExecute = $false
            $startInfo.CreateNoWindow = $true
            $startInfo.WorkingDirectory = Split-Path -Path $Path -Parent
            try {
                $process = [System.Diagnostics.Process]::Start($startInfo)
            }
            catch {
                $startError = $_.Exception
                while ($startError.InnerException) { $startError = $startError.InnerException }
                $nativeCode = 0
                if ($startError -is [System.ComponentModel.Win32Exception]) { $nativeCode = $startError.NativeErrorCode }
                # 5 access denied, 225 virus detected, 1260 blocked by policy, 4551 App Control policy violation.
                if (@(5, 225, 1260, 4551) -contains $nativeCode) {
                    throw ('Windows refused to start "{0}" ({1}, error {2}). A security feature probably blocked it: a Microsoft Defender attack surface reduction rule or detection, Smart App Control, App Control for Business or AppLocker (or the file permissions deny it). Event Viewer > Applications and Services Logs > Microsoft > Windows shows which: Windows Defender > Operational (events 1116, 1121), CodeIntegrity > Operational (3033, 3077) or AppLocker > EXE and DLL (8004).' -f $file, $startError.Message, $nativeCode)
                }
                throw ('{0} could not be started: "{1}": {2}' -f $Description, $file, $startError.Message)
            }
            try {
                $process.WaitForExit()
                $code = $process.ExitCode
            }
            finally {
                $process.Dispose()
            }

            Write-PackageLog ('{0} finished with exit code {1}.' -f $Description, $code)
            if ($SuccessCodes -notcontains $code) { throw ('{0} failed with exit code {1}.' -f $Description, $code) }
            if ($code -eq 1641 -or ($code -eq 3010 -and $script:RestartCode -ne 1641)) { $script:RestartCode = $code }
            return $code
        }
        """;

    private const string VersionFunction = """
        # Converts text such as '4.10.0.0' or '4.10 (build 3)' to a [version]; $null when there is no version.
        function ConvertTo-PackageVersion {
            param([string]$Text)
            $match = [regex]::Match([string]$Text, '\d+(\.\d+){0,3}')
            if (-not $match.Success) { return $null }
            $value = $match.Value
            if (-not $value.Contains('.')) { $value += '.0' }
            return [version]$value
        }
        """;

    private const string RegistryFunctions = """
        function Get-RegistryValue {
            param($Item, [string]$Name)
            $property = $Item.PSObject.Properties[$Name]
            if ($property) { return $property.Value }
            return $null
        }

        # Apps & features registrations (64-bit, 32-bit and the current account's) whose name matches -like $Pattern.
        function Get-InstalledApps {
            param([Parameter(Mandatory = $true)][string]$Pattern)
            $roots = @(
                'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall',
                'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall',
                'Registry::HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall'
            )
            foreach ($root in $roots) {
                if (-not (Test-Path -LiteralPath $root)) { continue }
                foreach ($key in @(Get-ChildItem -LiteralPath $root -ErrorAction SilentlyContinue)) {
                    $item = Get-ItemProperty -LiteralPath $key.PSPath -ErrorAction SilentlyContinue
                    if (-not $item) { continue }
                    $name = [string](Get-RegistryValue $item 'DisplayName')
                    if (-not $name -or -not ($name -like $Pattern)) { continue }
                    if (Get-RegistryValue $item 'ParentKeyName') { continue }
                    $productCode = $null
                    if ((Get-RegistryValue $item 'WindowsInstaller') -eq 1 -and $key.PSChildName -match '^\{[0-9A-Fa-f-]{36}\}$') { $productCode = $key.PSChildName }
                    [pscustomobject]@{
                        Name = $name
                        Version = [string](Get-RegistryValue $item 'DisplayVersion')
                        UninstallString = [string](Get-RegistryValue $item 'UninstallString')
                        QuietUninstallString = [string](Get-RegistryValue $item 'QuietUninstallString')
                        ProductCode = $productCode
                    }
                }
            }
        }

        function Test-PackageMsiInstalled {
            param([Parameter(Mandatory = $true)][string]$ProductCode)
            foreach ($root in @('Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall', 'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall')) {
                if (Test-Path -LiteralPath ($root + '\' + $ProductCode)) { return $true }
            }
            return $false
        }
        """;

    private const string StepFunctions = """
        function Invoke-PackageStep {
            param([string]$Name, [bool]$ContinueOnError, [scriptblock]$Action)
            Write-PackageLog ('Step: {0}' -f $Name)
            try {
                [void](& $Action)
            }
            catch {
                if (-not $ContinueOnError) { throw }
                Write-PackageLog ('The step failed and was skipped: {0}' -f (Protect-Text $_.Exception.Message)) -Level Error
            }
        }

        function Stop-PackageProcesses {
            param([string[]]$Names)
            foreach ($name in $Names) {
                foreach ($process in @(Get-Process -Name $name -ErrorAction SilentlyContinue)) {
                    if ($process.Id -eq $PID) { continue }
                    Write-PackageLog ('Closing process {0} ({1}).' -f $process.ProcessName, $process.Id)
                    try {
                        $process.Kill()
                        [void]$process.WaitForExit(30000)
                    }
                    catch {
                        Write-PackageLog ('Could not close {0}: {1}' -f $process.ProcessName, $_.Exception.Message)
                    }
                }
            }
        }

        # Each service is handled on its own: one that cannot be stopped does not stop the others, and the step
        # reports every failure at the end.
        function Stop-PackageServices {
            param([string[]]$Names)
            $failed = @()
            foreach ($name in $Names) {
                $services = @(Get-Service -Name $name -ErrorAction SilentlyContinue)
                if ($services.Count -eq 0) { Write-PackageLog ('No service matches {0}.' -f $name); continue }
                foreach ($service in $services) {
                    if ($service.Status -eq 'Stopped') { continue }
                    Write-PackageLog ('Stopping service {0}.' -f $service.Name)
                    try {
                        Stop-Service -InputObject $service -Force -ErrorAction Stop -WarningAction SilentlyContinue
                        $service.WaitForStatus([System.ServiceProcess.ServiceControllerStatus]::Stopped, [TimeSpan]::FromSeconds(30))
                    }
                    catch {
                        $failure = $_.Exception.Message
                        $all = @(Get-CimInstance -ClassName Win32_Service)
                        $entry = $all | Where-Object { $_.Name -eq $service.Name } | Select-Object -First 1
                        $processId = 0
                        if ($entry) { $processId = [int]$entry.ProcessId }
                        $sharing = @($all | Where-Object { $_.ProcessId -eq $processId })
                        # Only end the process when it hosts this service alone (never a shared svchost.exe).
                        if ($processId -gt 0 -and $sharing.Count -eq 1) {
                            Write-PackageLog ('Service {0} did not stop; ending its process {1}.' -f $service.Name, $processId)
                            Stop-Process -Id $processId -Force
                        }
                        else {
                            Write-PackageLog ('Service {0} could not be stopped: {1}' -f $service.Name, $failure) -Level Error
                            $failed += $service.Name
                        }
                    }
                }
            }
            if ($failed.Count -gt 0) { throw ('These services could not be stopped: {0}' -f ($failed -join ', ')) }
        }

        # Restarts running services and starts stopped ones. Disabled services are skipped. A service that fails does
        # not stop the others; the step reports every failure at the end.
        function Restart-PackageServices {
            param([string[]]$Names)
            $failed = @()
            foreach ($name in $Names) {
                $services = @(Get-Service -Name $name -ErrorAction SilentlyContinue)
                if ($services.Count -eq 0) {
                    Write-PackageLog ('No service matches {0}.' -f $name) -Level Error
                    $failed += $name
                    continue
                }
                foreach ($service in $services) {
                    if ([string]$service.StartType -eq 'Disabled') { Write-PackageLog ('{0} is disabled, so it is left alone.' -f $service.Name); continue }
                    try {
                        if ([string]$service.Status -eq 'Running') {
                            Write-PackageLog ('Restarting service {0}.' -f $service.Name)
                            Restart-Service -InputObject $service -Force -ErrorAction Stop -WarningAction SilentlyContinue
                        }
                        else {
                            Write-PackageLog ('Starting service {0}.' -f $service.Name)
                            Start-Service -InputObject $service -ErrorAction Stop -WarningAction SilentlyContinue
                        }
                    }
                    catch {
                        Write-PackageLog ('Could not restart {0}: {1}' -f $service.Name, $_.Exception.Message) -Level Error
                        $failed += $service.Name
                    }
                }
            }
            if ($failed.Count -gt 0) { throw ('These services could not be restarted: {0}' -f ($failed -join ', ')) }
        }

        # Starts services that are stopped. Running and disabled services are left alone, a name that matches no
        # service is only noted, and a service that will not start does not stop the others.
        function Start-PackageServices {
            param([string[]]$Names)
            $failed = @()
            foreach ($name in $Names) {
                $services = @(Get-Service -Name $name -ErrorAction SilentlyContinue)
                if ($services.Count -eq 0) { Write-PackageLog ('No service matches {0}.' -f $name); continue }
                foreach ($service in $services) {
                    if ([string]$service.Status -eq 'Running') { Write-PackageLog ('{0} is already running.' -f $service.Name); continue }
                    if ([string]$service.StartType -eq 'Disabled') { Write-PackageLog ('{0} is disabled, so it is not started.' -f $service.Name); continue }
                    try {
                        Write-PackageLog ('Starting service {0}.' -f $service.Name)
                        Start-Service -InputObject $service -ErrorAction Stop -WarningAction SilentlyContinue
                        Write-PackageLog ('{0} started.' -f $service.Name)
                    }
                    catch {
                        Write-PackageLog ('Could not start {0}: {1}' -f $service.Name, $_.Exception.Message) -Level Error
                        $failed += $service.Name
                    }
                }
            }
            if ($failed.Count -gt 0) { throw ('These services did not start: {0}' -f ($failed -join ', ')) }
        }

        # Splits a registered uninstall command into the program and its arguments.
        function Split-CommandLine {
            param([string]$CommandLine)
            $text = $CommandLine.Trim()
            if ($text.StartsWith('"')) {
                $end = $text.IndexOf('"', 1)
                if ($end -gt 0) { return [pscustomobject]@{ FilePath = $text.Substring(1, $end - 1); Arguments = $text.Substring($end + 1).Trim() } }
            }
            $match = [regex]::Match($text, '^(.+?\.(exe|cmd|bat))(\s+(.*))?$', 'IgnoreCase')
            if ($match.Success) { return [pscustomobject]@{ FilePath = $match.Groups[1].Value; Arguments = $match.Groups[4].Value } }
            return [pscustomobject]@{ FilePath = $text; Arguments = '' }
        }

        # NSIS uninstallers copy themselves to TEMP and return at once; wait for the copy to finish.
        function Wait-UninstallerHelpers {
            $deadline = (Get-Date).AddMinutes(5)
            while ((Get-Date) -lt $deadline -and @(Get-Process -Name 'Au_', 'Un_A' -ErrorAction SilentlyContinue).Count -gt 0) {
                Start-Sleep -Seconds 1
            }
        }

        function Uninstall-PackageMsi {
            param([Parameter(Mandatory = $true)][string]$ProductCode)
            $msiexec = Join-Path -Path $env:SystemRoot -ChildPath 'System32\msiexec.exe'
            # 1605: the product is not installed.
            [void](Invoke-PackageProgram -Path $msiexec -Arguments ('/x {0} /qn /norestart' -f $ProductCode) -SuccessCodes @(0, 1605, 3010, 1641) -Description ('Removing {0}' -f $ProductCode))
        }

        function Uninstall-PackageApps {
            param([Parameter(Mandatory = $true)][string]$Pattern, [string]$ExtraArguments = '')
            $apps = @(Get-InstalledApps -Pattern $Pattern)
            if ($apps.Count -eq 0) { Write-PackageLog ('No installed app matches {0}.' -f $Pattern); return }
            foreach ($app in $apps) {
                Write-PackageLog ('Uninstalling {0} {1}.' -f $app.Name, $app.Version)
                $productCode = $app.ProductCode
                if (-not $productCode -and $app.UninstallString -match '(?i)msiexec(\.exe)?"?\s+/[IX]\s*(\{[0-9A-Fa-f-]{36}\})') { $productCode = $Matches[2] }
                if ($productCode) {
                    Uninstall-PackageMsi -ProductCode $productCode
                    continue
                }

                if ($app.QuietUninstallString) {
                    $command = Split-CommandLine $app.QuietUninstallString
                    $arguments = $command.Arguments
                }
                elseif ($app.UninstallString) {
                    $command = Split-CommandLine $app.UninstallString
                    $arguments = ('{0} {1}' -f $command.Arguments, $ExtraArguments).Trim()
                }
                else {
                    throw ('{0} has no uninstall command.' -f $app.Name)
                }

                [void](Invoke-PackageProgram -Path $command.FilePath -Arguments $arguments -SuccessCodes @(0, 3010, 1641) -Description ('The uninstaller of {0}' -f $app.Name))
                Wait-UninstallerHelpers
            }
        }

        function Test-ProtectedFolder {
            param([string]$Path)
            $full = [System.IO.Path]::GetFullPath($Path).TrimEnd('\')
            $root = [System.IO.Path]::GetPathRoot($full).TrimEnd('\')
            if ($full -eq $root) { return $true }
            $protected = @($env:SystemRoot, $env:ProgramFiles, ${env:ProgramFiles(x86)}, $env:ProgramData, (Join-Path -Path $env:SystemDrive -ChildPath 'Users'), $PSScriptRoot)
            foreach ($folder in $protected) {
                if (-not $folder) { continue }
                $candidate = $folder.TrimEnd('\')
                if ($full -eq $candidate) { return $true }
            }
            $windows = $env:SystemRoot.TrimEnd('\') + '\'
            return $full.StartsWith($windows, [StringComparison]::OrdinalIgnoreCase) -or $PSScriptRoot.StartsWith($full + '\', [StringComparison]::OrdinalIgnoreCase)
        }

        # Deletes a folder tree. Links and junctions are removed, never followed.
        function Remove-FolderTree {
            param([System.IO.DirectoryInfo]$Directory)
            if (($Directory.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -eq 0) {
                foreach ($entry in $Directory.GetFileSystemInfos()) {
                    if ($entry -is [System.IO.DirectoryInfo]) {
                        Remove-FolderTree -Directory $entry
                    }
                    else {
                        $entry.Attributes = [System.IO.FileAttributes]::Normal
                        $entry.Delete()
                    }
                }
            }
            $Directory.Attributes = $Directory.Attributes -band (-bnot [System.IO.FileAttributes]::ReadOnly)
            $Directory.Delete()
        }

        function Remove-PackageFolders {
            param([string[]]$Paths)
            foreach ($value in $Paths) {
                $path = Expand-PackageValue $value
                if ($path.Contains('%') -or -not [System.IO.Path]::IsPathRooted($path)) { throw ('Could not resolve the folder {0}.' -f $path) }
                if (Test-ProtectedFolder $path) { throw ('Deleting {0} is not allowed.' -f $path) }
                if (Test-Path -LiteralPath $path -PathType Container) {
                    Write-PackageLog ('Deleting {0}.' -f $path)
                    Remove-FolderTree -Directory (New-Object -TypeName System.IO.DirectoryInfo -ArgumentList $path)
                }
                else {
                    Write-PackageLog ('{0} does not exist.' -f $path)
                }
            }
        }

        # Copies a file or folder into $Destination. With -ContentsOnly, copies what is inside the folder instead.
        function Copy-PackageItem {
            param([string]$Source, [string]$Destination, [switch]$ContentsOnly)
            if ($Destination.Contains('%') -or -not [System.IO.Path]::IsPathRooted($Destination)) { throw ('Could not resolve the folder {0}.' -f $Destination) }
            [void][System.IO.Directory]::CreateDirectory($Destination)
            if ($ContentsOnly -and (Test-Path -LiteralPath $Source -PathType Container)) {
                Write-PackageLog ('Copying the contents of {0} to {1}.' -f (Split-Path -Path $Source -Leaf), $Destination)
                foreach ($child in @(Get-ChildItem -LiteralPath $Source -Force)) {
                    Copy-Item -LiteralPath $child.FullName -Destination $Destination -Recurse -Force
                }
                return
            }

            Write-PackageLog ('Copying {0} to {1}.' -f (Split-Path -Path $Source -Leaf), $Destination)
            Copy-Item -LiteralPath $Source -Destination $Destination -Recurse -Force
        }
        """;
}
