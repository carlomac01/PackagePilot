# Copyright (c) 2026 Carlo Cunanan.
# SPDX-License-Identifier: Apache-2.0
<#
.SYNOPSIS
    Uninstaller for the "Contoso PS Tool" test app: removes its Installed apps entry and folder.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Remove-Item -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\ContosoPsToolPPTest' -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath (Join-Path -Path $env:ProgramFiles -ChildPath 'Contoso PS Tool') -Recurse -Force -ErrorAction SilentlyContinue
Write-Output 'Contoso PS Tool removed.'
exit 0
