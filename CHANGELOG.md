# Changelog

## [Unreleased]

### Planned for 2.2.1

**Manual upgrade required from 2.2.0.** The installed updater removed Setup before launch and the portable updater rejected the ZIP as an executable. Use the matching Setup or replace portable program files while keeping `Data`. Managed installations should use their package manager. In-app updates are intended to resume from 2.2.1 to 2.2.2 or later. End-to-end testing with published versions is pending.

- Fixed installer and portable downloads, checksum handling, cancellation and staging. Check temporary and destination storage, retain rollback diagnostics without user paths and preserve recovery files.
- Corrected Windows Update Agent collection indexing, update IDs and reboot flags. Bound concurrent searches, label cached results after network failures and check cancellation before installation.
- Improved WinGet scope and pin parsing, package status and reboot handling, command output decoding and error redaction. Kept Windows drivers out of bulk actions.
- Hardened quarantine transfers for hard links and read-only files, protected virtual disk roots, ACL checks, AI model dependencies and storage size parsing.
- Corrected Windows build support and rollback conflicts for tweaks. Fixed settings write ordering, keyboard navigation, high contrast and offline demo behavior.
- Reduced allocations during model and development-folder scans. Aligned portable licenses with the updater and verify every release digest before uploading artifacts.

## [2.2.0] - 2026-12-29

**Release notes:** the original updater needs a manual upgrade (see Unreleased) (Installer uses the matching Setup executable; Portable uses the matching zip helper; Managed Scoop/WinGet shows the update command). Users on v2.1.0 can update portable copies with the existing updater or download v2.2.0 manually. Portable self-update rejects executable paths reaching `MAX_PATH` (260 characters) before any download with a localized hint to move the folder to a shorter path or update manually. The v2.2.0 binaries are **not Authenticode-signed**; verify SHA-256 and GitHub Artifact Attestations. Inno Setup executables and ARM64 installers were built and attested in CI with Inno Setup 6.7.1; live Setup install/update VM smoke and physical ARM64 checks remain pending. Packaging manifests pin the final Standalone SHA-256 values from the v2.2.0 `SHA256SUMS.txt`.

