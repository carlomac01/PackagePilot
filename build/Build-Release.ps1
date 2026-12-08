# Copyright (c) 2026 Carlo Cunanan.
# SPDX-License-Identifier: Apache-2.0
<#
.SYNOPSIS
    Produces a verified PackagePilot release: build, tests, dependency audit, publish, packages, SBOM and checksums.

.DESCRIPTION
    Steps (any failure stops the script):
      1. Restore and build the solution in Release (warnings are errors).
      2. Run the unit and integration tests.
      3. Fail on any known-vulnerable direct or transitive NuGet package.
      4. Generate a CycloneDX SBOM (also shipped inside the app folder).
      5. Publish PackagePilot self-contained (.NET and Windows App SDK) for each runtime.
      6. Per runtime: a portable ZIP; unless -SkipInstallers, an .msi and a setup .exe (installer\Msi, installer\Setup);
         unless -SkipMsix, an MSIX.
      7. Copy installer\Install-PackagePilot.ps1 (for the ZIPs) and write SHA-256 checksums.

    Artifacts are written to artifacts\release. Without -CertificateThumbprint nothing is signed (see installer\README.md).

.PARAMETER UseDotnetHost
    Run tests with 'dotnet exec' instead of 'dotnet test' (for Windows setups that block new, unsigned .exe files).

.PARAMETER CertificateThumbprint
    Optional. Thumbprint of the project owner's production code-signing certificate in Cert:\CurrentUser\My.
    When supplied, PackagePilot binaries are signed before packaging, and each .msi, setup .exe (engine and bundle)
    and MSIX is signed.
    The MSIX manifest Publisher must equal the certificate subject. Never use a development certificate here.

.PARAMETER TimestampUrl
    RFC 3161 timestamp server of the certificate authority. Required with -CertificateThumbprint.
#>
[CmdletBinding()]
param(
    [string[]]$RuntimeIdentifiers = @('win-x64', 'win-arm64'),
    [switch]$SkipTests,
    [switch]$SkipMsix,
    [switch]$SkipInstallers,
    [switch]$UseDotnetHost,
    [string]$CertificateThumbprint,
    [string]$TimestampUrl
)

if ($CertificateThumbprint -and -not $TimestampUrl) { throw '-TimestampUrl is required when signing.' }

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$solution = Join-Path $root 'PackagePilot.slnx'
$appProject = Join-Path $root 'src\PackagePilot.App\PackagePilot.App.csproj'
$release = Join-Path $root 'artifacts\release'
$publishRoot = Join-Path $root 'artifacts\publish'

function Invoke-Step([string]$Name, [scriptblock]$Action) {
    Write-Host "==> $Name" -ForegroundColor Cyan
    & $Action
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) { throw "$Name failed with exit code $LASTEXITCODE." }
}

function Get-SignTool {
    $arch = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'arm64' } else { 'x64' }
    $signtool = Get-ChildItem (Join-Path $env:USERPROFILE '.nuget\packages\microsoft.windows.sdk.buildtools') -Recurse -Filter 'signtool.exe' |
        Where-Object { $_.Directory.Name -eq $arch } | Sort-Object FullName -Descending | Select-Object -First 1
    if (-not $signtool) { throw 'signtool.exe not found (restore Microsoft.Windows.SDK.BuildTools first).' }
    $signtool.FullName
}

function Invoke-Sign([string[]]$Files) {
    if (-not $CertificateThumbprint) { return }
    & (Get-SignTool) sign /sha1 $CertificateThumbprint /fd SHA256 /tr $TimestampUrl /td SHA256 /s My $Files
    if ($LASTEXITCODE -ne 0) { throw "Signing failed with exit code $LASTEXITCODE." }
}

