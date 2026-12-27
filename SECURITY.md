# Security policy

## Reporting a vulnerability

Report issues affecting the latest 1.9.x build privately to the maintainers through GitHub Security Advisories (`https://github.com/youuma1/cleanup-studio/security/advisories/new`) when enabled. If unavailable, request a private contact through a public issue with no technical details. Never attach personal reports, registry exports, access tokens or real directory inventories to a public issue.

Include the version, archive hash, Windows and WebView2 versions, privilege level, expected boundary, observed impact and minimal steps using disposable fixtures. Maintainers should reproduce privately, add a regression test, coordinate a fix with the reporter and publish an advisory with affected and fixed versions. No response deadline is guaranteed.

## Trust boundaries

Assume a hostile renderer, forged messages, untrusted manifests, unusual filenames and concurrent changes to the filesystem or registry. The installed binaries, Windows, the runtime and the account running the app must be trusted. Avoid shared writable installation directories. Launch without administrator rights. A compromised account, malicious administrator or replaced executable is outside these guarantees.

* The WebView2 host accepts the exact document https://app.cleanupstudio.localhost/ and serves an embedded resource map. It blocks other navigation and frames. CSP disables connections (`connect-src 'none'`). Native dispatch checks the sender and request shape independently. JSON depth is bounded at five. The ordinary limit is 64 KiB in UTF-8. Validated batch preparation methods (`tools.prepare`, `hub.prepare`, `ai.prepare`, `sweeper.prepare`) may reach 1 MiB with validated ID arrays, and `share.png` accepts validated 1200×630 PNG payloads up to 2 MiB (checked for `\x89PNG` signature and re-encoded via GDI+ before STA clipboard copy or `FileGuard`-verified save). The envelope must be parsed to identify the method. These are dispatch limits, not limits on browser memory allocation.
* Update checks contact GitHub on demand. Users can enable a startup check at most once per 24 hours. Portable updates require a separate installation action. On an API quota response or HTTP 502–504, one HEAD request to the repository’s public `releases/latest` URL reads the redirect target without following it. Only an exact stable release URL for this repository is accepted. This check provides version information only and cannot authorize an installation. The app verifies the ZIP against SHA256SUMS.txt from the same release. Anyone who controls both assets can replace both. The app does not verify GitHub attestations or Authenticode. For independent verification follow the steps below.
* Selection IDs refer to native state. Preview a plan and check it before confirmation. Expired and replayed plans are rejected. Unattended CLI cleanup is a separate entry point. Grant scheduled tasks only the access needed for the chosen profile.
* UAC gates system storage operations. The worker independently checks elevation, argument count, a GUID nonce and a closed list of operations. It launches fixed system commands and only writes numeric results to a local pipe. A nonce alone does not authenticate a caller. Review the program path in the UAC prompt.
* AppX actions check the package identity again and restrict eligible packages. They use a fixed script with data passed separately. Registry tweaks record previous values and types. Undo stops on a conflicting manual edit. Missing history, denied access or concurrent changes can prevent recovery.

### Elevation and recovery limits

The executable requests `asInvoker` with `uiAccess=false`. Both `Core` and `App` assemblies pin Win32/NT P/Invoke DLL resolution to `DllImportSearchPath.System32` to block side-by-side DLL planting in portable folders such as `Downloads`. Exact standalone `--version` and `--help` requests exit before the privilege check. An administrator token or failed token lookup blocks UI startup with exit code 5. The storage and startup approval workers have separate entry points and never create the renderer.

Exact Snapshot Undo for Tweaks 2.0 records value presence, native type and raw bytes for supported HKCU targets. It distinguishes absent values from zero and empty strings. Undo checks the recorded state and preserves conflicting edits. Compensation can be incomplete after access loss, interruption or a concurrent edit. Only recorded empty keys created by the operation are candidates for removal. Checksums detect corruption and provide no authentication against an attacker running as the same user.

Handle checks and registry re-reads narrow user-mode races. They cannot make a sequence of checks, registry writes or path-based operations atomic. Another process can change state between calls. Quarantine requires an intact manifest and payload for recovery. Permanent deletion and emptying the Recycle Bin have no snapshot undo.

The renderer can restart once after a renderer or browser process exit. The host requests cancellation and waits for active messages before accepting a new session. Check the actual operation result before retrying. Cancellation cannot reverse a completed change or stop an installer already running.

During an update the app marks the staged backup before replacing the executable. Successful startup or rollback clears the marker. If the operation is interrupted, automatic pruning skips the marked folder. Closing the warning hides it for the current session and preserves `previous.exe`. A local backup alone cannot establish publisher identity.

## What stays on disk

FileGuard and the individual scanners restrict cleanup to supported locations and candidates. Reparse points can lead outside a selected tree. Protected system paths, exclusions and unsafe candidates must not become cleanup targets. An active browser can leave its caches unscanned. Developer artifacts require project evidence and extra checks for version-controlled content. A leftover suggestion is not proof of ownership. Check shared data before confirming.

