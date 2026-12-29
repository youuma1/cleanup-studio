[Русский](README.ru.md) · **[Download for Windows](#download--choose-a-build)** · **[Try the browser demo](https://youuma1.github.io/cleanup-studio/demo/)** · [Website](https://youuma1.github.io/cleanup-studio/) · [Changelog](CHANGELOG.md) · [Security](SECURITY.md)

# Cleanup Studio — Windows Disk, Updates & AI Model Analyzer

**One portable, open-source Windows 10/11 toolbox: see what fills your drive, update apps from 20 package sources, clean safe caches through a reversible Quarantine, review local AI models, and apply reversible Windows tweaks — with no administrator rights, zero telemetry, and an MIT license.**

[![Latest Release](https://img.shields.io/github/v/release/youuma1/cleanup-studio?label=release)](https://github.com/youuma1/cleanup-studio/releases/latest)
[![Windows CI](https://github.com/youuma1/cleanup-studio/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/youuma1/cleanup-studio/actions/workflows/ci.yml)
[![License MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)
[![Platform Windows 10/11](https://img.shields.io/badge/platform-Windows%2010%2F11%20(x64%20%7C%20ARM64)-0078D4)](https://github.com/youuma1/cleanup-studio/releases/latest)
[![Lite x64 ~1.08 MB](https://img.shields.io/badge/Lite%20x64-~1.08%20MB-14b8a6)](https://github.com/youuma1/cleanup-studio/releases/latest/download/Lite-x64.zip)
[![Interactive Demo](https://img.shields.io/badge/demo-live%20in%20browser-6366f1)](https://youuma1.github.io/cleanup-studio/demo/)

> **Release candidate v2.2.0:** this branch prepares **v2.2.0** on top of the published **v2.1.0** release. Download links below still resolve to the latest published v2.1.0 binaries until v2.2.0 is published. The browser demo is rebuilt from this branch; the v2.2.0 Setup executables are built in CI and have not been run through a live install/update VM test yet. Binaries remain unsigned (no Authenticode); see [RELEASE_NOTES_2.2.0.md](RELEASE_NOTES_2.2.0.md).

**In 30 seconds:** extract the ZIP, open **Cleanup Studio.exe**, and choose a task. Nothing is moved or changed until you review and confirm it. Prefer to look first? [Try the offline browser demo](https://youuma1.github.io/cleanup-studio/demo/) with synthetic data.

[Review a cleanup](https://youuma1.github.io/cleanup-studio/demo/#smart-scan) · [Map disk usage](https://youuma1.github.io/cleanup-studio/demo/#disk-x-ray) · [Review AI model copies](https://youuma1.github.io/cleanup-studio/demo/#ai-radar) · [Preview a Windows tweak](https://youuma1.github.io/cleanup-studio/demo/#windows-tweaks)

![Disk X-Ray dashboard with demo data](docs/screenshots/dashboard.png)

[Light theme](docs/screenshots/light-theme.png) · [Share Card without names or paths](docs/screenshots/share-card.png) · [Try the browser demo](https://youuma1.github.io/cleanup-studio/demo/)

---

## Download & choose a build

**Which file do I need?**

| Your Windows PC | Download | Why |
| --- | --- | --- |
| Windows 10/11 on a normal Intel/AMD PC (**recommended**) | **[Standalone-x64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Standalone-x64.zip)** | Self-contained; nothing else to install except the WebView2 Runtime that ships with Windows 11 and most Windows 10 PCs. |
| Windows on ARM (Snapdragon, Surface Pro X etc.) | **[Standalone-arm64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Standalone-arm64.zip)** | Self-contained build for ARM64. CI-built and layout-verified; physical ARM64 hardware is not yet tested. |
| x64 PC that already has **.NET 10 Desktop Runtime (x64)** | **[Lite-x64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Lite-x64.zip)** | Same app in about **1.08 MB**; uses your installed runtime. |
| ARM64 PC that already has **.NET 10 Desktop Runtime (ARM64)** | **[Lite-arm64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Lite-arm64.zip)** | Same app in about **1.05 MB**; uses your installed runtime. |
| Scoop user | `scoop bucket add youuma1 https://github.com/youuma1/scoop-bucket` then `scoop install cleanup-studio` | Installs the Standalone package. |
| WinGet user | [`microsoft/winget-pkgs#508663`](https://github.com/microsoft/winget-pkgs/pull/508663) | Validated manifests live in [`packaging/winget/`](packaging/winget/); submission is still under review. |
| Prefer a classic installer (v2.2.0 CI build) | `CleanupStudio-2.2.0-Setup-x64.exe` / `-Setup-arm64.exe` | Inno Setup installer: per-user by default with no UAC, optional all-users install, Start Menu shortcuts, uninstaller that preserves user data by default. Not present in the published v2.1.0 release; CI builds it with `.\Build.ps1 -BuildInstallers` for v2.2.0. |

Check your architecture in **Settings → System → About → System type**. Extract the ZIP and open **Cleanup Studio.exe** — there is no installer and no registry footprint required. All builds need the Microsoft Edge **WebView2 Runtime** (preinstalled on Windows 11 and current Windows 10; if missing, install it from Microsoft).

| Build | Arch | Published v2.1.0 size | Notes |
| --- | --- | ---: | --- |
| **Standalone-x64.zip** | x64 | 47,020,145 B (~47.02 MB) | Self-contained (.NET 10 bundled). [VirusTotal](https://www.virustotal.com/gui/file/7bf2906547b450e91605e4371d095ff7fccb98262145a1c071b0924439b4c7b5) |
| **Standalone-arm64.zip** | ARM64 | 45,104,009 B (~45.10 MB) | Self-contained for Windows ARM64. [VirusTotal](https://www.virustotal.com/gui/file/6ac73e1b08fc8fa7fd26dc2314eee08c3cd904cd19332a191056eee311f58633) |
| **Lite-x64.zip** | x64 | 1,080,467 B (~1.08 MB) | Requires .NET 10 Desktop Runtime (x64) + WebView2. [VirusTotal](https://www.virustotal.com/gui/file/f46f70d262ccf0fef2e3e26089153df67f5319ef632ec7086635a359561afeb3) |
| **Lite-arm64.zip** | ARM64 | 1,051,842 B (~1.05 MB) | Requires .NET 10 Desktop Runtime (ARM64) + WebView2. [VirusTotal](https://www.virustotal.com/gui/file/3653eab0fe99e56153cb4cda1bccf97df6c63daf5c8e81e7f3351ab8ecefd7a8) |

> **VirusTotal** · On 2026-12-29, Bkav Pro flagged Lite-x64.zip as W32.Malware.22154A28 (1/68). No cause has been confirmed; it is reported here without guessing.
>
> **Signing & SmartScreen:** both the published `v2.1.0` and the upcoming `v2.2.0` binaries are **not Authenticode-signed**, so SmartScreen may warn on first run. Verify the exact archive or Setup executable with SHA-256 and GitHub Artifact Attestations below. See [Code Signing Policy](docs/CODE_SIGNING_POLICY.md).

### What `asInvoker` and “zero telemetry” mean here

- **No administrator rights by default (`asInvoker`):** the app runs with your normal user token, so it cannot silently touch system directories or install services. Machine-wide package updates may still trigger the package manager’s own UAC prompt; you will see a warning before that happens.
- **Zero telemetry:** no analytics, accounts, crash uploads or background network calls. Nothing contacts the internet at startup. Package managers run only when you ask to scan/update, and the separate Cleanup Studio release check is opt-in (at most once per 24 hours).
- **Reversible first:** cleanup moves items into a crash-safe journaled **Quarantine**, tweaks snapshot the exact registry values before changing them, and every destructive action requires an explicit review step.

### Verify checksums & build provenance

Every release includes [`SHA256SUMS.txt`](https://github.com/youuma1/cleanup-studio/releases/latest/download/SHA256SUMS.txt), a CycloneDX SBOM ([`inputs.cdx.json`](https://github.com/youuma1/cleanup-studio/releases/latest/download/inputs.cdx.json), 73 locked components), and [GitHub Artifact Attestations](SECURITY.md#verify-release-provenance):

```powershell
Get-FileHash -Algorithm SHA256 .\Standalone-x64.zip
gh attestation verify .\Standalone-x64.zip -R youuma1/cleanup-studio --signer-workflow youuma1/cleanup-studio/.github/workflows/release.yml
```

---

## Why Cleanup Studio?

| Capability | Cleanup Studio | UniGetUI | WizTree | WinDirStat | BleachBit |
| --- | :---: | :---: | :---: | :---: | :---: |
| Open source | MIT | GPL v3 | Closed | GPL v3 | GPL v3 |
| Runs without admin (`asInvoker`) | Yes | Partial — installers may request UAC | MFT needs UAC | Partial | Partial |
| Updates: 20 package managers + Windows Update, drivers, Defender, WSL, runtimes | Yes — **25 source groups** + self-update | Yes — package managers only | — | — | — |
| Disk treemap + snapshot diff | Yes | — | Yes — faster raw NTFS MFT scan | Yes | — |
| Local AI model Radar + shared-blob graph | Yes | — | — | — | — |
| Reversible Quarantine + exact HKCU tweak undo | Yes | — | — | — | Delete / shred |
| 53 reversible Windows tweaks + drift detection | Yes | — | — | — | — |
| Portable ~1 MB Lite + SBOM + attestations + live demo | Yes | Windows installer | Portable | Portable | Portable |

> **Honest notes:** **WizTree** is still faster for raw NTFS MFT scanning because it reads the MFT directly with administrator privileges. **UniGetUI** is a dedicated package-manager GUI with broader install/uninstall workflows; Cleanup Studio focuses on review-first updates (safe bulk selection, pins, duplicate detection, human failure hints) alongside disk, AI, cleanup and tweak tools in one portable app. **BleachBit** covers more application-specific cleaners; Cleanup Studio favors reversible quarantine and explicit previews. Cleanup Studio binaries are not Authenticode-signed yet, and ARM64 has not been run on physical hardware. See [Local limitations & honest notes](#local-limitations--honest-notes).

---

## New in 2.2.0 (release candidate)

Release candidate v2.2.0 builds on the published v2.1.0. Download links in this README resolve to the latest published release (v2.1.0) until v2.2.0 is published; Setup executables and ARM64 artifacts are produced by CI and still need a final CI/VM smoke test. The browser demo is rebuilt from this branch. Self-update inside the app is supported starting with **2.2.0 → 2.3.0+**; the new Setup.exe installer and portable PowerShell helper are documented below. The packaging manifests are version-bumped for v2.2.0, but their final Standalone SHA-256 hashes must be pinned from the CI `SHA256SUMS.txt` before publishing/tagging.

- **Universal Update Center — 25 source groups:** 20 package sources (WinGet plus 19 CLI managers including **VS Code Insiders**, Cursor, VSCodium, Bun, Composer, pnpm, pipx, PowerShell 7, Skills, etc.) **and** read-only Windows Update software + driver discovery through the native Windows Update Agent COM API, Microsoft Defender signature status/update, WSL 2 version/update, and detected WebView2, .NET and Visual C++ runtimes. Up to six package managers are polled concurrently and the “Scan all sources” choice is remembered.
- **System update safety:** Windows Update and driver updates are listed separately with severity, KB, size and “may restart” badges; drivers are never included in bulk updates and require a dedicated warning; one confirmed system action at a time, with a single point UAC elevation via a validated, hidden `--system-action` child; pending Windows restart warning; Defender disabled/third-party state is reported honestly; system results are recorded in History.
- **Queue & list controls:** pause/resume and cancel a running package queue; safe patch/minor updates run before major ones; retry only failed items; instant search; unified source/filter row with System and Drivers filters; duplicate detection requires matching installed versions and unambiguous identities; repeated identical offers stay out of repeat bulk actions; running apps, pins and unknown versions are protected; per-source retry without losing healthy results.
- **Inno Setup installer:** CI builds `CleanupStudio-<version>-Setup-x64.exe` and `-Setup-arm64.exe` with Inno Setup 6. Per-user install by default with no UAC; optional all-users install with a single UAC prompt. Bundles the Standalone executable, LICENSE, third-party notices and license texts, Start Menu shortcuts, a safe uninstaller that keeps user data by default, `install-info.json` marker and silent relaunch after self-update. The build script fails clearly if `ISCC.exe` is missing; local environment had no ISCC so CI supplies it.
- **Verified self-update for installed and portable copies:** `InstallMode` detects Installer (marker/registry), Portable (unpacked) and Managed (Scoop/WinGet — shows the right update command). Installer updates fetch the matching Setup executable, verify it against `SHA256SUMS.txt`, run silently with `/CURRENTUSER` or `/ALLUSERS /DIR=<existing>` plus `/CLEANUPRELAUNCH=1` (single point UAC for machine scope) and exit for Inno to relaunch only when that update parameter is present. Portable updates fetch the matching Lite/Standalone x64/ARM64 zip, validate entries and executable variant, extract to a private temp folder, then run an ASCII PowerShell 5.1 helper (no `-EncodedCommand`, no downloads, fixed arguments) that waits for exit, backs up only allowlisted files, copies with retry, verifies the new app starts, rolls back on failure with `--update-rolled-back` and logs `update-<id>.txt`. Progress stages, SHA-256 display, cancellation before replace and localized error mapping are shown in Trust Center; no automatic install runs on startup. Portable folders whose executable path reaches `MAX_PATH` (260 characters) are rejected **before** asset download/swap with a localized hint to move the folder to a shorter path or update manually, avoiding a download → replace → PowerShell error 206 → rollback loop.
- **Human failure guidance:** every error reason has a localized title and a concrete next step (admin rights, running app, checksum, network/DNS, rate limit, dependency conflict, Windows Update disabled/unavailable, restart, timeout, unchanged version) with the raw exit code tucked into Details. All **972** locale keys are synced across 9 languages.
- **53 reversible Windows tweaks + 3 read-only AI diagnostics:** new Explorer and input options (NTFS colors, all folders in the navigation pane, scroll only the active window), caution badges, a **Caution** filter, review-before-apply with exact registry snapshots, drift detection, and profiles that avoid aggressive shutdown tweaks.
- **Cleaner daily UX:** compact 910×512 layouts for Updates, Cleanup and Disk X-Ray; profile/search/selection controls on one row; cleanup search, selected-only view, category sorting and clearer Quarantine wording; Disk X-Ray extension filter with sorted extension sizes; AI Radar bulk selection and duplicate-safe “Keep one” helpers.
- **AI Radar and other views:** shared-layer graph renders only on demand, largest layers first, 20 rows per page (about 89% fewer DOM nodes on a 2,000-layer graph); Startup critical filter and expandable launch commands; Store risk filter; localized accessible controls and reduced-motion support.
- **Verified on this branch:** Release build with 0 warnings, Svelte/TypeScript/Vite checks, 1,441 C# console checks, 1,444 native WebView2 `-Live` checks, JavaScript tests, Playwright at 910×512 and 1280×800 across all 9 languages.

## New in 2.1.0 (published)

Multi-manager update center with **19 external sources** plus Cleanup Studio's own update check. Some tools run only on demand. Retry one source without rescanning the others. **Patch + minor** selects forward numeric changes and skips major upgrades, downgrades and prereleases. Review the plan before installing. The portable list contains up to 500 package IDs from scan results and their manager/source identifiers; importing it does not install software, and Privacy Mode disables both import and export. See [CHANGELOG.md](CHANGELOG.md) for 2.1.0 and earlier releases (`v2.0.0`, `v1.9.0`, `v1.8.x`).

---

## Screenshots

| Disk Space · HiDPI Treemap & Storage Changes | AI Radar 3.1 · Local Models & Duplicates |
| --- | --- |
| ![Disk Space Treemap](docs/screenshots/disk-treemap.png) | ![AI Radar 3.1](docs/screenshots/ai-radar.png) |

| Docker / WSL2 / Developer & Shader Storage Inspector | Safe Windows Tweaks & Exact Snapshot Undo |
| --- | --- |
| ![Developer & Shader Storage Inspector](docs/screenshots/dev-inspector.png) | ![Windows Tweaks](docs/screenshots/tweaks-undo.png) |

| Game Library Detective | Windows Storage Explained & Gaming Readiness |
| --- | --- |
| [![Workshop, shaders and unmatched folders](docs/screenshots/game-detective.png)](docs/screenshots/game-detective.png) | [![Read-only Windows storage and gaming checks](docs/screenshots/system-readiness.png)](docs/screenshots/system-readiness.png) |

---

## What you can inspect & clean

| Area | Capabilities |
| --- | --- |
| **Universal Update Center** | 20 package sources (WinGet + 19 CLI managers) plus Windows Update software/driver discovery via WUA COM, Defender signatures, WSL 2 and system runtime inventory (25 source groups total) and self-update; parallel polling, exact cross-manager deduplication, pause/resume/cancel queue with safe-first ordering, per-source retry, pins/skip-version, single-action system installs with explicit UAC, running-app and reboot warnings, human failure hints, persistent History for package and system results, portable package list export/import (up to 500 IDs). |
| **Disk X-Ray & Forecast** | HiDPI Canvas Treemap, Sunburst, logical vs. physical (`PhysicalBytes`) sizes for sparse/compressed NTFS files, cloud-placeholder protection (no accidental OneDrive hydration), largest-files filtering by type/size/extension, **“Where did my space go?”** snapshot diffs (since last run / 7d / 30d), and linear Storage Forecast (≥ 3 daily snapshots). |
| **AI Radar 3.1** | Unified radar for **Ollama**, **LM Studio 0.4+**, **`llama.cpp`**, **Foundry Local**, **ModelScope**, **HuggingFace Hub & Xet**, **Lemonade**, **Unsloth**, **Docker Model Runner** (read-only OCI), **ComfyUI** (`output` strictly excluded), **Stability Matrix / InvokeAI / SwarmUI**, **Jan**, **KoboldCpp**, and **vLLM / PyTorch / Triton / CUDA / AI IDE** caches with shared-blob dependency graph (`AiBlobGraph`) and grouped multi-file bundles. |
| **Developer Storage Inspector 2.0** | On-demand inspector in `Dev Space`: Docker Desktop & WSL2 `.vhdx` virtual disks are **strictly read-only** with copyable maintenance commands. Safe preview & Quarantine for Gradle, Android SDK, Unity, Unreal DDC, Conda/Mamba, Poetry, Ruff, Triton, pre-commit, Composer, sccache, JetBrains Toolbox, Playwright, vcpkg, Deno, Zig, Godot, Electron, Cypress, Puppeteer, Cursor/Windsurf/VS Code `CachedData`, and DirectX/NVIDIA/Optix/AMD/Intel shader caches (`PyTorch Hub` tracked as read-only `ai-radar-ref`). |
| **Cleanup, Smart Downloads & Dev Space** | Profile-scoped cache scans (`Basic`, `GamerMedia`, `Developer`, `All` — 56 rules), search and selected-only review, Smart Downloads Sweeper (`.exe`, `.msi`, `.msix`, `.appx`, `.iso`, `.img`, `.zip`, `.7z`, `.rar`, `.tar`/`.gz`/`.tgz`/`.xz`/`.bz2`/`.zst`), and manifest-verified Dev Space build artifact cleanup (`.sln`/`.slnx`, `Cargo.toml`, `package.json`, `pyproject.toml`, `build.zig`). |
| **Duplicates, Quarantine & Undo Center** | SSD/HDD-adaptive 3-point + full SHA-256 Duplicate Finder with explicit keeper selection, crash-safe journaled Quarantine (`Prepared → Moved → Committed`), in-place SHA-256 integrity checks, and one unified Undo timeline for Quarantine, Startup toggles, and HKCU tweaks. |
| **Games, Startup, Store & Tweaks** | Read-only Steam/Epic inventory, Startup manager with critical filter and local `CompanyName` metadata, safe AppX packages with risk filter, **53 reversible HKCU tweaks + 3 read-only AI diagnostics** with drift detection and caution warnings, `Ctrl+B` sidebar toggle, `Ctrl+K` command palette, and `?` keyboard shortcuts modal. |
| **Trust Center, Reports & 9 Languages** | Runtime checks for FileGuard ACL, process privileges, and WebView2 request filter; opt-in GitHub release checks with mode badge (Installed/Portable/Managed), SHA-256 verified self-update for installer/portable copies, staged progress and localized errors; schema v2 HTML/JSON reports with `Privacy Mode`; 9 embedded Brotli locales (`EN`, `RU`, `DE`, `ES`, `FR`, `ZH-CN`, `JA`, `PT-BR`, `CS`, see [docs/TRANSLATING.md](docs/TRANSLATING.md)). |

---

## Local limitations & honest notes

- Disk X-Ray totals are logical sizes including cloud placeholders; sparse and compressed files can occupy fewer on-disk bytes. Quarantining a file does not establish how much space was freed.
- If Quarantine recovery is pending, close applications using the affected files and refresh Quarantine. The CLI integrity check leaves pending journals intact.
- Storage Changes compares a limited set of folders from each snapshot; a path seen in just one snapshot says only where it was recorded. Games inventory shows up to 100 items per page.
- Dev Space inventories custom cache roots taken from tool environment variables; overlapping or AI-referenced paths stay read-only and outside totals.
- Quarantine shows 100 groups per page; changing search or type clears checked rows. Up to 10,000 groups can be purged in one batch after explicit confirmation.
- AI Radar accepts up to 1,000 items per operation. **Delete permanently** opens a review of every selected item before Windows asks for final confirmation; shared layers are accounted for in estimates. A failed operation can leave a partly removed model — rescan before retrying.
- Real installations, uninstalls, user-file cleanup and Windows registry tweaks are exercised only on isolated fixtures in the test suite; they were not run against live user data on the development machine. System update scanning is read-only against Windows Update Agent/registry/`wsl --version`; installs are mocked in tests and were not triggered on the developer machine. Store/AppX app updates continue through the WinGet `msstore` source when available. Inno Setup (`ISCC.exe`) was not installed on the local development machine, so Setup executables were not compiled locally; installer scripts, release workflow, asset selection, archive extraction and the portable PowerShell rollback helper were validated with sandbox tests, and CI supplies Inno Setup. Portable self-update refuses folders whose executable path reaches `MAX_PATH` (260 characters) before any download; move the folder to a shorter path or update manually. Physical ARM64 hardware, ReFS volumes and elevated DISM remain untested.

## CLI

Run read-only scans, snapshots, quarantine integrity checks, and schema v2 report exports without launching WebView2 (full reference in **[docs/CLI.md](docs/CLI.md)**):

```powershell
& '.\Cleanup Studio.exe' --version | Out-Host
& '.\Cleanup Studio.exe' --scan-json --profile Basic --privacy | Out-Host
& '.\Cleanup Studio.exe' --quarantine-check --privacy | Out-Host
& '.\Cleanup Studio.exe' --snapshot ai-report --format markdown --redact | Out-Host
& '.\Cleanup Studio.exe' --report --format html --privacy --output .\report.html
& '.\Cleanup Studio.exe' --dry-run --json --profile Basic | Out-Host
```

Profiles: `Basic`, `Developer`, `GamerMedia`, `All`. Use `--clean-caches` only after previewing the same profile with `--dry-run`. After closing applications that hold quarantined files, use `--quarantine-retry` to retry interrupted moves or restores. Exit 4 means recovery is still pending.

## Security architecture · FileGuard + Zero-Trust WebView2

See [docs/architecture.md](docs/architecture.md) and [SECURITY.md](SECURITY.md):

- **Zero-Network WebView2:** Serves embedded UI resources only for exact origin `https://app.cleanupstudio.localhost/` with strict CSP (`connect-src 'none'`, 0 CDNs), no `innerHTML` / `{@html}` / `eval`, and non-admin (`asInvoker`) execution.
- **Single-use plans, `System32` P/Invoke & FileGuard ACLs:** Operations resolve opaque IDs against native state; P/Invoke DLL resolution is pinned to `DllImportSearchPath.System32`; `FileGuard` pins directory handles and rejects reparse points, junctions, and OneDrive cloud placeholders.
- **Safe process launches:** External tools start with `UseShellExecute = false` and validated argument lists (never renderer-supplied command strings), and never force-kill an installer that is already running. The only `runas` launches are validated single-action helpers (Windows Update, drivers, Defender, WSL, all-users startup approval or machine-scope Setup self-update) after explicit in-app confirmation and the Windows UAC prompt. The portable update helper is a plain ASCII PowerShell 5.1 script with fixed arguments, disabled network use and no encoded command.
- **Zero Background Telemetry:** No network calls at startup by default. Update checks run only when initiated or explicitly opted into (at most once per 24 hours) and verify the archive against the same release's `SHA256SUMS.txt`.

## Build from source

See [CONTRIBUTING.md](CONTRIBUTING.md). `.\Build.ps1 -Runtime all` runs `svelte-check`, Vite build, `CoreAndBridge.Tests`, publishes `Standalone` and `Lite` for `x64` & `ARM64`, packages `Source.zip`, regenerates `inputs.cdx.json`, and writes `artifacts/local/all/SHA256SUMS.txt`. Original code is [MIT licensed](LICENSE); [third-party notices](THIRD-PARTY-NOTICES.md) apply separately.

## Repository layout

| Directory | Purpose |
| --- | --- |
| [src/App](src/App/) | Windows shell, CLI entry points, updater and WebView2 bridge |
| [src/Core](src/Core/) | Zero-dependency disk analysis, update sources, AI Radar, FileGuard and cleanup safeguards |
| [ui](ui/) | Svelte 5 interface and synthetic browser demo |
| [locales](locales/) | 9 translation dictionaries (972 synced keys) |
| [tests](tests/) | .NET regression suite (1,441 console checks, 1,444 native checks), layout & browser demo checks |
| [packaging](packaging/) | WinGet and Scoop manifests, third-party licenses |
| [docs](docs/) | Website, offline demo, architecture and CLI guides |