[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = ($props.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { throw 'Version not found in Directory.Build.props.' }

Remove-Item -LiteralPath $release, $publishRoot -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Path $release, $publishRoot -Force | Out-Null

Invoke-Step 'Restore tools' { dotnet tool restore }
# ContinuousIntegrationBuild maps local source paths to /_/ so binaries never embed this machine's folder layout.
$deterministic = '-p:ContinuousIntegrationBuild=true'
Invoke-Step 'Build (Release)' { dotnet build $solution -c Release --nologo $deterministic }

if (-not $SkipTests) {
    Invoke-Step 'Unit and integration tests' {
        if ($UseDotnetHost) {
            $tests = Get-ChildItem (Join-Path $root 'tests\PackagePilot.Tests\bin\Release') -Recurse -Filter 'PackagePilot.Tests.dll' | Select-Object -First 1
            dotnet exec $tests.FullName -xml (Join-Path $release 'test-results.xml')
        }
        else {
            dotnet test --project (Join-Path $root 'tests\PackagePilot.Tests\PackagePilot.Tests.csproj') -c Release --no-build
        }
    }
}

Invoke-Step 'Dependency vulnerability audit' {
    $report = dotnet list $solution package --vulnerable --include-transitive 2>&1
    $report | Set-Content (Join-Path $release 'vulnerability-report.txt')
    if ($report -match 'has the following vulnerable packages') {
        $report | Write-Host
        throw 'Vulnerable packages found.'
    }
}

Invoke-Step 'SBOM (CycloneDX)' {
    dotnet dotnet-CycloneDX $appProject --output $release --filename 'PackagePilot.sbom.cdx.json' --output-format Json `
        --set-name PackagePilot --set-version $version --set-type Application
}
$sbom = Join-Path $release 'PackagePilot.sbom.cdx.json'

foreach ($rid in $RuntimeIdentifiers) {
    $arch = $rid.Split('-')[1]
    $publish = Join-Path $publishRoot $rid

    Invoke-Step "Publish $rid" {
        dotnet publish $appProject -c Release -r $rid --self-contained true -o $publish --nologo $deterministic
    }

    # Remove debug symbols from the shipped folder; they are archived separately.
    $symbols = Join-Path $release "PackagePilot-$version-$rid-symbols.zip"
    Get-ChildItem $publish -Filter 'PackagePilot*.pdb' | Compress-Archive -DestinationPath $symbols -Force
    Get-ChildItem $publish -Filter '*.pdb' | Remove-Item -Force

    # Every package carries its component list beside LICENSE and THIRD-PARTY-NOTICES.md.
    Copy-Item $sbom $publish

    foreach ($required in 'PackagePilot.exe', 'LICENSE', 'NOTICE', 'THIRD-PARTY-NOTICES.md', 'PRIVACY.md') {
        if (-not (Test-Path (Join-Path $publish $required))) { throw "Publish output for $rid is missing $required." }
    }

    if (Test-Path (Join-Path $publish 'IntuneWinAppUtil.exe')) {
        throw 'The Microsoft Content Prep Tool must never be redistributed with PackagePilot.'
    }

    Invoke-Sign (Get-ChildItem $publish -Filter 'PackagePilot*.*' | Where-Object Extension -in '.exe', '.dll' | ForEach-Object FullName)

    Invoke-Step "Portable ZIP $rid" {
        # Antivirus scanners can briefly lock freshly built executables, so retry, then verify the archive.
        $zipPath = Join-Path $release "PackagePilot-$version-$rid-portable.zip"
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        for ($attempt = 1; ; $attempt++) {
            try {
                Remove-Item -LiteralPath $zipPath -Force -ErrorAction SilentlyContinue
                [System.IO.Compression.ZipFile]::CreateFromDirectory($publish, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)
                break
            }
            catch [System.IO.IOException], [System.UnauthorizedAccessException] {
                if ($attempt -ge 5) { throw "Could not read the publish output for $rid. If Windows blocks new executables on this device, build this runtime in CI instead (-RuntimeIdentifiers). $($_.Exception.Message)" }
                Write-Warning "ZIP attempt $attempt failed ($($_.Exception.Message)); retrying."
                Start-Sleep -Seconds (5 * $attempt)
            }
        }

        $expected = (Get-ChildItem $publish -Recurse -File).Count
        $archive = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
        try { $actual = @($archive.Entries | Where-Object { $_.Name }).Count } finally { $archive.Dispose() }
        if ($actual -ne $expected) { throw "ZIP for $rid has $actual files; expected $expected." }
    }

    if (-not $SkipInstallers) {
        Invoke-Step "Installers (.msi and setup .exe) $rid" {
            $installerOut = Join-Path $root "artifacts\installer\$rid"
            Remove-Item -LiteralPath $installerOut -Recurse -Force -ErrorAction SilentlyContinue
            $signing = @()
            if ($CertificateThumbprint) {
                $signing = @("-p:SigningCertificateThumbprint=$CertificateThumbprint", "-p:SigningTimestampUrl=$TimestampUrl", "-p:SignToolPath=$(Get-SignTool)")
            }

            dotnet build (Join-Path $root 'installer\Msi\PackagePilot.Msi.wixproj') -c Release --no-incremental --nologo `
                "-p:InstallerPlatform=$arch" "-p:AppPublishDir=$publish" -o $installerOut @signing
            if ($LASTEXITCODE -ne 0) { throw "MSI build for $rid failed." }
            $msi = Join-Path $installerOut "PackagePilot-$version-$arch.msi"

            dotnet build (Join-Path $root 'installer\Setup\PackagePilot.Setup.wixproj') -c Release --no-incremental --nologo `
                "-p:InstallerPlatform=$arch" "-p:MsiPath=$msi" -o $installerOut @signing
            if ($LASTEXITCODE -ne 0) { throw "Setup build for $rid failed." }

            Copy-Item $msi, (Join-Path $installerOut "PackagePilot-$version-$arch-setup.exe") $release
        }
    }

    if (-not $SkipMsix) {
        Invoke-Step "MSIX $rid" {
            $msixOut = Join-Path $root "artifacts\msix\$rid\"
            dotnet publish $appProject -c Release -r $rid --self-contained true --nologo $deterministic `
                -p:PackagingMode=Msix -p:GenerateAppxPackageOnBuild=true -p:AppxPackageDir=$msixOut `
                -p:AppxPackageSigningEnabled=false -p:AppxSymbolPackageEnabled=false -p:DebugType=none -p:Platform=$arch
            $msix = Get-ChildItem $msixOut -Recurse -Filter '*.msix' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
            if (-not $msix) { throw "No MSIX produced for $rid." }
            $suffix = if ($CertificateThumbprint) { '' } else { '-unsigned' }
            $target = Join-Path $release "PackagePilot-$version-$rid$suffix.msix"
            Copy-Item $msix.FullName $target
            Invoke-Sign @($target)
        }
    }
}

# The portable ZIPs are installed with this script, so it ships beside them (and is covered by SHA256SUMS.txt).
Copy-Item (Join-Path $root 'installer\Install-PackagePilot.ps1') $release

Invoke-Step 'Checksums' {
    Get-ChildItem $release -File | Where-Object Name -ne 'SHA256SUMS.txt' | Sort-Object Name | ForEach-Object {
        '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name
    } | Set-Content (Join-Path $release 'SHA256SUMS.txt') -Encoding ascii
}

Write-Host "Release artifacts:" -ForegroundColor Green
Get-ChildItem $release | Format-Table Name, Length -AutoSize
