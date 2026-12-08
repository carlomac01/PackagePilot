# Installer and distribution

Users install PackagePilot with the installers published on the release page. `build/Build-Release.ps1` builds them
for each architecture (x64, ARM64), along with a portable ZIP and an MSIX:

| Artifact | Install method | Notes |
|---|---|---|
| `PackagePilot-<ver>-<arch>-setup.exe` | Double-click | Setup program (WiX Burn) that installs the MSI below. Published. |
| `PackagePilot-<ver>-<arch>.msi` | Double-click, `msiexec /i`, or Intune (user context) | Per-user MSI: no admin rights. Published. |
| `PackagePilot-<ver>-<rid>-portable.zip` | `Install-PackagePilot.ps1`, or extract manually | Self-contained. Used by CI and the DevHost install; not published. |
| `PackagePilot-<ver>-<rid>[-unsigned].msix` | Double-click, `Add-AppxPackage`, Intune or winget | Needs a certificate the device trusts; published once releases are signed. |

Every package is self-contained (.NET and Windows App SDK) and includes `LICENSE`, `NOTICE`, `THIRD-PARTY-NOTICES.md`,
`PRIVACY.md` and the CycloneDX SBOM `PackagePilot.sbom.cdx.json`. The build also writes `SHA256SUMS.txt`.

## The installers

The installer sources are `Msi/Package.wxs` and `Setup/Bundle.wxs`, built with the WiX Toolset v7 (the project owner
accepted its Open Source Maintenance Fee EULA on 2026-12-08; see `AcceptEula` in the `.wixproj` files). Both show the
licence terms in `Assets/License.rtf`, which include the Windows App SDK terms end users must accept, before Install.
Their pictures come from `tools/AssetGenerator`.

- Installs to `%LOCALAPPDATA%\Programs\PackagePilot` for the current user, with a Start menu shortcut and an
  Installed apps entry. `%LOCALAPPDATA%\PackagePilot` (settings, logs, the downloaded Content Prep Tool) is never
  touched, so it survives upgrades and uninstalls.
- A newer version upgrades in place (`MajorUpgrade`); installing an older version over a newer one is refused.
- Silent install: `PackagePilot-<ver>-x64-setup.exe /quiet` or `msiexec /i PackagePilot-<ver>-x64.msi /qn`.
  Uninstall: `setup.exe /uninstall /quiet`, `msiexec /x <msi> /qn`, or Settings > Apps.

## How releases are published

Releases are built by the **Release** workflow (`.github/workflows/release.yml`), started by hand for a version on
`main`. On a GitHub-hosted runner it checks that the version matches `Directory.Build.props` and has a dated
CHANGELOG entry, then runs the tests and `Build-Release.ps1 -SkipMsix`. It records a build provenance attestation for
each installer and creates a **draft** release with only the four installers, listing their SHA-256 checksums in the
notes. The maintainer reviews the draft and publishes it; publishing creates the `v<version>` tag on the built commit.

Anyone can check a download:

```powershell
Get-FileHash .\PackagePilot-1.0.0-x64-setup.exe                 # compare with the release notes
gh attestation verify .\PackagePilot-1.0.0-x64-setup.exe --repo carlomac01/PackagePilot
```

## Portable install (development and CI)

```powershell
# Install, or upgrade in place (user data in %LOCALAPPDATA%\PackagePilot is preserved)
.\Install-PackagePilot.ps1 -ZipPath .\PackagePilot-1.0.0-win-x64-portable.zip -ExpectedSha256 <hash from SHA256SUMS.txt>

# Uninstall (add -RemoveUserData to delete settings, logs and the downloaded Content Prep Tool)
.\Install-PackagePilot.ps1 -Uninstall
```

The script installs into `%LOCALAPPDATA%\Programs\PackagePilot` and creates a Start menu shortcut. It also
registers the app in **Settings > Apps > Installed apps** for the current user (HKCU), showing the version,
publisher (`-Publisher`, default "Carlo Cunanan"), install date and size. **Uninstall** there runs the same
script, which refuses to remove the app while it is running. The script never deletes a folder it did not
create.

## Signing

Version 1.0.0 is published **unsigned**: the setup `.exe` and `.msi` installers, with SHA-256 checksums and build
provenance (the maintainer's decision, 2026-12-08). An unsigned MSIX cannot be installed without trusting a
certificate, so the MSIX is published once a production certificate is in place.

Signed releases must use the **project owner's production code-signing certificate**, for example an OV/EV
certificate or Azure Trusted Signing. Development or self-signed certificates must never be used for public releases.

1. Set the `Publisher` attribute in `src/PackagePilot.App/Package.appxmanifest` to the exact subject of
   the signing certificate. It is currently the placeholder `CN=PackagePilot Development`.
2. Run:
   ```powershell
   ./build/Build-Release.ps1 -CertificateThumbprint <thumbprint> -TimestampUrl <CA timestamp URL>
   ```
   This signs `PackagePilot.exe` and the PackagePilot assemblies before packaging, then each `.msi`, the setup
   program (its engine before the MSI is attached, then the finished `.exe`, through `installer/Directory.Build.targets`)
   and each MSIX.
3. Check the signatures with `Get-AuthenticodeSignature` before publishing.

### Testing the MSIX before a production certificate exists

On a **test device or VM only**, an administrator can create a self-signed certificate whose subject
matches the manifest, sign the MSIX with it, and import the public certificate into
`Cert:\LocalMachine\TrustedPeople`. Remove the certificate after testing. Never distribute packages signed
this way.

## Supported platforms

- Windows 11, x64 and ARM64. The manifest minimum is Windows 10 2004 (10.0.19041), but Windows 10 is not
  tested.
- The MSIX declares `runFullTrust` because PackagePilot runs the Content Prep Tool and opens Explorer.
