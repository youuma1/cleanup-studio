# Changelog

## [Unreleased]

- The Russian UI calls reversible Quarantine «Корзина» and the Windows Recycle Bin «Корзина Windows». Existing storage and recovery paths stay the same.
- Added folder previews, AI storage details and progress feedback.
- Added optional startup update checks and user-initiated portable updates. See [verification limits](docs/CODE_SIGNING_POLICY.md).
- Full builds refresh the CycloneDX inventory and include it in SHA256SUMS.txt. The bundled Scoop and WinGet manifests now reference published v1.6.0 archives.

## [1.6.0] - 2026-12-20

- **AI Radar shared-blob dependency graph:** Added `AiBlobGraph` tracking physical file identities (`vol:hi:lo`), shared Ollama blobs, cross-ecosystem hard links, external NTFS link counts, and exact `EstimateReclaimable(selectedIds)` (returns `0 B` while any unselected or external link remains, counts shared blobs once when the whole group is selected). UI clearly separates logical size, estimated reclaimable bytes, and reminds that quarantine frees volume space only after permanent deletion. Preserved fail-closed `VerifyPlan` / `QuarantineSelected` and grouped Undo.
- **Scriptable read-only `--snapshot` CLI:** Added `--snapshot scan | diff | ai-report` with `--format json|markdown`, `--redact` / `--privacy`, `--top`, and `--output` via `FileGuard.WriteNewText` (UTF-8 without BOM, no overwrite or reparse points). JSON output uses `"mode"` (avoiding `PrivacyPolicy.FilterJson` masking of `"command"`), emits strictly valid JSON on `stdout` (errors on `stderr`), exits `2` on ambiguous snapshot names, and keeps `exit code 5` unchanged for elevated execution. Markdown headings use ASCII `-` for compatibility with non-UTF-8 Windows consoles.
- **Multi-Drive Overview & Snapshot Diff:** Enriched `disk.drives` with normalized drive roots (`C:\`), `LastSnapshotUtc`, and `SnapshotCount` (safe for drives without snapshots or unavailable volumes), and added a `Clear` button to `Snapshot Diff`.
- **Disk X-Ray & Dev Storage Inspector:** Added sorting in `Largest Files` (numeric size, name, type, and date with empty/invalid dates always sorted last) plus `Back (Backspace)` tooltip. Added env-aware strictly read-only dev caches (`CARGO_HOME`, `NUGET_PACKAGES`, `GRADLE_USER_HOME`, `GOPATH`, `BUN_INSTALL`, `HF_HOME`, `NuGet v3-cache`, `Maven`, `Yarn`, `go-build`); `HuggingFace Hub` is marked `ai-radar-ref` and excluded from `TotalCacheBytes` to avoid double-counting with AI Radar.
- **Localization, Demo & Size Budget:** Synchronized all 9 locales (`690` identical keys, UTF-8 without BOM), updated the synthetic browser demo (preserving canonical URL, SEO metadata, and CSP SHA-256), and kept `Lite-x64.zip` at ~0.99 MiB (`1,036,647` bytes; CI budget `1,150,000` bytes) and `Lite-arm64.zip` at ~0.96 MiB (`1,009,558` bytes). The non-interactive regression suite now passes 620 checks.

## [1.5.1] - 2026-12-18

- Unified all remaining user-facing exports (Audit Log, PNG Share Card and WinGet package list) onto atomic exclusive-handle `FileGuard.WriteNewExport` / `WriteNewText` without overwriting existing files, and enforced `DereferenceLinks=false` across all file dialogs.
- Enforced Privacy Mode on Unlocker "show folder" action, terminated child `powershell.exe` processes on cancellation in `StoreApps`, and eliminated the 30-second stall and unbounded wait in `StorageWorker`. Toggling Windows accent in Settings now applies immediately.
- Removed ~970 lines of unused legacy WinForms diagnostics from `DiagnosticsService.cs` and staged daily space snapshots via `FileGuard.CreateExclusiveNewFile`, shrinking `Core.dll` by 74 KiB (returning `#Strings` below 64 KiB and `#~` to 2-byte indices) and reducing `Lite-x64.zip` to ~0.97 MiB (`1,016,278` bytes) and `Lite-arm64.zip` to ~0.94 MiB (`990,287` bytes).
- Fixed a browser demo crash and false "Saved" status when triggering Settings preset/exclusion actions, added `busy` guards, error/retry UI and live Privacy Mode refresh to the Security & Transparency tab, and listed `inputs.cdx.json` plus Tweaks 2.0 / AI Radar 2.0 screenshots on the landing page.
- Rewrote `PrivacyPolicy.FilterJson` as a single-pass UTF-8 streaming reader/writer (2.28× faster, −78.7% allocations on 2,000-row RPC payloads, also redacting `errorDetails`), reused a single 64 KiB unmanaged directory buffer in `FastScanner.WalkCore`, and eliminated per-file extension/parent allocations in `DiskAnalyzer.Analyze` (−25.7% managed allocations).
- Hardened `DropInspector` to reject all cloud placeholder attributes (`FileGuard.IsCloud`), bounded `StartupApproval` waits, supported ITU-T T.81 JPEG `0xFF` marker padding and SOF bounds checks in `PhotoPreview`, added clipboard retry handling for text copies, and aligned demo Quarantine byte totals and duplicate group badges. The non-interactive regression suite now passes 587 checks.

## [1.5.0] - 2026-12-18

- Tweaks 2.0 previews 14 per-user HKCU changes without UAC and offers three read-only Windows AI diagnostics. Export and import JSON profiles, then review each change before applying it.
- Exact Snapshot Undo preserves registry types, raw bytes and missing values. Drift Detection flags changes since application. Refresh Explorer settings without forcing Explorer to restart.
- Standalone `--version` and `--help` requests run before the elevation guard. The WebView2 UI refuses elevated or unverifiable tokens.
- Reports, scan JSON and presets now export through an exclusive temporary handle, flush to disk and publish with a non-replacing rename off the UI thread. Conflicts preserve existing files and clean up the temporary handle on error.
- HTML reports now render with `StringBuilder`, enforce an offline CSP (`default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'`), sanitize unknown forecast statuses and display localized privacy status. Settings warns when export redaction is off, global Privacy Mode locks redaction on, and the offline demo reports that no file was saved.
- CI and release workflows enforce `RestoreLockedMode=true` with separate NuGet lock files for regular builds and `win-x64`/`win-arm64` single-file publishes. Release artifacts include a combined CycloneDX dependency inventory (`inputs.cdx.json`, 78 locked components).
- Lite x64 weighs about 0.99 MiB (`1,039,352` bytes packaged with Windows PowerShell 5.1; CI budget `1,150,000` bytes). Each Windows bundle carries one WebView2 loader for its target architecture.
- Improved keyboard focus, progress announcements and layout across nine languages. The non-interactive regression suite now passes 577 checks.

## [1.4.0] - 2026-12-16

- X-Ray now shows cancellable scan progress with file and folder counts, bytes and a privacy-aware current folder. Results and private JSON/Markdown reports explain access failures, skipped reparse points and cloud allocation.
- Quarantine shows total size, oldest date and ages. Preview file counts and bytes before permanently clearing entries older than 14 or 30 days. Mixed-age groups stay together and restore conflicts leave existing files intact.
- Added cloud placeholder protection and read-only cloud metadata across storage workflows, private storage exports and Explorer path actions for local files.

- Extended AI Radar to ComfyUI checkpoints, LoRA, VAE and ControlNet, TorchHub and local model files. Added size and sampled-hash comparisons for large models and read-only handling for hard links.
- Added reversible quarantine for eligible uv, pip, Cargo, NuGet, npm and pnpm cache files with identity and link checks. Added read-only WSL2 and Docker virtual disk diagnostics with logical size, allocated space and availability.
- Added Multi-Drive Overview with capacity warnings and one-click X-Ray, plus named snapshots and same-root comparisons showing growth, shrinkage, new and removed folders.
- Added a searchable, filterable top 100 with guarded quarantine and treemap navigation via breadcrumbs and Backspace.
- Extended Privacy Mode and translated the new desktop workflows into all nine supported languages.
- Updated the browser demo with three synthetic drives, session snapshots, simulated quarantine and examples for AI and developer storage.
- Updated issue forms, security reporting links and the landing page. Documented the planned SignPath signing policy.

## [1.3.0] — Gamers, System & Automation

- **Game Library Detective** compares library folders with manifests, flags duplicate installs and orphaned Steam Workshop content, and totals shader caches. Unmatched folders are read-only.
- **Windows Storage Explained** breaks down system files, restore points and per-drive Recycle Bins. It explains access limits and why hard links inflate WinSxS totals.
- **Gaming & System Readiness** shows Game Mode, GPU scheduling, power plan, virtualization security and startup entries with shortcuts to Windows settings.
- **Space Watch** records one local free-space sample per day with `--snapshot`. Daily scheduling is off by default and requires confirmation.
- **Photo Duplicate Preview** opens small JPEG and PNG thumbnails on request. Privacy Mode blocks image transfer.
- **Safe Preset Export/Import** shares extension exclusions and interface preferences without paths. Imports are validated before saving.

## 1.2.0 — Disk X-Ray

- Start a system-volume scan from the dashboard. Follow live counts, cancel without replacing history, or review recently modified files over 24 hours, 7 days and 30 days.
- Explore Storage Spectrum and the size, growth, recent and category maps. Follow changes into the appropriate inspector for a fresh review.
- Inspect dropped files locally. Virtual disks remain read-only. AI Radar distinguishes logical size, linked data and independent copies, with a review plan before quarantine.
- Preview a localized aggregate-only PNG for disk discovery, AI Radar, changes or cleanup. Motion respects reduced-motion preferences.
- Add a portable Scoop manifest alongside WinGet. No automatic startup scans.

## 1.1.1 · 2026-12-14 — Safety, Privacy & Localization Patch

- **Safety & reliability:** centralized `ProtectedPaths` guard now blocks `.vhdx/.vhd` files, WSL/Docker roots, and directories containing virtual disks across Disk Space, Duplicates, AI Radar, and generic Quarantine. Quarantine journaling now requires an explicit completion record for directory batches; restore is journaled, runs step by step, and resumes after a partial group failure. AI Radar detects full model identity (all files/blobs, not only the primary weight) and counts shared Ollama blobs once in unique data. “Keep this copy” is enforced by `ai.prepare`; hardlinked Ollama blobs no longer abort a scan. ComfyUI output protection uses real resolved output roots, and `extra_model_paths.yaml` parsing supports quoted `#`, block scalars, and multiple paths.
- **Data & cleanup correctness:** “Old subfolders Temp” moves whole directories to Quarantine in the default reversible mode; WinGet cancellation now terminates the process/job and allows closing the window; Recycle Bin contents are rechecked before confirmation and before emptying and empty only after the rest of the plan completed; Startup/StorageWorker elevated actions authenticate the caller and show an in-app confirmation.
- **Privacy Mode & RPC:** read-only forecast/changes cards and preference updates no longer fail behind a single global RPC slot; card errors are shown. Privacy filtering now preserves static labels (tweaks, cache names, category codes, drive labels, repo slug, AI reason codes) while masking user paths/model/file names. Startup approval receives the privacy flag.
- **Recovery, localization & docs:** exclusion storage recovery has `rules.recover` / `rules.reset` actions in Settings. `Engine.Size` units follow the active locale; PowerShell CLI examples, `--help`, WinGet metadata, site footer/JSON-LD, version consistency, ARM64 notices, Source.zip media, and README.ru parity were fixed. Live QA now covers all 9 locales; localization tests inspect `.ts` files and Svelte expressions.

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
