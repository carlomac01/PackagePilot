# Copyright (c) 2026 Carlo Cunanan.
# SPDX-License-Identifier: Apache-2.0
<#
.SYNOPSIS
    Installs the DevHost flavour of PackagePilot for the current user, like a normal app.

.DESCRIPTION
    For Windows setups that block new, unsigned .exe files (see docs/DEVELOPMENT.md).
    Publishes the framework-dependent DevHost build and installs it with installer\Install-PackagePilot.ps1 into
    %LOCALAPPDATA%\Programs\PackagePilot-DevHost. That gives it a Start menu shortcut and an entry in
    Settings > Apps > Installed apps (version, publisher, install date, Uninstall). The shortcut starts the app
    through the signed dotnet host. Signed release builds should be installed from the portable ZIP or MSIX.

.EXAMPLE
    ./build/Install-DevHost.ps1
.EXAMPLE
    ./build/Install-DevHost.ps1 -Uninstall
#>
[CmdletBinding()]
param(
    [string]$WindowsAppSdkVersion = '2.6.4',
    [string]$Publisher = 'Carlo Cunanan',
    [switch]$Uninstall
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$installer = Join-Path $root 'installer\Install-PackagePilot.ps1'
$installDir = Join-Path $env:LOCALAPPDATA 'Programs\PackagePilot-DevHost'

# Migrate an install made by an earlier version of this script (different marker file, no registry entry).
$legacyMarker = Join-Path $installDir '.packagepilot-devhost'
if (Test-Path -LiteralPath $legacyMarker) {
    Get-CimInstance Win32_Process -Filter "Name = 'dotnet.exe'" | Where-Object { $_.CommandLine -like "*$installDir\*" } |
        ForEach-Object { throw 'Close PackagePilot first.' }
    Remove-Item -LiteralPath $installDir -Recurse -Force
}

if ($Uninstall) {
    & $installer -Uninstall -InstallRoot $installDir
    return
}

$rid = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'win-arm64' } else { 'win-x64' }
$staging = Join-Path $root 'artifacts\devhost-install'
Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue
& dotnet publish (Join-Path $root 'src\PackagePilot.App\PackagePilot.App.csproj') -c Release -r $rid --self-contained false `
    -p:DevHostBuild=true "-p:DevHostWindowsAppSdkVersion=$WindowsAppSdkVersion" -o (Join-Path $staging 'app') --nologo -v:minimal
if ($LASTEXITCODE -ne 0) { throw "Publish failed with exit code $LASTEXITCODE." }

$zip = Join-Path $staging 'PackagePilot-devhost.zip'
Compress-Archive -Path (Join-Path $staging 'app\*') -DestinationPath $zip
& $installer -ZipPath $zip -InstallRoot $installDir -Publisher $Publisher -LaunchViaDotnet
Remove-Item -LiteralPath $staging -Recurse -Force
