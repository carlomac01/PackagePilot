# Copyright (c) 2026 Carlo Cunanan.
# SPDX-License-Identifier: Apache-2.0
<#
.SYNOPSIS
    Builds the Intune lab: a set of test packages made with the real PackagePilot app, plus a device kit that checks
    and collects the results on a test device.

.DESCRIPTION
    1. Compiles the fictional Contoso test apps (installer, MSI) with the C# compiler that ships with Windows.
    2. Creates neutral demo content and one PackagePilot project file per scenario.
    3. Opens each project in PackagePilot and selects Build (for install-app projects it also types the test licence
       key and confirms the build dialog), exactly as a person would.
    4. Copies each package's Detect.ps1 into the device kit with the scenario list, and zips the kit.

    Needs an interactive desktop, PackagePilot (the installed DevHost app from ./build/Install-DevHost.ps1, else the
    DevHost build from ./build/Start-DevHost.ps1 -NoStart, or -AppPath) and Microsoft's Win32
    Content Prep Tool. The tool is found in PackagePilot's own data folder once you have downloaded it in Settings,
    or pass -ToolPath. It is copied into a temporary data folder for each build and deleted afterwards.

    Output (git-ignored): artifacts/intune-lab/
      packages/<id>/<name>/   what PackagePilot built: .intunewin, Scripts/, Intune settings.txt
      device-kit/             copy this folder (or the zip) to the test device
      projects/, source/      the project files and test content the packages were built from

.EXAMPLE
    ./tests/IntuneLab/New-IntuneLab.ps1
