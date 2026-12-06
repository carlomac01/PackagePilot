# Copyright (c) 2026 Carlo Cunanan.
# SPDX-License-Identifier: Apache-2.0
<#
.SYNOPSIS
    Installs, upgrades or removes the portable build of PackagePilot for the current user (no administrator rights).

.DESCRIPTION
    Install: extracts the portable ZIP to %LOCALAPPDATA%\Programs\PackagePilot (replacing any previous version),
    creates a Start menu shortcut, and registers PackagePilot in Settings > Apps > Installed apps (per user, under
    HKCU) with its version, publisher, install date, size and an Uninstall command.
    User data in %LOCALAPPDATA%\PackagePilot is kept across upgrades.

    Uninstall: removes the program folder, shortcut and Installed apps entry. Add -RemoveUserData to also delete
    settings, logs and the downloaded Content Prep Tool. Settings > Apps > Uninstall runs this same script.

.EXAMPLE
    .\Install-PackagePilot.ps1 -ZipPath .\PackagePilot-1.0.0-win-x64-portable.zip

.EXAMPLE
    .\Install-PackagePilot.ps1 -Uninstall -RemoveUserData
#>
[CmdletBinding(DefaultParameterSetName = 'Install', SupportsShouldProcess)]
param(
    [Parameter(Mandatory, ParameterSetName = 'Install')]
    [string]$ZipPath,

    [Parameter(Mandatory, ParameterSetName = 'Uninstall')]
    [switch]$Uninstall,

    [Parameter(ParameterSetName = 'Uninstall')]
    [switch]$RemoveUserData,

    # Report uninstall errors in a dialog (used by the Settings > Apps uninstall command).
    [Parameter(ParameterSetName = 'Uninstall')]
    [switch]$ShowMessages,

    [string]$InstallRoot = (Join-Path $env:LOCALAPPDATA 'Programs\PackagePilot'),
    [string]$ShortcutFolder = [Environment]::GetFolderPath('Programs'),
    [string]$ExpectedSha256,

    # Name shown as the publisher in Settings > Apps > Installed apps.
    [string]$Publisher = 'Carlo Cunanan',

    # Development builds only: start PackagePilot.dll through the signed dotnet host instead of PackagePilot.exe.
    [Parameter(ParameterSetName = 'Install')]
    [switch]$LaunchViaDotnet
)

$ErrorActionPreference = 'Stop'
$InstallRoot = [System.IO.Path]::GetFullPath($InstallRoot)
$shortcut = Join-Path $ShortcutFolder 'PackagePilot.lnk'
$marker = Join-Path $InstallRoot '.packagepilot-install'
$uninstallScript = Join-Path $InstallRoot 'Uninstall-PackagePilot.ps1'
# One Installed apps entry per install folder, so a portable and a development copy never overwrite each other.
$registryKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\' + (Split-Path $InstallRoot -Leaf)

function Assert-NotRunning {
    # Match only the app itself: PackagePilot.exe from this folder, or dotnet.exe hosting this folder's PackagePilot.dll.
    $dll = Join-Path $InstallRoot 'PackagePilot.dll'
    $running = Get-CimInstance Win32_Process -Filter "Name = 'PackagePilot.exe' OR Name = 'dotnet.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.ProcessId -ne $PID -and ($_.ExecutablePath -like "$InstallRoot\*" -or $_.CommandLine -like "*$dll*") }
    if ($running) { throw 'Close PackagePilot before installing or uninstalling.' }
}

function Assert-OwnedFolder {
    # Only touch a folder this script created (or an empty leftover), never an arbitrary path passed by mistake.
    if ((Test-Path -LiteralPath $InstallRoot) -and -not (Test-Path -LiteralPath $marker) -and
        (Get-ChildItem -LiteralPath $InstallRoot -Force | Select-Object -First 1)) {
        throw "$InstallRoot was not created by this installer; not changing it."
    }
}

function Remove-ProgramFolder {
    if (Test-Path -LiteralPath $InstallRoot) {
        Assert-OwnedFolder
        # Delete the contents first. The folder itself can be locked by another program that uses it as its
        # working directory; in that case an empty folder is left behind and reused by the next install.
        Get-ChildItem -LiteralPath $InstallRoot -Force | Remove-Item -Recurse -Force
        try { Remove-Item -LiteralPath $InstallRoot -Force -ErrorAction Stop } catch { Write-Warning "The empty folder $InstallRoot is in use and was left in place." }
    }
}

