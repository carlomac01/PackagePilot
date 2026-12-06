# Copyright (c) 2026 Carlo Cunanan.
# SPDX-License-Identifier: Apache-2.0
<#
.SYNOPSIS
    Captures the README screenshots from the real app, using neutral demo content.

.DESCRIPTION
    Creates demo content (a few Contoso template files and a stand-in installer that only looks like an NSIS setup;
    it is never run), starts the DevHost build of PackagePilot with an isolated data folder, fills in the Distribute
    files and Install app pages and saves window screenshots to docs/images. The demo folder lives in the Public
    Documents folder by default so no user name appears in the screenshots. Everything the script creates, except the
    screenshots, is deleted afterwards.

    Without Microsoft's Content Prep Tool the app shows a "tool required" banner at the top of each page; the
    screenshots then start below it. Pass -ToolPath (or set the tool up once in PackagePilot's Settings) to capture
    whole pages. The tool is copied into the temporary data folder only and deleted with it.

    Needs an interactive desktop and the DevHost build: ./build/Start-DevHost.ps1 -NoStart

.EXAMPLE
    ./build/Capture-Screenshots.ps1
#>
[CmdletBinding()]
param(
    [string]$DemoRoot = (Join-Path ([Environment]::GetFolderPath('CommonDocuments')) 'PackagePilot demo'),
    [string]$OutputDirectory = (Join-Path (Split-Path -Parent $PSScriptRoot) 'docs\images'),
    [string]$ToolPath = (@($env:PACKAGEPILOT_TEST_TOOL, (Join-Path $env:LOCALAPPDATA 'PackagePilot\Tools\IntuneWinAppUtil.exe')) |
        Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1),
    # Window size in physical pixels.
    [int]$Width = 1600,
    [int]$Height = 1000
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
public static class CaptureNative
{
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, out RECT value, int size);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

    public static void MakeDpiAware() { SetProcessDpiAwarenessContext(new IntPtr(-4)); }

    public static void Resize(IntPtr hWnd, int width, int height)
    {
        SetWindowPos(hWnd, IntPtr.Zero, 20, 20, width, height, 0x0004 | 0x0010);
        SetCursorPos(20 + width + 40, 20 + height - 40); // keep the pointer off the window, so nothing is hovered
    }

    // Copies the window from the screen, without its invisible resize border (DWM extended frame bounds).
    // PrintWindow is not used: it renders WinUI content at 100% scale whatever the display scaling is.
    public static void Capture(IntPtr hWnd, string path)
    {
        SetWindowPos(hWnd, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // topmost, so nothing covers it
        SetForegroundWindow(hWnd); // an active window draws its title bar in full colour
        System.Threading.Thread.Sleep(600);
        RECT frame;
        DwmGetWindowAttribute(hWnd, 9, out frame, Marshal.SizeOf(typeof(RECT)));
        SetCursorPos(frame.Right + 40, frame.Bottom - 40); // park the pointer beside the window so no tooltip shows
        System.Threading.Thread.Sleep(800);
        var bounds = new Rectangle(frame.Left, frame.Top, frame.Right - frame.Left, frame.Bottom - frame.Top);
        using (var image = new Bitmap(bounds.Width, bounds.Height))
        {
            using (var g = Graphics.FromImage(image)) { g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size); }
            image.Save(path, ImageFormat.Png);
        }
        SetWindowPos(hWnd, new IntPtr(-2), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
    }
}
'@ -ReferencedAssemblies System.Drawing
[CaptureNative]::MakeDpiAware()

$A = [System.Windows.Automation.AutomationElement]
$CT = [System.Windows.Automation.ControlType]

function Find-ById($window, [string]$id, [int]$timeoutSeconds = 15) {
    $condition = New-Object System.Windows.Automation.PropertyCondition($A::AutomationIdProperty, $id)
    $deadline = (Get-Date).AddSeconds($timeoutSeconds)
    do {
        $element = $window.FindFirst('Descendants', $condition)
        if ($element) { return $element }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $deadline)
    throw "Element '$id' not found."
}

function Find-Text($window, [string]$name) {
    $condition = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $name)),
        (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, $CT::Text)))
    $element = $window.FindFirst('Descendants', $condition)
    if (-not $element) { throw "Text '$name' not found." }
    $element
}

