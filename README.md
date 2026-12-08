<div align="center"><a name="readme-top"></a>

<img src="src/PackagePilot.App/Assets/AppIcon.png" width="112" alt="PackagePilot icon">

<h1>PackagePilot</h1>

Turn files and installers into Win32 packages for Microsoft Intune.<br/>
PackagePilot writes the install, uninstall and detection scripts and builds the `.intunewin` file for you.

[Download][releases-link] · [User guide][docs-guide] · [Changelog][changelog] · [Report a bug][issues-new] · [Request a feature][issues-new]

<!-- SHIELD GROUP -->

[![][licence-shield]][licence-link]
[![][platform-shield]][support-link]
[![][dotnet-shield]][dotnet-link]
[![][winui-shield]][winui-link]
[![][ci-shield]][ci-link]
<br/>
[![][privacy-shield]][privacy-link]
[![][scripts-shield]][feature-scripts-link]
[![][tool-shield]][feature-tool-link]

![][image-banner]

</div>

![][image-band]

<details>
<summary><kbd>Table of contents</kbd></summary>

#### TOC

- [<img src="docs/images/icons/getting-started.svg" height="20" align="top" alt=""> Getting started](#getting-started)
- [<img src="docs/images/icons/features.svg" height="20" align="top" alt=""> Features](#features)
  - [`1` Distribute files to every device](#1-distribute-files-to-every-device)
  - [`2` Wrap any installer](#2-wrap-any-installer)
  - [`3` Review every step and script](#3-review-every-step-and-script)
  - [`4` Microsoft's tool, verified](#4-microsofts-tool-verified)
  - [`5` Extract and repackage](#5-extract-and-repackage)
  - [`6` At home on Windows 11](#6-at-home-on-windows-11)
  - [`7` Open about what is inside](#7-open-about-what-is-inside)
- [<img src="docs/images/icons/files.svg" height="20" align="top" alt=""> What PackagePilot creates](#what-packagepilot-creates)
- [<img src="docs/images/icons/installation.svg" height="20" align="top" alt=""> Installation](#installation)
- [<img src="docs/images/icons/building.svg" height="20" align="top" alt=""> Building from source](#building-from-source)
- [<img src="docs/images/icons/documents.svg" height="20" align="top" alt=""> Project documents](#project-documents)
- [<img src="docs/images/icons/support.svg" height="20" align="top" alt=""> Support and warranty](#support-and-warranty)
- [<img src="docs/images/icons/licence.svg" height="20" align="top" alt=""> Licence and trademarks](#licence-and-trademarks)

####

<br/>

</details>

<a name="getting-started"></a>

## <img src="docs/images/icons/getting-started.svg" height="34" align="top" alt=""> Getting started

PackagePilot is a Windows 11 app for preparing Win32 apps for Intune. It has two jobs: copying files and folders to
each device, and wrapping an installer with the steps it needs before and after it.

1. Install PackagePilot (see [Installation](#installation)) and start it from the Start menu.
2. Open **Settings**, read and accept the licence for Microsoft's Win32 Content Prep Tool, and select **Download from
   Microsoft**. You only do this once.
3. To copy files, use **Distribute files**: enter a name, add content, choose where it goes and select **Build
   package**. To wrap an installer, use **Install app**: choose the installer, add any steps, check the review and
   select **Build app package**.
4. In Intune, add a **Windows app (Win32)**, upload the `.intunewin` file and copy the commands, install behaviour
   and detection script that PackagePilot shows.

> [!TIP]
> Save your work as a `.pkgpilot` or `.pkgapp` file. Next time a new version comes out, open it, change the version
> and press <kbd>Ctrl</kbd> + <kbd>B</kbd> to build again.

Full instructions, including the Intune settings for each page, are in the [user guide][docs-guide].

<div align="right">

[![][back-to-top]](#readme-top)

</div>

<a name="features"></a>

## <img src="docs/images/icons/features.svg" height="34" align="top" alt=""> Features

### `1` Distribute files to every device

![][image-feat-distribute]

Add files and folders with the pickers or by dragging them into the window. PackagePilot shows the file count and
size, and skips links and junctions safely. Then choose where they go:

- **The signed-in user's folder** (Desktop, Documents, Downloads, AppData and similar) with an optional subfolder.
  It is worked out at install time for whoever is signed in, and follows OneDrive folder redirection.
- **A fixed location on the device**, such as `%ProgramFiles%\Contoso` or `%ProgramData%`.

Every package installs as SYSTEM, so it works where standard users can't run PowerShell.

<div align="right">

[![][back-to-top]](#readme-top)

</div>

### `2` Wrap any installer

![][image-feat-install]

Choose an `.exe`, `.msi`, `.ps1`, `.cmd` or `.bat` installer. PackagePilot reads it without running it: it
recognises MSI, NSIS, Inno Setup, InstallShield and WiX Burn setups, reads the product details and signature, and
suggests the silent switches.

Add steps before and after the installer: close running apps, stop services, uninstall the previous version by name,
run an uninstaller, delete leftover folders, run commands, import configuration, copy files, restart services or
wait. Choose how a device restart is handled, which exit codes count as success, and whether a licence key is
needed. Detect the app by its installed name and version, a file, or an MSI product code.

<div align="right">

[![][back-to-top]](#readme-top)

</div>

<a name="3-review-every-step-and-script"></a>

### `3` Review every step and script

![][image-feat-review]

Before you build, the review lists the packaged files, what `Install.ps1` will do step by step, how the app is
detected and uninstalled, and the full text of each script. The generated scripts are plain Windows PowerShell 5.1:

- `Install.ps1` runs the steps and logs each one, with its command and exit code, to the Intune Management
  Extension log folder.
- `Uninstall.ps1` runs the app's uninstaller, or for distributed files removes only the files the package copied.
- `Detect.ps1` is a custom detection script. For distributed files it can also compare SHA-256 hashes, so outdated
  copies are found and replaced.

Every value you type goes into the scripts as a validated, safely quoted literal, so names and paths can't inject
code. A licence key is masked in logs, previews and saved copies.

<div align="right">

[![][back-to-top]](#readme-top)

</div>

<a name="4-microsofts-tool-verified"></a>

### `4` Microsoft's tool, verified

![][image-feat-tool]

PackagePilot builds the `.intunewin` file with Microsoft's own Win32 Content Prep Tool. It isn't bundled: once you
accept Microsoft's licence, PackagePilot downloads it from Microsoft's repository. The download must match a pinned
SHA-256 hash and carry a valid Microsoft signature, and the signature is checked again before every build. You can
also point PackagePilot at a copy you already have.

<div align="right">

[![][back-to-top]](#readme-top)

</div>

### `5` Extract and repackage

Open any `.intunewin` file and save its original files to a folder you choose. Integrity is checked first, and
nothing can be written outside that folder. Saved definitions (`.pkgpilot` for distributed files, `.pkgapp` for
installers) make the next version a matter of minutes. Licence keys are never saved in them.

<div align="right">

[![][back-to-top]](#readme-top)

</div>

### `6` At home on Windows 11

![][image-feat-themes]

Fluent design with Mica, light and dark themes, keyboard shortcuts (<kbd>Ctrl</kbd> + <kbd>N</kbd>, <kbd>O</kbd>,
<kbd>S</kbd> and <kbd>B</kbd>), screen-reader labels and a layout that adapts down to narrow windows.

<div align="right">

[![][back-to-top]](#readme-top)

</div>

### `7` Open about what is inside

![][image-feat-open-source]

The licence, notice, third-party notices, dependency list and privacy statement are all readable inside the app.
There is no telemetry, no account and no connection to Intune or Microsoft Graph: the only network request is the
tool download you start yourself. The release build also produces a CycloneDX SBOM and SHA-256 checksums.

<div align="right">

[![][back-to-top]](#readme-top)

</div>

<a name="what-packagepilot-creates"></a>

## <img src="docs/images/icons/files.svg" height="34" align="top" alt=""> What PackagePilot creates

Each build writes a folder named after the app, ready to upload:

| File | What it is |
|---|---|
| `<Name>.intunewin` | The package to upload to Intune |
| `Scripts\Install.ps1` | Install script (install command: `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install.ps1`) |
| `Scripts\Uninstall.ps1` | Uninstall script (uninstall command: the same, with `Uninstall.ps1`) |
| `Scripts\Detect.ps1` | Custom detection script to upload under **Detection rules** |
| `Intune settings.txt` | Every value to enter in Intune, grouped by the page of the Intune wizard it belongs on |

Devices log to `%ProgramData%\Microsoft\IntuneManagementExtension\Logs\PackagePilot_<Name>_Install.log`, which
Intune's **Collect diagnostics** picks up.

<div align="right">

[![][back-to-top]](#readme-top)

</div>

<a name="installation"></a>

## <img src="docs/images/icons/installation.svg" height="34" align="top" alt=""> Installation

From the [latest release][releases-link], download `Install-PackagePilot.ps1`, `SHA256SUMS.txt` and the portable
ZIP for your device (`win-x64` or `win-arm64`). Then, in Windows PowerShell in the download folder:

```powershell
# Compare these hashes with the lines for the same files in SHA256SUMS.txt
Get-FileHash .\Install-PackagePilot.ps1, .\PackagePilot-1.0.0-win-x64-portable.zip

# Allow the downloaded script to run, then install for the current user (no admin rights needed)
Unblock-File .\Install-PackagePilot.ps1
.\Install-PackagePilot.ps1 -ZipPath .\PackagePilot-1.0.0-win-x64-portable.zip -ExpectedSha256 <hash of the ZIP from SHA256SUMS.txt>
```

The script adds PackagePilot to the Start menu and to **Settings > Apps > Installed apps**, where you can uninstall
it. Running it again with a newer ZIP upgrades in place and keeps your settings.

| Other ways | How |
|---|---|
| Devices that block unsigned executables | `./build/Install-DevHost.ps1` from a source checkout |
| MSIX | Not published yet: it needs a production signing certificate (see [installer/README.md][installer-readme]) |

You also need Microsoft's Win32 Content Prep Tool, which PackagePilot downloads for you (see [step 2](#getting-started)).

> [!IMPORTANT]
> Releases are not code-signed yet, so Windows may warn before running them, and Smart App Control or an
> organisation's App Control policy can block them. Check each download against `SHA256SUMS.txt`. Each release also
> carries a GitHub build attestation that proves it was built from this repository:
> `gh attestation verify <file> --repo carlomac01/PackagePilot`.

<div align="right">

[![][back-to-top]](#readme-top)

</div>

<a name="building-from-source"></a>

## <img src="docs/images/icons/building.svg" height="34" align="top" alt=""> Building from source

Requires Windows 11 and the .NET 10 SDK (see `global.json`).

```powershell
dotnet build PackagePilot.slnx
dotnet test --project tests/PackagePilot.Tests
./build/Start-DevHost.ps1      # run the app
./build/Build-Release.ps1      # release artifacts, SBOM and checksums
```

The README pictures are generated too: `./build/Capture-Screenshots.ps1` drives the app over neutral demo content,
and `./build/Render-ReadmeArt.ps1` frames the screenshots.

See [docs/DEVELOPMENT.md][docs-development] and [docs/ARCHITECTURE.md][docs-architecture].

<div align="right">

[![][back-to-top]](#readme-top)

</div>

<a name="project-documents"></a>

## <img src="docs/images/icons/documents.svg" height="34" align="top" alt=""> Project documents

| For | Documents |
|---|---|
| Using PackagePilot | [User guide][docs-guide] · [Privacy][privacy-link] · [Changelog][changelog] |
| Working on it | [Architecture][docs-architecture] · [Development][docs-development] · [Contributing][contributing] |
| Security and licences | [Security][security-link] · [Threat model][docs-threat-model] · [Dependencies][dependencies] · [Third-party notices][third-party] |

<div align="right">

[![][back-to-top]](#readme-top)

</div>

<a name="support-and-warranty"></a>

## <img src="docs/images/icons/support.svg" height="34" align="top" alt=""> Support and warranty

PackagePilot is free, open-source software maintained by one person in their spare time. It is provided **"as
is", without warranty of any kind**, as set out in sections 7 and 8 of the [Apache License 2.0][licence-link]. This
does not limit any rights you have under consumer law that cannot be excluded.

Generated scripts make changes to the devices you deploy them to. Review and test every package on test devices
before you deploy it more widely.

- **Status:** actively maintained.
- **Tested on:** Windows 11 (x64 and ARM64). Windows 10 version 2004 or later may work but is not tested.
- **Help and bug reports:** open a [GitHub issue][issues-new]. Support is best effort, with no guaranteed response time.
- **Security issues:** report them privately, as described in [SECURITY.md][security-link].
- **Known limitations:** the generated scripts are not signed (sign them yourself where App Control or script
  signing is enforced); a licence key is stored in plain text inside the packaged `Install.ps1`; PackagePilot does
  not upload to Intune, so the app is added in the Intune admin center by hand.

<div align="right">

[![][back-to-top]](#readme-top)

</div>

<a name="licence-and-trademarks"></a>

## <img src="docs/images/icons/licence.svg" height="34" align="top" alt=""> Licence and trademarks

Copyright © 2026 Carlo Cunanan. Licensed under the [Apache License 2.0][licence-link] (SPDX: `Apache-2.0`). See
[NOTICE][notice] and [THIRD-PARTY-NOTICES.md][third-party] for third-party components. Microsoft's Win32 Content
Prep Tool is not part of PackagePilot and is used under Microsoft's own licence terms.

PackagePilot is an independent project and is not affiliated with, sponsored by or endorsed by Microsoft.
Microsoft, Intune, Windows and WinUI are trademarks of the Microsoft group of companies.

<div align="right">

[![][back-to-top]](#readme-top)

</div>

<!-- LINK GROUP -->

[back-to-top]: https://img.shields.io/badge/-back_to_top-1E2C3A?style=flat-square
[changelog]: CHANGELOG.md
[ci-link]: https://github.com/carlomac01/PackagePilot/actions/workflows/ci.yml
[ci-shield]: https://img.shields.io/github/actions/workflow/status/carlomac01/PackagePilot/ci.yml?branch=main&label=build&labelColor=1E2C3A&style=flat-square
[contributing]: CONTRIBUTING.md
[dependencies]: DEPENDENCIES.md
[docs-architecture]: docs/ARCHITECTURE.md
[docs-development]: docs/DEVELOPMENT.md
[docs-guide]: docs/USER-GUIDE.md
[docs-threat-model]: docs/THREAT-MODEL.md
[dotnet-link]: https://dotnet.microsoft.com/
[dotnet-shield]: https://img.shields.io/badge/.NET-10-3F6485?labelColor=1E2C3A&style=flat-square
[feature-scripts-link]: #3-review-every-step-and-script
[feature-tool-link]: #4-microsofts-tool-verified
[image-band]: docs/images/band.png
[image-banner]: docs/images/banner.png
[image-feat-distribute]: docs/images/feature-distribute.png
[image-feat-install]: docs/images/feature-install.png
[image-feat-open-source]: docs/images/feature-open-source.png
[image-feat-review]: docs/images/feature-review.png
[image-feat-themes]: docs/images/feature-themes.png
[image-feat-tool]: docs/images/feature-tool.png
[installer-readme]: installer/README.md
[issues-new]: https://github.com/carlomac01/PackagePilot/issues/new
[licence-link]: LICENSE
[licence-shield]: https://img.shields.io/badge/licence-Apache--2.0-3F6485?labelColor=1E2C3A&style=flat-square
[notice]: NOTICE
[platform-shield]: https://img.shields.io/badge/Windows_11-x64_|_ARM64-3F6485?labelColor=1E2C3A&style=flat-square
[privacy-link]: PRIVACY.md
[privacy-shield]: https://img.shields.io/badge/telemetry-none-A9BCCB?labelColor=1E2C3A&style=flat-square
[releases-link]: https://github.com/carlomac01/PackagePilot/releases/latest
[scripts-shield]: https://img.shields.io/badge/scripts-PowerShell_5.1-A9BCCB?labelColor=1E2C3A&style=flat-square
[security-link]: SECURITY.md
[support-link]: #support-and-warranty
[third-party]: THIRD-PARTY-NOTICES.md
[tool-shield]: https://img.shields.io/badge/tool-SHA--256_verified-A9BCCB?labelColor=1E2C3A&style=flat-square
[winui-link]: https://learn.microsoft.com/windows/apps/winui/winui3/
[winui-shield]: https://img.shields.io/badge/WinUI-3-3F6485?labelColor=1E2C3A&style=flat-square
