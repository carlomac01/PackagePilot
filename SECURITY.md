# Security policy

## Supported versions

| Version | Supported |
|---|---|
| 1.0.x | Yes |

## Reporting a vulnerability

Please **do not** report security vulnerabilities in public issues.

Report privately through GitHub's **private vulnerability reporting** (the repository's *Security* tab,
then *Report a vulnerability*, or go to
<https://github.com/carlomac01/PackagePilot/security/advisories/new>). Please include:

- the PackagePilot version and Windows version
- steps to reproduce, or a proof of concept
- the impact you observed or expect

We aim to acknowledge reports within 5 business days and to agree a disclosure timeline with you. Please
allow a reasonable time for a fix before any public disclosure.

## Security design summary

The full threat model is in [docs/THREAT-MODEL.md](docs/THREAT-MODEL.md). Key controls:

- **Tool integrity.** The Microsoft Win32 Content Prep Tool is downloaded only from a fixed HTTPS URL
  pinned to a release tag. It must match a pinned SHA-256 hash and carry a valid Microsoft Corporation
  Authenticode signature. The signature is checked again immediately before every run.
- **Private working folders.** Tools, temporary staging and logs live in `%LOCALAPPDATA%\PackagePilot`,
  which only the signed-in user can modify. They never live in shared locations such as `C:\Users\Public`.
- **Script injection prevention.** Every user-supplied value in a generated PowerShell script is a
  single-quoted literal, with all five PowerShell single-quote characters escaped. Names, paths and
  destinations are validated, and path traversal (`..`), UNC paths and system folders are rejected.
- **No shell execution of user data.** Processes are started without a shell, and arguments are passed
  through `ProcessStartInfo.ArgumentList`.
- **Safe deserialisation.** Project files are size-limited. They are parsed with source-generated
  System.Text.Json contracts for known types only, and are validated after loading.
- **Least privilege.** PackagePilot runs as the invoking user (`asInvoker`) and never asks for elevation.
- **No secrets.** PackagePilot stores no credentials and does not contact Intune or Microsoft Graph.

## Generated scripts

Generated scripts are not signed. Organisations that enforce PowerShell script signing, or App Control for
Business (WDAC) with Constrained Language Mode, should sign `Install.ps1`, `Uninstall.ps1` and
`Detect.ps1` with their own code-signing certificate before uploading the package.