function Invoke-Element($window, [string]$id) {
    (Find-ById $window $id).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 400
}

function Set-Text($window, [string]$id, [string]$text) {
    (Find-ById $window $id).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($text)
    Start-Sleep -Milliseconds 300
}

# Moves keyboard focus away from the last text box, so no focus border or tooltip shows. Best effort.
function Move-Focus($window, [string]$id) {
    try { (Find-ById $window $id 2).SetFocus() } catch { Write-Verbose "Could not focus $id." }
}

function Wait-Until([scriptblock]$condition, [int]$timeoutSeconds = 15) {
    $deadline = (Get-Date).AddSeconds($timeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        if (& $condition) { return }
        Start-Sleep -Milliseconds 250
    }
    throw "Timed out waiting for: $condition"
}

function Set-Navigation($window, [string]$name) {
    $condition = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $name)),
        (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, $CT::ListItem)))
    $item = $window.FindFirst('Descendants', $condition)
    $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 900
}

# Scrolls the page so that the top of an element sits $offset physical pixels below the top of the page's viewport.
# The page's own scroller: the nearest ancestor that scrolls vertically (text boxes have scrollers of their own).
function Get-PageScroller($element) {
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    $scroller = $walker.GetParent($element)
    while ($scroller) {
        if ($scroller.GetCurrentPropertyValue($A::IsScrollPatternAvailableProperty) -and
            $scroller.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern).Current.VerticallyScrollable) { return $scroller }
        $scroller = $walker.GetParent($scroller)
    }
}

# UI Automation clips rectangles to what is visible, so the element's position is read only while its top edge is in
# view: two readings a little apart give pixels per scroll percent, and the target percent is worked out from them.
function Set-ScrollTop($element, [double]$offset) {
    $scroller = Get-PageScroller $element
    if (-not $scroller) { return }
    $scroll = $scroller.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    $window = $element
    while (($parent = $walker.GetParent($window)) -and -not $parent.Equals($A::RootElement)) { $window = $parent }

    $scroll.SetScrollPercent(-1, 0.0); Start-Sleep -Milliseconds 500
    $viewTop = [double]$scroller.Current.BoundingRectangle.Top
    $viewBottom = [double]$window.Current.BoundingRectangle.Bottom - 40

    function Get-VisibleTop {
        $r = $element.Current.BoundingRectangle
        if (-not $element.Current.IsOffscreen -and -not [double]::IsInfinity($r.Top) -and $r.Top -gt $viewTop + 2 -and $r.Top -lt $viewBottom) { [double]$r.Top }
    }
    function Set-Percent([double]$value) { $scroll.SetScrollPercent(-1, [Math]::Max(0.0, [Math]::Min(100.0, $value))); Start-Sleep -Milliseconds 400 }

    # Step down the page until the element's top edge is in view.
    $p0 = 0.0
    while ($null -eq ($y0 = Get-VisibleTop) -and $p0 -lt 100.0) { $p0 = [Math]::Min(100.0, $p0 + 5.0); Set-Percent $p0 }
    if ($null -eq $y0) { Write-Verbose 'scroll: element never came into view'; return }

    $p1 = $null; $y1 = $null
    foreach ($candidate in ($p0 + 2.0), ($p0 - 2.0)) {
        if ($candidate -lt 0.0 -or $candidate -gt 100.0) { continue }
        Set-Percent $candidate
        if ($null -ne ($y1 = Get-VisibleTop)) { $p1 = $candidate; break }
    }
    if ($null -eq $p1 -or $y1 -eq $y0) { Set-Percent $p0; Write-Verbose 'scroll: could not measure the scroll rate'; return }

    $slope = ($y1 - $y0) / ($p1 - $p0)
    $target = $p0 + (($viewTop + $offset) - $y0) / $slope
    Write-Verbose ("scroll: top {0:N0} at {1:N1}%, {2:N0} at {3:N1}%, target {4:N1}%" -f $y0, $p0, $y1, $p1, $target)
    Set-Percent $target
    Start-Sleep -Milliseconds 300
}

