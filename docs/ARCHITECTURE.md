# Architecture

## Overview

PackagePilot is a single-user Windows desktop application in three layers. Dependencies point inward
only:

```
PackagePilot.App            WinUI 3 views, window, Windows-specific UI services (pickers, dialogs, clipboard)
      │
PackagePilot.Presentation   View models (MVVM, CommunityToolkit.Mvvm) and UI service interfaces
      │
PackagePilot.Core           Domain model, validation, script generation, payload staging,
                            Content Prep Tool management, packaging, settings, projects, logging
```

- **Core** has no UI dependencies and holds every business rule. It is covered by unit and integration
  tests.
- **Presentation** is UI-framework-agnostic. View models talk to the UI through `IDialogService`,
  `IShellService`, `IClipboardService`, `IThemeService` and `INavigationService`, so they are unit-tested
  with fakes.
- **App** is the composition root (`App.xaml.cs`, Microsoft.Extensions.DependencyInjection), plus XAML
  views and thin service implementations.

## Technology

| Concern | Choice | Rationale |
|---|---|---|
| Runtime | .NET 10 (LTS) | Latest supported LTS |
| UI | WinUI 3 / Windows App SDK 2.7 | Preferred stack for new Windows 11 apps; native Fluent controls (NavigationView, InfoBar, Mica) |
| MVVM | CommunityToolkit.Mvvm 8.4 | MIT, source-generated, no reflection |
| DI / logging | Microsoft.Extensions.* | MIT, standard |
| Tests | xUnit v3 on Microsoft.Testing.Platform; UI Automation | Apache-2.0; UIA is built into Windows |
| Packaging | Self-contained portable ZIP + MSIX | MSIX is preferred for managed installs; the ZIP needs no certificate trust |

## Packaging pipeline

`PackageBuilder.BuildAsync` runs these steps:

1. **Validate** the definition and output folder (`PackageValidator`).
2. **Verify the tool.** It must exist and carry a valid Microsoft signature (`ContentPrepToolService`,
   `AuthenticodeVerifier` using WinVerifyTrust).
3. **Stage** the content into `%LOCALAPPDATA%\PackagePilot\Work\<id>\Source\Payload` (`PayloadStager`).
   Links and junctions are skipped and recorded. The exact file list (and SHA-256 hashes, if needed) forms
   the `PayloadManifest`.
4. **Generate** `Install.ps1` and `Uninstall.ps1` into `Source`, and `Detect.ps1` separately
   (`ScriptGenerator`). Scripts are UTF-8 with BOM for Windows PowerShell 5.1.
5. **Package.** The signature is re-verified, then `IntuneWinAppUtil.exe -c Source -s Source\Install.ps1
   -o Out -q` runs without a shell, with standard input closed. The output is checked to be a zip
   containing `IntuneWinPackage/Metadata/Detection.xml`.
6. **Publish** to `<output>\<Name>\`: `<Name>.intunewin`, `Scripts\*.ps1` and `Intune settings.txt`.
7. **Clean up.** The work folder is always deleted. Stale folders from crashes are removed at start-up.

## Install-app pipeline

`Core/Installation` wraps an installer instead of copying files:

- `InstallerInspector` reads an installer without running it. It uses the version resource, markers in the
  first 4 MB (WiX Burn, Inno Setup, NSIS, InstallShield), and the MSI Property table through the read-only
  Windows Installer automation interface. From these it suggests silent switches.
- `AppInstallValidator` validates every value, including each step by kind, placeholders, protected
  folders and exit codes.
- `AppInstallScriptGenerator` writes `Install.ps1` (steps before, installer, steps after, exit code by
  restart behaviour), `Uninstall.ps1` and `Detect.ps1`. It reuses the shared preamble and logging from
  `ScriptGenerator`. Every value is a quoted literal, expanded at run time by `Expand-PackageValue`: first
  the placeholders, then machine environment variables, and the licence key last so its characters are
  never expanded. `Preview` produces display copies with the licence key hidden.
- `AppPackageBuilder` stages `Files\<installer + supporting items>`, writes the two scripts beside them and
  runs the shared `IntunewinPackager` (also used by `PackageBuilder`). It publishes the package,
  key-hidden script copies and `Intune settings.txt`.

`AppProjectSerializer` saves and loads `*.pkgapp` definitions (source-generated JSON, schema 1). It
never writes the licence key, only a `UsesLicenseKey` flag. Loading caps size, steps and files, range-checks
enums and reports missing files. The loaded values go through `AppInstallValidator` like typed ones.

The Install app page (`InstallAppViewModel`, `InstallAppPage`) regenerates the review list and the
script previews on every change. Building always goes through a confirmation that summarises the package.

## Extraction pipeline

`IntunewinExtractor` opens existing `.intunewin` files. The format follows Microsoft Graph's documented
`fileEncryptionInfo` resource (profile `ProfileVersion1`, SHA-256 digest, 16-byte IV, 32-byte MAC over IV and
ciphertext). The byte layout was confirmed against packages produced by the Content Prep Tool. Nothing in
Microsoft's tool was decompiled or disassembled.

```
.intunewin (zip)
├── IntuneWinPackage/Metadata/Detection.xml          keys, IV, MAC, digest, setup file, sizes
└── IntuneWinPackage/Contents/IntunePackage.intunewin
        [HMAC-SHA256 32 bytes][IV 16 bytes][AES-256-CBC (PKCS7) ciphertext of a zip]