#>
[CmdletBinding()]
param(
    [string]$OutputRoot = (Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'artifacts\intune-lab'),
    [string]$ToolPath = (@($env:PACKAGEPILOT_TEST_TOOL, (Join-Path $env:LOCALAPPDATA 'PackagePilot\Tools\IntuneWinAppUtil.exe'),
        (Join-Path $env:LOCALAPPDATA 'PackagePilot-DevHost\Tools\IntuneWinAppUtil.exe')) |
        Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1),
    # A made-up key: it shows that keys are passed to the installer but masked in every log.
    [string]$LicenseKey = 'PPTEST-2222-LICENCE',
    # Only one scenario, for example -Only I2.
    [string[]]$Only,
    # Prepare apps, content and projects without building packages.
    [switch]$SkipBuild,
    # PackagePilot.dll to build with: the installed DevHost app (./build/Install-DevHost.ps1) if present,
    # otherwise the DevHost build (./build/Start-DevHost.ps1 -NoStart).
    [string]$AppPath
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$source = Join-Path $OutputRoot 'source'
$apps = Join-Path $source 'apps'
$projects = Join-Path $OutputRoot 'projects'
$packages = Join-Path $OutputRoot 'packages'
$kit = Join-Path $OutputRoot 'device-kit'
$msiProductCode = '{5F3A9C21-8B4D-4E7F-A2C6-1D9E0B7F4A35}'

if (-not $SkipBuild -and -not $ToolPath) {
    throw "Microsoft's Win32 Content Prep Tool was not found. Open PackagePilot, go to Settings, accept Microsoft's licence and select 'Download from Microsoft' (or pass -ToolPath)."
}
New-Item -ItemType Directory -Force -Path $apps, $projects, $packages, $kit | Out-Null

#region Test apps and content

function Invoke-Csc([string]$out, [string[]]$extra, [string]$file) {
    & $csc /nologo /optimize "/out:$out" @extra $file
    if ($LASTEXITCODE -ne 0) { throw "Compiling $file failed." }
}

Write-Host '==> Compiling the Contoso test apps'
$appSource = Join-Path $PSScriptRoot 'TestApps'
$refs = '/r:System.ServiceProcess.dll', '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll'
Invoke-Csc (Join-Path $apps 'ContosoSetup-1.0.exe') (@('/target:winexe', '/platform:anycpu') + $refs) (Join-Path $appSource 'ContosoSetup.cs')
Invoke-Csc (Join-Path $apps 'ContosoSetup-2.0.exe') (@('/target:winexe', '/platform:anycpu', '/define:V2') + $refs) (Join-Path $appSource 'ContosoSetup.cs')
$makeMsi = Join-Path ([IO.Path]::GetTempPath()) ('MakeTestMsi-' + [Guid]::NewGuid().ToString('N') + '.exe')
Invoke-Csc $makeMsi @('/target:exe') (Join-Path $appSource 'MakeTestMsi.cs')
$msi = Join-Path $apps 'ContosoMsiTest-1.0.0.msi'
Remove-Item -LiteralPath $msi -ErrorAction SilentlyContinue
& $makeMsi $msi '1.0.0' $msiProductCode '{C2E8B4F1-6A3D-4B9C-8E15-7F0A2D6C3B98}' | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Creating the test MSI failed.' }
Remove-Item -LiteralPath $makeMsi -ErrorAction SilentlyContinue

# Installer folders: each holds one installer and the files that go next to it.
$psTool = New-Item -ItemType Directory -Force -Path (Join-Path $apps 'PsTool')
Copy-Item (Join-Path $appSource 'Install-ContosoPsTool.ps1'), (Join-Path $appSource 'Uninstall-ContosoPsTool.ps1') $psTool.FullName -Force
$batch = New-Item -ItemType Directory -Force -Path (Join-Path $apps 'BatchTool')
Copy-Item (Join-Path $appSource 'install-contoso-batch.cmd'), (Join-Path $appSource 'uninstall-contoso-batch.cmd') $batch.FullName -Force
Set-Content -Encoding UTF8 -Path (Join-Path $batch 'batch-tool.txt') -Value 'Contoso Batch Tool 1.0 (PackagePilot test)'
Set-Content -Encoding UTF8 -Path (Join-Path $apps 'viewer.config') -Value '<config product="Contoso Viewer" source="PackagePilot supporting file" />'

Write-Host '==> Creating demo content'
function New-TextFile([string]$path, [string]$text) {
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null
    [IO.File]::WriteAllText($path, $text, (New-Object Text.UTF8Encoding($false)))
}
$content = Join-Path $source 'content'
Remove-Item -LiteralPath $content -Recurse -Force -ErrorAction SilentlyContinue

# D1: awkward names (apostrophe, dash, accent, brackets, percent), nesting and one large file.
$templates = Join-Path $content 'D1\Templates'
New-TextFile (Join-Path $templates 'Letter.dotx') 'Demo template: letter'
New-TextFile (Join-Path $templates ("O'Brien " + [char]0x2013 + ' caf' + [char]0x00E9 + ' notes.txt')) 'File name with an apostrophe, an en dash and an accent.'
New-TextFile (Join-Path $templates 'Report [draft] 50%.txt') 'File name with brackets and a percent sign.'
New-TextFile (Join-Path $templates 'Nested\Deep\Level 3\readme.txt') 'Three folders deep.'
$big = New-Object byte[] (25MB); (New-Object Random 42).NextBytes($big)
[IO.File]::WriteAllBytes((Join-Path $templates 'big-file.bin'), $big)
New-TextFile (Join-Path $content 'D1\PPTest readme.txt') 'Loose file next to the Templates folder.'
New-TextFile (Join-Path $content 'D2\PPTest Desktop note.txt') 'Delivered to the Desktop by PackagePilot (test D2).'
New-TextFile (Join-Path $content 'D3\settings.json') '{ "product": "Contoso", "source": "PackagePilot test D3" }'
New-TextFile (Join-Path $content 'D4v1\config-a.txt') 'config A, version 1'
New-TextFile (Join-Path $content 'D4v1\config-b.txt') 'config B (same in both versions)'
New-TextFile (Join-Path $content 'D4v1\remove-in-v2.txt') 'Only in version 1.'
New-TextFile (Join-Path $content 'D4v2\config-a.txt') 'config A, version 2'
New-TextFile (Join-Path $content 'D4v2\config-b.txt') 'config B (same in both versions)'
New-TextFile (Join-Path $content 'D4v2\new-in-v2.txt') 'Only in version 2.'
New-TextFile (Join-Path $content 'D6\readme.txt') 'Delivered to Program Files by PackagePilot (test D6).'
New-TextFile (Join-Path $content 'D6\bin\tool.cfg') 'setting=1'

#endregion

#region Scenarios

function Step([string]$kind, [hashtable]$values = @{}) {
    $step = [ordered]@{ Kind = $kind; Names = ''; Path = ''; Arguments = ''; Destination = ''; Seconds = 3; ContinueOnError = $false; OnlyIfExists = $true; SuccessExitCodes = ''; CopyContents = $false }
    foreach ($k in $values.Keys) { $step[$k] = $values[$k] }
    $step
}

function FilesProject([string]$name, [string]$version, [string[]]$items, [string]$kind, [string]$userFolder, [string]$subPath, [string]$fixedPath, [string]$detection) {
    [ordered]@{
        SchemaVersion = 1; Name = $name; Version = $version; Publisher = 'PackagePilot test'
        Items = @($items | ForEach-Object { @{ Path = $_ } })
        DestinationKind = $kind; UserFolder = $userFolder; SubPath = $subPath; FixedPath = $fixedPath; DetectionMode = $detection
    }
}

function AppProject([hashtable]$values) {
    $project = [ordered]@{
        SchemaVersion = 1; Name = ''; Version = ''; Publisher = 'Contoso Ltd'; InstallerPath = ''; InstallerArguments = ''
        SupportingItems = @(); BeforeSteps = @(); AfterSteps = @(); SuccessExitCodes = '0, 3010, 1641'
        RestartBehavior = 'FollowInstaller'; WriteInstallerLog = $true; UsesLicenseKey = $false
        Detection = [ordered]@{ Kind = 'InstalledApp'; DisplayName = ''; MinimumVersion = ''; FilePath = ''; ProductCode = '' }
        Uninstall = [ordered]@{ Kind = 'InstalledApp'; DisplayName = ''; Arguments = ''; Path = ''; ProductCode = ''; StopProcesses = '' }
    }
    foreach ($k in $values.Keys) {
        if ($k -in 'Detection', 'Uninstall') { foreach ($j in $values[$k].Keys) { $project[$k][$j] = $values[$k][$j] } }
        else { $project[$k] = $values[$k] }
    }
    $project
}

# Checks are evaluated on the device by Test-PackagePilotDevice.ps1. {Documents}, {Desktop} and {RoamingAppData}
# are the signed-in user's folders (OneDrive redirection included); %VARIABLES% are machine environment variables.
function Check([string]$phase, [string]$kind, [string]$path, [string]$value = '', [string]$why = '') {
    [ordered]@{ Phase = $phase; Kind = $kind; Path = $path; Value = $value; Why = $why }
}

$viewer = '%ProgramFiles%\Contoso Viewer'
$scenarios = @(
    [ordered]@{
        Id = 'D1'; Name = 'PPTest D1 Documents'; Type = 'Files'
        Covers = "Signed-in user's Documents (OneDrive redirection), files with awkward names, nested folders, a 25 MB file, SHA-256 detection, uninstall keeps the user's own files"
        Project = FilesProject 'PPTest D1 Documents' '1.0' @((Join-Path $content 'D1\Templates'), (Join-Path $content 'D1\PPTest readme.txt')) 'UserFolder' 'Documents' 'PPTest' '' 'FileHash'
        Checks = @(
            Check Install Exists ("{Documents}\PPTest\Templates\O'Brien " + [char]0x2013 + ' caf' + [char]0x00E9 + ' notes.txt') '' 'Unicode and apostrophe file name delivered'
            Check Install Exists '{Documents}\PPTest\Templates\Report [draft] 50%.txt' '' 'Brackets and percent sign are not treated as wildcards'
            Check Install Exists '{Documents}\PPTest\Templates\Nested\Deep\Level 3\readme.txt' '' 'Nested folders delivered'
            Check Install FileSize '{Documents}\PPTest\Templates\big-file.bin' '26214400' 'Large file delivered intact'
            Check Install Exists '{Documents}\PPTest\PPTest readme.txt' '' 'Loose file delivered'
            Check Uninstall NotExists '{Documents}\PPTest\Templates\Letter.dotx' '' 'Package files removed'
            Check Uninstall Exists '{Documents}\PPTest\my-own-notes.txt' '' "The user's own file (created by -Prepare) is kept"
            Check Uninstall Exists '{Documents}' '' 'The Documents folder itself is never removed'
        )
    }
    [ordered]@{
        Id = 'D2'; Name = 'PPTest D2 Desktop'; Type = 'Files'
        Covers = "Signed-in user's Desktop with no subfolder, presence-only detection, uninstall from the root of a known folder"
        Project = FilesProject 'PPTest D2 Desktop' '1.0' @((Join-Path $content 'D2\PPTest Desktop note.txt')) 'UserFolder' 'Desktop' '' '' 'FilePresence'
        Checks = @(
            Check Install Exists '{Desktop}\PPTest Desktop note.txt' '' 'File on the Desktop'
            Check Uninstall NotExists '{Desktop}\PPTest Desktop note.txt' '' 'File removed'
            Check Uninstall Exists '{Desktop}' '' 'The Desktop folder itself is never removed'
        )
    }
    [ordered]@{
        Id = 'D3'; Name = 'PPTest D3 AppData'; Type = 'Files'
        Covers = "Signed-in user's roaming AppData with a two-level subfolder"
        Project = FilesProject 'PPTest D3 AppData' '1.0' @((Join-Path $content 'D3\settings.json')) 'UserFolder' 'RoamingAppData' 'Contoso\PPTest' '' 'FileHash'
        Checks = @(
            Check Install FileContains '{RoamingAppData}\Contoso\PPTest\settings.json' 'PackagePilot test D3' 'File in AppData\Roaming'
            Check Uninstall NotExists '{RoamingAppData}\Contoso\PPTest\settings.json' '' 'File removed'
        )
    }
    [ordered]@{
        Id = 'D4v1'; Name = 'PPTest D4 ProgramData'; Type = 'Files'; Version = '1.0'; SupersededBy = 'D4v2'
        Covers = 'Fixed device folder (%ProgramData%), SHA-256 detection, version 1 of an upgrade'
        Project = FilesProject 'PPTest D4 ProgramData' '1.0' @((Join-Path $content 'D4v1\config-a.txt'), (Join-Path $content 'D4v1\config-b.txt'), (Join-Path $content 'D4v1\remove-in-v2.txt')) 'FixedPath' 'Documents' '' '%ProgramData%\Contoso\PPTest' 'FileHash'
        Checks = @(
            Check Install FileContains '%ProgramData%\Contoso\PPTest\config-a.txt' 'version 1' 'Version 1 content'
        )
    }
    [ordered]@{
        Id = 'D4v2'; Name = 'PPTest D4 ProgramData'; Type = 'Files'; Version = '2.0'
        Covers = 'Upgrade: changed file contents make version 1 fail detection, so version 2 installs (with or without supersedence)'
        Project = FilesProject 'PPTest D4 ProgramData' '2.0' @((Join-Path $content 'D4v2\config-a.txt'), (Join-Path $content 'D4v2\config-b.txt'), (Join-Path $content 'D4v2\new-in-v2.txt')) 'FixedPath' 'Documents' '' '%ProgramData%\Contoso\PPTest' 'FileHash'
        Checks = @(
            Check Install FileContains '%ProgramData%\Contoso\PPTest\config-a.txt' 'version 2' 'Changed file replaced'
            Check Install Exists '%ProgramData%\Contoso\PPTest\new-in-v2.txt' '' 'New file added'
            Check Install Info '%ProgramData%\Contoso\PPTest\remove-in-v2.txt' '' 'Gone only if supersedence uninstalled version 1 first'
            Check Uninstall NotExists '%ProgramData%\Contoso\PPTest\config-a.txt' '' 'Package files removed'
            Check Uninstall Exists '%ProgramData%\Contoso\PPTest\keep-me.txt' '' 'A file the package did not install (created by -Prepare) is kept'
        )
    }
    [ordered]@{
        Id = 'D6'; Name = 'PPTest D6 Program Files'; Type = 'Files'
        Covers = 'Fixed device folder (%ProgramFiles%) with a folder inside, presence-only detection'
        Project = FilesProject 'PPTest D6 Program Files' '1.0' @((Join-Path $content 'D6\readme.txt'), (Join-Path $content 'D6\bin')) 'FixedPath' 'Documents' '' '%ProgramFiles%\Contoso PPTest' 'FilePresence'
        Checks = @(
            Check Install Exists '%ProgramFiles%\Contoso PPTest\bin\tool.cfg' '' 'Folder delivered'
            Check Uninstall NotExists '%ProgramFiles%\Contoso PPTest' '' 'Folder removed once empty'
        )
    }
    [ordered]@{
        Id = 'I1'; Name = 'PPTest I1 Contoso Viewer'; Type = 'App'; SupersededBy = 'I2'
        Covers = 'EXE installer with silent switches and installer log, supporting file, copy files, run command and start services steps, detection by installed app name and version, uninstall by name'
        Project = AppProject @{
            Name = 'PPTest I1 Contoso Viewer'; Version = '1.0'; InstallerPath = (Join-Path $apps 'ContosoSetup-1.0.exe'); InstallerArguments = '/S /LOG="{InstallerLog}"'
            SupportingItems = @(@{ Path = (Join-Path $apps 'viewer.config') })
            AfterSteps = @(
                (Step CopyFiles @{ Path = 'viewer.config'; Destination = '%ProgramData%\Contoso\Viewer' }),
                (Step RunCommand @{ Path = 'cmd.exe'; Arguments = '/c echo configured by PackagePilot> "%ProgramData%\Contoso\Viewer\post-install.txt"' }),
                (Step StartServices @{ Names = 'ContosoTestAgent' }))
            Detection = @{ Kind = 'InstalledApp'; DisplayName = 'Contoso Viewer'; MinimumVersion = '1.0' }
            Uninstall = @{ Kind = 'InstalledApp'; DisplayName = 'Contoso Viewer'; StopProcesses = 'ContosoViewer' }
        }
        Checks = @(
            Check Install FileContains "$viewer\version.txt" '1.0' 'Installer ran'
            Check Install Exists '%ProgramData%\Contoso\Viewer\viewer.config' '' 'Copy files step'
            Check Install FileContains '%ProgramData%\Contoso\Viewer\post-install.txt' 'configured by PackagePilot' 'Run command step'
            Check Install ServiceRunning 'ContosoTestAgent' '' 'Start services step'
            Check Install LogContains 'Install' 'finished with exit code 0' 'Installer exit code logged'
            Check Install InstallerLog '' 'Setup finished' "The installer's own log was written"
            Check Uninstall NotExists "$viewer\ContosoViewer.exe" '' 'Uninstalled by name'
            Check Uninstall ServiceAbsent 'ContosoTestAgent' '' 'Service removed by the uninstaller'
        )
    }
    [ordered]@{
        Id = 'I2'; Name = 'PPTest I2 Contoso Viewer'; Type = 'App'; LicenseKey = $LicenseKey
        Covers = 'Upgrade over I1: close running app, stop services, uninstall previous version, wait, delete leftover folder, a failing command that is allowed to fail, licence key (masked in logs), restart code 3010, detection by file version, run uninstaller'
        Project = AppProject @{
            Name = 'PPTest I2 Contoso Viewer'; Version = '2.0'; InstallerPath = (Join-Path $apps 'ContosoSetup-2.0.exe'); InstallerArguments = '/S /LOG="{InstallerLog}" /LICENSE={LicenseKey} /EXITCODE=3010'
            UsesLicenseKey = $true
            BeforeSteps = @(
                (Step StopProcesses @{ Names = 'ContosoViewer' }),
                (Step StopServices @{ Names = 'ContosoTestAgent' }),
                (Step UninstallByName @{ Names = 'Contoso Viewer'; Arguments = '' }),
                (Step Wait @{ Seconds = 8 }),
                (Step RemoveFolders @{ Names = '%ProgramData%\Contoso\Viewer\Cache' }),
                (Step RunCommand @{ Path = 'cmd.exe'; Arguments = '/c exit 5'; ContinueOnError = $true }))
            AfterSteps = @(
                (Step StartServices @{ Names = 'ContosoTestAgent' }))
            Detection = @{ Kind = 'File'; FilePath = "$viewer\ContosoViewer.exe"; MinimumVersion = '2.0' }
            Uninstall = @{ Kind = 'RunUninstaller'; Path = "$viewer\Uninstall.exe"; Arguments = '/S'; StopProcesses = 'ContosoViewer' }
        }
        Checks = @(
            Check Install FileContains "$viewer\version.txt" '2.0' 'Version 2 installed'
            Check Install FileContains "$viewer\licence.dat" $LicenseKey 'Licence key reached the installer'
            Check Install LogNotContains 'Install' $LicenseKey 'Licence key never appears in the PackagePilot log'
            Check Install InstallerLogNotContains '' $LicenseKey "Licence key masked in the installer's own log"
            Check Install NotExists '%ProgramData%\Contoso\Viewer\Cache\stale-v1.tmp' '' 'Leftover folder from version 1 deleted'
            Check Install LogContains 'Install' 'exit code 5' 'The failing command was logged and the install carried on'
            Check Install LogContains 'Install' '3010' 'Restart code 3010 passed to Intune'
            Check Install ServiceRunning 'ContosoTestAgent' '' 'Service started again'
            Check Install ProcessNotRunning 'ContosoViewer' '' 'The running viewer (started by -Prepare) was closed'
            Check Uninstall NotExists "$viewer\ContosoViewer.exe" '' 'Run-uninstaller step removed the app'
            Check Uninstall ServiceAbsent 'ContosoTestAgent' '' 'Service removed'
        )
    }
    [ordered]@{
        Id = 'I3'; Name = 'PPTest I3 Contoso MSI'; Type = 'App'
        Covers = 'MSI installer with verbose MSI log, detection and uninstall by MSI product code'
        Project = AppProject @{
            Name = 'PPTest I3 Contoso MSI'; Version = '1.0.0'; InstallerPath = $msi; InstallerArguments = '/qn /norestart'
            Detection = @{ Kind = 'MsiProductCode'; ProductCode = $msiProductCode }
            Uninstall = @{ Kind = 'MsiProductCode'; ProductCode = $msiProductCode }
        }
        Checks = @(
            Check Install MsiInstalled $msiProductCode '' 'MSI registered with Windows Installer'
            Check Install RegistryValue 'HKLM:\SOFTWARE\Contoso\MsiTest' 'Version=1.0.0' 'MSI wrote its registry value (per-machine)'
            Check Install InstallerLog '' 'Installation success or error status: 0' 'Verbose MSI log written'
            Check Uninstall MsiNotInstalled $msiProductCode '' 'Removed by product code'
        )
    }
    [ordered]@{
        Id = 'I4'; Name = 'PPTest I4 PowerShell installer'; Type = 'App'
        Covers = 'PowerShell (.ps1) installer with a supporting file, uninstall by name with a PowerShell uninstall command line'
        Project = AppProject @{
            Name = 'PPTest I4 PowerShell installer'; Version = '1.0'; InstallerPath = (Join-Path $psTool 'Install-ContosoPsTool.ps1'); InstallerArguments = '-Version 1.0'
            SupportingItems = @(@{ Path = (Join-Path $psTool 'Uninstall-ContosoPsTool.ps1') })
            RestartBehavior = 'None'
            Detection = @{ Kind = 'InstalledApp'; DisplayName = 'Contoso PS Tool'; MinimumVersion = '1.0' }
            Uninstall = @{ Kind = 'InstalledApp'; DisplayName = 'Contoso PS Tool' }
        }
        Checks = @(
            Check Install FileContains '%ProgramFiles%\Contoso PS Tool\tool.txt' 'Contoso PS Tool 1.0' 'PowerShell installer ran'
            Check Uninstall NotExists '%ProgramFiles%\Contoso PS Tool' '' 'Uninstalled by name'
        )
    }
    [ordered]@{
        Id = 'I5'; Name = 'PPTest I5 Batch installer'; Type = 'App'
        Covers = 'Batch (.cmd) installer with supporting files, detection by file, run-uninstaller with a batch file, never restart'
        Project = AppProject @{
            Name = 'PPTest I5 Batch installer'; Version = '1.0'; InstallerPath = (Join-Path $batch 'install-contoso-batch.cmd')
            SupportingItems = @(@{ Path = (Join-Path $batch 'batch-tool.txt') }, @{ Path = (Join-Path $batch 'uninstall-contoso-batch.cmd') })
            RestartBehavior = 'None'
            Detection = @{ Kind = 'File'; FilePath = '%ProgramData%\Contoso\BatchTool\batch-tool.txt' }
            Uninstall = @{ Kind = 'RunUninstaller'; Path = '%ProgramData%\Contoso\BatchTool\uninstall-contoso-batch.cmd' }
        }
        Checks = @(
            Check Install Exists '%ProgramData%\Contoso\BatchTool\batch-tool.txt' '' 'Batch installer ran'
            Check Uninstall NotExists '%ProgramData%\Contoso\BatchTool' '' 'Batch uninstaller removed the folder'
        )
    }
    [ordered]@{
        Id = 'F1'; Name = 'PPTest F1 Expected failure'; Type = 'App'; ExpectFailure = $true
        Covers = 'An installer that fails (exit code 1603): Intune must report a failure and the log must say why'
        Project = AppProject @{
            Name = 'PPTest F1 Expected failure'; Version = '1.0'; InstallerPath = (Join-Path $apps 'ContosoSetup-1.0.exe'); InstallerArguments = '/S /FAIL=1603 /LOG="{InstallerLog}"'
            Detection = @{ Kind = 'InstalledApp'; DisplayName = 'Contoso Viewer (never installed)' }
            Uninstall = @{ Kind = 'InstalledApp'; DisplayName = 'Contoso Viewer (never installed)' }
        }
        Checks = @(
            Check Install LogContains 'Install' 'failed with exit code 1603' 'The failure and its exit code are logged'
        )
    }
)
if ($Only) { $scenarios = @($scenarios | Where-Object { $_.Id -in $Only }) }

Write-Host '==> Writing project files'
foreach ($s in $scenarios) {
    $extension = if ($s.Type -eq 'Files') { '.pkgpilot' } else { '.pkgapp' }
    $s.ProjectFile = Join-Path $projects ($s.Id + ' ' + $s.Name + $extension)
    $s.Project | ConvertTo-Json -Depth 6 | Set-Content -Encoding UTF8 -LiteralPath $s.ProjectFile
}

#endregion

#region Building with the app

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class LabNative
{
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
}
'@
$A = [System.Windows.Automation.AutomationElement]
$CT = [System.Windows.Automation.ControlType]

function Find-ById($window, [string]$id, [int]$timeoutSeconds = 15) {
    $condition = New-Object System.Windows.Automation.PropertyCondition($A::AutomationIdProperty, $id)
    $deadline = (Get-Date).AddSeconds($timeoutSeconds)
    do {
        $element = $window.FindFirst('Descendants', $condition)
        if ($element) { return $element }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $deadline)
    return $null
}

function Find-Button($window, [string]$name, [int]$timeoutSeconds = 10) {
    $condition = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $name)),
        (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, $CT::Button)))
    $deadline = (Get-Date).AddSeconds($timeoutSeconds)
    do {
        $element = $window.FindFirst('Descendants', $condition)
        if ($element) { return $element }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $deadline)
    return $null
}

