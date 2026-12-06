// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using PackagePilot.Core.Models;

namespace PackagePilot.Core.Installation;

/// <summary>How the installer file is started.</summary>
public enum InstallerKind
{
    /// <summary>Windows Installer package, run with msiexec.exe.</summary>
    Msi,

    /// <summary>Setup program (.exe).</summary>
    Exe,

    /// <summary>PowerShell script (.ps1), run with Windows PowerShell.</summary>
    PowerShell,

    /// <summary>Batch file (.cmd or .bat), run with cmd.exe.</summary>
    Batch,
}

/// <summary>The setup technology detected inside an .exe, used to suggest silent-install switches.</summary>
public enum InstallerFramework
{
    Unknown,
    Msi,
    Nsis,
    InnoSetup,
    InstallShield,
    WixBurn,
}

/// <summary>A step that runs before or after the installer.</summary>
public enum InstallStepKind
{
    /// <summary>Stop running processes by name (wildcards allowed, without ".exe").</summary>
    StopProcesses,

    /// <summary>Stop Windows services by name.</summary>
    StopServices,

    /// <summary>Uninstall installed apps whose display name matches (both 64- and 32-bit registrations).</summary>
    UninstallByName,

    /// <summary>Run a specific uninstaller, if it exists.</summary>
    RunUninstaller,

    /// <summary>Delete folders (for example leftovers of an old version).</summary>
    RemoveFolders,

    /// <summary>Run a program with arguments (for example a configuration import).</summary>
    RunCommand,

    /// <summary>Copy a file or folder from the package to a folder on the device.</summary>
    CopyFiles,

    /// <summary>Restart (or start) Windows services.</summary>
    RestartServices,

    /// <summary>Start Windows services that are stopped (running and disabled services are left alone).</summary>
    StartServices,

    /// <summary>Pause for a number of seconds.</summary>
    Wait,
}

/// <summary>
/// One configurable step. Which properties apply depends on <see cref="Kind"/>:
/// <list type="bullet">
/// <item><see cref="Names"/>: process, service or display-name patterns, or folders (one per line).</item>
/// <item><see cref="Path"/>/<see cref="Arguments"/>: program and arguments (RunCommand, RunUninstaller), or the package item to copy (CopyFiles).</item>
/// <item><see cref="Destination"/>: target folder (CopyFiles).</item>
/// </list>
/// Values may use tokens: {Package} (the package's files on the device), {LogFolder}, {InstallerLog} and
/// {LicenseKey}, plus machine-wide environment variables such as %ProgramFiles%.
/// </summary>
public sealed record InstallStep
{
    public InstallStepKind Kind { get; init; }

    public string Names { get; init; } = string.Empty;

    public string Path { get; init; } = string.Empty;

    public string Arguments { get; init; } = string.Empty;

    public string Destination { get; init; } = string.Empty;

    public int Seconds { get; init; } = 3;

    /// <summary>Carry on with the next step if this one fails (for programs: an exit code other than 0).</summary>
    public bool ContinueOnError { get; init; }

    /// <summary>For RunCommand and RunUninstaller: skip the step (instead of failing) when the program does not exist.</summary>
    public bool OnlyIfExists { get; init; } = true;

    /// <summary>
    /// For RunCommand and RunUninstaller: exit codes that count as success, comma separated. Empty means the default
    /// (<see cref="DefaultSuccessExitCodes"/>).
    /// </summary>
    public string SuccessExitCodes { get; init; } = string.Empty;

    /// <summary>For CopyFiles: copy what is inside the folder rather than the folder itself.</summary>
    public bool CopyContents { get; init; }

    /// <summary>For CopyFiles: <see cref="Path"/> value that means every file in the package (installer and supporting files).</summary>
    public const string EntirePackage = "*";

    public static string DefaultSuccessExitCodes(InstallStepKind kind) => kind == InstallStepKind.RunUninstaller ? "0, 3010, 1641" : "0";

    public string EffectiveSuccessExitCodes => string.IsNullOrWhiteSpace(SuccessExitCodes) ? DefaultSuccessExitCodes(Kind) : SuccessExitCodes;

