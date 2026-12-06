# Copyright (c) 2026 Carlo Cunanan.
# SPDX-License-Identifier: Apache-2.0
<#
.SYNOPSIS
    Checks, on a test device, whether the PackagePilot lab packages deployed through Intune installed (or uninstalled)
    correctly, and collects the logs into one zip to share.

.DESCRIPTION
    Run it in an elevated Windows PowerShell on the test device, from the device-kit folder, while the test user is
    signed in. For every scenario in scenarios.json it:
      - runs the package's own Detect.ps1 (the script Intune runs) and records the result;
      - runs the scenario's checks (files, services, MSI state, registry, and what the PackagePilot log says);
      - looks for evidence that Intune deployed it (PackagePilot logs, Intune Management Extension logs);
      - gives a verdict: PASS, FAIL, BLOCKED (Windows security would not start the installer), NOT TESTED (no sign
        Intune deployed it) or SUPERSEDED (replaced by its upgrade).
    It then copies the PackagePilot, Contoso and Intune Management Extension logs, the Win32 app results Intune keeps
    in the registry and some device facts into a folder, writes report.md, and zips it all.

    Personal details are redacted in everything it collects: e-mail addresses (UPNs), the device name, the user name
    and the organisation name in OneDrive folder names. Object IDs (GUIDs) are kept, because they identify the apps.
    Use -NoRedact only for your own troubleshooting.

    Nothing on the device is changed, except with -Prepare, which sets up the "before" state for two tests:
      - starts Contoso Viewer (if I1 is installed), so I2 has to close it;
      - creates files the packages did not install (Documents\PPTest\my-own-notes.txt and
        %ProgramData%\Contoso\PPTest\keep-me.txt), so the uninstall tests can show they are kept.

.PARAMETER Phase
    Install (default): the packages should be installed. Uninstall: they were assigned as uninstall.

.EXAMPLE
    .\Test-PackagePilotDevice.ps1
    .\Test-PackagePilotDevice.ps1 -Prepare
    .\Test-PackagePilotDevice.ps1 -Phase Uninstall
#>
[CmdletBinding()]
param(
    [ValidateSet('Install', 'Uninstall')]
    [string]$Phase = 'Install',
    [switch]$Prepare,
    [string[]]$Only,
    [string]$OutputFolder = (Join-Path ([Environment]::GetFolderPath('CommonDocuments')) 'PackagePilot-Lab'),
    [switch]$NoRedact
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3.0

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host 'Run this script in an elevated Windows PowerShell (Run as administrator).' -ForegroundColor Red
    exit 1
}
if ([Environment]::Is64BitOperatingSystem -and -not [Environment]::Is64BitProcess) {
    Write-Host 'Run this script in 64-bit Windows PowerShell, not the (x86) one.' -ForegroundColor Red
    exit 1
}

$kit = $PSScriptRoot
if (-not $kit -or -not (Test-Path -LiteralPath (Join-Path $kit 'scenarios.json'))) {
    Write-Host 'Run this script from its file in the device-kit folder (cd to the folder, then .\Test-PackagePilotDevice.ps1), not by pasting it into the console.' -ForegroundColor Red
    exit 1
}
$scenarios = @((Get-Content -Raw -LiteralPath (Join-Path $kit 'scenarios.json') | ConvertFrom-Json).Scenarios)
if ($Only) { $scenarios = @($scenarios | Where-Object { $Only -contains $_.Id }) }
$imeLogs = Join-Path $env:ProgramData 'Microsoft\IntuneManagementExtension\Logs'

#region Signed-in user