function Invoke-Element($element) { $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }

function Get-StatusText($window) {
    $status = Find-ById $window 'StatusInfoBar' 1
    if (-not $status) { return '' }
    (($status.FindAll('Descendants', [System.Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name } | Where-Object { $_ }) -join ' | ')
}

function Build-Scenario($s) {
    $dll = if ($AppPath) { Get-Item -LiteralPath $AppPath }
        elseif (Test-Path -LiteralPath $installedApp) { Get-Item -LiteralPath $installedApp }
        else { Get-ChildItem (Join-Path $repo 'artifacts\devhost\PackagePilot.App\bin') -Recurse -Filter 'PackagePilot.dll' -ErrorAction SilentlyContinue | Select-Object -First 1 }
    if (-not $dll) { throw 'Install PackagePilot (./build/Install-DevHost.ps1) or build the DevHost flavour (./build/Start-DevHost.ps1 -NoStart).' }

    $output = Join-Path $packages $s.Id
    Remove-Item -LiteralPath $output -Recurse -Force -ErrorAction SilentlyContinue
    $data = Join-Path ([IO.Path]::GetTempPath()) ('pp-lab-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
    New-Item -ItemType Directory -Force -Path (Join-Path $data 'Tools') | Out-Null
    Copy-Item -LiteralPath $ToolPath -Destination (Join-Path $data 'Tools\IntuneWinAppUtil.exe')
    @{ Theme = 'Light'; OutputFolder = $output } | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $data 'settings.json')

    $info = New-Object System.Diagnostics.ProcessStartInfo('dotnet')
    $info.UseShellExecute = $false
    $info.WorkingDirectory = $dll.DirectoryName
    $info.Arguments = "exec `"$($dll.FullName)`" `"$($s.ProjectFile)`""
    $info.EnvironmentVariables['PACKAGEPILOT_DATA_DIR'] = $data
    $info.EnvironmentVariables['MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY'] = $dll.DirectoryName + '\'
    $process = [System.Diagnostics.Process]::Start($info)
    try {
        $condition = New-Object System.Windows.Automation.AndCondition(
            (New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $process.Id)),
            (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, $CT::Window)))
        $deadline = (Get-Date).AddSeconds(45)
        do { Start-Sleep -Milliseconds 300; $window = $A::RootElement.FindFirst('Children', $condition) } while (-not $window -and (Get-Date) -lt $deadline)
        if (-not $window) { throw 'The PackagePilot window did not appear.' }
        Start-Sleep -Seconds 3

        if ($s.Type -eq 'Files') {
            $build = Find-ById $window 'BuildButton'
            Invoke-Element $build
            $result = 'PackageFileText'
        }
        else {
            if ($s.LicenseKey) {
                # Keys are never saved in project files, so it is typed in, as a person would.
                $box = Find-ById $window 'LicenseKeyBox'
                [LabNative]::SetForegroundWindow([IntPtr]$window.Current.NativeWindowHandle) | Out-Null
                $box.SetFocus(); Start-Sleep -Milliseconds 400
                [System.Windows.Forms.SendKeys]::SendWait($s.LicenseKey)
                Start-Sleep -Milliseconds 600
                if (Find-ById $window 'NeedsLicenseKey' 1) { throw 'The licence key was not accepted by the Install app page.' }
            }
            Invoke-Element (Find-ById $window 'BuildAppButton')
            $confirm = Find-Button $window 'Build' 15
            if (-not $confirm) { throw "No build confirmation appeared. Status: $(Get-StatusText $window)" }
            Invoke-Element $confirm
            $result = 'AppPackageFileText'
        }

        if (-not (Find-ById $window $result 240)) { throw "The build did not finish. Status: $(Get-StatusText $window)" }
        $folder = Join-Path $output $s.Name
        if (-not (Test-Path -LiteralPath (Join-Path $folder ($s.Name + '.intunewin')))) { throw "No .intunewin in $folder." }
        Write-Host ("  {0,-5} built  {1}" -f $s.Id, (Join-Path $folder ($s.Name + '.intunewin')))
    }
    finally {
        if (-not $process.HasExited) {
            try { $window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close() } catch { }
            if (-not $process.WaitForExit(10000)) { $process.Kill() }
        }
        Remove-Item -LiteralPath $data -Recurse -Force -ErrorAction SilentlyContinue
    }
}

