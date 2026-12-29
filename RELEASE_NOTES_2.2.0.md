# Cleanup Studio v2.2.0 — Release Notes (Release Candidate)

> **Status:** local release candidate on `local/next-gen`. Not published yet. The public download links in `README.md` and `docs/index.html` still resolve to the latest published v2.1.0 release until v2.2.0 is tagged and published. Inno Setup executables and ARM64 installers are built by CI; a live Setup install/self-update VM smoke test and physical ARM64 check remain required before publication. Binaries are **not Authenticode-signed**.

## Which file should I download?

| Your Windows PC | Recommended file | Why |
| --- | --- | --- |
| Windows 10/11 x64 (most PCs) | **`CleanupStudio-2.2.0-Setup-x64.exe`** | Classic installer. Per-user install by default without UAC; optional all-users install with one UAC prompt. Installs Cleanup Studio, Start Menu shortcuts and an uninstaller that keeps your settings and quarantine unless you choose to remove them. |
| Windows 11 on ARM64 | **`CleanupStudio-2.2.0-Setup-arm64.exe`** | Same installer for Windows on ARM. Built and verified by CI; physical ARM64 hardware testing is still pending. |
| Windows 10/11 x64, no installer / portable use | **`Standalone-x64.zip`** | Extract and run `Cleanup Studio.exe`. Self-contained .NET 10 runtime; only the WebView2 Runtime is needed. |
| Windows on ARM64, portable use | **`Standalone-arm64.zip`** | Self-contained portable ARM64 build. |
| x64 PC that already has **.NET 10 Desktop Runtime (x64)** | **`Lite-x64.zip`** | Same app in about 1.1 MB; requires .NET 10 Desktop Runtime (x64) + WebView2. |
| ARM64 PC that already has **.NET 10 Desktop Runtime (ARM64)** | **`Lite-arm64.zip`** | Same app for ARM64 with the installed runtime. |
| Scoop / WinGet users | `scoop install cleanup-studio` / WinGet package | Managed copies show the correct update command inside the app. |

Check your architecture in **Settings → System → About → System type**. All builds need the Microsoft Edge **WebView2 Runtime**. WSL/Linux users should use the portable ZIP (they cannot run a Windows Setup installer directly).

## Highlights

- **Universal Update Center — 25 source groups + self-update.**
  - 20 package sources: WinGet plus 19 CLI managers (npm, pnpm, Bun, pip, pipx, uv, Cargo, Composer, Chocolatey, Scoop, .NET tools, PowerShell modules, PowerShell 7 modules, GitHub CLI extensions, Skills, VS Code, VS Code Insiders, Cursor, VSCodium).
  - Five system groups: **Windows Update** software and **Drivers** via the native Windows Update Agent COM API, **Microsoft Defender** signature status/update, **WSL 2** version/update, and read-only **Runtimes** inventory (WebView2, .NET, Visual C++).
  - Safer behavior: drivers never enter bulk updates and show a warning; system actions run one at a time after confirmation with a single point UAC; pending Windows restart warning; Defender disabled/third-party state reported honestly; human-readable localized failure titles and next-step hints with raw exit codes hidden in Details.
  - Queue controls: pause/resume and cancel a running package queue; safe patch/minor updates run before major upgrades; retry only failed items; exact cross-source deduplication; pins and skip-version; per-source retry; system and package results recorded in History.
