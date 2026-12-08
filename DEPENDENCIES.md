# Dependency and licence inventory

Last reviewed: 2026-11-04, for PackagePilot 1.0.0; versions updated 2026-12-08. Regenerate the raw data with
`build/Get-DependencyInventory.ps1` after any package change. The machine-readable SBOM is produced
by `build/Build-Release.ps1` (`artifacts/release/PackagePilot.sbom.cdx.json`, CycloneDX).

Key:
- **Ships** means the component is redistributed in binary releases.
- **Build** means it is used only at build time.
- **Test** means it is used only by test projects and is never distributed.
- **Verified** means the licence was checked against the licence file inside the package or the
  upstream repository, not only against NuGet metadata.

## Application (src/PackagePilot.App and libraries)

| Package | Version | Direct | Use | Licence (SPDX) | Verified | Compatible with Apache-2.0 | Notes |
|---|---|---|---|---|---|---|---|
| CommunityToolkit.Mvvm | 8.4.2 | Yes | Ships | MIT | NuGet expression; upstream repo CommunityToolkit/dotnet | Yes | MVVM source generators and base classes |
| Markdig | 1.6.0 | Yes | Ships | BSD-2-Clause | Yes: upstream `license.txt` (xoofx/markdig), Copyright (c) 2016-2026 Alexandre Mutel | Yes, with notice | Renders the shipped documents in the About viewer; HTML rendering disabled; no dependencies on .NET 10. Added 2026-11-12. |
| Microsoft.Extensions.DependencyInjection | 10.0.15 | Yes | Ships | MIT | NuGet expression; dotnet/runtime | Yes | |
| Microsoft.Extensions.DependencyInjection.Abstractions | 10.0.15 | No | Ships | MIT | as above | Yes | |
| Microsoft.Extensions.Logging | 10.0.15 | Yes | Ships | MIT | as above | Yes | |
| Microsoft.Extensions.Logging.Abstractions | 10.0.15 | Yes | Ships | MIT | as above | Yes | |
| Microsoft.Extensions.Options | 10.0.15 | No | Ships | MIT | as above | Yes | |
| Microsoft.Extensions.Primitives | 10.0.15 | No | Ships | MIT | as above | Yes | |
| Microsoft.WindowsAppSDK.WinUI | 2.7.0 | Yes | Ships | LicenseRef-Microsoft-WindowsAppSDK | Yes: `license.txt` in package | Accepted by owner (2026-11-04) | Proprietary Microsoft terms. Redistribution permitted under s.3 with conditions (end-user terms, indemnity). |
| Microsoft.WindowsAppSDK.Foundation | 2.7.0 | No | Ships | LicenseRef-Microsoft-WindowsAppSDK | Yes (identical licence file) | Accepted by owner (2026-11-04) | |
| Microsoft.WindowsAppSDK.InteractiveExperiences | 2.7.0 | No | Ships | LicenseRef-Microsoft-WindowsAppSDK | Yes | Accepted by owner (2026-11-04) | |
| Microsoft.WindowsAppSDK.Base | 2.7.0 | No | Build | LicenseRef-Microsoft-WindowsAppSDK | Yes | Build-only | MSBuild targets |
| Microsoft.Web.WebView2 | 1.0.3719.77 | No | Ships (WebView2Loader.dll) | BSD-3-Clause-style (Microsoft) | Yes: `LICENSE.txt` in package | Yes, with notice | Pulled in by WinUI; PackagePilot does not use WebView2 |
| Microsoft.Windows.SDK.BuildTools | 10.0.28000.3231 | Yes | Build | LicenseRef-Microsoft-WindowsSDK | URL only (aka.ms/WinSDKLicenseURL) | Build-only | makepri / makeappx tooling |
| Microsoft.Windows.SDK.BuildTools.MSIX | 1.7.251221100 | No | Build | LicenseRef-Microsoft-WindowsSDK | `sdk_license.txt` in package | Build-only | MSIX packaging targets |
| Microsoft.Windows.SDK.NET.Ref (Microsoft.Windows.SDK.NET.dll) | 10.0.19041.57 | Implicit (.NET SDK) | Ships | LicenseRef-Microsoft-WindowsSDK | URL only | Redistributable runtime projection; review recommended | Added automatically by the .NET SDK for `-windows10.0.x` target frameworks |
| Microsoft.NETCore.App runtime pack | 10.0.15 | Implicit | Ships (self-contained) | MIT | Yes: `LICENSE.TXT` and `THIRD-PARTY-NOTICES.TXT` in pack | Yes | Notices copied into `licenses/dotnet` |
| Microsoft.WindowsAppSDK.Runtime | 2.7.0 | DevHost flavour only | Never shipped | LicenseRef-Microsoft-WindowsAppSDK | Yes | n/a | Local UI verification only (see docs/DEVELOPMENT.md) |