$installedApp = Join-Path $env:LOCALAPPDATA 'Programs\PackagePilot-DevHost\PackagePilot.dll'
if (-not $SkipBuild) {
    if (-not $ToolPath) { throw "Microsoft's Win32 Content Prep Tool was not found: download it in PackagePilot's Settings, or pass -ToolPath." }
    Write-Host "==> Building packages with PackagePilot (tool: $ToolPath)"
    foreach ($s in $scenarios) { Build-Scenario $s }
}

#endregion

#region Device kit

Write-Host '==> Writing the device kit'
$detections = New-Item -ItemType Directory -Force -Path (Join-Path $kit 'detection')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Device\Test-PackagePilotDevice.ps1') -Destination $kit -Force
$list = foreach ($s in $scenarios) {
    $detect = Join-Path $packages "$($s.Id)\$($s.Name)\Scripts\Detect.ps1"
    if (Test-Path -LiteralPath $detect) { Copy-Item -LiteralPath $detect -Destination (Join-Path $detections "$($s.Id).ps1") -Force }
    [ordered]@{
        Id = $s.Id; Name = $s.Name; Type = $s.Type; Version = if ($s.Version) { $s.Version } else { $s.Project.Version }
        Covers = $s.Covers; ExpectFailure = [bool]$s.ExpectFailure; SupersededBy = [string]$s.SupersededBy; Checks = $s.Checks
        LogToken = ('PackagePilot_' + ($s.Name -replace '[^A-Za-z0-9]+', '_'))
    }
}
[ordered]@{ Generated = (Get-Date).ToString('s'); Scenarios = @($list) } | ConvertTo-Json -Depth 6 |
    Set-Content -Encoding UTF8 -LiteralPath (Join-Path $kit 'scenarios.json')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.md') -Destination (Join-Path $OutputRoot 'TEST-PLAN.md') -Force
$zip = Join-Path $OutputRoot 'PackagePilot-device-kit.zip'
Remove-Item -LiteralPath $zip -ErrorAction SilentlyContinue
Compress-Archive -Path (Join-Path $kit '*') -DestinationPath $zip
Write-Host "Done. Packages: $packages"
Write-Host "Device kit:     $zip"

#endregion
