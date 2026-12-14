# Changelog

## 1.1.0 · 2026-12-14 — Storage Intelligence & Safety Update

- **Safety & Reliability:**
  - Fail-closed protection for shared Ollama blobs across manifests with grouped single-click Undo across restarts.
  - Crash-safe Quarantine journal (`Prepared → Moved → Committed`) with batched writes and full `v1.0.0` manifest compatibility.
  - Handle-verified file identity checks for `planId` (`changedSinceScan`), unified `PrivacyPolicy.cs` redaction layer, RPC `OperationCoordinator` (`operationId`), and honest `StorageForecast` (`full` state + positive-delta growth driver).
  - Read-only `--version` and `--help` handled before elevation checks.
- **Global i18n (9 Languages) & Shortcuts:**
  - Embedded Brotli-compressed localization for **9 languages** (`en`, `ru`, `de`, `es`, `fr`, `zh-CN`, `ja`, `pt-BR`, `cs`) + **Same as Windows** auto-detection, header language selector, command palette switching, and contributor guide (`docs/TRANSLATING.md`).
  - Centralized keyboard shortcuts registry and `?` help modal (`ShortcutsDialog`).
- **Storage Changes ("Where did my space go?"):**
  - Multi-window snapshot comparison (**Since last run**, **7 days**, **30 days**) with zero double-counting of nested folders, largest growth, new/removed folders, exact `Other / unexplained changes` reconciliation, Quarantine size, and logical-vs-actual free space breakdown.
  - Click-to-drill into `Treemap` branches + **Show safe actions** shortcut; loads only saved summaries at startup with 0 disk walks.
- **Docker / WSL2 / Developer & Shader Storage Inspector:**
  - On-demand inspection in `Dev Space`. Docker Desktop & WSL2 `.vhdx` virtual disks are **strictly read-only** (never included in cleanup, delete, move, or auto-compaction plans) with copyable maintenance commands (`docker system prune`, `wsl --shutdown`).
  - Safe preview & reversible Quarantine for Gradle, Android SDK, Unity, Unreal DDC, and DirectX / NVIDIA / AMD Shader Caches (with shader recompile warnings and `saves`/`mods`/project protection).
- **AI Radar 2.0:**
  - Added **ComfyUI** (`models` + plain-text `extra_model_paths.yaml` parsing; `output` strictly excluded as user data; `temp` listed separately), **Jan**, **KoboldCpp** custom GGUF folders, **vLLM** Windows caches, and storage locations manager.
  - Cross-ecosystem duplicate detection (**Total models / Logical size / Unique data / Confirmed copies**), content-verified via size → SHA-256 while excluding NTFS hard links and shared Ollama blobs by physical file identity (`Volume`, `IndexHigh`, `IndexLow`), plus explicit **Keep this copy** selection.
- **Read-Only CLI & Schema v2 Reports:**
  - Added `--scan-json` and `--report --format json|html` (reusing `ReportExporter` schema v2 with inline SVG, `PrivacyPolicy`, and `FileGuard`-verified `--output` without launching WebView2). See `docs/CLI.md`.
- **Performance & Quality:**
  - Reduced retained disk paths and throttled scanner progress; **277/277** automated tests (`278/278` with live WebView2 QA across 5 themes, 6 resolutions, 4 DPI scales, and 9 locales), `Lite-x64.zip` **~1.14 MiB**, average `--visible-timing` **~460 ms**.

## 1.0.0 · 2026-12-13

First release with Standalone and Lite Windows `x64` and `ARM64` packages.

- **AI & ML Storage Radar:** Read-only discovery of local Ollama models (with live shared-blob protection across manifests), HuggingFace Hub models and `.incomplete` downloads (excluding `datasets--*`), LM Studio, GGUF/ComfyUI weights, and ML/AI IDE caches, plus size + SHA-256 duplicate detection, active process checks, reversible Quarantine, and PNG Share Card support.
- **Storage Forecast & Smart Downloads Sweeper:** Linear regression disk usage forecast on Dashboard and Disk Space (at ≥ 3 daily snapshots with snapshot growth driver), plus configurable Smart Downloads Sweeper for forgotten installers, disc images, and heavy archives (quarantine-only, never touching documents, photos, or code).
- **Trust & Security Center + Opt-in Release Checker:** Live security invariants dashboard (`FileGuard ACL 0x500D0156`, WebView2 zero-network & non-admin, zero telemetry, Portable/Standard), `FileGuard`-protected local audit log with Privacy Mode export, transparent "never touches" list, and strictly opt-in manual GitHub Releases check (0 startup network calls, strict `https://github.com/` URL validation).
- **C# PNG Share Card & Resilient Undo Center:** Guaranteed Windows STA clipboard PNG write (`Clipboard.SetDataObject` + `"PNG"` stream) and `FileGuard`-verified PNG save up to 2 MiB, plus graceful Undo Center status handling on externally deleted quarantine entries or manually edited registry tweaks.
- **Disk, Caches, Dev Space, Games & Windows Tools:** HiDPI Canvas Treemap, 5 themes (`Light`, `Dark`, `Midnight`, `Graphite`, `AMOLED`), `EN`/`RU`, Privacy Mode, HTML/JSON reports, CLI `--version`/`--dry-run`/`--diagnostics-json`/`--clean-caches`, and unified `SHA256SUMS.txt` across `Standalone-x64.zip`, `Lite-x64.zip`, `Standalone-arm64.zip`, `Lite-arm64.zip`, and `Source.zip`.
