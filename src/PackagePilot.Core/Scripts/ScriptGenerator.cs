// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using PackagePilot.Core.Content;
using PackagePilot.Core.Models;
using PackagePilot.Core.Validation;

namespace PackagePilot.Core.Scripts;

/// <summary>The three scripts that make up a package.</summary>
public sealed record GeneratedScripts(string Install, string Uninstall, string Detection);

/// <summary>Command lines to enter in the Intune Win32 app "Program" page.</summary>
public static class IntuneCommands
{
    public const string InstallScriptName = "Install.ps1";
    public const string UninstallScriptName = "Uninstall.ps1";
    public const string DetectionScriptName = "Detect.ps1";
    public const string PayloadFolderName = "Payload";

    public const string Install = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\\" + InstallScriptName;
    public const string Uninstall = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\\" + UninstallScriptName;
}

/// <summary>
/// Generates the install, uninstall and detection PowerShell scripts. User-supplied values are only ever emitted as
/// single-quoted literals (see <see cref="PowerShellLiteral"/>) and are never placed in comments.
/// </summary>
public static class ScriptGenerator
{
    private const string NewLine = "\r\n";

    /// <summary>UTF-8 with BOM so Windows PowerShell 5.1 reads non-ASCII file names correctly.</summary>
    public static readonly Encoding ScriptEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    public static GeneratedScripts Generate(PackageDefinition definition, PayloadManifest manifest, string generatorVersion)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentException.ThrowIfNullOrWhiteSpace(generatorVersion);

        if (PackageValidator.ValidateDestination(definition.Destination).HasErrors())
        {
            throw new ArgumentException("The destination is not valid.", nameof(definition));
        }

        if (definition.DetectionMode == DetectionMode.FileHash && manifest.Files.Any(f => f.Sha256 is null))
        {
            throw new ArgumentException("Hash detection requires a manifest with SHA-256 hashes.", nameof(manifest));
        }

