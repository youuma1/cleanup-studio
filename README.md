<div align="center">

<img src="assets/icon.svg" alt="Cleanup Studio icon" width="84" height="84" />

# Cleanup Studio

**Windows Disk X-Ray, Universal Update Center, AI Model Radar & Reversible Tweaks**

*One fast, open-source Windows 10/11 desktop app — no admin rights (`asInvoker`), zero telemetry, reversible Quarantine, MIT license.*

[![Latest Release](https://img.shields.io/github/v/release/youuma1/cleanup-studio?label=release&color=14b8a6)](https://github.com/youuma1/cleanup-studio/releases/latest)
[![Windows CI](https://github.com/youuma1/cleanup-studio/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/youuma1/cleanup-studio/actions/workflows/ci.yml)
[![License MIT](https://img.shields.io/badge/license-MIT-3b82f6)](LICENSE)
[![Windows 10/11 x64 | ARM64](https://img.shields.io/badge/Windows%2010%2F11-x64%20%7C%20ARM64-0078D4)](https://github.com/youuma1/cleanup-studio/releases/latest)
[![Lite x64](https://img.shields.io/badge/Lite%20x64-~1.2%20MB-0ea5e9)](https://github.com/youuma1/cleanup-studio/releases/latest/download/Lite-x64.zip)
[![Browser Demo](https://img.shields.io/badge/Interactive%20Demo-Try%20in%20Browser-6366f1)](https://youuma1.github.io/cleanup-studio/demo/)

[Русский](README.ru.md) · **[Download for Windows](#download--choose-a-build)** · **[Interactive Browser Demo](https://youuma1.github.io/cleanup-studio/demo/)** · [Website](https://youuma1.github.io/cleanup-studio/) · [Changelog](CHANGELOG.md) · [Security](SECURITY.md)

<br />

<img src="docs/media/social-preview.png" alt="Cleanup Studio showcase banner" width="900" />

</div>

---

## Download & choose a build

| Your Windows PC | Download | Why choose this build |
| --- | --- | --- |
| **Windows 10/11 (Intel / AMD x64)** — **Recommended** | **[CleanupStudio-2.4.0-Setup-x64.exe](https://github.com/youuma1/cleanup-studio/releases/download/v2.4.0/CleanupStudio-2.4.0-Setup-x64.exe)** | Modern Inno Setup installer (per-user without UAC by default, optional all-users, Start Menu shortcuts, keeps user data on uninstall). Requires WebView2. |
| **Windows on ARM (Snapdragon / ARM64)** | **[CleanupStudio-2.4.0-Setup-arm64.exe](https://github.com/youuma1/cleanup-studio/releases/download/v2.4.0/CleanupStudio-2.4.0-Setup-arm64.exe)** | ARM64 installer (CI-built and attested; physical ARM64 hardware verification pending). |
| **Portable x64** (self-contained) | **[Standalone-x64.zip](https://github.com/youuma1/cleanup-studio/releases/download/v2.4.0/Standalone-x64.zip)** | Extract and run `Cleanup Studio.exe`. Bundles .NET 10; requires WebView2. |
| **Portable ARM64** (self-contained) | **[Standalone-arm64.zip](https://github.com/youuma1/cleanup-studio/releases/download/v2.4.0/Standalone-arm64.zip)** | Self-contained portable ARM64 build. |
| **Lite x64** (~1.2 MB) | **[Lite-x64.zip](https://github.com/youuma1/cleanup-studio/releases/download/v2.4.0/Lite-x64.zip)** | Same full app; uses an existing **.NET 10 Desktop Runtime (x64)** + WebView2. |
| **Lite ARM64** (~1.1 MB) | **[Lite-arm64.zip](https://github.com/youuma1/cleanup-studio/releases/download/v2.4.0/Lite-arm64.zip)** | Same full app for ARM64; requires **.NET 10 Desktop Runtime (ARM64)** + WebView2. |
| **Scoop** | `scoop bucket add youuma1 https://github.com/youuma1/scoop-bucket` <br /> `scoop install cleanup-studio` | Installs Standalone ZIP with pinned SHA-256 hashes. |
| **WinGet** | [`microsoft/winget-pkgs#508663`](https://github.com/microsoft/winget-pkgs/pull/508663) | Validated manifests live in [`packaging/winget/`](packaging/winget/) while review is pending. |

> **Current release · v2.4.0.** Users on **v2.3.0** can update via in-app self-update or download v2.4.0 directly. Updating from **v2.2.0** requires a **one-time manual update** (v2.2.0 had bugs in `ApplyInstaller`, `ApplyPortable`, and WUA COM). See [`CHANGELOG.md`](CHANGELOG.md) for full release notes.
>
> **SmartScreen & verification:** release binaries are **not Authenticode-signed yet**, so Windows SmartScreen may warn on first run. Verify exact checksums from [`SHA256SUMS.txt`](https://github.com/youuma1/cleanup-studio/releases/download/v2.4.0/SHA256SUMS.txt), the CycloneDX SBOM ([`inputs.cdx.json`](https://github.com/youuma1/cleanup-studio/releases/download/v2.4.0/inputs.cdx.json), 73 locked components), and GitHub Artifact Attestations:
>
> ```powershell
> Get-FileHash -Algorithm SHA256 .\CleanupStudio-2.4.0-Setup-x64.exe
> gh attestation verify .\CleanupStudio-2.4.0-Setup-x64.exe -R youuma1/cleanup-studio --signer-workflow youuma1/cleanup-studio/.github/workflows/release.yml
> ```
>
> *(VirusTotal note: on 2026-12-29, Bkav Pro flagged v2.1.0 `Lite-x64.zip` 1/68 as W32.Malware.22154A28; v2.4.0 binaries were not uploaded to VirusTotal. See [Code Signing Policy](docs/CODE_SIGNING_POLICY.md).)*

---

## Try it in 30 seconds — no install required

Prefer to explore first? **[Open the offline interactive browser demo](https://youuma1.github.io/cleanup-studio/demo/)** (100% synthetic sample data, zero network requests):

[Smart Scan](https://youuma1.github.io/cleanup-studio/demo/#smart-scan) · [Disk X-Ray](https://youuma1.github.io/cleanup-studio/demo/#disk-x-ray) · [Update Center](https://youuma1.github.io/cleanup-studio/demo/#updates) · [AI Radar](https://youuma1.github.io/cleanup-studio/demo/#ai-radar) · [Windows Tweaks](https://youuma1.github.io/cleanup-studio/demo/#windows-tweaks)

### Interface preview (dark & light themes)

| Dashboard (Dark) | Dashboard (Light) |
| --- | --- |
| ![Cleanup Studio Dashboard Dark](docs/screenshots/dashboard.png) | ![Cleanup Studio Dashboard Light](docs/screenshots/light-theme.png) |

| Disk X-Ray · Treemap, Spectrum & Counts | Universal Update Center · 25 Source Groups |
| --- | --- |
| ![Disk X-Ray Treemap](docs/screenshots/disk-treemap.png) | ![Universal Update Center](docs/screenshots/updates.png) |

| AI Radar · GGUF Metadata, VRAM Fit & Duplicates | Reversible Windows Tweaks & Snapshot Undo |
| --- | --- |
| ![AI Radar](docs/screenshots/ai-radar.png) | ![Windows Tweaks](docs/screenshots/tweaks-undo.png) |

| Developer & Shader Cache Inspector | Game Library Detective |
| --- | --- |
| [![Developer Storage Inspector](docs/screenshots/dev-inspector.png)](docs/screenshots/dev-inspector.png) | [![Game Library Detective](docs/screenshots/game-detective.png)](docs/screenshots/game-detective.png) |

[System Storage & Readiness](docs/screenshots/system-readiness.png) · [Aggregate Share Card (path-free PNG)](docs/screenshots/share-card.png)

The local Audit Timeline opens the linked Undo Center group, shows read-only log capacity with `>= 80%` warning and `100%` pause banners (without affecting Undo Center), and supports manually removing old completed entries. The timeline filters recent operations by section, status and date. Exports omit free-text details. Update Center previews batch order and planned snapshots, and Disk X-Ray has filter presets and arrow-key navigation.

In the local preview, **Security & Transparency → Cleanup Studio health** checks indexed registry and task backups, relocation links and quarantine metadata. The [read-only CLI check](docs/CLI.md) reports aggregate results. Resetting stale caches leaves rollback files intact.

**Startup** shows offline signature details for SendTo and ShellNew targets. Eligible single-value user templates (`NullFile`, simple `FileName`, binary `Data` and narrowly scoped `Command`) require confirmation and a verified UTF-16 backup. Restore them in Undo Center. **Updates** lists due pin and skip reminders. Clear a reminder, extend it by 14, 30 or 90 days, or remove the local restriction. Reminders never expire a rule automatically.

The preview also includes audit-script export, startup snapshot history with path-free comparisons and WinGet version checks in migration profiles.

The local preview adds [Cleanup Studio health](docs/screenshots/self-diagnostics.png) for app data and obsolete caches, a Clean start comparison on the [dashboard](docs/screenshots/dashboard.png), and storage markers in the [treemap](docs/screenshots/disk-treemap.png). Source diagnostics identifies readable MSIX or standalone WinGet settings without starting WinGet.

In the local preview, [Dev Space](docs/screenshots/dev-git.png) can move selected unlinked Python environments into app quarantine and restore a partially moved group. System reserves previews dead user association commands and saves a verified registry backup before removing a command value. [Source diagnostics](docs/screenshots/update-sources.png) includes an offline configuration summary for WinGet, Chocolatey and Scoop. [Security & Transparency](docs/screenshots/trust-diff.png) compares two anonymized support archives.

---

### In the local preview

[Maintenance workflows](docs/screenshots/dashboard.png) run read-only previews across cleanup caches, custom rules, developer stores, AI Radar, Startup, and Updates before asking for step-by-step confirmation.

Disk X-Ray adds a virtualized scroll viewport for 100k+ item lists, compound smart filters (`*.vhdx >10gb >90d`), tree snapshot delta badges, folder bookmarks, and a persistent reusable SHA-256 cache for faster repeat duplicate scans.

AI Radar adds `Multimodal (mmproj)` bundle detection, a read-only Ollama store audit (valid/corrupt manifests, missing refs, fail-closed orphans), `OLLAMA_MODELS` / `HF_HOME` relocation planning, verified NTFS/ReFS directory junction moves with emergency rollback, and `4K`/`8K`/`32K`/`128K` VRAM context presets.

Startup adds localized `__MSG__` browser extension names with human-readable permission risk badges, read-only Explorer Shell Extension (`ContextMenuHandlers`) auditing with offline Authenticode checks, publisher grouping, and heuristic startup-impact badges. Installed Apps & Updates add on-demand disk footprint measurement, update policies, preflight free-space checks, MSI/WinGet error diagnostics, and JSON/CSV/HTML inventory export. Standalone print-A4 HTML reports include inline SVG charts with strict offline CSP.

[Dev Space](docs/screenshots/dev-git.png) can check trusted Git projects, inspect Docker `system df`, WSL2 `.vhdx` disks and developer package caches. [Preview folder rules](docs/screenshots/cleanup-rules.png) by filename pattern and age (depth 0–8), [review Undo Center](docs/screenshots/recovery.png), [compare startup snapshots](docs/screenshots/startup-diff.png), or [review a portable environment profile](docs/screenshots/environment-preview.png) without applying changes.

After a scan, [save the checked categories](docs/screenshots/cleanup-selection.png) for each of the four cleanup profiles. Restore them on a later scan to review the available items and their current size. Permanent deletion and the Windows Recycle Bin are excluded.

[Compare two daily free-space readings](docs/screenshots/space-history.png) on the dashboard. In [AI Radar](docs/screenshots/ai-radar.png), adjust context and KV cache precision to compare estimated memory across possible variants of a model. Only the duplicate scan verifies copies.

**Local preview · Update Center, Health & Diagnostics** — [Inspect source diagnostics](docs/screenshots/update-sources.png) across multiple Python and distinct global Node prefixes, run on-demand `pip check`, copy exact rollback commands (`WinGet`, `pip`, `npm`, `pnpm`, `uv`, `pipx`, `Bun`, `Deno`, `Chocolatey`) from History, download opt-in GitHub release assets with `SHA256SUMS` verification (never auto-executed), review read-only [System Health & Browser Profiles](docs/screenshots/system-readiness.png) (Pending Reboot, Defender, drive health, `WinSxS`/`System Restore` guidance, protected browser data badges), export an anonymized Support Bundle (`--support-bundle`), deduplicate NTFS hardlinks in Disk X-Ray, use `!exclude` globs in custom cleanup rules, and inspect ComfyUI / Stable Diffusion WebUI / GPT4All / Jan / KoboldCpp / InvokeAI stores in AI Radar. [CLI examples](docs/CLI.md) cover inventory, diagnostics and update reports.

## What Cleanup Studio does

**Local preview, unreleased.** Open the [space action plan](docs/screenshots/space-plan.png) after running scans. It counts identified files once across sources and leaves hard links and cloud-only files out of the estimate. [Installer matches](docs/screenshots/installers.png) are hints only. [Platform checks](docs/screenshots/system-readiness.png) run on request.

| Module | Highlights |
| --- | --- |
| **Disk X-Ray & Forecast** | SSD/NVMe-aware parallel directory walk (sequential on HDD/USB), HiDPI Treemap & Sunburst, logical vs. physical (`PhysicalBytes`) sparse/compressed sizes, OneDrive cloud-placeholder protection, real file/folder counts on `StorageSpectrum`, top-12 extension chips inside `Other`, largest-files filters (type/size/extension/age), **“Find duplicates here”** pivot, **“Where did my space go?”** snapshot diffs (tracking both grown and shrunken folders), and outlier-resistant **Theil-Sen** Storage Forecast. |
| **Universal Update Center** | **25 source groups** in one queue: WinGet + 19 CLI package managers plus Windows Update software & drivers (WUA COM), Defender signatures, WSL 2, and read-only system runtimes; live progress stage/% and collapsible sanitized output log during updates, `from → to` version deltas, targeted manager-only post-update refresh, safe-first queue ordering (`patch`/`minor` before `major`), driver exclusion from bulk actions, pins, release notes, and persistent History. |
| **AI Radar** | Unified scanner for **Ollama** (shared-blob graph & fail-closed orphan detection), **LM Studio 0.4+**, **`llama.cpp`**, **Foundry Local**, **ModelScope**, **HuggingFace Hub & Xet**, **Lemonade**, **Unsloth**, **Docker Model Runner** (read-only), **ComfyUI** (`output` strictly protected), **Stability Matrix / InvokeAI / SwarmUI**, **Jan**, **KoboldCpp**, and **vLLM / PyTorch / Triton / CUDA / AI IDE** caches; zero-dependency GGUF v2/v3 header parser, DXGI VRAM/RAM fit estimator, streaming live discovery, and fast 1 MiB-buffered cancellable SHA-256 duplicate detection. |
| **Cleanup, Downloads & Dev Space** | **72 safe opt-in cleanup categories** across 4 profiles (`Basic`, `GamerMedia`, `Developer`, `All`) with determinate step/byte progress, structured **“What resets”** inspector, HTML/JSON result export, Smart Downloads Sweeper, manifest-verified Dev Space build artifact cleanup (`.sln`/`.slnx`, `Cargo.toml`, `package.json`, `pyproject.toml`, `build.zig`), and strictly read-only Docker/WSL2 `.vhdx` inspection. |
| **Duplicates, Quarantine & Undo** | SSD/HDD-adaptive 3-point + full SHA-256 Duplicate Finder with explicit keeper selection; crash-safe journaled **Quarantine** (`Prepared → Moved → Committed`) with in-place SHA-256 verification and one unified Undo timeline across Quarantine, Startup toggles, and HKCU tweaks. |
| **Games, Startup, Store & Tweaks** | Steam (`appmanifest_*.acf` + `localconfig.vdf` `LastPlayed` fallback), Epic, GOG, Ubisoft, EA & Xbox game breakdown (Game / Workshop / Shaders); Startup manager with offline Authenticode + Windows Catalog (`CatRoot`) verification, Scheduled Tasks & `RunOnce`; safe AppX viewer; **53 reversible HKCU tweaks + 3 read-only AI diagnostics** with compact quick-profile chips, drift detection, and exact raw-byte registry rollback. |
| **Trust Center, CLI & 9 Languages** | Runtime ACL/privilege/WebView2 trust checks, opt-in SHA-256 verified self-update, schema v2 HTML/JSON reports with `Privacy Mode`, read-only CLI (`docs/CLI.md`), and **9 embedded Brotli languages** (`EN`, `RU`, `DE`, `ES`, `FR`, `ZH-CN`, `JA`, `PT-BR`, `CS`). |

---

## Why Cleanup Studio?

| Capability | Cleanup Studio | UniGetUI | WizTree | WinDirStat | BleachBit |
| --- | :---: | :---: | :---: | :---: | :---: |
| Open source | MIT | GPL v3 | Closed | GPL v3 | GPL v3 |
| Runs without admin (`asInvoker`) | Yes | Partial | MFT needs UAC | Partial | Partial |
| 20 package managers + Windows Update, drivers, Defender, WSL, runtimes | Yes (**25 groups**) | Package managers only | — | — | — |
| Disk treemap + snapshot diffs + forecast | Yes | — | Faster raw NTFS MFT | Treemap only | — |
| Local AI Model Radar + shared-blob graph | Yes | — | — | — | — |
| Reversible Quarantine + exact HKCU tweak undo | Yes | — | — | — | Delete / shred |
| 53 reversible Windows tweaks + drift detection | Yes | — | — | — | — |
| Portable ~1.2 MB Lite + SBOM + attestations + browser demo | Yes | Installer | Portable | Portable | Portable |

> **Honest notes:** **WizTree** remains faster on raw NTFS MFT scans because it elevates to read the MFT directly. **UniGetUI** offers broader package install/uninstall workflows. **BleachBit** includes more third-party application-specific cleaners. Cleanup Studio stays `asInvoker`, puts reversible Quarantine and explicit review first, and combines disk, updates, AI models, cleanup, and tweaks in one compact app.

---

## Security, privacy & zero telemetry

See [`docs/architecture.md`](docs/architecture.md) and [`SECURITY.md`](SECURITY.md):

- **No administrator rights by default (`asInvoker`):** runs with your normal user token. Single validated actions (Windows Update, drivers, Defender, WSL, all-users startup, or machine-scope Setup update) request point UAC only after explicit in-app confirmation.
- **Zero background telemetry:** no analytics, accounts, crash uploads, or startup network calls. Package scans run on demand; release checks are opt-in (max once per 24h) and verified against `SHA256SUMS.txt`.
- **Zero-Network WebView2 & `FileGuard`:** embedded UI served solely on `https://app.cleanupstudio.localhost/` with strict CSP (`connect-src 'none'`), zero `innerHTML`/`{@html}`/`eval`, `System32`-pinned P/Invoke, handle-pinned directory traversal rejecting junctions/reparse points/cloud hydration, and `UseShellExecute = false` + `ArgumentList` for all external commands.

---

## CLI

Run read-only scans, snapshots, quarantine integrity checks, and reports without launching WebView2 (full reference in **[`docs/CLI.md`](docs/CLI.md)**):

```powershell
& '.\Cleanup Studio.exe' --version | Out-Host
& '.\Cleanup Studio.exe' --scan-json --profile Basic --privacy | Out-Host
& '.\Cleanup Studio.exe' --quarantine-check --privacy | Out-Host
& '.\Cleanup Studio.exe' --snapshot ai-report --format markdown --redact | Out-Host
& '.\Cleanup Studio.exe' --report --format html --privacy --output .\report.html
& '.\Cleanup Studio.exe' --dry-run --json --profile Basic | Out-Host
& '.\Cleanup Studio.exe' --apps-json --privacy --output .\apps.json
& '.\Cleanup Studio.exe' --startup-json --privacy --output .\startup.json
```

---

## Honest limitations

- Disk X-Ray totals report logical sizes including cloud placeholders; sparse/compressed files can use less physical disk space. Moving files to Quarantine does not free disk space until permanent purge.
- Portable self-update refuses executable paths at or above `MAX_PATH` (260 characters) before download; move the portable folder to a shorter path or update manually.
- Real installs, uninstalls, user-file cleanup, and OS registry tweaks are validated on isolated synthetic fixtures rather than live personal data. Setup EXEs are compiled and attested in CI with Inno Setup 6.7.1; physical ARM64 hardware, ReFS volumes, and live Windows Sandbox Setup/WUA end-to-end runs remain outside local automation.

## Build from source

See [`CONTRIBUTING.md`](CONTRIBUTING.md). Run `.\Build.ps1 -Runtime all` in Windows PowerShell 5.1 to run `svelte-check`, Vite build, `CoreAndBridge.Tests`, publish `Standalone` & `Lite` (`x64` / `ARM64`), package `Source.zip`, regenerate `inputs.cdx.json`, and write `SHA256SUMS.txt`. Original code is [MIT licensed](LICENSE); [third-party notices](THIRD-PARTY-NOTICES.md) apply separately.

| Directory | Purpose |
| --- | --- |
| [`src/App`](src/App/) | Windows shell, CLI, updater, tray/icon integration, and WebView2 bridge |
| [`src/Core`](src/Core/) | Zero-dependency disk analysis, update sources, AI Radar, FileGuard, and cleanup core |
| [`ui`](ui/) | Svelte 5 + TypeScript UI and synthetic offline browser demo |
| [`locales`](locales/) | 9 embedded Brotli translation dictionaries (1,023 synced keys) |
| [`tests`](tests/) | .NET regression suite, native WebView2 matrix, and Playwright demo suites |
| [`installer`](installer/) | Localized Inno Setup 6.7.1 modern dynamic installer & light/dark artwork |
| [`packaging`](packaging/) | WinGet and Scoop manifests and third-party license notices |
| [`docs`](docs/) | Landing page, offline demo, screenshots, architecture, and CLI guides |
