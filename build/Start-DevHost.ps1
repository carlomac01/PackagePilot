# Copyright (c) 2026 Carlo Cunanan.
# SPDX-License-Identifier: Apache-2.0
<#
.SYNOPSIS
    Builds and starts the framework-dependent "DevHost" flavour of PackagePilot through the signed dotnet host.

.DESCRIPTION
    Some Windows setups block new, unsigned .exe files (for example Smart App Control, or an application control
    rule for low-prevalence executables). There the normal debug build cannot be started. This script builds the DevHost flavour, which uses the Windows
    App Runtime installed on the machine, and starts PackagePilot.dll with 'dotnet exec' so the UI can be inspected.

    The DevHost flavour is for local verification only. Release builds are self-contained and signed.

.PARAMETER WindowsAppSdkVersion
    Windows App SDK version matching a Windows App Runtime installed on this computer (default 2.6.4).

.PARAMETER NoBuild
    Start the existing DevHost build without rebuilding.

.PARAMETER NoStart
    Build only; do not start the app (used before running the UI tests).

.OUTPUTS
    The started System.Diagnostics.Process.
#>
[CmdletBinding()]
param(
    [string]$WindowsAppSdkVersion = '2.6.4',
    [string]$Configuration = 'Debug',
    [switch]$NoBuild,
    [switch]$NoStart,
    [string[]]$AppArguments = @()
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\PackagePilot.App\PackagePilot.App.csproj'

if (-not $NoBuild) {
    & dotnet build $project -c $Configuration -p:DevHostBuild=true "-p:DevHostWindowsAppSdkVersion=$WindowsAppSdkVersion" --nologo -v:minimal
    if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE." }
}

$output = Get-ChildItem (Join-Path $root "artifacts\devhost\PackagePilot.App\bin\$Configuration") -Recurse -Filter 'PackagePilot.dll' |
    Select-Object -First 1 -ExpandProperty DirectoryName
if (-not $output) { throw 'DevHost build output not found.' }

# Under dotnet.exe, MRT Core resolves resources relative to this base directory and loads resources.pri.
Copy-Item -LiteralPath (Join-Path $output 'PackagePilot.pri') -Destination (Join-Path $output 'resources.pri') -Force
if ($NoStart) { return }

$startInfo = [System.Diagnostics.ProcessStartInfo]::new('dotnet')
# ProcessStartInfo.ArgumentList is missing in Windows PowerShell 5.1 (.NET Framework), so quote each argument for
# the command line here. None of these arguments ends in a backslash or contains a quote.
$allArguments = @('exec', (Join-Path $output 'PackagePilot.dll')) + $AppArguments
$startInfo.Arguments = ($allArguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
$startInfo.WorkingDirectory = $output
$startInfo.UseShellExecute = $false
$startInfo.Environment['MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY'] = $output.TrimEnd('\') + '\'
[System.Diagnostics.Process]::Start($startInfo)