## Tests (tests/*) – never distributed

| Package | Version | Licence | Notes |
|---|---|---|---|
| xunit.v3 (+ assert, common, core.mtp-v2, extensibility.core, mtp-v2, runner.common, runner.inproc.console) | 4.0.4 | Apache-2.0 | Test framework |
| xunit.analyzers | 2.4.0 | Apache-2.0 | |
| Microsoft.Testing.Platform (+ MSBuild, TrxReport.Abstractions) | 2.5.3 | MIT | Test host |
| Microsoft.Testing.Extensions.Telemetry | 2.5.3 | MIT | Test-host telemetry. Opt out with `TESTINGPLATFORM_TELEMETRY_OPTOUT=1` (set in CI). |
| Microsoft.ApplicationInsights | 2.23.0 | MIT | Transitive dependency of the telemetry extension |
| Microsoft.Bcl.AsyncInterfaces | 6.0.0 | MIT | |
| Microsoft.Win32.Registry | 5.0.0 | MIT | |
| System.Security.AccessControl | 6.0.1 | MIT | |

## Installers (installer/Msi, installer/Setup)

| Package | Version | Use | Licence | Notes |
|---|---|---|---|---|
| WixToolset.Sdk | 7.0.1 | Build (MSBuild SDK) | MS-RL source; binaries under the WiX Open Source Maintenance Fee EULA | EULA accepted by the project owner on 2026-12-08 (`AcceptEula` wix7). A fee applies only to users with revenue of at least US$10,000 a year from WiX use. |
| WixToolset.UI.wixext | 7.0.1 | Ships in the `.msi` (dialog definitions and their custom actions) | as above | Dialog pictures are PackagePilot's own (`tools/AssetGenerator`). |
| WixToolset.BootstrapperApplications.wixext | 7.0.1 | Ships in the setup `.exe` (Burn engine and standard bootstrapper application) | as above | MS-RL text and the v7.0.1 source link are in THIRD-PARTY-NOTICES.md and the release notes. |

## Build tools

| Tool | Version | Licence | Use |
|---|---|---|---|
| .NET SDK | 10.0.403 (global.json, roll-forward latestFeature) | MIT | Build |
| CycloneDX (.NET tool) | 6.3.1 | Apache-2.0 | SBOM generation (`dotnet-tools.json`) |
| tools/AssetGenerator (this repository) | – | Apache-2.0 | Generates original artwork using WPF (part of .NET) |

## External software used at run time but not distributed

| Software | Licence | How it is obtained | Controls |
|---|---|---|---|
| Microsoft Win32 Content Prep Tool 1.8.7 (IntuneWinAppUtil.exe) | Microsoft Software License Terms (proprietary; no redistribution, s.4(e)) | Downloaded by each user from github.com/microsoft/Microsoft-Win32-Content-Prep-Tool after accepting the licence in Settings | Pinned tag URL, pinned SHA-256 `C1BA45B5…E671F6`, Microsoft Authenticode signature required, re-verified before each build |
| Windows PowerShell 5.1 | Part of Windows | Present on target devices | Runs the generated scripts |

## Compliance status

- No GPL, AGPL, LGPL or MPL licence anywhere in the dependency graph. The installers (not the app) contain parts of the
- No non-commercial, field-of-use or source-available terms.
- Windows App SDK redistribution terms (s.3(b)(ii) end-user terms, s.3(b)(iii) indemnity) were accepted
  by the project owner on 2026-11-04. Legal review of the indemnity is recommended. See
  [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- `dotnet list package --vulnerable --include-transitive` on 2026-11-04 found no known-vulnerable
  packages. `Build-Release.ps1` writes the audit to `vulnerability-report.txt` with every build.