- **Inno Setup installer:** per-user by default (no UAC), optional all-users mode, Start Menu shortcuts, uninstaller preserves user data by default, `install-info.json` marker, silent relaunch after update. The x64 installer excludes ARM64 systems so ARM64 devices receive the arm64 build.
- **Verified self-update:**
  - `Installer`: downloads the matching Setup executable, verifies it against `SHA256SUMS.txt`, runs silently with `/CURRENTUSER` or `/ALLUSERS`, existing `/DIR`, and `/CLEANUPRELAUNCH=1`; machine-scope uses one UAC prompt.
  - `Portable`: downloads the matching Lite/Standalone x64/ARM64 ZIP, validates the allowlist and executable variant, and runs a plain ASCII PowerShell 5.1 helper with fixed arguments (no `-EncodedCommand`, no downloads, no `Add-Type`/`CreateProcessW`). The helper waits for exit, backs up only allowlisted files, copies with retry, verifies startup, rolls back on failure with `--update-rolled-back`, and logs `update-<id>.txt`.
  - `Managed` (Scoop/WinGet): shows the exact update command instead of replacing files.
  - Trust Center shows the mode badge, selected asset, UAC warning, `Download → Verify → Prepare → Restart` stages, verified SHA-256, cancellation before replace and localized errors.
  - **Self-update inside the app works starting with 2.2.0 → 2.3.0+.** Users on v2.1.0 can update portable copies with the existing updater or download v2.2.0 manually; Setup.exe installers are new in 2.2.0.
  - **MAX_PATH limitation:** portable self-update rejects executable paths of 260 characters or more before any download/swap with a localized hint to move the folder to a shorter path or update manually. This avoids a PowerShell 5.1 error 206 download → replace → rollback loop.
- **Tweaks and polish:** 53 reversible HKCU tweaks + 3 read-only AI diagnostics, caution badges/filter, exact registry snapshots and rollback; compact 910×512 layouts; cleanup search/selected-only view; Disk X-Ray largest-file extension filter; AI Radar on-demand layer graph; Startup critical filter/command details; Store risk filter; 9 synced languages (972 keys).
- **Release weight:** `Lite-x64.zip` is roughly 1.12 MB, leaving about 29 KB of headroom below the 1,150,000-byte CI budget (rebuilt with Windows PowerShell 5.1 to match CI compression).

## Verification and provenance

Every release provides `SHA256SUMS.txt` (archives, Source.zip, both Setup executables, SBOM) and `inputs.cdx.json` plus GitHub Artifact Attestations for all release assets:

```powershell
Get-FileHash -Algorithm SHA256 .\CleanupStudio-2.2.0-Setup-x64.exe
Get-FileHash -Algorithm SHA256 .\Standalone-x64.zip
gh attestation verify .\CleanupStudio-2.2.0-Setup-x64.exe -R youuma1/cleanup-studio --signer-workflow youuma1/cleanup-studio/.github/workflows/release.yml
```

**Signing:** v2.2.0 binaries are not Authenticode-signed; SmartScreen may warn on first run. Verify SHA-256 and attestations as above. See `docs/CODE_SIGNING_POLICY.md` and `SECURITY.md`.

## Before publication (maintainer checklist)

1. Run the release workflow in CI and confirm it builds both `Setup-x64` and `Setup-arm64` executables, `Lite`/`Standalone` archives, `Source.zip`, `inputs.cdx.json`, `SHA256SUMS.txt` (8 lines), and attestations for all assets.
2. Smoke-test Setup install, silent self-update (`setup /VERYSILENT /CLEANUPRELAUNCH=1 ...`), portable self-update success/rollback, and uninstall data preservation on an isolated Windows VM; check ARM64 in CI or a VM.
3. Pin the final Standalone-x64/arm64 SHA-256 values from CI `SHA256SUMS.txt` in `packaging/scoop/cleanup-studio.json` and `packaging/winget/*.yaml` (manifests are version-bumped to 2.2.0 but still carry the previous release hashes), then re-validate the manifests.
4. Publish the tag/release and update download links/sizes if needed.

## Known limits

- Local environment had no `ISCC.exe`; Setup executables were not compiled locally. Installer scripts, release workflow, asset selection, archive extraction, PowerShell helper success/rollback and UI flows were validated with sandbox/mock tests.
- Real program installs/updates, user-file cleanup, registry tweaks, Defender/WSL/Windows Update actions were not executed on the developer machine.
- Store/AppX app updates are covered through the WinGet `msstore` source when configured; no separate Store API is used.
- Physical ARM64 hardware, ReFS volumes, elevated DISM and live installer self-update remain to be tested on real/VM systems.
- Packaging manifests require the final CI hash pinning step above before publishing.