        return new GeneratedScripts(
            BuildInstall(definition, manifest, generatorVersion),
            BuildUninstall(definition, manifest, generatorVersion),
            BuildDetection(definition, manifest, generatorVersion));
    }

    private static string BuildInstall(PackageDefinition definition, PayloadManifest manifest, string generatorVersion)
    {
        var s = new ScriptWriter();
        WritePreamble(s, "Install", "Copies the packaged content to the destination folder.", generatorVersion);
        WritePackageVariables(s, definition, "Install");
        WriteDestinationFunction(s, definition.Destination);
        WriteLogFunction(s);
        WriteArray(s, "Directories", manifest.Directories);
        WriteArray(s, "Files", manifest.Files.Select(f => f.RelativePath));

        s.Line("try {");
        s.Line("    $destination = Get-PackageDestination");
        WriteNoUserCheck(s, definition, "$RetryExitCode");
        s.Line("    $payload = Join-Path -Path $PSScriptRoot -ChildPath " + PowerShellLiteral.Quote(IntuneCommands.PayloadFolderName));
        s.Line("    Write-PackageLog \"Installing $PackageName $PackageVersion to '$destination'.\"");
        s.Line();
        s.Line("    if (-not (Test-Path -LiteralPath $payload -PathType Container)) {");
        s.Line("        throw \"The payload folder was not found: $payload\"");
        s.Line("    }");
        s.Line();
        s.Line("    [void][System.IO.Directory]::CreateDirectory($destination)");
        s.Line("    foreach ($directory in $Directories) {");
        s.Line("        [void][System.IO.Directory]::CreateDirectory((Join-Path -Path $destination -ChildPath $directory))");
        s.Line("    }");
        s.Line();
        s.Line("    foreach ($file in $Files) {");
        s.Line("        $source = Join-Path -Path $payload -ChildPath $file");
        s.Line("        $target = Join-Path -Path $destination -ChildPath $file");
        s.Line("        Copy-Item -LiteralPath $source -Destination $target -Force");
        s.Line("    }");
        s.Line();
        s.Line("    Write-PackageLog \"Installed $($Files.Count) file(s) to '$destination'.\"");
        s.Line("    exit 0");
        s.Line("}");
        s.Line("catch {");
        s.Line("    Write-PackageLog \"Installation failed: $($_.Exception.Message)\" -Level Error");
        s.Line("    exit 1");
        s.Line("}");
        return s.ToString();
    }

    private static string BuildUninstall(PackageDefinition definition, PayloadManifest manifest, string generatorVersion)
    {
        var s = new ScriptWriter();
        WritePreamble(s, "Uninstall",
            "Removes only the files this package deployed, then removes folders the package created if they are empty.",
            generatorVersion);
        WritePackageVariables(s, definition, "Uninstall");
        WriteDestinationFunction(s, definition.Destination);
        WriteLogFunction(s);
        WriteArray(s, "Files", manifest.Files.Select(f => f.RelativePath));

        // Deepest folders first so children are removed before their parents.
        var directories = manifest.Directories
            .OrderByDescending(d => d.Count(c => c == '\\'))
            .ThenByDescending(d => d, StringComparer.OrdinalIgnoreCase)
            .ToList();
        WriteArray(s, "Directories", directories);
        WriteArray(s, "DestinationFolders", CreatedDestinationFolders(definition.Destination));

        s.Line("function Remove-EmptyFolder {");
        s.Line("    param([Parameter(Mandatory = $true)][string]$Path)");
        s.Line("    if ((Test-Path -LiteralPath $Path -PathType Container) -and -not (Get-ChildItem -LiteralPath $Path -Force | Select-Object -First 1)) {");
        s.Line("        Remove-Item -LiteralPath $Path -Force");
        s.Line("    }");
        s.Line("}");
        s.Line();
        s.Line("try {");
        s.Line("    $destination = Get-PackageDestination");
        WriteNoUserCheck(s, definition, "$RetryExitCode");
        s.Line("    Write-PackageLog \"Uninstalling $PackageName $PackageVersion from '$destination'.\"");
        s.Line();
        s.Line("    $removed = 0");
        s.Line("    foreach ($file in $Files) {");
        s.Line("        $target = Join-Path -Path $destination -ChildPath $file");
        s.Line("        if (Test-Path -LiteralPath $target -PathType Leaf) {");
        s.Line("            Remove-Item -LiteralPath $target -Force");
        s.Line("            $removed++");
        s.Line("        }");
        s.Line("    }");
        s.Line();
        s.Line("    foreach ($directory in $Directories) {");
        s.Line("        Remove-EmptyFolder -Path (Join-Path -Path $destination -ChildPath $directory)");
        s.Line("    }");
        s.Line();
        s.Line("    # Remove the destination folder (and parents created for it) only when they are empty.");
        s.Line("    $current = $destination");
        s.Line("    foreach ($folder in $DestinationFolders) {");
        s.Line("        Remove-EmptyFolder -Path $current");
        s.Line("        $current = Split-Path -Path $current -Parent");
        s.Line("    }");
        s.Line();
        s.Line("    Write-PackageLog \"Removed $removed file(s).\"");
        s.Line("    exit 0");
        s.Line("}");
        s.Line("catch {");
        s.Line("    Write-PackageLog \"Uninstall failed: $($_.Exception.Message)\" -Level Error");
        s.Line("    exit 1");
        s.Line("}");
        return s.ToString();
    }

    private static string BuildDetection(PackageDefinition definition, PayloadManifest manifest, string generatorVersion)
    {
        var s = new ScriptWriter();
        var description = definition.DetectionMode == DetectionMode.FileHash
            ? "Intune custom detection script. Reports the app as installed when every deployed file exists and its SHA-256 hash matches."
            : "Intune custom detection script. Reports the app as installed when every deployed file exists.";
        WritePreamble(s, "Detection", description, generatorVersion);
        s.Line("$PackageName = " + PowerShellLiteral.Quote(definition.Name));
        s.Line();
        WriteDestinationFunction(s, definition.Destination);
        WriteArray(s, "TopLevelItems", manifest.TopLevelItems);

        if (definition.DetectionMode == DetectionMode.FileHash)
        {
            // .NET is used directly rather than Get-FileHash, which lives in a script module that can fail to load.
            s.Line("function Get-Sha256 {");
            s.Line("    param([Parameter(Mandatory = $true)][string]$Path)");
            s.Line("    $stream = [System.IO.File]::OpenRead($Path)");
            s.Line("    try {");
            s.Line("        $algorithm = [System.Security.Cryptography.SHA256]::Create()");
            s.Line("        try { return [BitConverter]::ToString($algorithm.ComputeHash($stream)).Replace('-', '') }");
            s.Line("        finally { $algorithm.Dispose() }");
            s.Line("    }");
            s.Line("    finally { $stream.Dispose() }");
            s.Line("}");
            s.Line();
            s.Line("$Files = [ordered]@{");
            foreach (var file in manifest.Files)
            {
                s.Line("    " + PowerShellLiteral.Quote(file.RelativePath) + " = " + PowerShellLiteral.Quote(file.Sha256!));
            }

            s.Line("}");
        }
        else
        {
            WriteArray(s, "Files", manifest.Files.Select(f => f.RelativePath));
        }

        s.Line();
        s.Line("try {");
        s.Line("    $destination = Get-PackageDestination");
        WriteNoUserCheck(s, definition, "1");
        s.Line("    foreach ($item in $TopLevelItems) {");
        s.Line("        if (-not (Test-Path -LiteralPath (Join-Path -Path $destination -ChildPath $item))) { exit 1 }");
        s.Line("    }");
        s.Line();

        if (definition.DetectionMode == DetectionMode.FileHash)
        {
            s.Line("    foreach ($entry in $Files.GetEnumerator()) {");
            s.Line("        $target = Join-Path -Path $destination -ChildPath $entry.Key");
            s.Line("        if (-not (Test-Path -LiteralPath $target -PathType Leaf)) { exit 1 }");
            s.Line("        if ((Get-Sha256 -Path $target) -ne $entry.Value) { exit 1 }");
            s.Line("    }");
        }
        else
        {
            s.Line("    foreach ($file in $Files) {");
            s.Line("        if (-not (Test-Path -LiteralPath (Join-Path -Path $destination -ChildPath $file) -PathType Leaf)) { exit 1 }");
            s.Line("    }");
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

    /// <summary>Destination-relative folders that the package itself creates (used to tidy up on uninstall).</summary>
    internal static IReadOnlyList<string> CreatedDestinationFolders(PackageDestination destination)
    {
        string remainder;
        if (destination.Kind == DestinationKind.UserFolder)
        {
            remainder = PackageValidator.NormaliseSubPath(destination.SubPath);
        }
        else
        {
            var path = PackageValidator.NormaliseFixedPath(destination.FixedPath);
            remainder = path.StartsWith('%')
                ? path[(path.IndexOf('%', 1) + 1)..]
                : path[2..];
        }

        // One entry per segment the package may have created; the uninstall script walks up that many levels.
        return remainder.Split('\\', StringSplitOptions.RemoveEmptyEntries);
    }

    internal static void WritePreamble(ScriptWriter s, string kind, string description, string generatorVersion)
    {
        s.Line("#Requires -Version 5.1");
        s.Line("<#");
        s.Line($"    {kind} script generated by PackagePilot {SanitiseComment(generatorVersion)}.");
        s.Line($"    {description}");
        s.Line("    Review generated scripts before deploying them to production devices.");
        s.Line("#>");
        s.Line("[CmdletBinding()]");
        s.Line("param()");
        s.Line();
        s.Line("Set-StrictMode -Version 3.0");
        s.Line("$ErrorActionPreference = 'Stop'");
        s.Line();
        s.Line("# Relaunch in 64-bit PowerShell when started by a 32-bit host on 64-bit Windows so that");
        s.Line("# %ProgramFiles% and other system folders resolve to their native locations.");
        s.Line("if ($env:PROCESSOR_ARCHITEW6432 -and -not [Environment]::Is64BitProcess) {");
        s.Line("    $nativePowerShell = Join-Path -Path $env:SystemRoot -ChildPath 'Sysnative\\WindowsPowerShell\\v1.0\\powershell.exe'");
        s.Line("    if (Test-Path -LiteralPath $nativePowerShell) {");
        s.Line("        & $nativePowerShell -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath");
        s.Line("        exit $LASTEXITCODE");
        s.Line("    }");
        s.Line("}");
        s.Line();
    }

    private static void WritePackageVariables(ScriptWriter s, PackageDefinition definition, string action)
    {
        s.Line("$PackageName = " + PowerShellLiteral.Quote(definition.Name));
        s.Line("$PackageVersion = " + PowerShellLiteral.Quote(definition.Version));

        var logName = $"PackagePilot_{definition.Name.Replace(' ', '_')}_{action}.log";
        s.Line("$LogDirectory = Join-Path -Path $env:ProgramData -ChildPath 'Microsoft\\IntuneManagementExtension\\Logs'");
        s.Line("$LogFileName = " + PowerShellLiteral.Quote(logName));
        s.Line();
    }

    /// <summary>Exit code Intune treats as "retry later" (one of its default return codes).</summary>
    public const int RetryExitCode = 1618;

    private static void WriteDestinationFunction(ScriptWriter s, PackageDestination destination)
    {
        if (destination.Kind == DestinationKind.FixedPath)
        {
            var path = PackageValidator.NormaliseFixedPath(destination.FixedPath);
            s.Line("function Get-PackageDestination {");
            s.Line("    $path = [Environment]::ExpandEnvironmentVariables(" + PowerShellLiteral.Quote(path) + ")");
            s.Line("    if ($path.Contains('%')) { throw \"Could not resolve the destination folder '$path'.\" }");
            s.Line("    return $path");
            s.Line("}");
            s.Line();
            return;
        }

        WriteSignedInUserFunctions(s);
        var (valueName, defaultRelative) = UserShellFolder(destination.UserFolder);
        var subPath = PackageValidator.NormaliseSubPath(destination.SubPath);

        s.Line("# Returns the destination inside the signed-in user's profile, or $null when nobody is signed in.");
        s.Line("function Get-PackageDestination {");
        s.Line("    $user = Get-SignedInUser");
        s.Line("    if (-not $user) { return $null }");
        s.Line("    $script:SignedInUser = $user");
        s.Line(valueName is null
            ? "    $base = $user.ProfilePath"
            : "    $base = Get-UserFolderPath -User $user -ValueName " + PowerShellLiteral.Quote(valueName) + " -DefaultRelative " + PowerShellLiteral.Quote(defaultRelative!));
        s.Line(subPath.Length == 0
            ? "    return $base"
            : "    return (Join-Path -Path $base -ChildPath " + PowerShellLiteral.Quote(subPath) + ")");
        s.Line("}");
        s.Line();
    }

    /// <summary>
    /// Emits functions that find the interactive user while the script runs as SYSTEM: the console user (or the owner
    /// of explorer.exe for remote sessions), their profile folder from the ProfileList (never a guessed
    /// C:\Users\name), and their known folders from their own registry hive so OneDrive folder redirection is honoured.
    /// </summary>
    private static void WriteSignedInUserFunctions(ScriptWriter s)
    {
        s.Line("$RetryExitCode = " + RetryExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture) + "  # Intune: retry later");
        s.Line("$script:SignedInUser = $null");
        s.Line();
        s.Line("function Get-SignedInUser {");
        s.Line("    $consoleUser = $null");
        s.Line("    try { $consoleUser = (Get-CimInstance -ClassName Win32_ComputerSystem).UserName } catch { $consoleUser = $null }");
        s.Line();
        s.Line("    $candidates = @()");
        s.Line("    foreach ($process in @(Get-CimInstance -ClassName Win32_Process -Filter \"Name = 'explorer.exe'\" -ErrorAction SilentlyContinue)) {");
        s.Line("        try {");
        s.Line("            $owner = Invoke-CimMethod -InputObject $process -MethodName GetOwner");
        s.Line("            $ownerSid = Invoke-CimMethod -InputObject $process -MethodName GetOwnerSid");
        s.Line("            if ($owner.ReturnValue -eq 0 -and $ownerSid.ReturnValue -eq 0) {");
        s.Line("                $candidates += [pscustomobject]@{ Name = ('{0}\\{1}' -f $owner.Domain, $owner.User); Sid = $ownerSid.Sid }");
        s.Line("            }");
        s.Line("        }");
        s.Line("        catch {");
        s.Line("            continue");
        s.Line("        }");
        s.Line("    }");
        s.Line();
        s.Line("    $user = $null");
        s.Line("    if ($consoleUser) { $user = $candidates | Where-Object { $_.Name -eq $consoleUser } | Select-Object -First 1 }");
        s.Line("    if (-not $user) { $user = $candidates | Select-Object -First 1 }");
        s.Line("    if (-not $user) { return $null }");
        s.Line();
        s.Line("    $profileKey = 'Registry::HKEY_LOCAL_MACHINE\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\ProfileList\\' + $user.Sid");
        s.Line("    $profilePath = (Get-ItemProperty -LiteralPath $profileKey -Name ProfileImagePath).ProfileImagePath");
        s.Line("    if (-not $profilePath -or -not (Test-Path -LiteralPath $profilePath -PathType Container)) {");
        s.Line("        throw \"The profile folder of $($user.Name) was not found.\"");
        s.Line("    }");
        s.Line();
        s.Line("    return [pscustomobject]@{ Name = $user.Name; Sid = $user.Sid; ProfilePath = $profilePath }");
        s.Line("}");
        s.Line();
        s.Line("function Get-UserFolderPath {");
        s.Line("    param(");
        s.Line("        [Parameter(Mandatory = $true)]$User,");
        s.Line("        [Parameter(Mandatory = $true)][string]$ValueName,");
        s.Line("        [Parameter(Mandatory = $true)][string]$DefaultRelative");
        s.Line("    )");
        s.Line("    $path = $null");
        s.Line("    try {");
        s.Line("        $key = [Microsoft.Win32.Registry]::Users.OpenSubKey($User.Sid + '\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\User Shell Folders')");
        s.Line("        if ($key) {");
        s.Line("            try { $path = [string]$key.GetValue($ValueName, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) }");
        s.Line("            finally { $key.Dispose() }");
        s.Line("        }");
        s.Line("    }");
        s.Line("    catch {");
        s.Line("        $path = $null");
        s.Line("    }");
        s.Line();
        s.Line("    if ($path) {");
        s.Line("        # Expand %USERPROFILE% to the user's profile, not SYSTEM's.");
        s.Line("        $path = [regex]::Replace($path, '%USERPROFILE%', { param($match) $User.ProfilePath }, 'IgnoreCase')");
        s.Line("    }");
        s.Line();
        s.Line("    if (-not $path -or $path.Contains('%') -or -not [System.IO.Path]::IsPathRooted($path)) {");
        s.Line("        $path = Join-Path -Path $User.ProfilePath -ChildPath $DefaultRelative");
        s.Line("    }");
        s.Line();
        s.Line("    return $path");
        s.Line("}");
        s.Line();
    }

    /// <summary>Stops the script with Intune's retry code when a user-folder package runs while nobody is signed in.</summary>
    private static void WriteNoUserCheck(ScriptWriter s, PackageDefinition definition, string exitCodeExpression)
    {
        if (definition.Destination.Kind != DestinationKind.UserFolder)
        {
            return;
        }

        s.Line("    if (-not $destination) {");
        if (exitCodeExpression == "$RetryExitCode")
        {
            s.Line("        Write-PackageLog 'No user is signed in, so there is no profile to deploy to. Intune will retry later.'");
        }

        s.Line("        exit " + exitCodeExpression);
        s.Line("    }");
        if (exitCodeExpression == "$RetryExitCode")
        {
            s.Line("    Write-PackageLog \"Signed-in user: $($script:SignedInUser.Name)\"");
        }

        s.Line();
    }

    /// <summary>Registry value under "User Shell Folders" and the default relative path for each folder.</summary>
    internal static (string? ValueName, string? DefaultRelative) UserShellFolder(KnownUserFolder folder) => folder switch
    {
        KnownUserFolder.Desktop => ("Desktop", "Desktop"),
        KnownUserFolder.Documents => ("Personal", "Documents"),
        KnownUserFolder.Downloads => ("{374DE290-123F-4565-9164-39C4925E467B}", "Downloads"),
        KnownUserFolder.Pictures => ("My Pictures", "Pictures"),
        KnownUserFolder.Music => ("My Music", "Music"),
        KnownUserFolder.Videos => ("My Video", "Videos"),
        KnownUserFolder.LocalAppData => ("Local AppData", "AppData\\Local"),
        KnownUserFolder.RoamingAppData => ("AppData", "AppData\\Roaming"),
        KnownUserFolder.UserProfile => (null, null),
        _ => throw new ArgumentOutOfRangeException(nameof(folder)),
    };

    internal static void WriteLogFunction(ScriptWriter s)
    {
        s.Line("function Write-PackageLog {");
        s.Line("    param(");
        s.Line("        [Parameter(Mandatory = $true)][string]$Message,");
        s.Line("        [ValidateSet('Info', 'Error')][string]$Level = 'Info'");
        s.Line("    )");
        s.Line("    $line = '{0} [{1}] {2}' -f (Get-Date).ToString('yyyy-MM-dd HH:mm:ss'), $Level, $Message");
        s.Line("    Write-Host $line");
        s.Line("    foreach ($directory in @($LogDirectory, (Join-Path -Path $env:TEMP -ChildPath 'PackagePilot'))) {");
        s.Line("        try {");
        s.Line("            [void][System.IO.Directory]::CreateDirectory($directory)");
        s.Line("            Add-Content -LiteralPath (Join-Path -Path $directory -ChildPath $LogFileName) -Value $line -Encoding UTF8");
        s.Line("            return");
        s.Line("        }");
        s.Line("        catch {");
        s.Line("            continue");
        s.Line("        }");
        s.Line("    }");
        s.Line("}");
        s.Line();
    }

    internal static void WriteArray(ScriptWriter s, string name, IEnumerable<string> values)
    {
        var list = values.ToList();
        if (list.Count == 0)
        {
            s.Line($"${name} = @()");
            s.Line();
            return;
        }

        s.Line($"${name} = @(");
        foreach (var value in list)
        {
            s.Line("    " + PowerShellLiteral.Quote(value));
        }

        s.Line(")");
        s.Line();
    }

    private static string SanitiseComment(string value) =>
        new(value.Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '+').ToArray());

    internal sealed class ScriptWriter
    {
        private readonly StringBuilder _builder = new();

        public void Line(string text = "") => _builder.Append(text).Append(NewLine);

        public override string ToString() => _builder.ToString();
    }
}
