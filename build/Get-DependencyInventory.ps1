# Copyright (c) 2026 Carlo Cunanan.
# SPDX-License-Identifier: Apache-2.0
<#
.SYNOPSIS
    Lists every NuGet package (direct and transitive) used by each project, with the licence declared in the
    package itself. Output is a CSV used to maintain DEPENDENCIES.md.

.DESCRIPTION
    Reads obj\project.assets.json (run a restore first) and each package's .nuspec from the global packages folder.
    Licence metadata from NuGet is a starting point only; important licences are verified against the licence
    file shipped inside the package (see DEPENDENCIES.md).
#>
[CmdletBinding()]
param(
    [string]$OutFile
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$packagesFolder = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }

$rows = foreach ($assets in Get-ChildItem $root -Recurse -Filter 'project.assets.json' | Where-Object { $_.FullName -notmatch '\\artifacts\\' }) {
    $json = Get-Content $assets.FullName -Raw | ConvertFrom-Json
    $project = $json.project.restore.projectName
    $direct = @($json.project.frameworks.PSObject.Properties.Value | ForEach-Object { $_.dependencies.PSObject.Properties.Name })
    foreach ($library in $json.libraries.PSObject.Properties) {
        if ($library.Value.type -ne 'package') { continue }
        $name, $version = $library.Name.Split('/')
        $packageDir = Join-Path $packagesFolder (Join-Path $name.ToLowerInvariant() $version.ToLowerInvariant())
        $nuspec = Get-ChildItem $packageDir -Filter '*.nuspec' -ErrorAction SilentlyContinue | Select-Object -First 1
        $licence = ''; $licenceType = ''; $authors = ''; $projectUrl = ''; $repository = ''
        if ($nuspec) {
            [xml]$xml = Get-Content $nuspec.FullName
            $meta = $xml.package.metadata
            if ($meta.license) { $licence = $meta.license.'#text'; $licenceType = $meta.license.type }
            elseif ($meta.licenseUrl) { $licence = $meta.licenseUrl; $licenceType = 'url' }
            $authors = $meta.authors
            $projectUrl = $meta.projectUrl
            if ($meta.repository) { $repository = $meta.repository.url }
        }
        [pscustomobject]@{
            Project     = $project
            Package     = $name
            Version     = $version
            Direct      = $direct -contains $name
            Licence     = $licence
            LicenceType = $licenceType
            Authors     = $authors
            ProjectUrl  = $projectUrl
            Repository  = $repository
        }
    }
}

$rows = $rows | Sort-Object Project, Package
if ($OutFile) { $rows | Export-Csv -Path $OutFile -NoTypeInformation -Encoding utf8 }
$rows
