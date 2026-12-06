# PackagePilot Intune lab: test plan

An end-to-end test of PackagePilot with real Intune deployments. Every package here was built by the PackagePilot app
itself (`New-IntuneLab.ps1` opens each project in the app and selects **Build**). The test apps are fictional
"Contoso" products made for this lab; nothing is downloaded from third parties.

## What you need

- An Intune tenant you can add Win32 apps to, and a **test device**: Windows 11, enrolled in Intune, with the
  Intune Management Extension (any device that has received a Win32 app or script has it).
- A **test user** signed in on that device, and a way to open an **elevated** PowerShell there (for the device
  script only).
- Don't use a production device. The packages install a test service and test apps, and I2 asks for a restart.

> [!NOTE]
> The Contoso test installer (`ContosoSetup-*.exe`) is not code-signed. If the device blocks unsigned executables
> (Smart App Control, or the Defender ASR rule for executables that don't meet a prevalence or age criterion), I1, I2
> and F1 can't run it. That isn't a PackagePilot fault, and the logs will say so. Use a test device without those
> blocks, or expect those three to fail.

## The packages

Each folder in `packages\<id>\<name>\` holds what PackagePilot built: the `.intunewin` file, the `Scripts` folder
(Install, Uninstall, Detect) and **`Intune settings.txt`**, which lists every value to enter in Intune.

| Id | Intune app name | What it tests |
|---|---|---|
| D1 | PPTest D1 Documents | Signed-in user's Documents (OneDrive redirection), awkward file names, nested folders, a 25 MB file, SHA-256 detection, uninstall keeps the user's own files |
| D2 | PPTest D2 Desktop | Signed-in user's Desktop with no subfolder, presence-only detection |
| D3 | PPTest D3 AppData | Signed-in user's roaming AppData with a subfolder |
| D4v1 | PPTest D4 ProgramData (1.0) | Fixed device folder `%ProgramData%`, SHA-256 detection |
| D4v2 | PPTest D4 ProgramData (2.0) | Upgrade: changed contents fail v1 detection, so v2 installs; supersedence |
| D6 | PPTest D6 Program Files | Fixed device folder `%ProgramFiles%` with a subfolder |
| I1 | PPTest I1 Contoso Viewer | EXE installer, installer log, supporting file, copy files, run command, start services, detection by installed app name and version, uninstall by name |
| I2 | PPTest I2 Contoso Viewer | Upgrade over I1: close running app, stop services, uninstall previous version, wait, delete leftover folder, a command allowed to fail, licence key (masked in logs), restart code 3010, detection by file version, run uninstaller |
| I3 | PPTest I3 Contoso MSI | MSI installer with verbose MSI log, detection and uninstall by product code |
| I4 | PPTest I4 PowerShell installer | `.ps1` installer, uninstall by name through a PowerShell uninstall command |
| I5 | PPTest I5 Batch installer | `.cmd` installer with supporting files, detection by file, batch uninstaller, never restart |
| F1 | PPTest F1 Expected failure | The installer fails with 1603: Intune must show **Failed**, and the log must say why |

## Adding each app in Intune

In the Intune admin center: **Apps > Windows > Add > Windows app (Win32)**, then for each package:

1. **App package file:** the `.intunewin` from its folder.
2. **App information:** name as in the table above (keep the `PPTest` names: the device script looks for them in
   the Intune logs). Publisher: anything.
3. **Program:** copy the install and uninstall commands from `Intune settings.txt`. Install behaviour **System**.
   Device restart behaviour **Determine behavior based on return codes**. Keep the default return codes
   (0 success, 1707 success, 3010 soft reboot, 1641 hard reboot, 1618 retry).
4. **Requirements:** 64-bit, minimum Windows 10 1607 (or what `Intune settings.txt` says).
5. **Detection rules:** *Use a custom detection script*, upload `Scripts\Detect.ps1` from the same folder. Run as
   32-bit: **No**. Enforce signature check: **No**.
6. **Assignments:** see the rounds below. Assign to a group that contains the **test device** (or the test user).

For **D4v2**, also open **Supersedence**, add D4v1 and set *Uninstall previous version* to **Yes**. For **I2**, no
supersedence: its own steps remove version 1.

## Round 1: install

1. Assign as **Required**: D1, D2, D3, D4v1, D6, I1, I3, I4, I5, F1.
2. On the device, sync: **Company Portal > Settings > Sync**, or restart the *Microsoft Intune Management Extension*
   service. Wait until Company Portal (or the Intune admin center) shows a result for each app, usually 5 to 30
   minutes. F1 should show **Failed**; everything else **Installed**.
3. Copy the `device-kit` folder to the device, open an elevated Windows PowerShell in it and run:

   ```powershell
   Set-ExecutionPolicy -Scope Process Bypass
   .\Test-PackagePilotDevice.ps1
   ```

4. Share the zip it names, `C:\Users\Public\Documents\PackagePilot-Lab\PackagePilot-Lab-Install-<time>.zip`.

## Round 2: upgrade

1. On the device, in the elevated PowerShell: `.\Test-PackagePilotDevice.ps1 -Prepare`. It starts Contoso Viewer
   (leave its window open) and creates two files the packages didn't install, for round 3.
2. Assign as **Required**: I2 and D4v2. Sync.
3. I2 returns 3010, so Intune asks for a restart. Watch the Contoso Viewer window close when I2 installs, then restart
   when asked.
4. Run `.\Test-PackagePilotDevice.ps1` again and share the new zip. I1 and D4v1 should now show **SUPERSEDED**.

## Round 3: uninstall

1. Change the assignment of D1, D2, D3, D4v2, D6, I2, I3, I4 and I5 to **Uninstall** (remove the Required one).
2. Sync and wait for the uninstalls to finish.
3. Run `.\Test-PackagePilotDevice.ps1 -Phase Uninstall` and share the zip.

## Optional extras

- **Nobody signed in:** assign a user-folder package (D2) while the device sits at the sign-in screen. The PackagePilot
  log shows exit code 1618 (Intune retries), then success once the user signs in.
- **OneDrive folder redirection:** if the test user's Documents and Desktop are redirected to OneDrive, D1 and D2 must
  land in the OneDrive folders. The report shows which folders were used.
- **Available install:** assign D2 as *Available* to the test user and install it from Company Portal.

## What the device script reports

For each package: **PASS**, **FAIL** (with the checks that failed), **BLOCKED** (Windows security refused to start the\ninstaller, see the note at the top), **NOT TESTED** (no sign Intune deployed it) or
**SUPERSEDED**. It runs each package's own `Detect.ps1` (the script Intune runs), then checks files, services, MSI
state, registry values and what the PackagePilot logs say. The zip contains:

- `report.md` and `results.json`: the verdicts and every check;
- `logs\`: the PackagePilot logs (`PackagePilot_<name>_Install.log`, `_Uninstall.log`, `_Installer.log`) and the Intune
  Management Extension logs;
- `intune-win32apps-registry.json`: the result Intune itself recorded for each Win32 app;
- security-events.json: Defender, App Control and AppLocker events about the test files from the last 7 days;
- device facts: Windows version, Intune agent version, restart pending, the user's folder locations, the state of the
  Defender prevalence rule and Smart App Control.

E-mail addresses, the device name, the user name and the organisation name in OneDrive paths are redacted.
Object IDs (GUIDs) are kept because they identify the apps. Look through the zip before you share it.

## Rebuilding the lab

```powershell
./build/Install-DevHost.ps1                    # or ./build/Start-DevHost.ps1 -NoStart
./tests/IntuneLab/New-IntuneLab.ps1            # all scenarios
./tests/IntuneLab/New-IntuneLab.ps1 -Only I2   # one scenario
```

It needs Microsoft's Win32 Content Prep Tool: download it once in PackagePilot's **Settings** (after accepting
Microsoft's licence), or pass `-ToolPath`. Output goes to `artifacts\intune-lab\` (git-ignored).
