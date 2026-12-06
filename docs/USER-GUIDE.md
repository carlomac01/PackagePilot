# PackagePilot user guide

## Installing

### Portable ZIP

1. Download `PackagePilot-<version>-win-x64-portable.zip` (or `win-arm64` for ARM devices).
2. Check the SHA-256 against `SHA256SUMS.txt`, then extract the ZIP to a folder you own, for example
   `%LOCALAPPDATA%\Programs\PackagePilot`.
3. Run `PackagePilot.exe`. Nothing else needs to be installed.

To uninstall, delete the folder. To remove settings and logs too, delete `%LOCALAPPDATA%\PackagePilot`.

### MSIX

Install a publisher-signed `.msix` by double-clicking it, or with
`Add-AppxPackage .\PackagePilot-<version>-win-x64.msix`. Remove it from **Settings > Apps**.

> Some organisations block unsigned or unknown executables. Use releases signed by the publisher, and
> follow your IT department's software approval process.

## First-time setup: the Content Prep Tool

PackagePilot creates `.intunewin` files with Microsoft's **Win32 Content Prep Tool**. Microsoft licenses
the tool separately, so PackagePilot does not include it.

1. Open **Settings** (bottom left).
2. Select **Read the Microsoft licence terms**. If you agree, tick **I have read and accept…**
3. Select **Download from Microsoft**. PackagePilot downloads release 1.8.7 from Microsoft's GitHub
   repository and checks its SHA-256 hash and Microsoft signature. The status changes to **Ready**.

Already have the tool? Select **Use a copy I already have…**. PackagePilot copies it into its private
folder, but only if it carries a valid Microsoft signature.

## Distributing files

Use **Distribute files** (left menu) to copy files and folders to each device.

1. **Application.** Enter a *Name*, for example `Contoso Templates`. Letters, numbers, spaces and
   `- _ . ( ) +` are allowed. *Version* and *Publisher* are optional and appear in the summary.
2. **Content.** Select **Add files** or **Add folder**, or drag items onto the list. Folders are copied
   with everything inside them. Links and junctions are skipped. Remove items with the bin button or the
   Delete key.
3. **Destination on each device.**
   - *The signed-in user's folder.* Choose Desktop, Documents, Downloads, Pictures, Music, Videos,
     AppData or the profile folder, and optionally a subfolder such as `Contoso\Templates`.
     The script runs as SYSTEM and finds the signed-in user at install time. It reads their real profile folder and any OneDrive redirection, so it never guesses `C:\Users\<name>`. If nobody is signed in, it returns `1618` and Intune retries later. **Intune install behavior: System.**
   - *A fixed location on the device.* Enter a path such as `%ProgramFiles%\Contoso` or use **Presets**.
     Supported variables: `%ProgramFiles%`, `%ProgramFiles(x86)%`, `%ProgramW6432%`, `%ProgramData%`,
     `%PUBLIC%`, `%ALLUSERSPROFILE%`, `%SystemDrive%`, `%CommonProgramFiles%`,
     `%CommonProgramFiles(x86)%`. **Intune install behavior: System.**
4. **Detection and output.** Turn on *Verify file contents* to make detection compare SHA-256 hashes, so
   Intune reinstalls when a newer package changes file contents. Choose the output folder.
5. Select **Build package** (Ctrl+B).

The output folder then contains `<Name>\<Name>.intunewin`, `Scripts\Install.ps1`, `Scripts\Uninstall.ps1`,
`Scripts\Detect.ps1` and `Intune settings.txt`.

Use **Save** (Ctrl+S) to store the definition as a `.pkgpilot` file. Reopen it later with **Open**
(Ctrl+O) to repackage a new version.

## Installing an app (wrapping an installer)

Use **Install app** (left menu) when the package should run a setup program rather than copy files.
Everything runs as SYSTEM through the Intune Management Extension.

1. **Installer.** Paste the installer's path, drop it on the card or select **Browse…**. Supported: `.exe`,
   `.msi`, `.ps1`, `.cmd` and `.bat`. PackagePilot reads the file without running it. It shows the setup
   technology (Windows Installer, NSIS, Inno Setup, InstallShield or WiX Burn), the product name, version
   and publisher, and whether the file is validly signed. It then suggests silent switches, for example
   `/S` for NSIS or `/qn /norestart` for MSI, and fills in the name, detection and uninstall fields.
   Fields you have typed yourself are never overwritten.