    public IReadOnlyList<string> NameList =>
        Names.Split(['\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>What the install script returns when it finishes, which drives Intune's restart handling.</summary>
public enum RestartBehavior
{
    /// <summary>Always return 0, even if the installer asked for a restart.</summary>
    None,

    /// <summary>Pass on the installer's own restart request (3010 or 1641); otherwise 0.</summary>
    FollowInstaller,

    /// <summary>Return 3010 so Intune schedules a restart according to the assignment's restart settings.</summary>
    RequestRestart,

    /// <summary>Return 1641 so Intune restarts the device after installation (hard reboot).</summary>
    ForceRestart,
}

public enum DetectionKind
{
    /// <summary>An installed app (Apps &amp; features registration) whose name matches, optionally at a minimum version.</summary>
    InstalledApp,

    /// <summary>A file that exists, optionally at a minimum file version.</summary>
    File,

    /// <summary>A Windows Installer product code is installed.</summary>
    MsiProductCode,
}

public sealed record AppDetection
{
    public DetectionKind Kind { get; init; } = DetectionKind.InstalledApp;

    /// <summary>Display name pattern, for example "Fabrikam" or "Fabrikam*".</summary>
    public string DisplayName { get; init; } = string.Empty;

    /// <summary>Optional minimum version (for InstalledApp and File).</summary>
    public string MinimumVersion { get; init; } = string.Empty;

    public string FilePath { get; init; } = string.Empty;

    public string ProductCode { get; init; } = string.Empty;
}

public enum UninstallKind
{
    /// <summary>Uninstall apps whose display name matches, using their registered uninstall command.</summary>
    InstalledApp,

    /// <summary>Run a specific uninstaller with arguments.</summary>
    RunUninstaller,

    /// <summary>Remove a Windows Installer product by product code.</summary>
    MsiProductCode,
}

public sealed record AppUninstall
{
    public UninstallKind Kind { get; init; } = UninstallKind.InstalledApp;

    public string DisplayName { get; init; } = string.Empty;

    /// <summary>Extra arguments for .exe uninstallers found by name (MSI products are always removed silently).</summary>
    public string Arguments { get; init; } = string.Empty;

    public string Path { get; init; } = string.Empty;

    public string ProductCode { get; init; } = string.Empty;

    /// <summary>Processes to stop before uninstalling (one per line).</summary>
    public string StopProcesses { get; init; } = string.Empty;
}

/// <summary>Everything needed to wrap an installer in an .intunewin package.</summary>
public sealed record AppInstallDefinition
{
    public string Name { get; init; } = string.Empty;

    public string Version { get; init; } = string.Empty;

    public string Publisher { get; init; } = string.Empty;

    public string InstallerPath { get; init; } = string.Empty;

    public InstallerKind InstallerKind { get; init; } = InstallerKind.Exe;

    public string InstallerArguments { get; init; } = string.Empty;

    /// <summary>Extra files and folders shipped with the installer (configuration, keys, transforms).</summary>
    public IReadOnlyList<ContentItem> SupportingItems { get; init; } = [];

    public IReadOnlyList<InstallStep> BeforeSteps { get; init; } = [];

    public IReadOnlyList<InstallStep> AfterSteps { get; init; } = [];

    /// <summary>Installer exit codes that count as success, comma separated.</summary>
    public string SuccessExitCodes { get; init; } = "0, 3010, 1641";

    public RestartBehavior RestartBehavior { get; init; } = RestartBehavior.FollowInstaller;

    /// <summary>Ask the installer to write its own log ({InstallerLog}); MSI packages get a verbose log automatically.</summary>
    public bool WriteInstallerLog { get; init; } = true;

    /// <summary>Optional secret available as {LicenseKey}. It is masked in logs but stored inside the package.</summary>
    public string LicenseKey { get; init; } = string.Empty;

    public AppDetection Detection { get; init; } = new();

    public AppUninstall Uninstall { get; init; } = new();

    public string InstallerFileName => System.IO.Path.GetFileName(InstallerPath);
}