- **Inno Setup installer:** added `installer/CleanupStudio.iss`, `scripts/Build-Installer.ps1`, `-BuildInstallers` pipeline integration, Setup artifact checksums and release workflow steps. Per-user setup without UAC by default, optional all-users mode, Start Menu shortcuts, safe uninstaller preserving user data by default, `install-info.json` marker and silent relaunch after update. The CI release workflow built both Setup executables with Inno Setup 6.7.1; local ISCC was not available. Audit fixes: x64 installer uses `ArchitecturesAllowed=x64compatible and not arm64` so ARM64 users get the arm64 build; silent relaunch requires the explicit `/CLEANUPRELAUNCH=1` update parameter; release workflow re-detects `ISCC.exe` after `choco install innosetup` and fails clearly if unavailable; docs confirm `choco` currently ships Inno Setup 6.7.1, which supports all used directives including `x64compatible` (6.3.3+) and `arm64`.
- **Portable long-path guard:** `InstallMode.PortablePathAllowed` rejects executable paths reaching `MAX_PATH` (260 chars) in release checks (`unavailable=pathTooLong`, no Install button) and again at the start of `SelfUpdate.ApplyPortable` before any download, extraction or swap (RPC error `-32026`), with localized hint to move the folder to a shorter path or update manually; prevents the PowerShell 5.1 error 206 download→replace→rollback loop. Added C# and Playwright checks for the unavailable/error states.
- **Release size:** rebuilt `Lite-x64.zip` with Windows PowerShell 5.1 matching CI/release compression (previous local pwsh 7 build was ~17 KB larger), keeping the same features and reducing package weight without code changes.
- **Verified self-update for installed and portable copies:** added `InstallMode` detection for Installer (marker/registry), Portable (unpacked) and Managed (Scoop/WinGet command); extended `Updater` with mode-aware asset selection, shared allowlist/zip-slip validation for directory extraction, verification hash return and stage callbacks; added `SelfUpdate` with installer silent launch (per-user direct, machine-scope single UAC), portable ASCII PowerShell 5.1 helper with allowlisted backup, retry, startup check, rollback and log; added Trust Center mode badge, stages, SHA-256 display, cancel and localized error mapping; 29 new C# checks cover install mode, assets, extraction and PowerShell success/rollback; Playwright covers portable/installer/managed update cards and error flow.
- **Universal Update Center:** the Updates tab now adds five system source groups alongside 20 package managers (25 source groups total) and self-update: Windows Update software and drivers via the native Windows Update Agent COM API, Microsoft Defender signature status and update, WSL 2 version and update, and read-only WebView2/.NET/Visual C++ runtime inventory. Driver updates are separated, never enter bulk updates, and require an explicit warning; system actions run one at a time after confirmation with a single point UAC via a validated hidden `--system-action` child. Pending Windows restart is surfaced, Defender disabled/third-party state is reported honestly, and system results are written to History.
- **Update queue and UX:** pause/resume and cancel for running package queues; safe patch/minor updates run before major upgrades; human reason titles and next-step hints cover Windows Update service/network/admin failures; search/filter row adds System and Drivers filters; source filter and targeted refresh include system sources; system rows show KB/severity/size/reboot/UAC/read-only badges.
- **Reliability and tests:** system probe supports online WUA search with offline fallback, bounded timeouts, cancellation and isolated probe injection; C# tests cover WSL version parsing, WUA error classification, action validation, preflight forwarding, grouped scans, Hub plan safety and RPC source validation; Playwright covers system updates, driver warnings, read-only runtimes, targeted refresh and pause/resume.
- Updates: localized human explanations and next-step hints for every failure reason, with raw exit codes tucked into Details; up to six package managers polled concurrently; the Scan all sources choice is remembered across navigation.
- Updates UI: contradictory Completed 0/N status removed under failed results, and update failure cards now separate the human reason from technical details.
- Dashboard and Cleanup: welcome card explains the review-before-action promise, the Updates tile reflects package and system updates, Hub tables use multi-row loading skeletons, and an empty cleanup profile has an illustrated state.
- Tweaks: overview states that all 53 per-user tweaks are reversible and the 3 AI checks are read-only; 972 locale keys stay synced across all 9 languages.
- Demo and showcase: offline demo lists all 20 package sources (10 active batches + 10 unavailable diagnostics) plus Windows Update, Drivers, Defender, WSL and Runtimes system rows, adds an `#updates` route, README/README.ru and the landing page document the Universal Update Center and v2.2.0 with honest UniGetUI/WizTree/BleachBit comparisons, and the landing hero explains the 30-second start, `asInvoker` and zero telemetry.
- Tests: 1,441 C# console checks including system update, installer/self-update, PowerShell rollback and localization guards; release build, Svelte, JavaScript and Playwright suites remain green.

## [2.1.0] - 2026-12-29

- Updates now covers 19 external sources plus Cleanup Studio's own update check. Cargo, pnpm, pipx, Bun, Composer, PowerShell 7, Cursor and VSCodium join the existing sources. Some actions run on demand. Results stream in as each check finishes. Retry one source or just the failures without losing results on cancellation.
- Review possible duplicates and the update plan, set local pins or select Patch + minor. This filter skips downgrades, prereleases and ambiguous versions. Transfer up to 500 package IDs from scan results without installing anything on import.
- Preview anonymous support diagnostics or run `--support-diagnostics --json`. Privacy mode protects paths in AI Radar and CLI errors, hides raw WinGet errors and blocks package list transfers. Command copying retries a busy clipboard and reports failures.
- Disk X-Ray streams scan results and limits growth ranking to 200 folders. Snapshot comparison handles missing data and read failures. Damaged pin files are protected against overwrite. Invalid audit entries are skipped. The CLI rejects conflicting output paths.
- Filter expired quarantine groups, review Recycle Bin contents separately and find protected Store apps in search. Keyboard shortcuts, focus restoration and compact menus work more consistently across views.
- Physical ARM64 hardware and real installations through every package manager have not been tested.