2. **Installer arguments.** Use **Insert** to add placeholders:
   - `{Package}` is the folder on the device that holds the installer and your supporting files.
   - `{LicenseKey}` is the licence key you enter further down.
   - `{InstallerLog}` is a log file in the Intune logs folder.
   - `{LogFolder}` is that folder itself.
   Machine variables such as `%ProgramFiles%` are expanded too. For MSI packages you can turn on a verbose
   Windows Installer log.
3. **Supporting files** (optional). Add configuration files, keys or transforms, for example
   `config.json`. Refer to them as `{Package}\config.json`.
4. **Before the installer** and **After the installer.** Add steps with **Add step**. They run in order,
   and the arrows reorder them. **Replace previous version** adds the usual pair: force-close the app,
   then uninstall the old version.

   | Step | What it does |
   |---|---|
   | Force-close apps | Ends processes by name (`fabrikam*`; `.exe` is optional) |
   | Stop services | Stops services. If one will not stop, it ends that service's own process (never a shared `svchost.exe`). One that cannot be stopped does not stop the others. |
   | Uninstall previous version | Finds apps in *Apps & features* by name (`*` allowed) and runs their uninstaller silently. MSI products are removed with `msiexec /x`; your arguments are added to other uninstallers. |
   | Run an uninstaller | Runs a specific uninstaller, such as `%ProgramFiles%\Fabrikam\uninstall.exe /S /ClearConfig`, if it exists. Success exit codes default to `0, 3010, 1641`; you can set your own. |
   | Delete folders | Removes leftovers such as `%ProgramFiles%\Fabrikam`. Drive roots, `Program Files`, `ProgramData`, `Users`, user profiles and the Windows folder are refused. Links inside are removed, never followed. |
   | Run a command | Runs a program, for example `%ProgramFiles%\Fabrikam\fabrikam-cli.exe` with `config import "{Package}\config.json"`. Windows tools such as `msiexec.exe`, `cmd.exe`, `reg.exe` and `sc.exe` can be given by name. Only exit code `0` counts as success unless you set **Success exit codes** (for example `0, 3010` for a setup that can ask for a restart). |
   | Copy package files | Copies a supporting file or folder to a folder on the device. Enter `*` to copy everything in the package (installer and supporting files), or tick **Copy what is inside the folder** to copy a folder's contents rather than the folder itself. |
   | Start services | Starts services that are stopped, for example `*Adobe*`. Running and disabled services are left alone, and a name that matches nothing is only noted. If one service will not start, the others are still started and the step then reports the failure. |
   | Restart services | Restarts running services and starts stopped ones (disabled ones are skipped). Each service is handled on its own. |
   | Wait | Pauses for 1–600 seconds |

   Each step can **carry on if it fails**. Otherwise a failing step stops the installation and Intune
   reports it as failed.
5. **Restart, licence and logs.**
   - *Device restart.* Choose one: follow the installer (pass on 3010 or 1641), never restart, ask
     Intune for a soft restart (3010), or force a restart (1641).
   - *Installer success codes.* The default is `0, 3010, 1641`.
   - *Licence key.* See the note below.
6. **Detection.** Choose one method:
   - an installed app by name, optionally at a minimum version;
   - a file, optionally at a minimum file version;
   - an MSI product code.
7. **Uninstall.** Choose what `Uninstall.ps1` does: use the app's registered uninstaller (found by name),
   run a specific uninstaller, or remove an MSI product code. Optionally force-close apps first.
8. **Review.** The review card shows:
   - the packaged files, and every step in plain language;
   - the detection rule and the uninstall action;
   - the three generated scripts, under **Install.ps1**, **Detect.ps1** and **Uninstall.ps1**.

   The scripts update as you type. Select **Build app package** (Ctrl+B). A confirmation lists what will
   be packaged before anything is built.