Duplicate cleanup checks a retained copy. Quarantine can preserve candidates for restoration but is not a backup. Resolve destination collisions manually. Smart Downloads Sweeper uses reversible Quarantine. AI Radar offers Quarantine and a separate permanent delete action. Both use a single-use `planId` and native confirmation. Permanent deletion cannot be undone. An interruption can leave a partly removed bundle. The audit counts completed file removals, including zero-byte entries for snapshot links. Directory review checks identities, names, sizes and timestamps. These metadata checks cannot detect a same-size in-place rewrite with restored timestamps. For supported Hugging Face snapshot links to internal blobs, direct deletion opens the link itself and checks its identity before unlinking it. External links and directory junctions block this path. Before quarantining Ollama manifests, AI Radar re-scans remaining manifests live and preserves any shared blob still referenced by another model (failing closed if another manifest is unreadable). Cache cleanup, system maintenance and package removal may be irreversible. The game analyzer only inventories data and offers no removal of saves, mods or game files.

### Quarantine integrity and recovery

FileGuard compares a volume serial number and the full 128-bit file ID where supported. Only unsupported API or filesystem responses permit a legacy 64-bit index. Access errors fail the check. File identities can be reused after deletion, so the app still checks metadata and content where required.

Run `--quarantine-check` to inspect the committed state without replaying move or restore journals. After closing affected apps, refresh Quarantine or run `--quarantine-retry` to retry recovery. Incomplete recovery blocks further changes. Preserve conflicting copies and malformed journals. No force-delete switch bypasses verification.

**Check selected** reads a manifest snapshot and validates payloads locally. It reports a known destination collision, a verified checksum, a legacy directory summary or a failed check. Passing this check does not reserve the destination. The app checks again when acting. A failure may indicate a locked file, changed content, a missing member or an unsupported stream.

For new folders the manifest stores a single SHA-256 digest covering sorted relative directory names, relative file names and SHA-256 file digests. Older folder entries have only byte and file counts. They cannot detect an equal-size substitution. Individual files without a recorded hash cannot be permanently removed through the verified purge path. The manifest and journal are local data. Their checksums cannot authenticate a malicious rewrite of both the manifest and the stored files.

Before resuming an interrupted folder purge, the app checks the original directory names and file digests against the recorded tree hash. It validates all remaining files before deleting the first one and checks each again through its open handle. A legacy journal without a directory list can resume only when the remaining directory names still reproduce the original hash. For older entries without a tree hash, a new purge records its own baseline after checking the original summary. Keep the payload and journal if the check fails.

A group can still be partially processed on cancellation, interruption or concurrent changes. Refresh the list before retrying. If a folder no longer matches its recorded digest, preserve the remaining payload and manifest for manual recovery. Never assume a purge freed its estimated size.

Path-based checks cannot eliminate all races with concurrent writers. Stop applications using the affected data. Back up important files before changes. A partial scan is not an all-clear.

## Data handling

Standard exports can contain names and paths. Privacy Mode substitutes labels for free text and keeps selected categories and measurements. Counts and sizes can still identify a machine. Inspect exports before sharing. Portable settings can fall back to LocalAppData. WebView2 and Windows can retain local state. SHA-256 checks detect byte changes only when the reference hashes are trusted.

## Verify release provenance

For artifacts produced by the release workflow, verify the downloaded file with GitHub CLI. Replace the filename for each ZIP or SHA256SUMS.txt.

```powershell
gh attestation verify .\Standalone-x64.zip -R youuma1/cleanup-studio --signer-workflow youuma1/cleanup-studio/.github/workflows/release.yml
```

Check the source commit against the intended release tag. Manual runs can also produce attestations. This verifies build provenance and does not provide Windows Authenticode signing. The original v1.2.0 assets predate this workflow.

The release workflow includes `inputs.cdx.json` in the checksums and provenance attestation. This CycloneDX inventory covers committed application and UI dependency locks, including optional build inputs. It excludes the OS and SDK runtime packs.

## Code Signing Policy

**The v1.9.0 binaries are not Authenticode-signed.** No certificate has been issued. A previous application to the [SignPath Foundation](https://signpath.org/) was not approved. See the full [Code Signing Policy](docs/CODE_SIGNING_POLICY.md) for team roles, build/signing controls, and terms.

[Verify build provenance with GitHub Artifact Attestations](#verify-release-provenance) for the archive and `SHA256SUMS.txt`, then compare the archive’s SHA-256 with the corresponding entry in that file.

### Privacy

Disk scans, model inspection, snapshot comparisons and quarantine work entirely offline. They make no network requests and collect no telemetry. Scan data stays on the device. The update feature contacts GitHub as described above.

### Responsibilities

Cleanup Studio is a solo open-source project. The maintainer serves as **Author** (changes and tests), **Reviewer** (public diff and CI results) and **Approver** (release commit, checksums and signing request). These roles currently have one owner. Contributors can independently review the source and repeat the GitHub Actions build using the public workflow and dependency locks. Byte-for-byte reproducibility has not been verified.

### Release and signing controls

Under the planned signing policy, only GitHub Actions may produce binaries for signing. The approver must verify that the release tag points to a reviewed commit from protected `main`, that branch protections are in force and that CI passed. The [release workflow](.github/workflows/release.yml) accepts tags and manual runs. A successful run alone does not authorize signing.

Before distribution, verify the workflow and source commit in GitHub Artifact Attestations and check each final archive against `SHA256SUMS.txt`. Local builds and arbitrary manual builds are ineligible for signing.