# Without the Content Prep Tool, start the screenshot below the "tool required" banner.
function Hide-ToolBanner($window, [string]$bannerId) {
    $condition = New-Object System.Windows.Automation.PropertyCondition($A::AutomationIdProperty, $bannerId)
    $banner = $window.FindFirst('Descendants', $condition)
    if (-not $banner) { return }
    # Measure the banner at the top of the page: scrolled out of view, it has no size.
    $scroller = Get-PageScroller $banner
    if ($scroller) { $scroller.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern).SetScrollPercent(-1, 0); Start-Sleep -Milliseconds 600 }
    Set-ScrollTop $banner (-($banner.Current.BoundingRectangle.Height + 8))
}

function Save-Window($session, [string]$name) {
    Start-Sleep -Milliseconds 900
    $path = Join-Path $OutputDirectory "$name.png"
    [CaptureNative]::Capture([IntPtr]$session.Window.Current.NativeWindowHandle, $path)
    Write-Host "  saved $path"
}

function New-DemoContent {
    $templates = New-Item -ItemType Directory -Force -Path (Join-Path $content 'Templates')
    $logos = New-Item -ItemType Directory -Force -Path (Join-Path $content 'Logos')
    foreach ($name in 'Letter.dotx', 'Report.dotx', 'Memo.dotx', 'Invoice.xltx', 'Presentation.potx') {
        Set-Content -Encoding UTF8 -Path (Join-Path $templates "Contoso $name") -Value "Demo template: Contoso $name"
    }
    foreach ($name in 'Contoso logo.svg', 'Contoso logo (white).svg') {
        Set-Content -Encoding UTF8 -Path (Join-Path $logos $name) -Value '<svg xmlns="http://www.w3.org/2000/svg"/>'
    }

    # A stand-in for a downloaded installer: just enough bytes for PackagePilot to recognise an NSIS setup.
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $installer) | Out-Null
    $bytes = New-Object System.Collections.Generic.List[byte]
    $bytes.AddRange([byte[]](0x4D, 0x5A)); $bytes.AddRange((New-Object byte[] 512))
    $bytes.AddRange([Text.Encoding]::ASCII.GetBytes('Nullsoft Install System')); $bytes.AddRange((New-Object byte[] 64))
    [IO.File]::WriteAllBytes($installer, $bytes.ToArray())

    $project = Join-Path $DemoRoot 'Contoso Templates.pkgpilot'
    [ordered]@{
        SchemaVersion = 1; Name = 'Contoso Templates'; Version = '2.1'; Publisher = 'Contoso IT'
        Items = @(@{ Path = $templates.FullName }, @{ Path = $logos.FullName })
        DestinationKind = 'UserFolder'; UserFolder = 'Documents'; SubPath = 'Contoso'; FixedPath = ''; DetectionMode = 'FileHash'
    } | ConvertTo-Json | Set-Content -Encoding UTF8 -Path $project
    $project
}

function Start-App([string]$theme, [string[]]$arguments) {
    $dll = Get-ChildItem (Join-Path $root 'artifacts\devhost\PackagePilot.App\bin') -Recurse -Filter 'PackagePilot.dll' -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $dll) { throw 'Build the DevHost flavour first: ./build/Start-DevHost.ps1 -NoStart' }
    $dataDirectory = Join-Path $data $theme
    New-Item -ItemType Directory -Force -Path $dataDirectory | Out-Null
    $settings = [ordered]@{ Theme = $theme; OutputFolder = (Join-Path $DemoRoot 'Packages') }
    if ($ToolPath) {
        New-Item -ItemType Directory -Force -Path (Join-Path $dataDirectory 'Tools') | Out-Null
        Copy-Item -LiteralPath $ToolPath -Destination (Join-Path $dataDirectory 'Tools\IntuneWinAppUtil.exe')
    }
    $settings | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $dataDirectory 'settings.json')

    $info = New-Object System.Diagnostics.ProcessStartInfo('dotnet')
    $info.UseShellExecute = $false
    $info.WorkingDirectory = $dll.DirectoryName
    $info.Arguments = "exec `"$($dll.FullName)`"" + (($arguments | ForEach-Object { " `"$_`"" }) -join '')
    $info.EnvironmentVariables['PACKAGEPILOT_DATA_DIR'] = $dataDirectory
    $info.EnvironmentVariables['MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY'] = $dll.DirectoryName + '\'
    $process = [System.Diagnostics.Process]::Start($info)

    $condition = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $process.Id)),
        (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, $CT::Window)))
    $deadline = (Get-Date).AddSeconds(45)
    do {
        Start-Sleep -Milliseconds 250
        $window = $A::RootElement.FindFirst('Children', $condition)
    } while (-not ($window -and $window.Current.Name -eq 'PackagePilot') -and (Get-Date) -lt $deadline)
    if (-not $window) { $process.Kill(); throw 'The main window did not appear.' }

    [CaptureNative]::Resize([IntPtr]$window.Current.NativeWindowHandle, $Width, $Height)
    Start-Sleep -Seconds 2
    [pscustomobject]@{ Process = $process; Window = $window }
}