The output folder contains `<Name>.intunewin`, `Scripts\` (Install, Uninstall and Detect) and
`Intune settings.txt`. That file includes the device restart behavior and return codes to enter in Intune.

Use **Save** (Ctrl+S) to store the app as a `.pkgapp` file. Later, open it with **Open** (Ctrl+O) or by
double-clicking the file to repackage a new version: choose the new installer, check the review and build.
**New** (Ctrl+N) clears the page. The licence key is never saved. When you open a file that used one,
PackagePilot asks you to enter it again and will not build until you do.

> **Licence keys.** The key is written in plain text into the `Install.ps1` inside the package. Intune
> administrators can read it, and so can anyone who can read the device's Intune cache while the app
> installs. PackagePilot never saves the key anywhere else. The key is masked:
> - in the logs the script writes on devices;
> - in the previews and copied scripts;
> - in the `Scripts\` copies saved next to the package.
>
> Only use keys you are allowed to distribute this way.

**Example: a fictional app, Fabrikam.** Choose the Fabrikam setup (NSIS, so `/S`), add `/NoDesktopIcon`, and
add your configuration JSON and licence file as supporting files. Then set up these steps:

- **Before the installer:** force-close `fabrikam*`; run `%ProgramFiles%\Fabrikam\uninstall.exe /S /ClearConfig`;
  delete `%ProgramFiles%\Fabrikam` and `%ProgramData%\Fabrikam`.
- **After the installer:** force-close `fabrikam*`; run
  `%ProgramFiles%\Fabrikam\fabrikam-cli.exe config import "{Package}\<config>.json"`; run
  `fabrikam-cli.exe license import "{Package}\<licence>.lic"`; wait 3 seconds; restart `FabrikamService`.
- **Detection:** installed app `Fabrikam*`, minimum version 4.10.0.0.

## Extracting an existing package

Use **Extract package** (left menu) to see what is inside a `.intunewin` file or to recover its files.

1. Select **Browse…** and choose the `.intunewin` file. You can also drag it onto the page or paste its path.
   PackagePilot shows the setup file, size and the Content Prep Tool version that created it.
2. Choose the **Destination** folder. By default PackagePilot creates a subfolder named after the
   package; untick that option to extract straight into the chosen folder.
3. Select **Extract package**. When it finishes, select **Open folder**.

Before writing anything, PackagePilot checks the package's built-in integrity code and content digest.
A damaged or modified package is rejected. Packages that try to place files outside the destination,
for example with `..\` paths, are also rejected. If the destination already has files, PackagePilot asks
first: files with the same name are replaced and other files are kept. If extraction fails or is cancelled,
no new destination folder is left behind.

## Adding the app in Intune

In the Microsoft Intune admin center, go to **Apps > Windows > Add > Windows app (Win32)**:

| Page | Setting | Value |
|---|---|---|
| App package file | File | `<Name>.intunewin` |
| Program | Install command | `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install.ps1` |
| Program | Uninstall command | `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Uninstall.ps1` |
| Program | Install behavior | **System** (always; scripts never run as the user) |
| Detection rules | Rules format | Use a custom detection script, then upload `Scripts\Detect.ps1` |
| Detection rules | Run script as 32-bit process on 64-bit clients | No |
| Detection rules | Enforce script signature check | No, unless you have signed the scripts |

Return codes: `0` means success and `1` means failure. User-folder packages also return `1618`, which Intune treats as "retry" (it is one of Intune's default return codes).

## Troubleshooting

| Symptom | What to check |
|---|---|
| "Content Prep Tool required" | Complete the first-time setup in Settings. |
| "Signature check failed" | The tool file was changed or replaced. Select **Download from Microsoft** again. |
| Download fails | Internet access to `github.com` and `raw.githubusercontent.com`, or a proxy that inspects HTTPS. |
| Install fails on devices | Device log: `%ProgramData%\Microsoft\IntuneManagementExtension\Logs\PackagePilot_<Name>_Install.log`. |
| Installer step fails | `PackagePilot_<Name>_Install.log` lists every step, the exact command (licence key masked) and each exit code. MSI packages also write `_Installer.log`. |
| Log says "Windows refused to start …" | A device security feature blocked the installer or a step's program: a Microsoft Defender attack surface reduction rule (often the one for new, unsigned programs), Smart App Control, App Control for Business or AppLocker. The log line names the Event Viewer logs that show which. Sign the installer, or ask your security team for an exclusion. |
| User-folder package shows "retry" or stays pending | Exit code 1618 means nobody was signed in. Intune retries automatically; it installs once a user is signed in. |
| Shared devices | User-folder packages deploy to whoever is signed in at the time. Detection checks that user, so Intune installs again when a different user signs in and the app is re-evaluated. |
| Scripts blocked by App Control / Constrained Language Mode | Sign the generated scripts with your organisation's code-signing certificate. |
| App problems | **Settings > Open logs folder** and attach the latest log to your report. |

## Keyboard shortcuts

| Keys | Action |
|---|---|
| Ctrl+N | New package |
| Ctrl+O | Open package |
| Ctrl+S / Ctrl+Shift+S | Save / Save as |
| Ctrl+B | Build the package on the current page |
| Delete | Remove the selected content (when the list has focus) |
