# Development guide

## Prerequisites

- Windows 11 (x64 or ARM64)
- .NET SDK 10.0.403 or a later 10.0 feature band (`global.json`)
- Optional: Visual Studio 2026 with the *WinUI application development* workload, for the XAML designer
  and debugging

All other tools (Windows SDK build tools, MSIX tooling, CycloneDX) come from NuGet or the local tool
manifest (`dotnet tool restore`).

## Repository layout

| Path | Contents |
|---|---|
| `src/PackagePilot.Core` | Business logic (no UI) |
| `src/PackagePilot.Presentation` | View models and UI service interfaces |
| `src/PackagePilot.App` | WinUI 3 app (views, services, assets, MSIX manifest) |
| `tests/PackagePilot.Tests` | Unit and integration tests (Core and Presentation) |
| `tests/PackagePilot.UiTests` | UI Automation end-to-end tests |
| `tools/AssetGenerator` | Generates the original icon and tile artwork |
| `build/` | Release, DevHost and inventory scripts |
| `installer/` | Signing and installation helpers |
| `docs/` | Documentation and README images |

## Build and test

```powershell
dotnet build PackagePilot.slnx
dotnet test --project tests/PackagePilot.Tests
```

Warnings are treated as errors, with .NET analyzers at `latest-recommended`.

### End-to-end tests with the real Content Prep Tool

Some tests run the genuine Microsoft tool when it is available. They look at the
`PACKAGEPILOT_TEST_TOOL` environment variable, then at the tool installed by PackagePilot in
`%LOCALAPPDATA%\PackagePilot\Tools`. Without the tool, those tests are skipped and say so.

### Windows setups that block new executables

Some Windows protections, such as Smart App Control or an application control rule for low-prevalence
executables, block freshly built, unsigned `.exe` files, including the test host and `PackagePilot.exe`, with
"Access is denied". Do not turn the protection off. Instead:

```powershell
# Unit tests: run the test assembly through the signed dotnet host
dotnet build tests/PackagePilot.Tests
dotnet exec tests/PackagePilot.Tests/bin/Debug/net10.0-windows10.0.19041.0/PackagePilot.Tests.dll

# App: build and start the framework-dependent "DevHost" flavour through dotnet.exe
./build/Start-DevHost.ps1
```

To use the app day to day on such a setup, install the DevHost flavour for your account with a Start
menu shortcut named "PackagePilot". Remove it with `-Uninstall`.

```powershell
./build/Install-DevHost.ps1
```

This installs to `%LOCALAPPDATA%\Programs\PackagePilot-DevHost` and the shortcut launches it through
`dotnet.exe`. This route is for your own development builds only; distribute signed release builds to others.

The **DevHost** flavour (`-p:DevHostBuild=true`) is for local use only and is never shipped:

- It is framework-dependent on the installed Windows App Runtime. By default it pins version 2.6.4;
  change it with `-WindowsAppSdkVersion`.
- It builds into `artifacts/devhost`, separate from normal output.
- The UI and logic are identical to the release flavour. Only deployment differs.

### UI automation tests

```powershell
./build/Start-DevHost.ps1 -NoStart
dotnet build tests/PackagePilot.UiTests
$env:PACKAGEPILOT_TEST_TOOL = '<path to IntuneWinAppUtil.exe>'   # optional: enables the end-to-end build test
dotnet exec tests/PackagePilot.UiTests/bin/Debug/net10.0-windows10.0.19041.0/PackagePilot.UiTests.dll
```

Each test starts the app with an isolated data folder (`PACKAGEPILOT_DATA_DIR`) and saves screenshots to
`artifacts/ui-screenshots`. Set `PACKAGEPILOT_UI_NETWORK=1` to include the live tool download test. The
tests need an interactive desktop session.

## Release

```powershell
./build/Build-Release.ps1                 # add -UseDotnetHost where Windows blocks new executables (above)
```

The script builds and tests, audits dependencies for known vulnerabilities, and publishes self-contained
builds for win-x64 and win-arm64. It then creates portable ZIPs and unsigned MSIX packages, a CycloneDX
SBOM and `SHA256SUMS.txt` in `artifacts/release`. Sign the artifacts with the project owner's production
certificate before publishing them; see [installer/README.md](../installer/README.md).

Where Windows blocks new executables, it can also block reading the newly built native executable for the
device's own architecture. For example, on an ARM64 device the win-arm64 `PackagePilot.exe` can't be zipped.
There, run `-RuntimeIdentifiers win-x64` and produce the other architecture in CI.

Before each public release, check that DEPENDENCIES.md and THIRD-PARTY-NOTICES.md match the SBOM, and update
CHANGELOG.md.

## Regenerating artwork

```powershell
dotnet run --project tools/AssetGenerator -- src/PackagePilot.App/Assets
```

The icon is drawn in code in the same palette as the README artwork (`docs/images/src/theme.css`).

### README pictures

```powershell
./build/Start-DevHost.ps1 -NoStart
./build/Capture-Screenshots.ps1    # drives the app over neutral Contoso demo content; needs the desktop
./build/Render-ReadmeArt.ps1       # frames the screenshots with Microsoft Edge (headless)
```

`Capture-Screenshots.ps1` works in `C:\Users\Public\Documents\PackagePilot demo`, so no user name appears in the
pictures, and deletes the demo folder afterwards. Without the Content Prep Tool the screenshots start below the "tool
required" banner; pass `-ToolPath` to capture whole pages. `Render-ReadmeArt.ps1` loads two Google Fonts (SIL Open
Font License) while rendering; the PNGs contain only the rendered text.

## Coding conventions

- Nullable reference types on. File-scoped namespaces. Apache-2.0 SPDX header in every source file.
- Business logic goes in Core, with tests. View models must not reference WinUI types.
- User-supplied values in generated PowerShell must go through `PowerShellLiteral.Quote` and
  `PackageValidator`.
- Start processes with `ArgumentList` and never with a shell.
- Use `[LoggerMessage]` source-generated logging. Never log file contents or secrets.