function Get-ConsoleUser {
    $explorer = Get-CimInstance -ClassName Win32_Process -Filter "Name = 'explorer.exe'" -ErrorAction SilentlyContinue |
        Sort-Object -Property CreationDate | Select-Object -First 1
    if (-not $explorer) { return $null }
    $owner = Invoke-CimMethod -InputObject $explorer -MethodName GetOwner
    if (-not $owner -or -not $owner.User) { return $null }
    $account = New-Object Security.Principal.NTAccount($owner.Domain, $owner.User)
    $sid = $account.Translate([Security.Principal.SecurityIdentifier]).Value
    $profilePath = (Get-ItemProperty -LiteralPath "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$sid").ProfileImagePath
    $shell = "Registry::HKEY_USERS\$sid\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders"
    function Expand-UserPath([string]$value, [string]$fallback) {
        if (-not $value) { return (Join-Path $profilePath $fallback) }
        return [Environment]::ExpandEnvironmentVariables($value.Replace('%USERPROFILE%', $profilePath).Replace('%userprofile%', $profilePath))
    }
    $folders = Get-ItemProperty -LiteralPath $shell -ErrorAction SilentlyContinue
    function Get-Folder([string]$name) { if ($folders -and $folders.PSObject.Properties[$name]) { return [string]$folders.$name } }
    [pscustomobject]@{
        Name           = $owner.User
        Domain         = $owner.Domain
        Sid            = $sid
        Profile        = $profilePath
        Documents      = Expand-UserPath (Get-Folder 'Personal') 'Documents'
        Desktop        = Expand-UserPath (Get-Folder 'Desktop') 'Desktop'
        RoamingAppData = Expand-UserPath (Get-Folder 'AppData') 'AppData\Roaming'
    }
}

$user = Get-ConsoleUser

function Resolve-LabPath([string]$path) {
    foreach ($token in 'Documents', 'Desktop', 'RoamingAppData') {
        if ($path.Contains("{$token}")) {
            if (-not $user) { throw 'Nobody is signed in, so user folders cannot be checked.' }
            $path = $path.Replace("{$token}", $user.$token)
        }
    }
    [Environment]::ExpandEnvironmentVariables($path)
}

#endregion

#region Redaction

$redactions = New-Object System.Collections.Generic.List[object]
if (-not $NoRedact) {
    $redactions.Add(@('[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}', '<email>'))
    $redactions.Add(@('OneDrive - [^\\/"\r\n]+', 'OneDrive - <org>'))
    $redactions.Add(@([regex]::Escape($env:COMPUTERNAME), '<device>'))
    if ($user) {
        $redactions.Add(@([regex]::Escape((Split-Path -Leaf $user.Profile)), '<user>'))
        # In PowerShell the comma binds tighter than +, so the concatenation must be in its own parentheses.
        $redactions.Add(@(('(?<![A-Za-z0-9])' + [regex]::Escape($user.Name) + '(?![A-Za-z0-9])'), '<user>'))
        if ($user.Domain -and $user.Domain -ne $env:COMPUTERNAME -and $user.Domain -notmatch '^(AzureAD|NT AUTHORITY)$') {
            $redactions.Add(@(('(?<![A-Za-z0-9])' + [regex]::Escape($user.Domain) + '(?![A-Za-z0-9])'), '<domain>'))
        }
    }
}

function Protect-Text([string]$text) {
    if ($null -eq $text) { return $text }
    foreach ($r in $redactions) { $text = [regex]::Replace($text, $r[0], $r[1], 'IgnoreCase') }
    $text
}

#endregion

#region Prepare

if ($Prepare) {
    Write-Host 'Preparing the "before" state:' -ForegroundColor Cyan
    $viewer = Join-Path $env:ProgramFiles 'Contoso Viewer\ContosoViewer.exe'
    if (Test-Path -LiteralPath $viewer) {
        Start-Process -FilePath $viewer
        Write-Host '  Started Contoso Viewer. Leave it open, then sync I2 in Company Portal (or wait for Intune).'
    }
    else { Write-Host '  Contoso Viewer is not installed (deploy I1 first), so it was not started.' }

    if ($user) {
        $own = Join-Path $user.Documents 'PPTest\my-own-notes.txt'
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $own) | Out-Null
        Set-Content -LiteralPath $own -Value 'Created by Test-PackagePilotDevice.ps1 -Prepare. Uninstalling D1 must keep this file.'
        Write-Host '  Created Documents\PPTest\my-own-notes.txt'
    }
    else { Write-Host '  Nobody is signed in, so Documents\PPTest\my-own-notes.txt was not created.' }

    $keep = Join-Path $env:ProgramData 'Contoso\PPTest\keep-me.txt'
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $keep) | Out-Null
    Set-Content -LiteralPath $keep -Value 'Created by Test-PackagePilotDevice.ps1 -Prepare. Uninstalling D4 must keep this file.'
    Write-Host '  Created %ProgramData%\Contoso\PPTest\keep-me.txt'
    # A record that -Prepare ran, so the uninstall checks can tell "deleted" from "never created".
    New-Item -ItemType Directory -Force -Path $OutputFolder | Out-Null
    Set-Content -LiteralPath (Join-Path $OutputFolder 'prepared.txt') -Value (Get-Date).ToString('s')
    exit 0
}

