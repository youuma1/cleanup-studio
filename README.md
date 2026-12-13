# Cleanup Studio

[![Windows CI](https://github.com/youuma1/cleanup-studio/actions/workflows/ci.yml/badge.svg)](https://github.com/youuma1/cleanup-studio/actions/workflows/ci.yml)
[![Latest Release](https://img.shields.io/github/v/release/youuma1/cleanup-studio?color=13815e)](https://github.com/youuma1/cleanup-studio/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-444)](LICENSE)
[![Windows 10/11 x64 & ARM64](https://img.shields.io/badge/Windows%2010%2F11-x64%20%7C%20ARM64-1765ce)](https://github.com/youuma1/cleanup-studio/releases/latest)
[![Zero Telemetry](https://img.shields.io/badge/telemetry-zero-007865)](SECURITY.md)

[Русский](README.ru.md) · [Website &amp; Demo](https://youuma1.github.io/cleanup-studio/) · [Security](SECURITY.md) · [Release audit](AUDIT.md) · [Changelog](CHANGELOG.md) · [Contributing](CONTRIBUTING.md)

**Fast, zero-telemetry Windows 10/11 cleanup & storage studio** built with `.NET 10`, Win32/DWM + `WebView2`, and `Svelte 5`. Find out where your disk space went before deleting a single byte: interactive HiDPI Disk Treemap, **AI & ML Storage Radar** (Ollama, HuggingFace, LM Studio, GGUF/ComfyUI, CUDA/IDE caches), Dev Space Crusher, Smart Downloads Sweeper, Unified Undo Center, 5 themes (`Light`, `Dark`, `Midnight`, `Graphite`, `AMOLED`), `EN`/`RU`, and `Privacy Mode`.

[![Cleanup Studio Promo Demo](docs/screenshots/demo.gif)](https://youuma1.github.io/cleanup-studio/)

## Download

Get the latest archives and `SHA256SUMS.txt` from **[GitHub Releases](https://github.com/youuma1/cleanup-studio/releases/latest)**:

| Package | Architecture | Size | Notes |
| --- | --- | --- | --- |
| **[Standalone-x64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Standalone-x64.zip)** | Windows x64 | ~45 MB | **Recommended — 1-click run, .NET 10 bundled** |
| **[Standalone-arm64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Standalone-arm64.zip)** | Windows ARM64 | ~43 MB | Self-contained for Snapdragon / ARM64 Windows |
| **[Lite-x64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Lite-x64.zip)** | Windows x64 | ~1 MB | Requires installed .NET 10 Desktop Runtime (x64) |
| **[Lite-arm64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Lite-arm64.zip)** | Windows ARM64 | ~1 MB | Requires installed .NET 10 Desktop Runtime (ARM64) |
| **[SHA256SUMS.txt](https://github.com/youuma1/cleanup-studio/releases/latest/download/SHA256SUMS.txt)** | All | — | SHA-256 checksums for all release archives & `Source.zip` |

> Both editions require the built-in Microsoft Edge WebView2 Runtime (preinstalled on Windows 11 and modern Windows 10). Always launch **Cleanup Studio.exe** as a standard (non-admin) user.

```powershell
Get-FileHash .\Standalone-x64.zip -Algorithm SHA256
```

For portable settings, launch with `--portable` from a trusted writable folder (falls back to `LocalAppData` if `Data/` cannot be verified via `FileGuard`).

## Screenshots

| Disk Space · HiDPI Treemap & Storage Forecast | AI & ML Storage Radar (Privacy Mode) |
| --- | --- |
| ![Disk Space Treemap](docs/screenshots/disk-treemap.png) | ![AI & ML Storage Radar](docs/screenshots/ai-radar.png) |

| Safe Windows Tweaks & Reversible Controls |
| --- |
| ![Windows Tweaks](docs/screenshots/tweaks-undo.png) |

## What you can inspect & clean

| Area | How to use it |
| --- | --- |
| **Disk Map & Storage Forecast** | Explore folder sizes with HiDPI Canvas Treemap, file categories, snapshot diffs, and a linear storage forecast (requires ≥ 3 daily snapshots). |
| **AI & ML Storage Radar** | Read-only discovery of local **Ollama** models (with live shared-blob protection across manifests), **HuggingFace Hub** models & `.incomplete` downloads (never `datasets--*`), **LM Studio**, **GGUF / ComfyUI / SD** weights, and **PyTorch / Triton / CUDA / AI IDE** caches. Detects duplicate models by size + SHA-256 and moves selected items strictly to reversible **Quarantine**. |
| **Cleanup, Smart Downloads & Dev Space** | Profile-scoped cache scans (`Basic`, `GamerMedia`, `Developer`, `All`), Smart Downloads Sweeper for forgotten heavy installers/images/archives (never touches documents, photos, or code), and manifest-verified Dev Space build artifact cleanup. |
| **Duplicates, Leftovers & Undo Center** | Choose keepers, quarantine safely, and roll back quarantine entries, startup toggles, or HKCU tweaks from one unified timeline. |
| **Games Inventory** | Read-only inventory of Steam libraries, Workshop content, shader caches, and Epic Games. No delete action for saves or game files. |
| **Windows Tools** | Fluent-toggle Startup manager, WinGet updates/pins/history, safe AppX packages, and 10 reversible HKCU tweaks. |
| **Trust Center & Reports** | Live security invariants (`FileGuard ACL 0x500D0156`, WebView2 zero-network & non-admin, zero telemetry), `FileGuard`-protected audit log, HTML/JSON reports with `Privacy Mode`, C# PNG Share Cards, and strictly opt-in manual GitHub release check. |

## CLI

Run from the extracted directory (piping captures output from the WinExe):

```powershell
& '.\Cleanup Studio.exe' --version | Out-Host
& '.\Cleanup Studio.exe' --dry-run --json --profile Basic | Out-Host
& '.\Cleanup Studio.exe' --diagnostics-json | Out-Host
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
