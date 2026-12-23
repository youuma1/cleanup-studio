# Code Signing Policy

This policy describes the current signing status, release verification process, team roles, and planned code-signing controls for **Cleanup Studio — Windows Disk & AI Model Analyzer** (`youuma1/cleanup-studio`), aligned with the [SignPath Foundation Terms](https://signpath.org/terms.html).

## Current Status

**Windows releases are currently NOT Authenticode-signed.** No code-signing certificate has been issued or is active for this project. A previous application to the SignPath Foundation was not approved.

Until code signing is formally approved and active, verify every downloaded release artifact using both:

1. **SHA-256 checksum comparison** against `SHA256SUMS.txt` attached to the official GitHub Release:

   ```powershell
   Get-FileHash -Algorithm SHA256 .\Standalone-x64.zip
   ```

2. **GitHub Artifact Attestations** (requires GitHub CLI):

   ```powershell
   gh attestation verify .\Standalone-x64.zip -R youuma1/cleanup-studio --signer-workflow youuma1/cleanup-studio/.github/workflows/release.yml
   ```

GitHub Artifact Attestations confirm that an artifact was built by the public GitHub Actions workflow `.github/workflows/release.yml` in `youuma1/cleanup-studio`. **They verify build provenance and do not replace Windows Authenticode signing.**

If a future application to the SignPath Foundation is approved, signed Windows binaries will display **`SignPath Foundation`** as the publisher in Windows.

## Team and Roles

| Role | Member |
| --- | --- |
| Author | [@youuma1](https://github.com/youuma1) |
| Reviewer | [@youuma1](https://github.com/youuma1) |
| Approver | [@youuma1](https://github.com/youuma1) |
| Release Manager | [@youuma1](https://github.com/youuma1) |

- Cleanup Studio is currently maintained by a single maintainer (`@youuma1`) with two-factor authentication (2FA) enabled on GitHub.
- All external pull requests require maintainer review before merging.
- If additional maintainers or committers are added in the future, they must undergo code review and separately confirm MFA (including SignPath MFA) before receiving any signing permissions.

## Build and Future Signing Controls

- Changes to `main` are merged through pull requests with a passing **`Windows CI`** workflow (`.github/workflows/ci.yml`), which runs UI checks, builds the .NET 10 solution, executes tests, and validates the Lite package layout and dependency inventory.
- Release artifacts are built exclusively by the public GitHub-hosted workflow [`.github/workflows/release.yml`](../.github/workflows/release.yml) from a version tag (`v*`) verified against `Directory.Build.props`.
- Signing applies strictly to first-party binaries built by this repository (`Cleanup Studio.exe` for `Standalone` and `Lite` across `x64` and `ARM64`). Third-party upstream dependencies are never represented as first-party code.
- For any future signed release:
  - Every signing request requires explicit **manual approval** in SignPath by an authorized Approver.
  - Private signing keys are stored exclusively inside SignPath's HSM; no private key material is ever exported or stored in this repository or CI secrets.
  - A signing failure blocks publication of any release represented as signed.

## Software Behavior and Privacy

- **License & Source:** MIT-licensed open-source software. All source code, build scripts, and dependency locks are publicly available in this repository.
- **Least Privilege:** The executable manifest requests `asInvoker` with `uiAccess=false`. The UI refuses to start under an administrator token (exit code `5`). The application does not bypass operating system security controls and contains no cracking or exploitation utilities.
- **Transparent, Reversible Changes:**
  - `Tweaks 2.0` previews current and proposed per-user HKCU values and supports Exact Snapshot Undo.
  - Cleanup operations use explicit confirmation plans, journaled Quarantine, and `FileGuard` handle/ACL checks.
  - Docker Desktop and WSL2 `.vhdx` inspection is strictly read-only.
- **Zero Telemetry & Local UI Isolation:** No analytics, telemetry, crash reporting, or hidden background network requests run at startup or during normal use. The embedded WebView2 UI serves only origin `https://app.cleanupstudio.localhost/` with strict CSP (`connect-src 'none'`).
- **Actual Network Requests (Exhaustive List):**
  1. **Updates.** By default only a manual check queries the latest GitHub release. Users can opt into a startup check at most once per 24 hours. Installation requires a separate click. On an API quota response or HTTP 502–504, one HEAD request to the repository’s public `releases/latest` URL reads the redirect target without following it. Only an exact stable release URL for this repository is accepted. This check provides version information only and cannot authorize an installation. The app uses HTTPS GET for release metadata, the matching ZIP and SHA256SUMS.txt, with bounded redirects to approved GitHub hosts for assets. The same-release SHA-256 comparison detects corruption and in-transit substitution of the archive when the checksum remains intact. A compromised GitHub account or release can replace both files. The updater does not verify attestations, Authenticode or a signature against a pinned key. Independent provenance verification above remains recommended.
  2. **User-Initiated External Links:** Documentation, repository, or release pages opened in the default browser only when explicitly clicked by the user.

## Reporting Security and Authenticity Issues

- **Security vulnerabilities:** Report privately via [GitHub Security Advisories](https://github.com/youuma1/cleanup-studio/security/advisories/new) (see [SECURITY.md](../SECURITY.md)).
- **Authenticity, packaging, or signing concerns:** Open an issue in [GitHub Issues](https://github.com/youuma1/cleanup-studio/issues) with the version, archive filename, and observed SHA-256 hash. Do not attach private paths, reports, or credentials.
- For future SignPath Foundation-signed releases, signing terms and abuse reporting policies are governed by the [SignPath Foundation Terms](https://signpath.org/terms.html).
