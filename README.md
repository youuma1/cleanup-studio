[Русский](README.ru.md) · **[Try Interactive Demo](https://youuma1.github.io/cleanup-studio/demo/)** · [Website](https://youuma1.github.io/cleanup-studio/) · MIT · 9 languages · Zero telemetry

# Cleanup Studio — Windows Disk & AI Model Analyzer

Open-source Windows 10/11 utility (`.NET 10`, `Svelte 5`, `WebView2`, portable, no admin, MIT, zero telemetry) — **v1.8.0**.

[![CI](https://github.com/youuma1/cleanup-studio/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/youuma1/cleanup-studio/actions/workflows/ci.yml)
[![License MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)
[![Latest Release](https://img.shields.io/github/v/release/youuma1/cleanup-studio)](https://github.com/youuma1/cleanup-studio/releases/latest)

## Review Windows settings before changing them

Tweaks 2.0 previews the current and proposed values for 14 per-user settings. Apply changes without UAC and use Exact Snapshot Undo to restore the previous values.

## Where did your disk space go?

Start X-Ray in one click. Find large files modified in the last day, week or month. Compare snapshots to see which folders actually grew. In AI Radar, choose which copy of a model to keep.

**[Download for Windows x64 — Standalone](https://github.com/youuma1/cleanup-studio/releases/latest/download/Standalone-x64.zip)**

[Lite x64 · ~922 KB](https://github.com/youuma1/cleanup-studio/releases/latest/download/Lite-x64.zip) · [ARM64](https://github.com/youuma1/cleanup-studio/releases/latest/download/Standalone-arm64.zip) · [SHA-256](https://github.com/youuma1/cleanup-studio/releases/latest/download/SHA256SUMS.txt)

Windows 10/11. All builds require WebView2 Runtime. Standalone includes .NET. Lite requires .NET 10 Desktop Runtime. SmartScreen may flag the unsigned executable.

Or install via [Scoop](https://scoop.sh) from the personal bucket:

```powershell
scoop bucket add youuma1 https://github.com/youuma1/scoop-bucket
scoop install cleanup-studio
```

Before running, verify build provenance with [GitHub Artifact Attestations](SECURITY.md#verify-release-provenance) and compare the archive’s SHA-256 with `SHA256SUMS.txt`:

```powershell
gh attestation verify .\Standalone-x64.zip -R youuma1/cleanup-studio --signer-workflow youuma1/cleanup-studio/.github/workflows/release.yml
```

See the [Code Signing Policy](docs/CODE_SIGNING_POLICY.md) for current signing status (currently unsigned), release controls, and SignPath Foundation terms.

## New in 1.8.0

- **AI Radar 3.1 (2026 local AI coverage & multi-file bundles):** Added discovery for LM Studio 0.4+ (`.lmstudio-home-pointer`, `LMSTUDIO_HOME`, `settings.json`, `llmster` process guard), `llama.cpp` (extensionless GGUF magic header), `HF_HUB_CACHE`, ModelScope, Microsoft Foundry Local, Lemonade, Unsloth, Docker Model Runner (read-only OCI store), Jan, Atomic Chat, AnythingLLM, Open WebUI Desktop, GPT4All, Msty, LocalAI, Stability Matrix, InvokeAI, SwarmUI, and Whisper/TTS; atomic grouped Quarantine/Undo for sharded GGUF + exclusive `mmproj`, sharded Safetensors + `.index.json`, ONNX + `.onnx.data`, and `.litertlm`/`.task`; interrupted Ollama `*-partial`, `*.gguf.part`/`*.safetensors.download`, and Hugging Face Xet cache with a 15-minute freshness guard and live re-check before quarantine.
- **Developer Storage Inspector 2.0 & GPU shaders:** Added 2026 caches (`Playwright`, `vcpkg`, `Deno`, `Zig`, `Flutter / Dart Pub`, `Electron`, `Cypress`, `Puppeteer`, `Intel ShaderCache`), `.slnx` / `.svelte-kit` / `.astro` detection in `DevSpace`, and expanded NVIDIA (`PerDriverVersion\DXCache`, `OptixCache`) and AMD (`DxcCache`, `VkCache`) shader cache rules.
- **Zero-dependency `Core`, `System32` hardening & ~922 KB Lite build:** Replaced `System.Management` and `ServiceController` with aligned native Win32/NT queries (`NtQuerySystemInformation`, `advapi32` SCM), pinned P/Invoke resolution to `DllImportSearchPath.System32`, compressed embedded desktop JS/CSS with Brotli (bringing `Lite-x64.zip` down to ~922 KB and SBOM to 74 locked components), and added zero-syscall `PhysicalBytes` / sparse & compressed reporting in Disk X-Ray.
- **Quarantine, Undo, Duplicate Finder, Unlocker, Apps, WinGet & a11y:** Added in-place **Check selected** SHA-256 verification, full-group Undo validation, directory tree digests, `--quarantine-check` CLI, SSD/HDD-adaptive 3-point `DuplicateFinder`, `ProcessOwner` optimization, `InstalledAppsManager` shell-wrapper protection with a Settings → Apps fallback, `StartupManager` local publisher display (`FileVersionInfo.CompanyName`), multilingual `WinGet` parsing (`0x8A150063` `PIN_DOES_NOT_EXIST` and fullwidth CJK `：` support), `UpdateSwap` orphan artifact pruning and GitHub API fallback, modal focus trap/restoration in `confirmation.ts` / `ShortcutsDialog`, and +133 regression checks (`793 passed`).

## New in 1.7.0

The Russian UI now distinguishes reversible app storage («Корзина») from «Корзина Windows». Preview folders before cleanup and check for updates in Settings. Startup checks are optional and run at most once per day. Portable updates require a separate click and verify the ZIP against the same release’s SHA-256. See [verification limits](SECURITY.md).

![Disk X-Ray dashboard with demo data](docs/screenshots/dashboard.png)

[Light theme](docs/screenshots/light-theme.png) · [Share Card without names or paths](docs/screenshots/share-card.png)

## New in 1.6.0

[Try the browser demo](https://youuma1.github.io/cleanup-studio/demo/) with synthetic data. Changes last until the page reloads.

- **AI Radar shared-blob dependency graph (`AiBlobGraph`)** tracking physical file identities (`vol:hi:lo`), shared blobs, cross-ecosystem hard links, external link counts, and exact `EstimateReclaimable(selectedIds)` with fail-closed `VerifyPlan` / `QuarantineSelected` preserved.
- **Scriptable read-only CLI:** `--snapshot scan | diff | ai-report` (`--format json|markdown`, `--redact`/`--privacy`, `"mode"` JSON field, UTF-8 no BOM `--output`, `exit code 5` preserved, ASCII `-` Markdown headings).
- **Multi-Drive Overview, X-Ray & Dev Inspector:** last snapshot dates and counts per drive, `Clear` in `Snapshot Diff`, numeric/date-null-last sorting in `Largest Files`, env-aware read-only dev caches (`HF_HOME` excluded from `TotalCacheBytes` as `ai-radar-ref`), 9 synced locales (`690` keys), and Lite builds at ~0.99 MiB x64 (`1,036,647` bytes) / ~0.96 MiB ARM64 (`1,009,558` bytes).

See the [Code Signing Policy](docs/CODE_SIGNING_POLICY.md) for signing status and the planned SignPath Foundation application criteria.

## Games and system tools

| Game Library Detective | Windows Storage Explained & Gaming Readiness |
| --- | --- |
| [![Workshop, shaders and unmatched folders](docs/screenshots/game-detective.png)](docs/screenshots/game-detective.png) | [![Read-only Windows storage and gaming checks](docs/screenshots/system-readiness.png)](docs/screenshots/system-readiness.png) |

Compare game installs across drives and inspect orphaned Workshop content. Unmatched folders may contain saves or mods, so you can only open them in Explorer. Windows Storage Explained breaks down Windows disk usage and shows Game Mode, GPU scheduling, power and security settings without changing them.

- **Space Watch** records free space once a day. Run `--snapshot` or opt into a daily task in Settings.
- **Photo Duplicate Preview** loads JPEG and PNG thumbnails on request. Privacy Mode blocks previews.
- **Presets** transfer extension exclusions, language, theme and preview preferences in validated JSON without local paths.

## Screenshots

| Disk Space · HiDPI Treemap & Storage Changes | AI Radar · Safe Reclaim Plan |
| --- | --- |
| ![Disk Space Treemap](docs/screenshots/disk-treemap.png) | ![AI Radar 2.0](docs/screenshots/ai-radar.png) |

| Docker / WSL2 / Developer & Shader Storage Inspector | Safe Windows Tweaks & Reversible Controls |
| --- | --- |
| ![Developer & Shader Storage Inspector](docs/screenshots/dev-inspector.png) | ![Windows Tweaks](docs/screenshots/tweaks-undo.png) |

## What you can inspect & clean

| Area | How to use it |
| --- | --- |
| **Disk Map, Storage Changes & Forecast** | HiDPI Canvas Treemap, **"Where did my space go?"** multi-window diffing (since last run / 7d / 30d with zero nested double-counting and click-to-Treemap), and linear Storage Forecast (requires ≥ 3 daily snapshots). |
| **AI Radar 3.1** | Unified read-only radar for **Ollama** (fail-closed shared-blob protection + grouped Undo + `*-partial` cleanup), **HuggingFace Hub** (models, `.incomplete` & Xet cache with freshness guard, never `datasets--*`), **LM Studio 0.4+**, **llama.cpp**, **Foundry Local**, **ModelScope**, **Lemonade**, **Unsloth**, **Docker Model Runner** (read-only OCI), **ComfyUI** (`models` + `extra_model_paths.yaml`, `output` strictly excluded, `temp` separate), **Stability Matrix / InvokeAI / SwarmUI**, **Jan**, **KoboldCpp**, and **vLLM / PyTorch / Triton / CUDA / AI IDE** caches. Bundles sharded GGUF + `mmproj`, Safetensors + `index.json`, and ONNX + `.onnx.data` atomically. |
| **Docker / WSL2 & Shader Storage Inspector** | On-demand inspector in `Dev Space`: Docker Desktop & WSL2 `.vhdx` virtual disks are **strictly read-only** with copyable maintenance commands (`docker system prune`, `wsl --shutdown`). Safe preview & Quarantine for Gradle, Android SDK, Unity, Unreal DDC, and DirectX/NVIDIA/AMD shader caches (excluding saves, projects & mods). |
| **Cleanup, Smart Downloads & Dev Space** | Profile-scoped cache scans (`Basic`, `GamerMedia`, `Developer`, `All`), Smart Downloads Sweeper for forgotten heavy installers/images/archives, and manifest-verified Dev Space build artifact cleanup. |
| **Duplicates, Leftovers & Undo Center** | Choose keepers, crash-safe journaled Quarantine (`Prepared → Moved → Committed`), and roll back quarantine batches, startup toggles, or HKCU tweaks from one unified timeline. |
| **Games Inventory & Windows Tools** | Read-only Steam/Epic inventory, Fluent-toggle Startup manager, WinGet updates/pins/history, safe AppX packages, 14 reversible HKCU tweaks, and `?` keyboard shortcuts modal. |
| **Trust Center, Reports & 9 Languages** | Runtime checks cover the FileGuard ACL, process privileges and registration of the WebView2 request filter. The absence of built-in telemetry and automatic background requests is listed separately as an architectural invariant. Includes schema v2 HTML/JSON reports with inline SVG & `Privacy Mode`, 9 embedded locales (`docs/TRANSLATING.md`), and opt-in GitHub release check. |

### Reports & export privacy

Settings starts with report redaction enabled. Turning it off can expose app names and original quarantine paths. Global Privacy Mode forces redaction. Dates, sizes and counts remain visible. Choose a new file on a local fixed drive. The browser demo simulates exports without saving files.

## CLI

Run read-only scans and schema v2 report exports without launching WebView2 (see full reference in **[docs/CLI.md](docs/CLI.md)**):

```powershell
& '.\Cleanup Studio.exe' --version | Out-Host
& '.\Cleanup Studio.exe' --scan-json --profile Basic --privacy | Out-Host
& '.\Cleanup Studio.exe' --quarantine-check --privacy | Out-Host
& '.\Cleanup Studio.exe' --report --format html --privacy --output .\report.html
& '.\Cleanup Studio.exe' --dry-run --json --profile Basic | Out-Host
```

Profiles: `Basic`, `Developer`, `GamerMedia`, `All`. Use `--clean-caches` only after previewing the same profile with `--dry-run`.

## Security architecture · FileGuard + Zero-Trust WebView2

[Architecture and recovery paths](docs/architecture.md)

- **Zero-Network WebView2:** Serves embedded UI resources only for exact origin `https://app.cleanupstudio.localhost/` with strict CSP (`connect-src 'none'`, 0 CDNs), no `innerHTML` / `{@html}` / `eval`, and non-admin execution.
- **Single-use plans and FileGuard ACLs** — Planned operations resolve opaque IDs against native state. FileGuard checks paths and handles for protected file operations. Tweaks 2.0 previews registry changes and requires explicit confirmation.
- **Zero Background Telemetry:** Zero network calls at startup. The opt-in GitHub release check runs strictly on manual click on the C# side and validates links strictly against `https://github.com/youuma1/cleanup-studio/`. See [SECURITY.md](SECURITY.md) for the full threat model.

## Build from source

See [CONTRIBUTING.md](CONTRIBUTING.md). `.\Build.ps1 -Runtime all` runs `svelte-check`, Vite build, `CoreAndBridge.Tests`, publishes `Standalone` and `Lite` for `x64` & `ARM64`, packages `Source.zip`, and writes `artifacts/local/all/SHA256SUMS.txt`. Original code is [MIT licensed](LICENSE); [third-party notices](THIRD-PARTY-NOTICES.md) apply separately.

## Repository layout

| Directory | Purpose |
| --- | --- |
| [src/App](src/App/) | Windows shell and WebView2 bridge |
| [src/Core](src/Core/) | Disk analysis and cleanup safeguards |
| [ui](ui/) | Svelte interface and browser demo |
| [locales](locales/) | Translation dictionaries |
| [tests](tests/) | .NET tests and progress checks |
| [packaging](packaging/) | WinGet and Scoop manifests, licenses |
| [docs](docs/) | Website, demo and guides |

## Windows SmartScreen

Windows SmartScreen may warn about unsigned open-source executables until they build reputation. Always verify `Get-FileHash -Algorithm SHA256 ".\Standalone-x64.zip"` against `SHA256SUMS.txt` from the official release — or [build directly from source](CONTRIBUTING.md).
