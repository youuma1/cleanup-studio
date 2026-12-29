[Русский](README.ru.md) · **[Download for Windows](#download--choose-a-build)** · **[Try the browser demo](https://youuma1.github.io/cleanup-studio/demo/)** · [Website](https://youuma1.github.io/cleanup-studio/) · [Changelog](CHANGELOG.md) · [Security](SECURITY.md)

# Cleanup Studio — Windows Disk & AI Model Analyzer

Open-source Windows 10/11 utility (`.NET 10`, `Svelte 5`, `WebView2`, portable, no admin, MIT, zero telemetry) — **v2.0.0**.

[![Latest Release](https://img.shields.io/github/v/release/youuma1/cleanup-studio?label=release)](https://github.com/youuma1/cleanup-studio/releases/latest)
[![Windows CI](https://github.com/youuma1/cleanup-studio/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/youuma1/cleanup-studio/actions/workflows/ci.yml)
[![License MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)
[![Platform Windows 10/11](https://img.shields.io/badge/platform-Windows%2010%2F11%20(x64%20%7C%20ARM64)-0078D4)](https://github.com/youuma1/cleanup-studio/releases/latest)
[![Lite x64 ~1.04 MB](https://img.shields.io/badge/Lite%20x64-~1.04%20MB-14b8a6)](https://github.com/youuma1/cleanup-studio/releases/latest/download/Lite-x64.zip)
[![Interactive Demo](https://img.shields.io/badge/demo-live%20in%20browser-6366f1)](https://youuma1.github.io/cleanup-studio/demo/)

See what’s filling your Windows drive. Map large folders, compare snapshots over time, and find duplicate local AI models. Review files before moving them to **Quarantine**, where you can restore them.

Try a workflow with sample data. [Review a cleanup](https://youuma1.github.io/cleanup-studio/demo/#smart-scan) · [Map disk usage](https://youuma1.github.io/cleanup-studio/demo/#disk-x-ray) · [Review AI model copies](https://youuma1.github.io/cleanup-studio/demo/#ai-radar) · [Preview a Windows tweak](https://youuma1.github.io/cleanup-studio/demo/#windows-tweaks)

![Disk X-Ray dashboard with demo data](docs/screenshots/dashboard.png)

[Light theme](docs/screenshots/light-theme.png) · [Share Card without names or paths](docs/screenshots/share-card.png) · [Try the browser demo](https://youuma1.github.io/cleanup-studio/demo/)

---

## Download & choose a build

Choose **Standalone** for your Windows architecture, extract the ZIP, and open **Cleanup Studio.exe**. All builds require WebView2. Choose **Lite** if you already have the matching .NET 10 Desktop Runtime.
Check your architecture in **Settings → System → About → System type**.

| Build / Channel | Arch | Size (`v2.0.0`) | Requirements & notes |
| --- | --- | ---: | --- |
| **[Standalone-x64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Standalone-x64.zip)** *(Recommended)* | x64 | ~44.8 MiB (`46,976,691` B) | Self-contained (.NET 10 bundled). Requires WebView2 Runtime. |
| **[Standalone-arm64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Standalone-arm64.zip)** | ARM64 | ~43.0 MiB (`45,060,564` B) | Self-contained for Windows ARM64 (CI-built & layout-verified; not yet tested on physical ARM64 hardware). |
| **[Lite-x64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Lite-x64.zip)** | x64 | **~1.04 MB** (`1,035,151` B) | Requires installed .NET 10 Desktop Runtime (x64) + WebView2. |
| **[Lite-arm64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Lite-arm64.zip)** | ARM64 | **~1.01 MB** (`1,010,012` B) | Requires installed .NET 10 Desktop Runtime (ARM64) + WebView2. |
| **[Scoop](https://scoop.sh)** (`youuma1/scoop-bucket`) | x64 / ARM64 | Standalone | `scoop bucket add youuma1 https://github.com/youuma1/scoop-bucket` → `scoop install cleanup-studio` |
| **WinGet** *(pending review)* | x64 / ARM64 | Standalone | Validated manifests live in [`packaging/winget/`](packaging/winget/); submission under review in [`microsoft/winget-pkgs#508663`](https://github.com/microsoft/winget-pkgs/pull/508663). |

> **Signing & SmartScreen:** The `v2.0.0` binaries are **not Authenticode-signed**, so Windows SmartScreen may warn on first run. Zero telemetry and no background network requests run by default. See [Code Signing Policy](docs/CODE_SIGNING_POLICY.md).

### Verify checksums & build provenance

Every release includes [`SHA256SUMS.txt`](https://github.com/youuma1/cleanup-studio/releases/latest/download/SHA256SUMS.txt), a CycloneDX SBOM ([`inputs.cdx.json`](https://github.com/youuma1/cleanup-studio/releases/latest/download/inputs.cdx.json), 73 locked components), and [GitHub Artifact Attestations](SECURITY.md#verify-release-provenance):

```powershell
Get-FileHash -Algorithm SHA256 .\Standalone-x64.zip
gh attestation verify .\Standalone-x64.zip -R youuma1/cleanup-studio --signer-workflow youuma1/cleanup-studio/.github/workflows/release.yml
```

**VirusTotal (v2.0.0, 2026-12-28):** [Standalone-x64.zip (0/63)](https://www.virustotal.com/gui/file/b7c4b68bdd406806342417fe33d488dd52eafa88c7b13bc401158b524a68ce5f) · [Standalone-arm64.zip (0/49)](https://www.virustotal.com/gui/file/a7f93b05deb4b272ef8f9b695449c9abf09715752d0b0c1ebbf5d36686ab4f37) · [Lite-x64.zip (1/49)](https://www.virustotal.com/gui/file/43980ab73772f97f4a89a2b9edcd22d48a2e9272b23796a969488803aaa5dc70) · [Lite-arm64.zip (0/50)](https://www.virustotal.com/gui/file/3d93c99ea969e0f2d7814bd4d5dff18452934c541337b216b64d2441a2d31afd). Bkav Pro flagged Lite-x64.zip as `W32.Malware.3CD34C28`. This may be a false positive.

---

## Why Cleanup Studio?

| Capability | Cleanup Studio | WizTree | WinDirStat | BleachBit | CCleaner |
| --- | :---: | :---: | :---: | :---: | :---: |
| Open source (MIT) & zero telemetry | Yes | Closed | GPL v3 | GPL v3 | Closed / Telemetry |
| Runs without admin (`asInvoker`) | Yes | MFT needs UAC | Partial | Partial | Installer / UAC |
| Local AI Model Radar (`Ollama`, `LM Studio`, `ComfyUI`, `HF`) + shared-blob graph | Yes | — | — | — | — |
| Crash-safe Quarantine & Exact HKCU Snapshot Undo | Yes | — | — | Delete / shred | Limited |
| Docker / WSL2 `.vhdx` read-only guard + 2026 dev caches | Yes | — | — | Partial | — |
| Portable ~1.04 MB Lite + CycloneDX SBOM + GitHub Attestations + Live browser demo | Yes | Portable | Portable | Portable | — |

> **Honest note:** **WizTree** is still faster for raw NTFS MFT scanning because it reads the MFT directly with administrator privileges. Cleanup Studio intentionally stays `asInvoker` (zero UAC) and combines visual disk analysis (`PhysicalBytes`, Treemap 2.0, snapshot diffs) with local AI Radar, safe developer/shader caches, and reversible Quarantine & Undo.

---

## New in 2.0.0

[PR #38](https://github.com/youuma1/cleanup-studio/pull/38) groups navigation into seven sections and adds on-demand updates from multiple package managers. Disk X-Ray reuses indexed paths for comparisons. Quarantine now supports cross-page search and cancellable batch purges.

## New in 1.9.0

- **Design System 2.0 & UI streamlining (PR #34):** Six themes aligned with native Windows DWM caption colors, Windows High Contrast (`forced-colors: active`), Dashboard `ImpactCard` and AI Radar promoted first, interactive Disk X-Ray **Sunburst** (unified denominator, `Other` tail, keyboard `Explore`), 16 Before→After vector tweak previews, 6 miniature theme cards, 4 Share Card presets, unified `Quarantine ↔ Undo Center` switcher, and a zero-`innerHTML` bilingual landing page with shareable demo routes.
- **Quarantine batch purge & WinGet Update Center (PR #34):** Explicit `Select page` vs. filter-scoped `Select all N`, `Clear`, live counters, `PurgeSelected` with progress/cancel and honest partial-failure summaries; redesigned Updates tab with summary header, `All / Pinned / Not pinned` filter, per-row `Update` CTA, checkboxes + `Update selected`, retry states, and `Pinned` protection in `Update all`.
- **AI Radar in-app Quarantine & Direct Delete (PR #34):** Direct in-app Quarantine and permanent deletion across local model formats with shared-layer confirmation defaulting to safe single-model removal, `ReadOnly` clearing on verified open handles, safe internal Hugging Face symlink unlinking, concrete busy-file paths + `Retry`, and `deferScan` on single-model drop.
- **Audit hardening, analyzers & CI (PR #33, #34):** Real UTC `LastWriteUtc` duplicate selection (`Keep newest` / `Keep oldest` disabled when dates are missing), fail-closed WSL/Docker protected root discovery, zero empty `catch {}` blocks (`AuditLogStore.LastWriteFailed`), 5s WebView2 recovery drain timeout, typed `ToolPlan`/`HubPlan` records (`0 CA*`, `0 CS8602` in `Core`/`App`), 15-cycle renderer soak test, `EdgeCaseFuzzTests`, Playwright demo CI checks, **862** synced locale keys, and **`1,186 passed`** console checks in CI.

## New in 1.8.1

- **Quarantine & recovery integrity (PR #26, #28):** Durable `pending.log`/`restore.log`/`purge.log` recovery, `.partial` cross-volume staging with SHA-256 verification, explicit `:Zone.Identifier:` ADS preservation (`BackupRead`/`BackupWrite` on exclusive handles; unexpected streams rejected with `-32003`), `FILE_BASIC_INFO` preservation, `OldFolders` safety enforcement, paged quarantine reviews (100/page, 10,000-group bulk cap), and `--quarantine-check` locked retry.
- **WinGet, DISM, Startup, Undo & Updater hardening (PR #27, #28):** Detached mutating `winget upgrade`/`DISM` processes, real `GetOEMCP()` + `/English` DISM output, WinGet reboot exit codes (`0x8A150109`–`0x8A15010B`, `3010`), strict `IsCriticalSystemEntry` allowlist, confirmed-only `startup-history.json`, `--startup-approved` deadline, rollback relaunch notice (`--update-rolled-back <id>`), and `recovery-required.marker` protection.
- **AI Radar, Storage Snapshots, Games & UI (PR #28):** Faster blob graph and snapshot diff aggregation, Game Library paging sorted by actual play time, scoped visible selections, case-insensitive locale duplicate guards (`Move to Quarantine` merged across all 9 locales), renderer crash recovery hardening, atomic archive/SBOM/checksum staging, and `977 passed` console checks.

## New in 1.8.0

- **AI Radar 3.1 (2026 local AI coverage & multi-file bundles):** Discovery across **LM Studio 0.4+** (`.lmstudio-home-pointer`, `LMSTUDIO_HOME`, `settings.json`, `llmster` process guard), **`llama.cpp`** (extensionless GGUF magic header), `HF_HUB_CACHE`, **ModelScope**, **Microsoft Foundry Local**, **Lemonade**, **Unsloth**, **Docker Model Runner** (read-only OCI store), **Jan**, **Atomic Chat**, **AnythingLLM**, **Open WebUI Desktop**, **GPT4All**, **Msty**, **LocalAI**, **Stability Matrix**, **InvokeAI**, **SwarmUI**, and **Whisper / TTS**. Atomic grouped Quarantine/Undo for sharded GGUF + exclusive `mmproj`, sharded Safetensors + `.index.json`, ONNX + `.onnx.data`, and `.litertlm`/`.task`. Safe cleanup of interrupted Ollama `*-partial`, `*.gguf.part`/`*.safetensors.download`, and Hugging Face Xet caches with a 15-minute freshness guard and live re-check before moving.
- **Developer Storage Inspector 2.0 & GPU shaders:** Added `Playwright`, `vcpkg`, `Deno`, `Zig`, `Flutter / Dart Pub` (read-only), `Electron`, `Cypress`, `Puppeteer`, and `Intel ShaderCache`; `.slnx` / `.svelte-kit` / `.astro` in `DevSpace`; expanded NVIDIA (`PerDriverVersion\DXCache`, `OptixCache`) and AMD (`DxcCache`, `VkCache`) shader cache rules.
- **Zero-dependency `Core`, `System32` hardening & ~922 KB Lite build:** Replaced `System.Management` and `ServiceController` with ABI-aligned native `NtQuerySystemInformation` and `advapi32` SCM calls, pinned P/Invoke DLL resolution to `DllImportSearchPath.System32`, Brotli-packed embedded desktop JS/CSS (`Lite-x64.zip` = `921,617` B, SBOM = `74` locked components), and added zero-syscall `PhysicalBytes` / sparse & compressed reporting in Disk X-Ray.
- **Quarantine, Undo, Duplicate Finder, Apps, Startup, WinGet & a11y:** In-place **Check selected** SHA-256 verification, full-group Undo checks, directory tree SHA-256 digests, `--quarantine-check` CLI, SSD/HDD-adaptive 3-point `DuplicateFinder`, `ProcessOwner` optimization, shell-wrapper uninstaller blocking (`cmd`/`powershell`/`wscript`/`cscript`/`mshta`) with a **Settings → Apps** fallback, local executable company metadata (`FileVersionInfo.CompanyName`) in Startup (no signature verification), multilingual `WinGet` parsing (`0x8A150063` `PIN_DOES_NOT_EXIST` and fullwidth CJK `：` support), `UpdateSwap` orphan artifact pruning and GitHub API fallback, modal focus trap/restoration in `confirmation.ts` / `ShortcutsDialog`, and +133 regression checks (`793 passed`).

See [CHANGELOG.md](CHANGELOG.md) for earlier releases (`v1.7.0`, `v1.6.0`, `v1.5.x`).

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
| **Disk Map, PhysicalBytes & Forecast** | HiDPI Canvas Treemap, zero-syscall `PhysicalBytes` for sparse/compressed NTFS files, cloud-only placeholder awareness (no accidental OneDrive hydration), **"Where did my space go?"** multi-window snapshot diffs (since last run / 7d / 30d), and linear Storage Forecast (≥ 3 daily snapshots). |
| **AI Radar 3.1** | Unified radar for **Ollama**, **LM Studio 0.4+**, **`llama.cpp`**, **Foundry Local**, **ModelScope**, **HuggingFace Hub & Xet**, **Lemonade**, **Unsloth**, **Docker Model Runner** (read-only OCI), **ComfyUI** (`output` strictly excluded, `temp` separate), **Stability Matrix / InvokeAI / SwarmUI**, **Jan**, **KoboldCpp**, and **vLLM / PyTorch / Triton / CUDA / AI IDE** caches with shared-blob dependency graph (`AiBlobGraph`) and grouped multi-file bundles. |
| **Developer Storage Inspector 2.0** | On-demand inspector in `Dev Space`: Docker Desktop & WSL2 `.vhdx` virtual disks are **strictly read-only** with copyable maintenance commands. Safe preview & Quarantine for Gradle, Android SDK, Unity, Unreal DDC, Conda/Mamba, Poetry, Ruff, Triton, pre-commit, Composer, sccache, JetBrains Toolbox, Playwright, vcpkg, Deno, Zig, Godot, Electron, Cypress, Puppeteer, Cursor/Windsurf/VS Code `CachedData`, and DirectX/NVIDIA/Optix/AMD/Intel shader caches (`PyTorch Hub` tracked as read-only `ai-radar-ref`). |
| **Cleanup, Smart Downloads & Dev Space** | Profile-scoped cache scans (`Basic`, `GamerMedia`, `Developer`, `All` — 56 rules including LibreWolf, Notion, Figma, Obsidian, Claude Desktop, Discord Canary, Windsurf, VS Code Insiders, Ruff, Poetry), Smart Downloads Sweeper (`.exe`, `.msi`, `.msix`/`.msixbundle`, `.appx`/`.appxbundle`, `.iso`, `.img`, `.zip`, `.7z`, `.rar`, `.tar`/`.gz`/`.tgz`/`.xz`/`.bz2`/`.zst`), and manifest-verified Dev Space build artifact cleanup (`.sln`/`.slnx`, `Cargo.toml`, `package.json`, `pyproject.toml` + `.nox`/`.tox`, `build.zig`). |
| **Duplicates, Quarantine & Undo Center** | SSD/HDD-adaptive 3-point + full SHA-256 Duplicate Finder with explicit keeper selection, crash-safe journaled Quarantine (`Prepared → Moved → Committed`), in-place SHA-256 integrity checks, and one unified Undo timeline for Quarantine, Startup toggles, and HKCU tweaks. |
| **Games Inventory & Windows Tools** | Read-only Steam/Epic inventory, Startup manager with Fluent toggles and local `CompanyName` metadata, WinGet updates/pins/history, safe AppX packages, 50 reversible HKCU tweaks with Drift Detection, `Ctrl+B` sidebar toggle, `Ctrl+K` command palette (including instant X-Ray, folder analysis, updates & sidebar actions), and `?` keyboard shortcuts modal. |
| **Trust Center, Reports & 9 Languages** | Runtime checks for FileGuard ACL, process privileges, and WebView2 request filter; schema v2 HTML/JSON reports with `Privacy Mode`; 9 embedded Brotli locales (`EN`, `RU`, `DE`, `ES`, `FR`, `ZH-CN`, `JA`, `PT-BR`, `CS`, see [docs/TRANSLATING.md](docs/TRANSLATING.md)); and opt-in GitHub release checks. |

---

## Local development builds

The local build for 2.1.0 has a **1,080,447-byte Lite x64 ZIP**. Updates supports **19 external sources** plus a separate check for Cleanup Studio itself. Some tools only run on demand.

Retry one source without rescanning the others. **Patch + minor** selects forward numeric changes and skips major upgrades, downgrades and prereleases. Review the plan before installing.

The portable list contains up to 500 package IDs from scan results and their manager and source identifiers. It omits free-form names and logs. Importing the list does not install software. Privacy mode disables both import and export.

The download sizes and dependency count above describe the published release. A local build can have the same version and different contents. Use its own SHA256SUMS.txt and inputs.cdx.json. Keep package manager hashes tied to the published files.

Disk X-Ray totals are logical sizes, including cloud placeholders. Sparse and compressed files can occupy fewer bytes. Quarantining a file does not establish how much space was freed. If recovery is pending, close applications using the affected files and refresh Quarantine. The CLI integrity check leaves pending journals intact.

Storage Changes compares a limited set of folders from each snapshot. A path seen in just one snapshot says only where it was recorded. Its estimated size is excluded from the explanation of the measured change. The Games inventory shows up to 100 games or findings per page.

Dev Space inventories custom cache roots taken directly from tool environment variables. These paths are read-only. Overlapping cache paths are read-only and counted once in the summary. Paths that overlap an AI Radar reference stay outside the cache total.

Quarantine displays 100 groups per page. Page changes preserve checked groups. Changing the search or type clears them. Review the item count, file count and exact bytes before confirming permanent deletion. A batch can include up to 10,000 groups.

AI Radar accepts up to 1,000 items per operation. Choose **Move to Quarantine** for reversible cleanup. **Delete permanently** opens a review of every selected item before Windows asks for final confirmation. The byte estimate accounts for shared model layers. File sizes can differ from the actual change in disk free space. A failed operation can leave a partly removed model, so rescan before retrying.

Changing the search in Apps or AI Radar clears checked rows. In AI Radar, choosing a copy to keep or preparing the duplicate plan clears restrictive filters so you can review copies across platforms.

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

Profiles: `Basic`, `Developer`, `GamerMedia`, `All`. Use `--clean-caches` only after previewing the same profile with `--dry-run`.

After closing applications that hold quarantined files, use `--quarantine-retry` to retry interrupted moves or restores. Exit 4 means recovery is still pending.

## Security architecture · FileGuard + Zero-Trust WebView2

See [docs/architecture.md](docs/architecture.md) and [SECURITY.md](SECURITY.md):

- **Zero-Network WebView2:** Serves embedded UI resources only for exact origin `https://app.cleanupstudio.localhost/` with strict CSP (`connect-src 'none'`, 0 CDNs), no `innerHTML` / `{@html}` / `eval`, and non-admin (`asInvoker`) execution.
- **Single-use plans, `System32` P/Invoke & FileGuard ACLs:** Operations resolve opaque IDs against native state; P/Invoke DLL resolution is pinned to `DllImportSearchPath.System32`; `FileGuard` pins directory handles and rejects reparse points, junctions, and OneDrive cloud placeholders.
- **Zero Background Telemetry:** No network calls at startup by default. Update checks run only when initiated or explicitly opted into (at most once per 24 hours) and verify the archive against the same release's `SHA256SUMS.txt`.

## Build from source

See [CONTRIBUTING.md](CONTRIBUTING.md). `.\Build.ps1 -Runtime all` runs `svelte-check`, Vite build, `CoreAndBridge.Tests`, publishes `Standalone` and `Lite` for `x64` & `ARM64`, packages `Source.zip`, regenerates `inputs.cdx.json`, and writes `artifacts/local/all/SHA256SUMS.txt`. Original code is [MIT licensed](LICENSE); [third-party notices](THIRD-PARTY-NOTICES.md) apply separately.

## Repository layout

| Directory | Purpose |
| --- | --- |
| [src/App](src/App/) | Windows shell, CLI entry points, updater and WebView2 bridge |
| [src/Core](src/Core/) | Zero-dependency disk analysis, AI Radar, FileGuard and cleanup safeguards |
| [ui](ui/) | Svelte 5 interface and synthetic browser demo |
| [locales](locales/) | 9 translation dictionaries (862 synced keys) |
| [tests](tests/) | .NET regression suite (1,186 console checks in CI), layout & browser demo checks |
| [packaging](packaging/) | WinGet and Scoop manifests, third-party licenses |
| [docs](docs/) | Website, offline demo, architecture and CLI guides |
