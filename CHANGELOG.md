# Changelog

All notable changes are documented here. The format follows [Keep a Changelog](https://keepachangelog.com/en-AU/1.1.0/)
and versions follow [Semantic Versioning](https://semver.org/).

## [1.0.0] – 2026-12-08

First release.

### Known limitations
- The installers are not code-signed yet, so Windows SmartScreen may warn before installing. Each comes with a
  SHA-256 checksum and GitHub build provenance. The MSIX will follow once a production signing certificate is in place.
- Tested on a real Intune-managed device (Windows 11, ARM64): file distribution, MSI, PowerShell and batch
  installers, steps before and after the installer, the licence key, failure reporting and uninstall. Not yet
  tested on a device: `.exe` installers (covered by automated tests with test installers) and Intune supersedence.

### Added
- Installers for x64 and ARM64: a setup `.exe` and an `.msi`. Both install for the current user without administrator
  rights, add a Start menu shortcut and an Installed apps entry, and upgrade earlier versions in place.
- Install app steps for scenarios such as Adobe Creative Cloud and Acrobat:
  - **Start services**: starts only stopped services, skipping running and disabled ones.
  - Service steps handle each service on its own and report all failures at the end.
  - **Success exit codes** per command and uninstaller step, so a second setup can return 3010.
  - **Copy package files** can copy everything in the package (`*`) or a folder's contents.
- **Install app** page for wrapping installers (.exe, .msi, .ps1, .cmd, .bat) in an `.intunewin`:
  - reads the installer without running it: setup technology (MSI, NSIS, Inno Setup, InstallShield, WiX
    Burn), product details, MSI product code and signature, and suggests silent switches;
  - ordered steps before and after the installer: force-close apps, stop services (ending a stuck
    service's own process), uninstall previous versions by name, run an uninstaller, delete folders (with
    guards against system folders), run commands, copy package files, restart services, wait;
  - device restart handling (follow the installer, never, soft 3010 or hard 1641), success exit codes,
    an optional licence key (masked in logs, previews and saved script copies), installer logging;
  - detection by installed app name and minimum version, file and file version, or MSI product code;
  - uninstall through the registered uninstaller, a specific uninstaller or an MSI product code;
  - a review panel listing the packaged files and every step in plain language, live previews of
    `Install.ps1`, `Detect.ps1` and `Uninstall.ps1`, and a confirmation before building.
- Install app definitions can be saved and reopened (`*.pkgapp`, Ctrl+N/O/S, "Open with" and the MSIX file
  association). Licence keys are never written to the file; reopening asks for the key again and building is
  blocked until it is entered.
- **Distribute files** page for copying files and folders to every device.
- **Extract package** page: open an existing `.intunewin`, see its setup file, size and tool version, and
  extract its original files to a chosen folder. It verifies the integrity code and content digest, and
  is protected against path traversal, links and oversized content.
- In-app document viewer for the licence, notice, third-party notices, dependencies and privacy statement.
  It shows formatted headings, tables, lists and links in light and dark themes.
- Installed apps registration (version, publisher, install date, Uninstall) for the per-user installer.
- WinUI 3 desktop app with Windows 11 Fluent design, Mica, light and dark themes, keyboard accelerators and
  screen-reader labels.
- Content list with file and folder pickers, drag and drop, size summary, and safe skipping of links and
  junctions.
- Destinations: the signed-in user's known folders or fixed device paths with an allow-list of environment
  variables. All packages install as SYSTEM (standard users are often blocked from PowerShell). User-folder
  packages find the signed-in user from SYSTEM, look up their real profile folder and honour OneDrive folder
  redirection; they return 1618 (retry) when nobody is signed in and never guess `C:\Users\<name>`.
- Generated `Install.ps1`, `Uninstall.ps1` (removes only deployed files) and `Detect.ps1` (presence or
  SHA-256 detection of **every** deployed file) for Windows PowerShell 5.1, with 64-bit relaunch and logging.
- Packaging with the Microsoft Win32 Content Prep Tool. The tool is downloaded on request with a pinned
  hash and signature verification, and is never bundled.
- `Intune settings.txt` summary with every value to enter in Intune.
- Save and open package definitions (`*.pkgpilot`).
- Settings for theme, default output folder and the Content Prep Tool; About page with licences and
  disclaimer.

### Security
- All working data lives in `%LOCALAPPDATA%\PackagePilot`, never in shared folders such as `C:\Users\Public`
  (writable by every user).
- Injection-safe PowerShell generation, input validation, and process execution without a shell.
- When Windows refuses to start an installer or a step's program (for example a Defender attack surface
  reduction rule, Smart App Control, App Control for Business or AppLocker), the device log says so and names the
  Event Viewer logs that show which feature blocked it.

[1.0.0]: https://github.com/carlomac01/PackagePilot/releases/tag/v1.0.0
