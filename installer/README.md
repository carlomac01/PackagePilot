# Installer and distribution

`build/Build-Release.ps1` produces two kinds of distribution for each architecture (x64, ARM64):

| Artifact | Install method | Notes |
|---|---|---|
| `PackagePilot-<ver>-<rid>-portable.zip` | `Install-PackagePilot.ps1`, or extract manually | Self-contained (.NET and Windows App SDK). Per-user, no admin rights, no certificate trust needed. |
| `PackagePilot-<ver>-<rid>[-unsigned].msix` | Double-click, `Add-AppxPackage`, Intune or winget | Preferred for managed deployment. Must be signed by a certificate the device trusts. |

## Portable install, upgrade and uninstall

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

## Signing (release blocker)

Releases must be signed with the **project owner's production code-signing certificate**, for example
an OV/EV certificate or Azure Trusted Signing. Development or self-signed certificates must never be used
for public releases.

1. Set the `Publisher` attribute in `src/PackagePilot.App/Package.appxmanifest` to the exact subject of
   the signing certificate. It is currently the placeholder `CN=PackagePilot Development`.
2. Run:
   ```powershell
   ./build/Build-Release.ps1 -CertificateThumbprint <thumbprint> -TimestampUrl <CA timestamp URL>
   ```
   This signs `PackagePilot.exe` and the PackagePilot assemblies before zipping, and signs each MSIX.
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