function Stop-App($session) {
    try { $session.Window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close() } catch { }
    if (-not $session.Process.WaitForExit(10000)) { $session.Process.Kill() }
}

function Show-Distribute($session) {
    Wait-Until { (Find-ById $session.Window 'NameTextBox').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value -eq 'Contoso Templates' }
    Move-Focus $session.Window 'NameTextBox' # off the New button, whose tooltip would show
    Hide-ToolBanner $session.Window 'ToolWarning'
}

$content = Join-Path $DemoRoot 'Content'
$installer = Join-Path $DemoRoot 'Downloads\contoso-viewer-setup.exe'
$data = Join-Path $DemoRoot 'App data'
if (Test-Path $DemoRoot) { throw "$DemoRoot already exists; remove it or pass -DemoRoot." }
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
if ($ToolPath) { Write-Host "Using the Content Prep Tool at $ToolPath" } else { Write-Host 'No Content Prep Tool found: screenshots start below the "tool required" banner.' }

try {
    Write-Host '==> Creating demo content'
    $project = New-DemoContent

    Write-Host '==> Light theme'
    $session = Start-App 'Light' @($project)
    try {
        Show-Distribute $session
        Save-Window $session 'distribute-light'

        Set-Navigation $session.Window 'Install app'
        Set-Text $session.Window 'InstallerPathTextBox' $installer
        Wait-Until { (Find-ById $session.Window 'InstallerDetails').Current.Name -like '*NSIS*' }
        Set-Text $session.Window 'AppNameTextBox' 'Contoso Viewer'
        Set-Text $session.Window 'AppVersionTextBox' '4.2'
        Set-Text $session.Window 'AppPublisherTextBox' 'Contoso Ltd'
        Set-Text $session.Window 'DetectionNameTextBox' 'Contoso Viewer*'
        Set-Text $session.Window 'UninstallNameTextBox' 'Contoso Viewer*'
        Invoke-Element $session.Window 'ReplacePreviousButton'
        Move-Focus $session.Window 'AppNameTextBox' # closes the button's tooltip
        Hide-ToolBanner $session.Window 'AppToolWarning'
        Save-Window $session 'install-light'

        Set-ScrollTop (Find-Text $session.Window 'Review') 24
        Save-Window $session 'review-light'
        Set-ScrollTop (Find-ById $session.Window 'ScriptSelector') 120
        Save-Window $session 'script-light'

        Set-Navigation $session.Window 'Settings'; Save-Window $session 'settings-light'
        Set-Navigation $session.Window 'About'; Save-Window $session 'about-light'
    }
    finally { Stop-App $session }

    Write-Host '==> Dark theme'
    $session = Start-App 'Dark' @($project)
    try {
        Show-Distribute $session
        Save-Window $session 'distribute-dark'
        [CaptureNative]::Resize([IntPtr]$session.Window.Current.NativeWindowHandle, 760, $Height)
        Start-Sleep -Seconds 1
        Hide-ToolBanner $session.Window 'ToolWarning'
        Save-Window $session 'narrow-dark'
    }
    finally { Stop-App $session }
}
finally {
    Remove-Item -LiteralPath $DemoRoot -Recurse -Force -ErrorAction SilentlyContinue
}