#endregion

#region Checks

$preparedFile = Join-Path $OutputFolder 'prepared.txt'
$preparedAt = if (Test-Path -LiteralPath $preparedFile) { (Get-Content -LiteralPath $preparedFile -TotalCount 1) } else { $null }

# The Intune Management Extension (and a package that is running) keeps its logs open for writing.
# [IO.File]::ReadAllText refuses to share a file with a writer, so open the file allowing other writers.
function Read-SharedText([string]$path) {
    $share = [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete
    $stream = New-Object IO.FileStream($path, [IO.FileMode]::Open, [IO.FileAccess]::Read, $share)
    try {
        $reader = New-Object IO.StreamReader($stream, [Text.Encoding]::UTF8, $true)
        try { return $reader.ReadToEnd() } finally { $reader.Dispose() }
    }
    finally { $stream.Dispose() }
}

$imeText = ''
foreach ($pattern in 'IntuneManagementExtension*.log', 'AppWorkload*.log') {
    foreach ($file in (Get-ChildItem -Path $imeLogs -Filter $pattern -ErrorAction SilentlyContinue)) {
        try { $imeText += Read-SharedText $file.FullName }
        catch { Write-Warning "Could not read $($file.Name): $($_.Exception.Message)" }
    }
}

function Get-PackageLog($scenario, [string]$action) {
    $path = Join-Path $imeLogs ('{0}_{1}.log' -f $scenario.LogToken, $action)
    if (Test-Path -LiteralPath $path) { return Read-SharedText $path }
    return $null
}

function Test-MsiInstalled([string]$code) {
    $installer = New-Object -ComObject WindowsInstaller.Installer
    return ($installer.ProductState($code) -eq 5)
}

function Invoke-Check($scenario, $check) {
    $result = [ordered]@{ Check = $check.Why; Kind = $check.Kind; Outcome = 'FAIL'; Detail = '' }
    try {
        switch ($check.Kind) {
            'Exists' { $p = Resolve-LabPath $check.Path; $ok = Test-Path -LiteralPath $p; $result.Detail = $(if ($ok) { 'present' } else { "missing: $p" }) }
            'NotExists' { $p = Resolve-LabPath $check.Path; $ok = -not (Test-Path -LiteralPath $p); $result.Detail = $(if ($ok) { 'absent' } else { "still present: $p" }) }
            'Info' { $p = Resolve-LabPath $check.Path; $ok = $true; $result.Outcome = 'INFO'; $result.Detail = $(if (Test-Path -LiteralPath $p) { "present: $p" } else { "absent: $p" }) }
            'FileContains' {
                $p = Resolve-LabPath $check.Path
                $ok = (Test-Path -LiteralPath $p) -and ((Read-SharedText $p).Contains($check.Value))
                $result.Detail = $(if ($ok) { "contains '$($check.Value)'" } elseif (Test-Path -LiteralPath $p) { "does not contain '$($check.Value)'" } else { "missing: $p" })
            }
            'FileSize' {
                $p = Resolve-LabPath $check.Path
                $size = if (Test-Path -LiteralPath $p) { (Get-Item -LiteralPath $p).Length } else { -1 }
                $ok = ($size -eq [long]$check.Value); $result.Detail = "size $size (expected $($check.Value))"
            }
            'ServiceRunning' {
                $svc = Get-Service -Name $check.Path -ErrorAction SilentlyContinue
                $ok = $svc -and $svc.Status -eq 'Running'; $result.Detail = $(if ($svc) { "service is $($svc.Status)" } else { 'service not found' })
            }
            'ServiceAbsent' { $svc = Get-Service -Name $check.Path -ErrorAction SilentlyContinue; $ok = -not $svc; $result.Detail = $(if ($svc) { "service still exists ($($svc.Status))" } else { 'service removed' }) }
            'ProcessNotRunning' { $proc = @(Get-Process -Name $check.Path -ErrorAction SilentlyContinue); $ok = $proc.Count -eq 0; $result.Detail = "$($proc.Count) running" }
            'MsiInstalled' { $ok = Test-MsiInstalled $check.Path; $result.Detail = $(if ($ok) { 'installed' } else { 'not installed' }) }
            'MsiNotInstalled' { $ok = -not (Test-MsiInstalled $check.Path); $result.Detail = $(if ($ok) { 'not installed' } else { 'still installed' }) }
            'RegistryValue' {
                $name, $expected = $check.Value.Split('=', 2)
                $item = Get-ItemProperty -LiteralPath $check.Path -Name $name -ErrorAction SilentlyContinue
                $actual = if ($item -and $item.PSObject.Properties[$name]) { $item.$name } else { '<missing>' }
                $ok = ([string]$actual -eq $expected); $result.Detail = "$name = '$actual'"
            }
            { $_ -in 'LogContains', 'LogNotContains' } {
                $log = Get-PackageLog $scenario $check.Path
                if ($null -eq $log) { $ok = $false; $result.Detail = "no $($check.Path) log" }
                else {
                    $has = $log.Contains($check.Value)
                    $ok = $(if ($check.Kind -eq 'LogContains') { $has } else { -not $has })
                    $shown = if ($check.Value -match 'LICENCE') { '<the test licence key>' } else { "'$($check.Value)'" }
                    $result.Detail = $(if ($has) { "log contains $shown" } else { "log does not contain $shown" })
                }
            }
            { $_ -in 'InstallerLog', 'InstallerLogNotContains' } {
                $log = Get-PackageLog $scenario 'Installer'
                if ($null -eq $log) { $ok = $false; $result.Detail = 'no installer log' }
                else {
                    $has = $log.Contains($check.Value)
                    $ok = $(if ($check.Kind -eq 'InstallerLog') { $has } else { -not $has })
                    $result.Detail = $(if ($has) { 'found in the installer log' } else { 'not in the installer log' })
                }
            }
            default { throw "Unknown check '$($check.Kind)'." }
        }
        if ($result.Outcome -ne 'INFO') { $result.Outcome = $(if ($ok) { 'PASS' } else { 'FAIL' }) }
    }
    catch { $result.Detail = "error: $($_.Exception.Message)" }
    # Files that -Prepare creates can only be checked if -Prepare ran.
    if ($result.Outcome -eq 'FAIL' -and $check.Why -like '*-Prepare*' -and -not $preparedAt) {
        $result.Outcome = 'N/A'; $result.Detail = 'not checked: there is no record that -Prepare was run on this device'
    }
    $result.Detail = Protect-Text $result.Detail
    [pscustomobject]$result
}

function Invoke-Detection($scenario) {
    $script = Join-Path $kit "detection\$($scenario.Id).ps1"
    if (-not (Test-Path -LiteralPath $script)) { return [pscustomobject]@{ Installed = $false; ExitCode = $null; Output = 'no detection script in the kit' } }
    $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $out = & $powershell -NoProfile -ExecutionPolicy Bypass -File $script 2>&1 | Out-String
    $code = $LASTEXITCODE
    [pscustomobject]@{ Installed = ($code -eq 0 -and $out.Trim().Length -gt 0); ExitCode = $code; Output = (Protect-Text $out.Trim()) }
}

$results = @()
$detections = @{}
foreach ($s in $scenarios) { $detections[$s.Id] = Invoke-Detection $s }

foreach ($s in $scenarios) {
    $detection = $detections[$s.Id]
    $installLog = Get-PackageLog $s 'Install'
    $uninstallLog = Get-PackageLog $s 'Uninstall'
    $intuneSawIt = $imeText.IndexOf($s.Name, [StringComparison]::OrdinalIgnoreCase) -ge 0
    # Two versions of one package (D4v1 and D4v2) share a name, a log file and the name in the Intune logs, so only a
    # log line naming this version counts as evidence for it.
    if (@($scenarios | Where-Object { $_.Name -eq $s.Name }).Count -gt 1) {
        $intuneSawIt = $false
        if ($installLog -and -not $installLog.Contains("Installing $($s.Name) $($s.Version)")) { $installLog = $null }
        if ($uninstallLog -and -not $uninstallLog.Contains("Uninstalling $($s.Name) $($s.Version)")) { $uninstallLog = $null }
    }
    $checks = @($s.Checks | Where-Object { $_.Phase -eq $Phase } | ForEach-Object { Invoke-Check $s $_ })
    $failed = @($checks | Where-Object { $_.Outcome -eq 'FAIL' })
    $notes = New-Object System.Collections.Generic.List[string]

    if ($Phase -eq 'Install') {
        $evidence = $detection.Installed -or $installLog -or $intuneSawIt
        if ($s.SupersededBy -and $detections.ContainsKey($s.SupersededBy) -and $detections[$s.SupersededBy].Installed) {
            $verdict = 'SUPERSEDED'; $notes.Add("Replaced by $($s.SupersededBy), as expected after the upgrade.")
            # Its own install checks describe the version that was replaced, so they no longer apply.
            foreach ($c in $checks) { if ($c.Outcome -eq 'FAIL') { $c.Outcome = 'N/A' } }
        }
        elseif (-not $evidence) { $verdict = 'NOT TESTED'; $notes.Add('No sign that Intune deployed this package to the device.') }
        elseif (-not $detection.Installed -and $installLog -and $installLog -match 'Access is denied') {
            # PackagePilot ran and reported the failure; Windows would not start the (unsigned) test installer.
            $verdict = 'BLOCKED'
            $notes.Add('Windows refused to start the installer ("Access is denied"). PackagePilot logged it and returned a failure to Intune. See AsrPrevalenceRule, SmartAppControl and security-events.json.')
        }
        elseif ($s.ExpectFailure) {
            $verdict = $(if (-not $detection.Installed -and $failed.Count -eq 0 -and $installLog) { 'PASS' } else { 'FAIL' })
            $notes.Add('This package is meant to fail: Intune should show "Failed" for it.')
        }
        else {
            $verdict = $(if ($detection.Installed -and $failed.Count -eq 0) { 'PASS' } else { 'FAIL' })
            if (-not $detection.Installed) { $notes.Add('Detect.ps1 says it is not installed.') }
            if (-not $installLog) { $notes.Add('No PackagePilot install log: Intune may not have run the package yet.') }
        }
    }
    else {
        # Uninstall.ps1 always writes a log, and Intune runs it only for an app that is detected. So no uninstall log
        # means nothing was uninstalled (a package that never installed, such as a blocked one, is not a PASS).
        if (-not $uninstallLog -and $detection.Installed) { $verdict = 'NOT TESTED'; $notes.Add('Still installed and no uninstall log: not assigned as uninstall yet?') }
        elseif (-not $uninstallLog) { $verdict = 'NOT TESTED'; $notes.Add('No PackagePilot uninstall log: Intune has not uninstalled this package (it may never have been installed).') }
        else {
            $verdict = $(if (-not $detection.Installed -and $failed.Count -eq 0) { 'PASS' } else { 'FAIL' })
            if ($detection.Installed) { $notes.Add('Detect.ps1 still says it is installed.') }
        }
    }

    $results += [pscustomobject]@{
        Id = $s.Id; Name = $s.Name; Verdict = $verdict; Covers = $s.Covers
        Detected = $detection.Installed; DetectExitCode = $detection.ExitCode; DetectOutput = $detection.Output
        InstallLog = [bool]$installLog; UninstallLog = [bool]$uninstallLog; IntuneLogsMentionIt = $intuneSawIt
        Notes = @($notes); Checks = $checks
    }
}

#endregion

#region Collect

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$folder = Join-Path $OutputFolder "PackagePilot-Lab-$Phase-$stamp"
$logsOut = New-Item -ItemType Directory -Force -Path (Join-Path $folder 'logs')
function Copy-Redacted([string]$path, [string]$destination) {
    try { [IO.File]::WriteAllText($destination, (Protect-Text (Read-SharedText $path)), (New-Object Text.UTF8Encoding($false))) }
    catch { Write-Warning "Could not copy $(Split-Path -Leaf $path): $($_.Exception.Message)" }
}
foreach ($pattern in 'PackagePilot_*.log', 'IntuneManagementExtension*.log', 'AppWorkload*.log', 'AgentExecutor*.log') {
    foreach ($file in (Get-ChildItem -Path $imeLogs -Filter $pattern -ErrorAction SilentlyContinue)) {
        Copy-Redacted $file.FullName (Join-Path $logsOut $file.Name)
    }
}
$contosoLog = Join-Path $env:ProgramData 'Contoso\Viewer\uninstall.log'
if (Test-Path -LiteralPath $contosoLog) { Copy-Redacted $contosoLog (Join-Path $logsOut 'Contoso-Viewer-uninstall.log') }

# What Intune itself recorded for each Win32 app (enforcement and compliance state, exit codes).
$win32Apps = @()
$root = 'HKLM:\SOFTWARE\Microsoft\IntuneManagementExtension\Win32Apps'
if (Test-Path -LiteralPath $root) {
    foreach ($key in (Get-ChildItem -LiteralPath $root -Recurse -ErrorAction SilentlyContinue)) {
        $values = [ordered]@{}
        foreach ($name in $key.GetValueNames()) { $values[$name] = Protect-Text ([string]$key.GetValue($name)) }
        if ($values.Count) { $win32Apps += [pscustomobject]@{ Key = $key.Name.Replace('HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\IntuneManagementExtension\Win32Apps\', ''); Values = $values } }
    }
}
$win32Apps | ConvertTo-Json -Depth 5 | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $folder 'intune-win32apps-registry.json')

# Windows security features that stop programs from starting, from the last 7 days: Defender attack surface reduction
# (1121 blocked, 1122 audited), Defender detections (1116, 1117), App Control / Smart App Control (3033, 3077, 3089
# and others in Code Integrity) and AppLocker. "Access is denied" from an installer usually has its cause here.
$since = (Get-Date).AddDays(-7)
$securityEvents = foreach ($query in @(
        @{ LogName = 'Microsoft-Windows-Windows Defender/Operational'; Id = 1116, 1117, 1121, 1122 },
        @{ LogName = 'Microsoft-Windows-CodeIntegrity/Operational'; Id = 3033, 3034, 3076, 3077, 3089 },
        @{ LogName = 'Microsoft-Windows-AppLocker/EXE and DLL'; Id = 8003, 8004 })) {
    try {
        Get-WinEvent -FilterHashtable ($query + @{ StartTime = $since }) -MaxEvents 200 -ErrorAction Stop |
            Where-Object { $_.Message -match 'Contoso|IMECache|PackagePilot|PPTest' } |
            ForEach-Object { [pscustomobject]@{ Time = $_.TimeCreated.ToString('s'); Log = $query.LogName; Id = $_.Id; Message = Protect-Text $_.Message } }
    }
    catch { }   # The log is missing or has no matching events.
}
$securityEvents = @($securityEvents | Where-Object { $_ })
# -InputObject, so that no events still writes [] (an empty array sent down the pipeline writes nothing).
ConvertTo-Json -InputObject $securityEvents -Depth 3 | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $folder 'security-events.json')

# The Defender rule "Block executable files from running unless they meet a prevalence, age, or trusted list criterion"
# stops new unsigned programs such as the Contoso test installer.
$asrPrevalence = 'not configured'
try {
    $mp = Get-MpPreference -ErrorAction Stop
    $ids = @($mp.AttackSurfaceReductionRules_Ids); $actions = @($mp.AttackSurfaceReductionRules_Actions)
    for ($i = 0; $i -lt $ids.Count; $i++) {
        if ($ids[$i] -eq '01443614-cd74-433a-b99e-2ecdc07bfc25') {
            $asrPrevalence = switch ([int]$actions[$i]) { 0 { 'off' } 1 { 'block' } 2 { 'audit' } 6 { 'warn' } default { "action $($actions[$i])" } }
        }
    }
}
catch { $asrPrevalence = 'unknown (Defender settings not readable)' }
$sac = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\CI\Policy' -Name VerifiedAndReputablePolicyState -ErrorAction SilentlyContinue)
$smartAppControl = if ($sac) { switch ([int]$sac.VerifiedAndReputablePolicyState) { 0 { 'off' } 1 { 'on' } 2 { 'evaluation' } default { [string]$sac.VerifiedAndReputablePolicyState } } } else { 'off' }

$os = Get-CimInstance -ClassName Win32_OperatingSystem
$agent = Get-Item -LiteralPath (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Intune Management Extension\Microsoft.Management.Services.IntuneWindowsAgent.exe') -ErrorAction SilentlyContinue
$pending = (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending') -or
    (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired') -or
    [bool](Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager' -Name PendingFileRenameOperations -ErrorAction SilentlyContinue)
$device = [ordered]@{
    Phase                  = $Phase
    PreparedAt             = $(if ($preparedAt) { $preparedAt } else { 'never (no record of -Prepare)' })
    Collected              = (Get-Date).ToString('s')
    Windows                = "$($os.Caption) $($os.Version) (build $($os.BuildNumber))"
    Architecture           = $env:PROCESSOR_ARCHITECTURE
    LastBoot               = $os.LastBootUpTime.ToString('s')
    RestartPending         = $pending
    IntuneAgentVersion     = $(if ($agent) { $agent.VersionInfo.FileVersion } else { 'not found' })
    AsrPrevalenceRule      = $asrPrevalence
    SmartAppControl        = $smartAppControl
    SecurityBlockEvents    = @($securityEvents | Where-Object { $_.Id -in 1121, 3033, 3077, 3089, 8004 }).Count
    SignedInUser           = $(if ($user) { Protect-Text "$($user.Domain)\$($user.Name)" } else { 'nobody' })
    DocumentsFolder        = $(if ($user) { Protect-Text $user.Documents } else { '' })
    DesktopFolder          = $(if ($user) { Protect-Text $user.Desktop } else { '' })
    DocumentsUsesOneDrive  = $(if ($user) { $user.Documents -match 'OneDrive' } else { $false })
    ContosoServices        = @(Get-Service -Name 'ContosoTestAgent' -ErrorAction SilentlyContinue | ForEach-Object { "$($_.Name): $($_.Status)" })
    ContosoInstalledApps   = @(Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall' -ErrorAction SilentlyContinue |
        ForEach-Object { Get-ItemProperty -LiteralPath $_.PSPath } | Where-Object { $_.PSObject.Properties['DisplayName'] -and $_.DisplayName -like 'Contoso*' } |
        ForEach-Object { "$($_.DisplayName) $(if ($_.PSObject.Properties['DisplayVersion']) { $_.DisplayVersion })" })
}

[ordered]@{ Device = $device; Results = $results } | ConvertTo-Json -Depth 6 | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $folder 'results.json')

$md = New-Object System.Text.StringBuilder
[void]$md.AppendLine("# PackagePilot lab results ($Phase)")
[void]$md.AppendLine()
foreach ($k in $device.Keys) { [void]$md.AppendLine("- **$k**: $(@($device[$k]) -join ', ')") }
[void]$md.AppendLine()
[void]$md.AppendLine('| Id | Package | Verdict | Detected | Notes |')
[void]$md.AppendLine('|---|---|---|---|---|')
foreach ($r in $results) { [void]$md.AppendLine("| $($r.Id) | $($r.Name) | **$($r.Verdict)** | $($r.Detected) (exit $($r.DetectExitCode)) | $($r.Notes -join ' ') |") }
foreach ($r in $results) {
    [void]$md.AppendLine()
    [void]$md.AppendLine("## $($r.Id) $($r.Name): $($r.Verdict)")
    [void]$md.AppendLine()
    [void]$md.AppendLine("Covers: $($r.Covers)")
    [void]$md.AppendLine()
    [void]$md.AppendLine("Detect.ps1: exit $($r.DetectExitCode), output: ``$($r.DetectOutput -replace '\r?\n', ' ')``")
    [void]$md.AppendLine()
    foreach ($c in $r.Checks) { [void]$md.AppendLine("- [$($c.Outcome)] $($c.Check): $($c.Detail)") }
}
Set-Content -Encoding UTF8 -LiteralPath (Join-Path $folder 'report.md') -Value $md.ToString()

$zip = "$folder.zip"
Compress-Archive -Path (Join-Path $folder '*') -DestinationPath $zip -Force

#endregion

Write-Host ''
Write-Host "PackagePilot lab results ($Phase)" -ForegroundColor Cyan
foreach ($r in $results) {
    $colour = switch ($r.Verdict) { 'PASS' { 'Green' } 'FAIL' { 'Red' } 'SUPERSEDED' { 'Gray' } default { 'Yellow' } }
    Write-Host ('  {0,-5} {1,-34} {2}' -f $r.Id, $r.Name, $r.Verdict) -ForegroundColor $colour
    foreach ($c in ($r.Checks | Where-Object { $_.Outcome -eq 'FAIL' })) { Write-Host "          x $($c.Check): $($c.Detail)" -ForegroundColor Red }
    foreach ($n in $r.Notes) { Write-Host "          $n" -ForegroundColor DarkGray }
}
Write-Host ''
Write-Host "Share this file: $zip" -ForegroundColor Cyan
Write-Host '(E-mail addresses, the device name, your user name and organisation are redacted. Have a look before sharing.)'
