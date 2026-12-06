# Privacy statement

PackagePilot is a desktop application that runs entirely on your computer.

## What PackagePilot collects

**Nothing is sent to the PackagePilot project or to anyone else.** PackagePilot has no telemetry, no
analytics, no crash reporting service and no user account.

## Network access

PackagePilot connects to the internet only when you choose **Download from Microsoft** in Settings. It then
downloads the Microsoft Win32 Content Prep Tool from `github.com` (Microsoft's repository). That request
is handled by GitHub and Microsoft under their own privacy statements. PackagePilot sends only a standard
HTTPS request with the user agent `PackagePilot/<version>`.

## Data stored on your computer

| Data | Location | Retention |
|---|---|---|
| Settings (theme, default output folder, licence acknowledgement) | `%LOCALAPPDATA%\PackagePilot\settings.json` | Until you delete it |
| Content Prep Tool | `%LOCALAPPDATA%\PackagePilot\Tools` | Until you delete it |
| Temporary staging copies of your content during a build | `%LOCALAPPDATA%\PackagePilot\Work` | Deleted after each build; leftovers are removed on the next start |
| Diagnostic logs (file paths, errors; no file contents) | `%LOCALAPPDATA%\PackagePilot\Logs` | Deleted automatically after 14 days |
| Project files you save (`*.pkgpilot`, `*.pkgapp`) and packages you build. They contain file paths, names, commands and settings; `*.pkgapp` files never contain the licence key. | Folders you choose | Under your control |

Log files and project files contain local file paths, which may include your Windows user name. They
stay on your computer unless you share them.

To remove all PackagePilot data, uninstall the app and delete `%LOCALAPPDATA%\PackagePilot`.

## Third-party software

- **Microsoft Win32 Content Prep Tool.** Microsoft's licence terms state that this tool may collect
  information and send it to Microsoft. PackagePilot does not control that behaviour. Review Microsoft's
  terms before you accept them in Settings.
- **Windows App SDK.** Microsoft's licence terms state that the SDK may collect diagnostic data in some
  scenarios, subject to Windows diagnostic data settings and the Microsoft Privacy Statement.

## Generated packages

The scripts that PackagePilot generates run as SYSTEM and write a log file on each managed device in
`%ProgramData%\Microsoft\IntuneManagementExtension\Logs`.

These logs contain the package name, destination folder and outcome. For user-folder packages they also
contain the signed-in user's account name, which the script looks up locally to find that user's profile.
Nothing is sent anywhere by the scripts. Install-app packages log each step and the commands they run. A licence key entered in PackagePilot is masked in these logs, but it is stored in plain text in the packaged `Install.ps1`. PackagePilot itself never saves the key anywhere else. Organisations deploying packages are
responsible for their own privacy obligations to device users, for example under the Australian Privacy
Act 1988.

## Questions

Open an issue in the project repository (do not include personal information in public issues). Report
security problems privately as described in [SECURITY.md](SECURITY.md).

This statement describes the software's behaviour. It is not legal advice.
