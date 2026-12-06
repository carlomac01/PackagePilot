# Threat model

Method: STRIDE over the data flows below. Scope: the PackagePilot desktop app and the scripts it
generates. Reviewed 2026-11-04 for version 1.0.0.

## Assets

1. The integrity of the Content Prep Tool that PackagePilot executes.
2. The integrity of generated scripts and packages. They run as SYSTEM or as the user on many managed
   devices.
3. Packaging-machine user data, meaning source content and output folders.
4. End-user data on managed devices, such as files near the deployment destination.

## Data flows and trust boundaries

```
User input (names, paths, files) ──► PackagePilot (user context) ──► %LOCALAPPDATA%\PackagePilot\Work
                                          │                                  │
GitHub (Microsoft repo) ──HTTPS──► Tools\IntuneWinAppUtil.exe ──runs──► .intunewin + scripts
                                                                             │
                                                    Intune ──► Managed devices run scripts as SYSTEM
                                                               (user folders resolved for the signed-in user)
Project files (*.pkgpilot, *.pkgapp, possibly from others) ──► PackagePilot
Existing .intunewin packages (possibly from others) ──► PackagePilot ──► chosen extraction folder
```

## Threats and mitigations

| # | Threat (STRIDE) | Mitigation | Residual risk |
|---|---|---|---|
| T1 | **Tampering/Spoofing:** malicious tool substituted (download MITM, moved tag, planted file) | HTTPS only; fixed URL pinned to tag v1.8.7; SHA-256 pinned; Authenticode must be valid and the signer must be `O=Microsoft Corporation`; re-verified before each run; stored in a per-user folder | Low. Microsoft releasing a new version requires a PackagePilot update. Certificate revocation is not checked online, so verification also works offline; for downloads the pinned hash compensates. |
| T2 | **Elevation:** planted executable in a shared folder run by another user (for example `C:\Users\Public`) | All tools and work files are under `%LOCALAPPDATA%`; nothing is written to shared locations | Low |
| T3 | **Tampering:** script injection through crafted file names, package names or paths reaching scripts that run as SYSTEM | Strict validation; every value is emitted as a single-quoted literal with all five PowerShell quote characters escaped; control characters are rejected; publisher never reaches scripts; tests parse generated scripts with the PowerShell AST and check hostile names stay literal | Low |
| T4 | **Tampering:** path traversal (`..`, rooted sub-paths, UNC, `%TEMP%`-style variables) making scripts write or delete outside the destination | Segment validation; allow-list of machine-wide variables; `..`, UNC and the Windows folder rejected; uninstall deletes only manifest files | Low |
| T5 | **Information disclosure/Tampering:** following junctions or symlinks out of the selected content | Links and junctions are never followed during staging; they are skipped and reported | Low |
| T6 | **Tampering/DoS:** malicious project file, `*.pkgpilot` or `*.pkgapp` (huge, unknown types, bad enums, hostile commands) | `*.pkgapp` files also cap steps (100) and files (500), clamp waits and re-validate every step before anything is generated; opened steps are shown on the page and in the review before building, which always needs confirmation. 1 MB cap; source-generated System.Text.Json for known types; enum and schema checks; paths must be fully qualified; missing items dropped with a warning | Low |
| T7 | **Elevation:** command injection when starting processes | `UseShellExecute=false` with `ArgumentList`; Explorer is opened with paths PackagePilot created (quotes cannot occur in Windows file names); only HTTPS URIs are opened | Low |
| T8 | **Repudiation/Information disclosure:** sensitive data in logs | Logs hold paths and errors only, are kept 14 days and stay local | Paths may include user names (documented in PRIVACY.md) |
| T9 | **DoS:** oversized or slow download | 10 MB cap; 2-minute timeout; cancellable | Low |
| T10 | **Elevation/Tampering:** a SYSTEM script writing into the wrong profile, or into a path a user controls (guessed `C:\Users\<name>`, wrong user on a shared device, junctions planted by the user) | User resolved from the console session or the owner of explorer.exe, by SID; profile path read from ProfileList, never guessed; known folders read from that user's own hive; no user means exit 1618 (retry), not false success; content goes only into the destination validated at build time | Medium. The destination is inside a user-writable profile, so a user could pre-create links there. Files are only copied, never executed. |
| T11 | **Tampering:** unsigned generated scripts modified before upload | Documented: organisations should sign scripts; output is in a user-chosen folder | Medium. The organisation's process must control this. |
| T12 | **Tampering:** user data loss on uninstall | Uninstall removes only files listed in the package manifest and only empty folders | Low |
| T13 | **Supply chain:** vulnerable or malicious NuGet packages | `nuget.config` maps every package to nuget.org; central version pinning; NuGet audit (all, low); release fails on known vulnerabilities; SBOM | Low |
| T16 | **Tampering/Spoofing:** content in the shipped documents (or a modified copy in the install folder) used to open unexpected links or run script in the document viewer | Native rendering (no browser engine, no script); Markdown HTML disabled; only shipped documents and `https` links are clickable; 2 MB size cap | Low |
| T15 | **Tampering/Elevation:** a malicious or damaged `.intunewin` given to the user (zip slip, absolute paths, junction redirection, XXE in metadata, zip bomb, forged content) | HMAC-SHA256 verified (constant time) before decryption; SHA-256 digest after; DTDs prohibited; every entry path validated before any write; reparse points in the destination refused; declared sizes enforced; entry cap; free-space check; staged output, so nothing partial remains | Low. A package with a valid MAC is only as trustworthy as its source: extraction never runs the files. |
| T17 | **Information disclosure:** a licence key entered on the Install app page leaks | The key is never saved by PackagePilot (not in settings, projects or app logs). It is written only into the packaged `Install.ps1`, which the UI and `Intune settings.txt` disclose. Generated scripts mask it in device logs (no transcript is used). Previews, copied scripts and the `Scripts\` copies show `<licence key hidden>`. The confirmation dialog repeats the warning. | Medium, by design. Anyone with access to the app content in Intune, or to the device's IME cache during installation, can read the key. Documented in the user guide. |
| T18 | **Tampering/DoS:** a "Delete folders" step (or a typo in one) wiping system or user data while running as SYSTEM | Build-time validation refuses drive roots, `Program Files`, `Program Files (x86)`, `ProgramData`, `Users`, user profiles and anything in the Windows folder. The script re-checks the expanded path at run time, also refusing the package's own folder. It deletes with a walker that removes links and junctions without following them. Tested with a junction pointing outside. | Low to medium. A deliberately configured app folder is still deleted; the review panel and confirmation list every deletion. |
| T19 | **Elevation:** installer, step commands or uninstall strings run as SYSTEM | This is the administrator's intent. Values are quoted literals that are expanded only for tokens and machine environment variables, never evaluated. Processes start without a shell (`ProcessStartInfo`, `UseShellExecute=false`). Programs given by name are limited to an allow-list of System32 tools. Registered uninstall strings come from HKLM (and SYSTEM's own HKCU). PackagePilot shows the installer's Authenticode status but never runs the installer itself. | Medium. A malicious installer is out of scope (see below); administrators should check the signature shown. |
| T20 | **DoS:** stopping services kills a shared host | A service whose stop fails is ended only if its process hosts that service alone (never a shared `svchost.exe`). Otherwise the step fails with a message. | Low |
| T14 | **Spoofing:** PackagePilot binaries replaced or tampered with | Release checksums; MSIX and executables must be signed with the owner's production certificate before distribution | Open until a signing certificate is in place |

## Out of scope

- Compromise of the packaging computer itself (an administrator-level attacker can change anything).
- The security of Intune, the Intune Management Extension and Microsoft's tool.
- Content the administrator chooses to deploy.
- Installers and commands the administrator chooses to run (PackagePilot shows the installer's signature but cannot vouch for it).