## [2.0.0] - 2026-12-28

- Apps → Updates ([#38](https://github.com/youuma1/cleanup-studio/pull/38)) can now scan installed managers on request. Results arrive by source. Global npm, user pip, uv tools, Scoop, Chocolatey and global Skills join WinGet. VS Code, .NET tools, PowerShell modules and GitHub CLI extensions have separate on-demand actions. History can request a previous npm or pip version after checking the installed version.
- Disk X-Ray now reports separate scan, map and snapshot phases. Snapshot comparison reuses indexed paths. File identity comes from the directory scan and is checked again on demand before quarantine.
- Quarantine and undo history share one navigation entry. Search results can span pages. Review the count and size once, then purge in cancellable batches. A stop leaves completed deletions in place. The progress meter counts removed payloads separately from measured free space.
- The apps view groups installed apps, updates and leftovers. WinGet excludes identical versions, reports progress on the active row and skips pinned apps in Update all. A single known, unpinned update starts immediately. Bulk and pinned updates ask once.
- Seven main destinations, compact AI model rows, contextual selection controls and theme tiles replace redundant controls. General settings save on change. Host-only prompts also work if the web renderer is unavailable.
- The Update Center validates package identifiers and command arguments before invoking a manager. The [browser demo](https://youuma1.github.io/cleanup-studio/demo/) shows the new interface with sample data.

## [1.9.0] - 2026-12-27

- **Design System 2.0 & UI streamlining (PR #34):**
  - Upgraded the visual design system across all 6 themes and Windows High Contrast (`forced-colors: active`), aligned CSS `--bg` tokens pixel-exact with native Windows DWM caption colors, added a dismissible First-Run Welcome card, Dashboard `ImpactCard` (bytes moved to Quarantine in the 100 most recent audit entries + aggregate PNG preview), promoted **AI Radar** first on Dashboard, replaced brittle `:nth-child` sidebar dividers with semantic `.nav-sep`, and added a unified `Quarantine ↔ Undo Center` header switcher.
  - Added interactive Disk X-Ray **Sunburst** chart (unified `max(total, sum)` denominator, explicit `Other` tail, 2-arc 1-item ring, keyboard `Explore` buttons), size filters, signed delta formatting and clamped growth bars, AI Radar quantization badges & Shared layer graph, Developer Storage VHDX allocation bars, Games unplayed > 90 days filter, Smart Downloads old-installers preset, Apps/Startup monogram avatars, Undo Center vertical color-coded timeline, 16 Before→After vector previews in Windows Tweaks, 6 miniature theme preview cards in Settings, 4 Share Card presets (`Emerald`, `Midnight`, `Sunset`, `Light`), and 6 SVG empty-state illustrations.
  - Improved command palette search and keyboard activation, unified word-order/diacritic-insensitive `searchMatcher` across views, distinguished empty search/filter results (`No matches` + `Reset`) from empty datasets, masked AI Radar locations in Privacy Mode on the client side, added retry actions on failed Disk X-Ray/Forecast loads, and fixed narrow-window Russian text clipping (`910×512`).
- **Quarantine batch selection & partial-failure purge (PR #34):**
  - Added explicit `Select page` vs. filter-scoped `Select all N` selection, `Clear`, live item/byte counter, and permanent purge confirmation modal.
  - Added backend `PurgeSelected` with progress reporting, cancellation, manifest/audit updates, and honest partial-failure summaries (`Removed / Busy / Unverified / Failed / Unprocessed`).
- **WinGet Update Center redesign (PR #34):**
  - Redesigned the Updates tab with summary header (`Available updates: N`), search, `All / Pinned / Not pinned` filter, prominent per-row `Update` buttons, selective checkboxes + `Update selected`, retry flow, and dedicated loading/error/empty/missing-WinGet states.
  - Fixed the `on` / `Pinned` collision: `Update all` and default `Select all` skip `Pinned` packages so user pins are never overwritten accidentally; explicit per-row updates of pinned packages display a `Pinned` badge in the confirmation modal.
- **AI Radar in-app Quarantine & Direct Delete (PR #34):**
  - Enabled in-app **Move to Quarantine** and **Delete permanently** across local model formats (GGUF, Ollama, LM Studio, HuggingFace, ComfyUI, llama.cpp, Jan, Foundry, ModelScope, PyTorch) with per-row actions, batch selection, and concrete busy-file paths + `Retry`.
  - Shared-layer confirmation modal defaults to safe single-model removal (`includeSharers = false`), preserving shared blobs/hardlinks for sibling models unless the user explicitly opts in.
  - Cleared `FileAttributes.ReadOnly` strictly on verified open handles (`FILE_FLAG_OPEN_REPARSE_POINT`, `SamePath`, `Identity`, `ProtectedPaths`), unlinked supported internal Hugging Face snapshot links without following external targets, kept Docker Model Runner / WSL / Docker / external reparse targets protected with explicit reasons, and deferred auto-scan on single model drag-and-drop (`deferScan`).
- **Reliability, security, analyzers & performance (PR #33, #34):**
  - Enabled .NET recommended analyzers (`0 CA*`, `0 CS8602` in `Core` + `App` under `Nullable=enable`), added `EdgeCaseFuzzTests`, fixed `WinGet` column-shift fallback on unsafe IDs, cleared `CA1305` in `SwapSmoke`, optimized single-file AI identity / ISO UTC parsing / diff map pre-sizing, and added a 15-cycle WebView2 renderer soak test (stable handle plateau after warmup).
  - Propagated real UTC `LastWriteUtc` from `FastScanner` through typed `DuplicateRowDto` and `DuplicateSelectionPolicy` so `Keep newest` / `Keep oldest` sort chronologically with deterministic tie-breakers and disable cleanly when dates are missing/invalid.
  - Made WSL/Docker protected root discovery (`ProtectedPaths.DiscoverVirtualDiskRoots`) fail-closed when `Lxss` or `LocalAppData` cannot be fully enumerated, eliminated all 65 lexically empty `catch {}` blocks (adding `AuditLogStore.LastWriteFailed`), added a bounded 5-second request-drain timeout in `Bridge.ProcessFailed`, replaced untyped tuple plans in `Tools.cs` and `Hub.cs` with validated typed `ToolPlan`/`HubPlan` records, split `AiRadar.cs` and `QuarantineStore.cs` into modular `partial` files, and split `--timing` WebView2 init into `webviewEnv` vs. `webviewController`.
- **Docs, landing page, demo & CI (PR #33, #34):**
  - Upgraded the GitHub Pages landing page with a zero-`innerHTML` 5-tab Hero showcase, full `EN / RU` localization (`?lang=ru` + remembered choice), responsive comparison table, and copyable verification commands; added shareable hash routes (`#smart-scan`, `#disk-x-ray`, `#ai-radar`, `#windows-tweaks`) with manual copy fallback to the interactive demo.
  - Removed the unused 3.6 MB `demo.gif` and duplicate 453 KB `docs/screenshots/social-preview.png`, synced all **862** locale keys across 9 languages, added Playwright demo checks to Windows CI (`1,186 passed` console checks in CI), and refreshed `docs/assets/social-preview.png` for `v1.9.0` (`Lite x64 ~1.02 MB`).
- **Known limits & signing status:** Binaries remain **not Authenticode-signed** (verify SHA-256 + GitHub Artifact Attestations; see `docs/CODE_SIGNING_POLICY.md`). Physical Windows ARM64 hardware execution, ReFS volumes, and elevated admin `DISM /English` remain untested.

## [1.8.1] - 2026-12-24

- **Quarantine, recovery & purge integrity (PR #26, #28):**
  - Preserved `pending.log` / `restore.log` until all entries resolve, added deterministic rollback for incomplete directory moves/restores, validated purge journals and remaining payloads before resuming deletion, and blocked mutations during unresolved recovery.
  - Staged cross-volume moves/restores via `.partial` files with SHA-256 verification before atomic rename; explicitly preserved `:Zone.Identifier:` ADS (≤ 64 KiB) via `BackupRead`/`BackupWrite` on exclusive handles (rejecting unexpected streams with JSON-RPC `-32003`), preserved `FILE_BASIC_INFO` timestamps/safe attributes, cleared `ReadOnly` before empty directory removal, and kept post-restore cleanup non-fatal.
  - Enforced `OldFolders` cutoff, attributes, `ProtectedPaths`, and `Exclusions` in both `CreatePlan` and `Clean`; added `purge.log` resumable purging, `--quarantine-check` locked retry, and native purge count matching.
  - Paged large quarantine reviews (100 per page) with persistent cross-page selections, filter-change resets, and a 10,000-group bulk action cap.
- **WinGet, DISM, Startup, Undo & Updater hardening (PR #27, #28):**
  - Decoupled mutating `winget upgrade` and `DISM /StartComponentCleanup` from `KILL_ON_JOB_CLOSE` / `Kill(true)`; registered `CodePagesEncodingProvider` in `Core`, resolved real `GetOEMCP()`, and passed `/English` to `dism.exe`.
  - Handled WinGet reboot exit codes (`0x8A150109`–`0x8A15010B`, `3010`) with `StopQueue = true` and localized status labels across all 9 locales.
  - Tightened `StartupManager.IsCriticalSystemEntry` to require trusted paths + exact allowlist, preserved full `.lnk` filenames, persisted `startup-history.json` only after confirmed changes, and added a deadline-enforced `--startup-approved` dialog.
  - Relaunched restored target UI with `--update-rolled-back <id>` after rollback, protected failed recovery directories with `recovery-required.marker`, updated `LastUpdateCheckUtc` only after successful checks, launched system utilities via `UseShellExecute = true`, and removed unused `StorageWorker.cs` / `--elevated-worker`.
- **AI Radar, Storage Snapshots, Games & Performance (PR #28):**
  - Grouped identity reads and reduced blob graph allocations in AI Radar; guarded live model bundles, counted distinct hardlink paths, bound copy consent, and preserved full file IDs.
  - Aligned logical tree totals, bounded snapshot history, collapsed snapshot changes by indexed parent paths, and distinguished recorded growth from snapshot membership.
  - Paged Game Library and folder findings results, sorted by actual play time, and reset pagination on filter/sort/data changes.
- **UI, 9 Locales, WebView2 & CI (PR #28):**
  - Scoped Apps/AI/Quarantine actions to visible selections, surfaced recovery state, confined vertical navigation styles to the sidebar, and localized accessible controls.
  - Merged the case-colliding `Move to Quarantine` key across all 9 locales with case-insensitive duplicate guards in `locales/catalog.mjs` and `LocalizationTests.cs`, and rebuilt `docs/demo/index.html`.
  - Rejected ambiguous RPC IDs and corrupt histories, canceled reservations on WebView2 renderer crash, verified renderer restart/shutdown, enforced atomic archive/SBOM/checksum staging, and expanded the non-interactive regression suite (`977 passed`).

## [1.8.0] - 2026-12-23

- **AI Radar 3.1 (2026 Windows local AI coverage & multi-file model bundles):**
  - Expanded discovery across LM Studio 0.4+ (`.lmstudio-home-pointer`, `LMSTUDIO_HOME`, `settings.json` `downloadsFolder`, `llmster` process guard), `llama.cpp` (`LLAMA_CACHE` + magic-byte detection for extensionless GGUFs), Hugging Face (`HF_HUB_CACHE` / `HUGGINGFACE_HUB_CACHE`), ModelScope (`MODELSCOPE_CACHE`), Microsoft Foundry Local (`.foundry\cache\models` + `foundry.config.json`), Lemonade (`config.json` `extra_models_dir`), Unsloth, Docker Model Runner (read-only OCI store inventory), Jan (`settings.json` `data_folder`), Atomic Chat, AnythingLLM, Open WebUI Desktop, GPT4All, Msty, LocalAI, Stability Matrix (`settings.json` `LibraryDir`), InvokeAI (`invokeai.yaml` `models_dir`), SwarmUI, SD Forge / reForge / SD.Next, and Whisper / TTS audio caches.
  - Added `.litertlm` / `.task` (Google LiteRT-LM / Gemma 4), `.pt` / `.pth`, and unified multi-file model bundling: sharded GGUFs (`-00001-of-0000N.gguf`) + exclusive `mmproj`/`mtp` projectors, sharded Safetensors + `.index.json`, and ONNX graphs + external `.onnx.data` / `.onnx_data` weights. Bundles are fingerprinted, quarantined, verified, and restored atomically as one group; shared `mmproj` files across multiple GGUFs stay protected while orphaned projectors can be cleaned up.
  - Added detection and safe Quarantine of interrupted Ollama `sha256-*-partial` blobs, universal partial weight downloads (`*.gguf.part`, `*.safetensors.download`, `*.onnx.part`, etc.), and Hugging Face Xet chunk caches (`HF_HOME\xet` / `.cache\huggingface\xet`) with a 15-minute freshness guard and live re-check before quarantine so active downloads with HTTP retries or active `hf-incomplete` blobs stay protected.
  - Added platform filter, search box, file-count badge, and localized `Config` source labels across all 9 languages to the AI Radar UI, pooled 256 KiB sequential SHA-256 hashing in `AiRadar`, and file counts in `--snapshot ai-report`.
- **Developer Storage Inspector 2.0 & DevSpace:** Added 2026 developer & browser-test caches (`Playwright`, `vcpkg` binary cache, `Deno`, `Zig`, `Flutter / Dart Pub`, `Electron`, `Cypress`, `Puppeteer`, `Intel ShaderCache`), short-circuited redundant hardlink `TryGetFileIdentity` syscalls once a cache is flagged read-only (5×–10× faster on `pnpm`/`uv` stores while preserving exact file and byte totals), and added `.slnx` solution and `.svelte-kit`/`.astro` detection in `DevSpace`.
- **NTFS, Unlocker, Apps, Startup, WinGet & Updater hardening:** Upgraded `SystemStorageAnalyzer.Measure` to `FastScanner.Walk` with full OneDrive cloud-placeholder (`FileGuard.IsCloud`) and long-path (`\\?\`) protection; exposed zero-syscall `AllocatedBytes` / `PhysicalBytes` and sparse/compressed breakdown metrics in `FastScanner`, `DiskAnalyzer`, and Disk Space UI; eliminated duplicate `Process.GetProcessById` and per-iteration `WindowsIdentity.GetCurrent()` calls in `ProcessOwner.Owners`; unified blocked script interpreter filtering (`cmd`/`powershell`/`pwsh`/`wscript`/`cscript`/`mshta`) in `InstalledAppsManager` with a Settings → Apps fallback button in the UI; surfaced local executable publisher info in Startup; expanded `WinGet` parsing across all 9 UI locales and `PIN_DOES_NOT_EXIST` (`0x8A150063`) handling with tree termination on cancel; hardened `UpdateSwap.HandOff` failure cleanup and added `PruneStaleArtifacts` for stale update temp folders; added focus trap and focus restoration to `ShortcutsDialog` / `confirmationKeys`; expanded NVIDIA (`PerDriverVersion\DXCache`, `OptixCache`) and AMD (`DxcCache`, `VkCache`) shader cache rules.
- Fixed cross-volume Quarantine cancellation cleanup so preallocated destination files are deleted through the still-open exclusive handle before stream disposal (eliminating TOCTOU/sharing-violation orphan files), replaced TOCTOU manifest reads in `Games.Text` with `FileGuard.OpenRegularRead`, upgraded `FileGuard`/`Exclusions`/`DiskAnalyzer`/`Updater` hashing & copy buffers to pooled `IncrementalHash`/`SHA256.HashData`, and added Cleanup select-all/clear plus accessibility polish (`aria-pressed`, `aria-label`, `role="switch"`) across Apps, Startup, Tweaks, Games, and Dashboard.
- Replaced `System.Management` (WMI) and `System.ServiceProcess.ServiceController` with aligned native Win32/NT kernel queries (`NtQuerySystemInformation` with `STATUS_INFO_LENGTH_MISMATCH` fallback, `advapi32` SCM) and pinned both `Core` and `App` P/Invoke DLL resolution to `DllImportSearchPath.System32`. `Core` now has zero NuGet dependencies, cutting over 400 KiB of managed assemblies from single-file binaries and reducing `Lite-x64.zip` well under 1 MiB.
- Duplicate Finder now hashes start, middle and end 64 KiB slices as documented, uses pooled 256 KiB buffers with `IncrementalHash` and `FILE_FLAG_SEQUENTIAL_SCAN`, queries `StorageDeviceSeekPenaltyProperty` to stay sequential on HDD/USB/unknown volumes while parallelizing on confirmed SSD/NVMe drives, and streams live hashing progress to the UI.
- Added read-only `--quarantine-check [--privacy] [--output <file.json>] [--silent]` CLI audit command (exits `0` when intact, `4` when any payload fails verification).
- Check selected Quarantine items in place with SSD/HDD-aware bounded parallel SHA-256 verification (`FILE_FLAG_SEQUENTIAL_SCAN`), interactive status chips to select verified, occupied, summary-only or unverified groups in one click, and preallocated 256 KiB pooled cross-volume moves. Added search and refresh controls to Undo Center, `aria-current="page"` across sidebar navigation, and `aria-pressed`/`aria-label` polish in Disk Space.
- Fixed a startup race where the initial Quarantine badge refresh could collide with an immediate navigation click, and added transient `ERROR_DIR_NOT_EMPTY` (`145`) retry to `UpdateSwap.Clean` for delete-pending `.exe` handles.
- New directory records include a SHA-256 fingerprint of relative names, empty directories and file contents. Restore and purge recheck group membership, metadata and stored content. Alternate destination restores now use the recovery journal.
- Undo validates all members of a quarantined group. Known destination collisions block the group before the first move.
- Reduced allocations in `FastScanner.ReadDirectory` (zero-allocation `.`/`..` filtering), `DiskAnalyzer.Analyze` (span-based directory lookups and in-place `TopFileHeap` reuse), and Quarantine summaries. Desktop scripts and styles use Brotli compression. Updated the native WebView2 disk fixture to match the current scanner response.
- Quarantine now scopes age-based removal to search and type filters. Review the affected rows, file count and exact bytes before confirming permanent removal. Changing filters clears the selection.
- When the GitHub API is rate-limited or temporarily unavailable, the app can check the stable version via the official release page. Only API metadata enables installation.
- Local builds use separate output directories and reuse unchanged locale resources. Full builds exercise the updater against all four packaged archives.

## [1.7.0] - 2026-12-23

- The Russian UI calls reversible Quarantine «Корзина» and the Windows Recycle Bin «Корзина Windows». Existing storage and recovery paths stay the same.
- Added folder previews, AI storage details and progress feedback.
- Added optional startup update checks and user-initiated portable updates. See [verification limits](docs/CODE_SIGNING_POLICY.md).
- Full builds refresh the CycloneDX inventory and include it in SHA256SUMS.txt.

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
