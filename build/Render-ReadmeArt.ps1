# Copyright (c) 2026 Carlo Cunanan.
# SPDX-License-Identifier: Apache-2.0

<#
.SYNOPSIS
    Renders the README artwork (cover, word band and feature pictures) from the HTML in docs/images/src.

.DESCRIPTION
    Uses Microsoft Edge in headless mode to render each page to a PNG in docs/images. Run
    build/Capture-Screenshots.ps1 first: the feature pictures frame its screenshots. Edge downloads the two web fonts
    from Google Fonts while rendering; nothing else is sent.
#>
[CmdletBinding()]
param(
    [string]$Edge = (@(
        "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe",
        "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1),
    [double]$Scale = 1.5
)

$ErrorActionPreference = 'Stop'
if (-not $Edge) { throw 'Microsoft Edge was not found; pass -Edge <path to msedge.exe>.' }

$root = Split-Path -Parent $PSScriptRoot
$images = Join-Path $root 'docs\images'
$source = Join-Path $images 'src'
$edgeProfile = Join-Path $env:TEMP ('packagepilot-art-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))

# name = page, query string, width, height, scale
$pictures = @(
    @{ Name = 'banner';              Page = 'banner.html';  Query = '';                                              W = 1280; H = 640 }
    @{ Name = 'social-preview';      Page = 'banner.html';  Query = '';                                              W = 1280; H = 640; Scale = 1 }
    @{ Name = 'band';                Page = 'band.html';    Query = '';                                              W = 1280; H = 150 }
    @{ Name = 'feature-distribute';  Page = 'feature.html'; Query = '?shot=distribute-light&bg=sand&orb=right';      W = 1280; H = 760 }
    @{ Name = 'feature-install';     Page = 'feature.html'; Query = '?shot=install-light&bg=paper&orb=left';         W = 1280; H = 760 }
    @{ Name = 'feature-review';      Page = 'feature.html'; Query = '?shot=review-light&bg=sand&orb=right';          W = 1280; H = 760 }
    @{ Name = 'feature-tool';        Page = 'feature.html'; Query = '?shot=settings-light&bg=paper&orb=left';        W = 1280; H = 760 }
    @{ Name = 'feature-themes';      Page = 'feature.html'; Query = '?shot=distribute-dark,narrow-dark&bg=navy&orb=right'; W = 1280; H = 760 }
    @{ Name = 'feature-open-source'; Page = 'feature.html'; Query = '?shot=about-light&bg=sand&orb=left';            W = 1280; H = 760 }
)

try {
    foreach ($picture in $pictures) {
        $scale = if ($picture.ContainsKey('Scale')) { $picture.Scale } else { $Scale }
        $out = Join-Path $images "$($picture.Name).png"
        $url = ([Uri](Join-Path $source $picture.Page)).AbsoluteUri + $picture.Query
        $arguments = @(
            '--headless=new', '--disable-gpu', '--hide-scrollbars', '--no-first-run', '--disable-extensions',
            "--user-data-dir=`"$edgeProfile`"", "--force-device-scale-factor=$scale",
            "--window-size=$($picture.W),$($picture.H)", '--virtual-time-budget=8000',
            "--screenshot=`"$out`"", "`"$url`"")
        $process = Start-Process -FilePath $Edge -ArgumentList $arguments -PassThru -Wait -WindowStyle Hidden
        if ($process.ExitCode -ne 0 -or -not (Test-Path $out)) { throw "Edge could not render $($picture.Name)." }
        Write-Host ("  {0,-22} {1,6:N0} KB" -f "$($picture.Name).png", ((Get-Item $out).Length / 1KB))
    }
}
finally {
    Remove-Item -LiteralPath $edgeProfile -Recurse -Force -ErrorAction SilentlyContinue
}