```

1. **Read metadata.** Size-capped; parsed with DTDs prohibited and no XML resolver; profile, algorithm and key
   lengths are checked.
2. **Verify the MAC** over IV and ciphertext with a constant-time comparison, before anything is decrypted.
3. **Decrypt** to a private work file, enforcing the declared size, and verify the SHA-256 digest.
4. **Plan the extraction.** Every entry path is validated before any file is written. Both `/` and `\` are
   accepted, because the tool writes backslashes. Rooted paths, drive letters, `.`/`..` and names Windows
   cannot represent are rejected. Entry count is capped and free space checked.
5. **Extract** into a staging folder next to the destination and rename it into place at the end. When
   extracting into an existing folder, writing through existing junctions or links is refused.
6. **Clean up** the work folder and staging folder in every case.

## Generated scripts

Each script has the same preamble: StrictMode, stop on error, and a relaunch in 64-bit PowerShell if
started from a 32-bit host. That way `%ProgramFiles%` resolves to the native folder.

| Script | Behaviour |
|---|---|
| Install | Resolves the destination, creates folders, copies each manifest file from `Payload`, logs, and exits 0 or 1. |
| Uninstall | Deletes only the manifest files, removes empty package folders deepest-first, then removes empty destination folders the package created. User-added files are never deleted. |
| Detect | Exits 0 and writes to STDOUT only if every top-level item and every file exists (and, in hash mode, every SHA-256 matches). Errors go to STDERR with exit code 1. |

Every package uses the Intune install behavior **System**. Organisations often block standard users from
PowerShell, for example with AppLocker, so generated scripts never depend on running as the user.

Destination resolution:
- **User folder.** Resolved at install time while the script runs as SYSTEM:
  1. The signed-in user is the console user (`Win32_ComputerSystem.UserName`) matched to the owner of an
     `explorer.exe` process. If there is no console user, for example in a remote session, the owner of
     `explorer.exe` is used. The match is by SID.
  2. The profile folder is read from `HKLM\...\ProfileList\<SID>\ProfileImagePath`, never guessed as
     `C:\Users\<name>`.
  3. The known folder is read from the user's own loaded hive, `HKU\<SID>\...\User Shell Folders`, with
     `%USERPROFILE%` expanded to *their* profile. This honours OneDrive Known Folder Move. It falls back to
     the default location under the profile.
  4. If nobody is signed in, install and uninstall exit with **1618**, an Intune default "retry" code, and
     detection reports "not installed". Exiting 0 would make Intune record success with nothing deployed.
- **Fixed path.** `[Environment]::ExpandEnvironmentVariables` over an allow-list of machine-wide
  variables.

## Key decisions

| Decision | Alternatives considered | Reason |
|---|---|---|
| Call Microsoft's Content Prep Tool instead of writing the `.intunewin` format | Reimplementing the encrypted format | The tool is authoritative. The tool's licence prohibits reverse engineering, and reimplementing the format from third-party descriptions carries IP and correctness risk. |
| Implement `.intunewin` *extraction* natively | Asking users for a third-party decoder | Microsoft's tool cannot extract. The format is documented in Microsoft Graph and verified against real output, and reading packages needs no reverse engineering. Packaging still uses Microsoft's tool. |
| Download the tool on demand and never bundle it | Bundling | Microsoft licence s.4(e) prohibits redistribution |
| Pin the release URL and SHA-256, and require a Microsoft signature | Trusting GitHub HTTPS alone | Protects against a moved tag or tampered content |
| All packages install as SYSTEM; user folders resolved for the signed-in user | User install context | Standard users are often blocked from PowerShell by AppLocker, so user-context scripts fail. Running as SYSTEM is made robust for user folders: SID-based profile lookup, OneDrive redirection, 1618 retry when nobody is signed in. |
| Uninstall removes only deployed files | Deleting whole folders | Avoids destroying user data in shared folders |
| Unpackaged, self-contained Windows App SDK for the portable build | Framework-dependent | No runtime installation needed on the user's machine |
| `ResourceManagerRequested` supplies the app's own PRI | Default lookup | Robust if the exe is renamed or hosted by `dotnet.exe` (DevHost flavour) |

## Data locations

| Path | Contents |
|---|---|
| `%LOCALAPPDATA%\PackagePilot\settings.json` | Settings |
| `%LOCALAPPDATA%\PackagePilot\Tools\IntuneWinAppUtil.exe` | Verified Content Prep Tool |
| `%LOCALAPPDATA%\PackagePilot\Work\` | Temporary staging (deleted after each build) |
| `%LOCALAPPDATA%\PackagePilot\Logs\` | Daily log files, 14-day retention |

Setting `PACKAGEPILOT_DATA_DIR` to an absolute path relocates this folder. The UI tests use it for
isolation.

## Error handling and logging

- Expected failures (validation, tool verification, I/O) raise typed exceptions. These are
  `PackageBuildException`, `ToolVerificationException` and `ProjectFormatException`, and view models
  turn them into InfoBar messages.
- Unexpected exceptions are caught centrally in `App` (XAML, AppDomain and unobserved tasks), logged at
  Critical level, and reported in a dialog.
- Logging uses source-generated `[LoggerMessage]` methods and a minimal daily rolling file provider. Logs
  contain paths and error details, never file contents or credentials.
