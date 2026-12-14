# Cleanup Studio

[![Windows CI](https://github.com/youuma1/cleanup-studio/actions/workflows/ci.yml/badge.svg)](https://github.com/youuma1/cleanup-studio/actions/workflows/ci.yml)
[![Latest Release](https://img.shields.io/github/v/release/youuma1/cleanup-studio?color=13815e)](https://github.com/youuma1/cleanup-studio/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-444)](LICENSE)
[![Windows 10/11 x64 & ARM64](https://img.shields.io/badge/Windows%2010%2F11-x64%20%7C%20ARM64-1765ce)](https://github.com/youuma1/cleanup-studio/releases/latest)
[![Zero Telemetry](https://img.shields.io/badge/telemetry-zero-007865)](SECURITY.md)

[Русский](README.ru.md) · [Website &amp; Demo](https://youuma1.github.io/cleanup-studio/) · [CLI Reference](docs/CLI.md) · [Translating](docs/TRANSLATING.md) · [Security](SECURITY.md) · [Release audit](AUDIT.md) · [Changelog](CHANGELOG.md) · [Contributing](CONTRIBUTING.md)

**Fast, zero-telemetry Windows 10/11 cleanup & storage intelligence studio** built with `.NET 10`, Win32/DWM + `WebView2`, and `Svelte 5` (`~460 ms` startup, `~1.17 MiB` Lite zip, **325+ automated tests**). Find out where your disk space went before deleting a single byte: **"Where did my space go?"** multi-window snapshot diffing, **Docker / WSL2 / Developer & Shader Storage Inspector** (`.vhdx` strictly read-only), **AI Radar 2.0** (Ollama, HuggingFace, LM Studio, ComfyUI, Jan, KoboldCpp, vLLM + hardlink-safe cross-ecosystem deduplication), HiDPI Disk Treemap, Unified Undo Center, **9 languages** (`EN`, `RU`, `DE`, `ES`, `FR`, `ZH-CN`, `JA`, `PT-BR`, `CS` + Same as Windows), 5 themes, and `Privacy Mode`.

[![Cleanup Studio Promo Demo](docs/screenshots/demo.gif)](https://youuma1.github.io/cleanup-studio/)

## Download

Get the latest archives and `SHA256SUMS.txt` from **[GitHub Releases](https://github.com/youuma1/cleanup-studio/releases/latest)**:

| Package | Architecture | Size | Notes |
| --- | --- | --- | --- |
| **[Standalone-x64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Standalone-x64.zip)** | Windows x64 | ~45.1 MiB | **Recommended — 1-click run, .NET 10 bundled** |
| **[Standalone-arm64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Standalone-arm64.zip)** | Windows ARM64 | ~43.3 MiB | Self-contained for Snapdragon / ARM64 Windows |
| **[Lite-x64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Lite-x64.zip)** | Windows x64 | ~1.17 MiB | Requires installed .NET 10 Desktop Runtime (x64) |
| **[Lite-arm64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Lite-arm64.zip)** | Windows ARM64 | ~1.14 MiB | Requires installed .NET 10 Desktop Runtime (ARM64) |
| **[SHA256SUMS.txt](https://github.com/youuma1/cleanup-studio/releases/latest/download/SHA256SUMS.txt)** | All | — | SHA-256 checksums for all release archives & `Source.zip` |

> Both editions require the built-in Microsoft Edge WebView2 Runtime (preinstalled on Windows 11 and modern Windows 10). Always launch **Cleanup Studio.exe** as a standard (non-admin) user.

```powershell
Get-FileHash .\Standalone-x64.zip -Algorithm SHA256
```

For portable settings, launch with `--portable` from a trusted writable folder (falls back to `LocalAppData` if `Data/` cannot be verified via `FileGuard`).

## Screenshots

| Disk Space · HiDPI Treemap & Storage Changes | AI Radar 2.0 (Privacy Mode) |
| --- | --- |
| ![Disk Space Treemap](docs/screenshots/disk-treemap.png) | ![AI Radar 2.0](docs/screenshots/ai-radar.png) |

| Docker / WSL2 / Developer & Shader Storage Inspector | Safe Windows Tweaks & Reversible Controls |
| --- | --- |
| ![Developer & Shader Storage Inspector](docs/screenshots/dev-inspector.png) | ![Windows Tweaks](docs/screenshots/tweaks-undo.png) |

## What you can inspect & clean

| Area | How to use it |
| --- | --- |
| **Disk Map, Storage Changes & Forecast** | HiDPI Canvas Treemap, **"Where did my space go?"** multi-window diffing (since last run / 7d / 30d with zero nested double-counting and click-to-Treemap), and linear Storage Forecast (requires ≥ 3 daily snapshots). |
| **AI Radar 2.0** | Unified read-only radar for **Ollama** (fail-closed shared-blob protection + grouped Undo), **HuggingFace Hub** (models & `.incomplete`, never `datasets--*`), **LM Studio**, **ComfyUI** (`models` + `extra_model_paths.yaml`, `output` strictly excluded, `temp` separate), **Jan**, **KoboldCpp**, and **vLLM / PyTorch / Triton / CUDA / AI IDE** caches. Cross-ecosystem duplicate detection (size → SHA-256, excluding NTFS hard links & shared blobs) with explicit **Keep this copy** choice. |
| **Docker / WSL2 & Shader Storage Inspector** | On-demand inspector in `Dev Space`: Docker Desktop & WSL2 `.vhdx` virtual disks are **strictly read-only** with copyable maintenance commands (`docker system prune`, `wsl --shutdown`). Safe preview & Quarantine for Gradle, Android SDK, Unity, Unreal DDC, and DirectX/NVIDIA/AMD shader caches (excluding saves, projects & mods). |
| **Cleanup, Smart Downloads & Dev Space** | Profile-scoped cache scans (`Basic`, `GamerMedia`, `Developer`, `All`), Smart Downloads Sweeper for forgotten heavy installers/images/archives, and manifest-verified Dev Space build artifact cleanup. |
| **Duplicates, Leftovers & Undo Center** | Choose keepers, crash-safe journaled Quarantine (`Prepared → Moved → Committed`), and roll back quarantine batches, startup toggles, or HKCU tweaks from one unified timeline. |
| **Games Inventory & Windows Tools** | Read-only Steam/Epic inventory, Fluent-toggle Startup manager, WinGet updates/pins/history, safe AppX packages, 10 reversible HKCU tweaks, and `?` keyboard shortcuts modal. |
| **Trust Center, Reports & 9 Languages** | Live security invariants (`FileGuard ACL 0x500D0156`, WebView2 zero-network & non-admin, zero telemetry), schema v2 HTML/JSON reports with inline SVG & `Privacy Mode`, 9 embedded locales (`docs/TRANSLATING.md`), and opt-in GitHub release check. |

## CLI

Run read-only scans and schema v2 report exports without launching WebView2 (see full reference in **[docs/CLI.md](docs/CLI.md)**):

```powershell
& '.\Cleanup Studio.exe' --version | Out-Host
& '.\Cleanup Studio.exe' --scan-json --profile Basic --privacy | Out-Host
& '.\Cleanup Studio.exe' --report --format html --privacy --output .\report.html
& '.\Cleanup Studio.exe' --dry-run --json --profile Basic | Out-Host
```

Profiles: `Basic`, `Developer`, `GamerMedia`, `All`. Use `--clean-caches` only after previewing the same profile with `--dry-run`.

## Security architecture · FileGuard + Zero-Trust WebView2

- **Zero-Network WebView2:** Serves embedded UI resources only for exact origin `https://app.cleanupstudio.localhost/` with strict CSP (`connect-src 'none'`, 0 CDNs), no `innerHTML` / `{@html}` / `eval`, and non-admin execution.
- **Single-Use `planId` + `FileGuard` ACL (`0x500D0156`):** The renderer receives opaque IDs only; every mutation requires a short-lived `planId`, native Win32 confirmation, reparse/junction checks, and exclusion checks.
- **Zero Background Telemetry:** Zero network calls at startup. The opt-in GitHub release check runs strictly on manual click on the C# side and validates links strictly against `https://github.com/youuma1/cleanup-studio/`. See [SECURITY.md](SECURITY.md) for the full threat model.

## Build from source

See [CONTRIBUTING.md](CONTRIBUTING.md). `.\Build.ps1 -Runtime all` runs `svelte-check`, Vite build, `CoreAndBridge.Tests`, publishes `Standalone` and `Lite` for `x64` & `ARM64`, packages `Source.zip`, and writes `release/SHA256SUMS.txt`. Original code is [MIT licensed](LICENSE); [third-party notices](THIRD-PARTY-NOTICES.md) apply separately.

## Windows SmartScreen

Windows SmartScreen may warn about unsigned open-source executables until they build reputation. Always verify `Get-FileHash -Algorithm SHA256 ".\Standalone-x64.zip"` against `SHA256SUMS.txt` from the official release — or [build directly from source](CONTRIBUTING.md).