<#
    Replaces the installed files with the staged ones. The install folder itself is kept (it may be another
    program's working directory), its current contents are moved aside first, and they are restored if anything
    fails, so a failed upgrade never leaves a half-installed app.
#>
function Install-StagedFolder([string]$Staging) {
    New-Item -ItemType Directory -Path $InstallRoot -Force | Out-Null
    $backup = "$InstallRoot.old"
    if (Test-Path -LiteralPath $backup) { Remove-Item -LiteralPath $backup -Recurse -Force }
    New-Item -ItemType Directory -Path $backup | Out-Null
    try {
        Get-ChildItem -LiteralPath $InstallRoot -Force | Move-Item -Destination $backup
        Get-ChildItem -LiteralPath $Staging -Force | Move-Item -Destination $InstallRoot
    }
    catch {
        Get-ChildItem -LiteralPath $InstallRoot -Force | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
        Get-ChildItem -LiteralPath $backup -Force | Move-Item -Destination $InstallRoot -ErrorAction SilentlyContinue
        throw "The update could not be applied and the previous version was restored: $($_.Exception.Message)"
    }
    finally {
        Remove-Item -LiteralPath $backup -Recurse -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $Staging -Recurse -Force -ErrorAction SilentlyContinue
    }
}

if ($Uninstall) {
    if ($ShowMessages) {
        # Started from Settings > Apps, where a console message would vanish: report problems in a dialog.
        trap {
            Add-Type -AssemblyName PresentationFramework
            [void][System.Windows.MessageBox]::Show($_.Exception.Message, 'Uninstall PackagePilot', 'OK', 'Warning')
            exit 1
        }
    }

    if ($PSCmdlet.ShouldProcess($InstallRoot, 'Uninstall PackagePilot')) {
        Assert-NotRunning
        Remove-ProgramFolder
        if (Test-Path -LiteralPath $shortcut) { Remove-Item -LiteralPath $shortcut -Force }
        if (Test-Path -LiteralPath $registryKey) { Remove-Item -LiteralPath $registryKey -Recurse -Force }
        if ($RemoveUserData) {
            $data = Join-Path $env:LOCALAPPDATA 'PackagePilot'
            if (Test-Path -LiteralPath $data) { Remove-Item -LiteralPath $data -Recurse -Force }
        }
        Write-Output 'PackagePilot was removed.'
    }
    return
}

$zip = (Resolve-Path -LiteralPath $ZipPath).Path
if ($ExpectedSha256) {
    $actual = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
    if ($actual -ne $ExpectedSha256.ToUpperInvariant()) { throw "SHA-256 mismatch: expected $ExpectedSha256, got $actual." }
}

if ($PSCmdlet.ShouldProcess($InstallRoot, 'Install PackagePilot')) {
    Assert-NotRunning
    Assert-OwnedFolder
    $staging = "$InstallRoot.new"
    if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
    Expand-Archive -LiteralPath $zip -DestinationPath $staging
    $entryFile = if ($LaunchViaDotnet) { 'PackagePilot.dll' } else { 'PackagePilot.exe' }
    if (-not (Test-Path -LiteralPath (Join-Path $staging $entryFile))) {
        Remove-Item -LiteralPath $staging -Recurse -Force
        throw "The archive does not contain $entryFile."
    }

    Set-Content -LiteralPath (Join-Path $staging '.packagepilot-install') -Value (Get-Date -Format o)
    # Keep a copy of this script inside the install folder so Settings > Apps can run the uninstall.
    Copy-Item -LiteralPath $PSCommandPath -Destination (Join-Path $staging 'Uninstall-PackagePilot.ps1')
    Install-StagedFolder $staging

    # Start menu shortcut.
    $icon = Join-Path $InstallRoot 'Assets\AppIcon.ico'
    New-Item -ItemType Directory -Path $ShortcutFolder -Force | Out-Null
    $shell = New-Object -ComObject WScript.Shell
    $link = $shell.CreateShortcut($shortcut)
    if ($LaunchViaDotnet) {
        $link.TargetPath = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
        $link.Arguments = "exec `"$(Join-Path $InstallRoot 'PackagePilot.dll')`""
        $link.WindowStyle = 7   # Start minimised; the app detaches from the host console immediately.
    }
    else {
        $link.TargetPath = Join-Path $InstallRoot 'PackagePilot.exe'
    }
    $link.WorkingDirectory = $InstallRoot
    $link.IconLocation = "$icon,0"
    $link.Description = 'Prepare Win32 apps for Microsoft Intune'
    $link.Save()

    # Settings > Apps > Installed apps registration (per user; no administrator rights needed).
    $fileVersion = (Get-Item -LiteralPath (Join-Path $InstallRoot 'PackagePilot.dll')).VersionInfo.FileVersion
    $version = ([version]$fileVersion).ToString(3)
    $sizeKb = [int][math]::Ceiling(((Get-ChildItem -LiteralPath $InstallRoot -Recurse -File | Measure-Object Length -Sum).Sum) / 1KB)
    $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $uninstallCommand = "`"$powershell`" -NoProfile -ExecutionPolicy Bypass -File `"$uninstallScript`" -Uninstall -ShowMessages -InstallRoot `"$InstallRoot`" -ShortcutFolder `"$ShortcutFolder`""

    New-Item -Path $registryKey -Force | Out-Null
    $values = [ordered]@{
        DisplayName     = 'PackagePilot'
        DisplayVersion  = $version
        Publisher       = $Publisher
        InstallDate     = (Get-Date -Format 'yyyyMMdd')
        InstallLocation = $InstallRoot
        DisplayIcon     = $icon
        UninstallString = $uninstallCommand
        Comments        = 'Prepare Win32 apps for Microsoft Intune'
    }
    foreach ($name in $values.Keys) {
        New-ItemProperty -Path $registryKey -Name $name -Value $values[$name] -PropertyType String -Force | Out-Null
    }
    foreach ($name in 'NoModify', 'NoRepair') {
        New-ItemProperty -Path $registryKey -Name $name -Value 1 -PropertyType DWord -Force | Out-Null
    }
    New-ItemProperty -Path $registryKey -Name EstimatedSize -Value $sizeKb -PropertyType DWord -Force | Out-Null

    Write-Output "PackagePilot $version was installed to $InstallRoot."
}
