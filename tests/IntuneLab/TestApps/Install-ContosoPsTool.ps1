# Copyright (c) 2026 Carlo Cunanan.
# SPDX-License-Identifier: Apache-2.0
<#
.SYNOPSIS
    Test installer for PackagePilot's PowerShell-installer support: installs "Contoso PS Tool" (fictional).

.DESCRIPTION
    Copies its uninstaller to %ProgramFiles%\Contoso PS Tool, writes tool.txt and registers the app in Installed apps
    with a PowerShell UninstallString, so PackagePilot's "uninstall by name" has to split a real command line.
#>
[CmdletBinding()]
param(
    [string]$Version = '1.0'
)

$ErrorActionPreference = 'Stop'
$dir = Join-Path -Path $env:ProgramFiles -ChildPath 'Contoso PS Tool'
New-Item -ItemType Directory -Force -Path $dir | Out-Null
Copy-Item -LiteralPath (Join-Path -Path $PSScriptRoot -ChildPath 'Uninstall-ContosoPsTool.ps1') -Destination $dir -Force
Set-Content -LiteralPath (Join-Path -Path $dir -ChildPath 'tool.txt') -Value "Contoso PS Tool $Version"

$key = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\ContosoPsToolPPTest'
New-Item -Path $key -Force | Out-Null
$uninstaller = Join-Path -Path $dir -ChildPath 'Uninstall-ContosoPsTool.ps1'
$values = @{
    DisplayName     = 'Contoso PS Tool'
    DisplayVersion  = $Version
    Publisher       = 'Contoso Ltd'
    InstallLocation = $dir
    UninstallString = ('"{0}\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "{1}"' -f $env:SystemRoot, $uninstaller)
}
foreach ($name in $values.Keys) { Set-ItemProperty -Path $key -Name $name -Value $values[$name] }
Write-Output "Contoso PS Tool $Version installed to $dir."
exit 0
