# Cleanup Studio v2.2.0

Portable Windows 10/11 utility: disk and AI-model analysis, reversible cleanup and tweaks, a 25-source Universal Update Center, Inno Setup installers, and SHA-256 verified self-update.

## Which file should I download?

| Your Windows PC | Recommended file | Why |
| --- | --- | --- |
| Windows 10/11 x64 (most PCs) | **`CleanupStudio-2.2.0-Setup-x64.exe`** | Classic installer. Per-user install by default without UAC; optional all-users install with one UAC prompt. Start Menu shortcuts and an uninstaller that keeps settings and quarantine unless you choose to remove them. |
| Windows 11 on ARM64 | **`CleanupStudio-2.2.0-Setup-arm64.exe`** | Same installer for Windows on ARM. Built and verified by CI; physical ARM64 hardware testing is still pending. |
| Windows 10/11 x64, portable | **`Standalone-x64.zip`** | Extract and run `Cleanup Studio.exe`. Self-contained .NET 10 runtime; only the WebView2 Runtime is needed. |
| Windows on ARM64, portable | **`Standalone-arm64.zip`** | Self-contained portable ARM64 build. |
| x64 PC with **.NET 10 Desktop Runtime (x64)** | **`Lite-x64.zip`** | Same app in about 1.12 MB; requires .NET 10 Desktop Runtime (x64) + WebView2. |
| ARM64 PC with **.NET 10 Desktop Runtime (ARM64)** | **`Lite-arm64.zip`** | Same app for ARM64 in about 1.10 MB with the installed runtime. |

Check your architecture in **Settings → System → About → System type**. All builds need the Microsoft Edge **WebView2 Runtime**.

## Highlights

- **Universal Update Center — 25 source groups + self-update.** 20 package sources (WinGet plus 19 CLI managers including VS Code Insiders, Cursor, VSCodium, Bun, Composer, pnpm, pipx, PowerShell 7 and Skills) and five system groups: Windows Update software and Drivers via the native Windows Update Agent COM API, Microsoft Defender signature status/update, WSL 2 version/update, and read-only WebView2/.NET/Visual C++ runtime inventory.
- **Safer update decisions.** Drivers never enter bulk updates and show a warning; system actions run one at a time after confirmation with a single point UAC; pending Windows restart warning; honest Defender disabled/third-party status; localized failure titles and next-step hints with raw exit codes hidden in Details.
- **Queue controls.** Pause/resume and cancel a running package queue; safe patch/minor updates run before major upgrades; retry only failed items; exact cross-source deduplication; pins and skip-version; per-source retry; system and package results recorded in History.
- **Inno Setup installer.** Per-user by default (no UAC), optional all-users mode, Start Menu shortcuts, uninstaller preserving user data by default, `install-info.json` marker, silent relaunch only for self-update (`/CLEANUPRELAUNCH=1`). The x64 installer excludes ARM64 systems so ARM64 devices receive the arm64 build.
- **Verified self-update.**
  - `Installer`: downloads the matching Setup executable, verifies it against `SHA256SUMS.txt`, runs silently with `/CURRENTUSER` or `/ALLUSERS`, existing `/DIR` and `/CLEANUPRELAUNCH=1`; machine-scope uses one UAC prompt.
  - `Portable`: downloads the matching Lite/Standalone x64/ARM64 ZIP, validates the allowlist and executable variant, and runs a plain ASCII PowerShell 5.1 helper with fixed arguments (no `-EncodedCommand`, no downloads, no `Add-Type`/`CreateProcessW`). The helper waits for exit, backs up only allowlisted files, copies with retry, verifies startup, rolls back on failure with `--update-rolled-back`, and logs `update-<id>.txt`.
  - `Managed` (Scoop/WinGet): shows the exact update command instead of replacing files.
  - Trust Center shows the mode badge, selected asset, UAC warning, `Download → Verify → Prepare → Restart` stages, verified SHA-256, cancellation before replace and localized errors.
  - **Correction after publication.** Upgrade from 2.2.0 manually when 2.2.1 ships. Use the matching Setup or replace portable program files while keeping `Data`. The repaired in-app updater is intended for 2.2.1 → 2.2.2 and later.
  - **MAX_PATH limitation:** portable self-update rejects executable paths of 260 characters or more before any download/swap with a localized hint to move the folder to a shorter path or update manually. This avoids a PowerShell 5.1 error 206 download → replace → rollback loop.
- **Tweaks and polish.** 53 reversible HKCU tweaks + 3 read-only AI diagnostics, caution badges/filter, exact registry snapshots and rollback; compact 910×512 layouts; cleanup search/selected-only view; Disk X-Ray largest-file extension filter; AI Radar on-demand layer graph; Startup critical filter/command details; Store risk filter; 9 synced languages (972 keys).
- **Release weight.** `Lite-x64.zip` is 1,120,967 B (~1.12 MB), inside the 1,150,000-byte CI budget.

## Verification and provenance

Every release provides `SHA256SUMS.txt` (archives, `Source.zip`, both Setup executables, SBOM), `inputs.cdx.json`, and GitHub Artifact Attestations for all release assets:

```powershell
Get-FileHash -Algorithm SHA256 .\CleanupStudio-2.2.0-Setup-x64.exe
Get-FileHash -Algorithm SHA256 .\Standalone-x64.zip
gh attestation verify .\CleanupStudio-2.2.0-Setup-x64.exe -R youuma1/cleanup-studio --signer-workflow youuma1/cleanup-studio/.github/workflows/release.yml
```

**Signing:** v2.2.0 binaries are **not Authenticode-signed**; SmartScreen may warn on first run. Verify SHA-256 and attestations as above. See [docs/CODE_SIGNING_POLICY.md](docs/CODE_SIGNING_POLICY.md) and [SECURITY.md](SECURITY.md).

## Known limits

- Setup executables were compiled and attested in CI with Inno Setup 6.7.1; a live Setup install/self-update smoke test on an isolated Windows VM and physical ARM64 hardware testing remain pending.
- ReFS volumes and elevated DISM remain untested.
- Store/AppX app updates are covered through the WinGet `msstore` source when configured; no separate Store API is used.
- Real program installs, Windows Update/Defender/WSL actions, user-file cleanup and registry tweaks are exercised only on isolated fixtures/mocks and are not run automatically by the app.
