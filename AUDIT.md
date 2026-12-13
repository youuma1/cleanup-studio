# Cleanup Studio 1.0.0 · Windows x64 & ARM64 release audit

Release audit for `youuma1/cleanup-studio` (`v1.0.0`, 13 December 2026). Scope covers the `next/` implementation (`src/Core`, `src/App`, `ui/`, `tests/`) and read-only compatibility checks against 14.0. This is a source review, automated regression run, live WebView2 matrix verification, and GitHub Actions CI check — not independent third-party security certification.

## 1. IPC, WebView2 and UI security

- **Exact origin & CSP:** The WebView2 host serves embedded GET resources strictly for `https://app.cleanupstudio.localhost/`, blocks foreign navigation, frames, downloads, new windows, and permission requests (`CoreWebView2PermissionState.Deny`), and enforces `Content-Security-Policy: default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self'; connect-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'` (zero CDNs, zero WebView2 network access).
- **Strict JSON-RPC 2.0 validation:** Exact sender equality, JSON depth capped at 5, duplicate keys rejected, UTF-8 byte accounting enforced:
  - Ordinary requests: `<= 64 KiB` (tested at 64 KiB and 64 KiB + 1);
  - Validated batch preparation methods (`tools.prepare`, `hub.prepare`, `ai.prepare`, `sweeper.prepare`): `<= 1 MiB` (tested at 1 MiB and 1 MiB + 1, including 10,000 copies + keepers);
  - `share.png`: validated 1200×630 PNG payload up to `2 MiB` (checked for `\x89PNG\r\n\x1a\n` signature, `IHDR` dimensions, and GDI+ re-encoding before STA clipboard write or `FileGuard`-verified save).
- **UI static invariants:** Zero `innerHTML`, `{@html}`, `eval`, or `new Function` calls across all `ui/*.svelte` and `ui/*.ts` sources; `svelte-check` passes with 0 errors and 0 warnings. No live hostile-renderer exploit test was performed.

## 2. Privilege separation and reversible controls

- **Non-admin UI & closed UAC worker:** The main application refuses elevated execution (`SystemStorageAnalyzer.IsElevated()` exits with code 5). `StorageWorker` uses a closed allowlist (`analyze`, `cleanup`, `vss`), validates argument count, elevation, and GUID nonce, launches fixed system binaries from `System32`, and writes numeric results over a local pipe. No real elevated maintenance or package removal was executed in CI.
- **Registry tweaks & Unified Undo Center:** All 10 HKCU tweaks pass apply, external manual-edit conflict detection, preservation of manual edits, and typed rollback under isolated HKCU keys (including shared parent keys and previously absent keys). Unified Undo Center (`src/App/Undo.cs`) handles desynchronization gracefully (`ok` / `missing` / `conflict` statuses without crashes) when quarantine items are purged externally, target paths collide, or registry values are modified outside the app.

## 3. Filesystem safety, AI Radar, Forecast and Smart Downloads

- **FileGuard ACL (`0x500D0156`) & compatibility:** Settings, quarantine manifests, snapshots, and audit logs use `FileGuard` directory leases, exclusive temp creation, atomic publication, and ACL validation rejecting untrusted write/delete/permission bits. `tests/Compatibility.ps1` verified `FastScanner.Walk`, `DiskAnalyzer`, ADS handling, junctions, symlinks, and normalized `CleanupCatalog` against 14.0.
- **Profile-scoped Cleanup & Dev Space:** `cleanup.scan` supports profile filtering (`Basic`, `GamerMedia`, `Developer`, `All`) so narrower profiles scan only their eligible categories. `DevSpace` enforces project manifest evidence, blocks nested `.git` directories (including inserted after scan), and skips junctions.
- **AI & ML Storage Radar (`src/Core/AiRadar.cs`):** Read-only discovery of Ollama manifests/blobs, HuggingFace Hub (`models--*` and `.incomplete`, explicitly excluding `datasets--*`), LM Studio, GGUF/ComfyUI/SD weights (`.gguf`, `.safetensors`, `.ckpt`, `.onnx`), and ML/AI IDE caches. Detects duplicate models by size + SHA-256, skips junctions, blocks quarantine while active servers (`ollama`, `llama-server`, etc.) are running, and moves selected items strictly into reversible Quarantine (`QuarantineKind.AiModel`). Before quarantining Ollama manifests, live manifest re-scanning preserves any shared blob still referenced by another model (failing closed if any sibling manifest is unreadable).
- **Storage Forecast & Smart Downloads Sweeper (`src/Core/StorageForecast.cs`, `src/Core/DownloadsSweeper.cs`):** Linear regression disk forecast over 7–30 days of `FileGuard`-verified `space-*.txt` snapshots (requires `>= 3` samples; calm status when stable or insufficient; privacy-masked growth driver from `disk-snapshots\`). Smart Downloads Sweeper filters strictly by allowlisted installer/image/archive extensions (`.exe`, `.msi`, `.msix`, `.iso`, `.img`, `.zip`, `.7z`, `.rar`), age, and size, never listing documents, photos, or source code, and moves selections strictly into reversible Quarantine (`QuarantineKind.Downloads`).

## 4. Trust Center, Opt-in Release Checker, Reports and Lifecycle

- **Trust & Security Center (`src/Core/AuditLog.cs`):** Reports live `FileGuard` ACL status, WebView2 zero-network and non-admin invariants, zero telemetry, and storage mode (`Portable` / `Standard`). Persists operation history in `FileGuard`-protected `audit-log.json` with `Privacy Mode` detail redaction and `FileGuard`-verified JSON/TXT export.
- **Opt-in GitHub Release Checker (`src/Core/ReleaseChecker.cs`):** Zero background network calls at startup. Triggered strictly by manual user click (`updates.check`) on the C# side (`HttpClient`, 10 s timeout, `AllowAutoRedirect = false`), targeting `https://api.github.com/repos/youuma1/cleanup-studio/releases/latest` from a single `RepoSlug` constant. Never downloads or runs installers automatically and validates returned release links strictly against `https://github.com/youuma1/cleanup-studio/`.
- **C# PNG Share Card & Taskbar Progress (`src/App/NativeExtras.cs`):** Guaranteed STA Windows clipboard PNG write (`Bitmap` + separate fresh `"PNG"` stream via `Clipboard.SetDataObject(..., copy: true)`) and `FileGuard`-verified PNG file save. `TaskbarProgress` wraps `ITaskbarList3` COM with deterministic `Dispose()` / `Marshal.ReleaseComObject` verified across 32 live acquire/release cycles and no-HWND safety tests.
- **Games, Reports, Tray & Portable Fallback:** Strict Steam VDF and duplicate-key-rejecting Epic JSON parsers, HTML-encoded/privacy-redacted reports, verified tray/timer disposal, single-instance signaling, and real deny-ACL portable `LocalAppData` fallback.

## 5. Verification & Publication

- **Automated tests (`CoreAndBridge.Tests` + `SprintBTests.cs`):**
  - **225/225 passed** locally and in Windows CI simulation (`TEMP`/`TMP` inside `AppData\Local\Temp` with neutral `-TestRoot`).
  - **226/226 passed** with `CLEANUP_LIVE=True` live WebView2 matrix: all **30/30** combinations (`5` themes `Light`/`Dark`/`Midnight`/`Graphite`/`AMOLED` × `6` resolutions `910×512`..`3840×2160`) matched exact WebView2 and DWM colors with `0` horizontal overflow, all `4` DPI scales (`1.25`–`2.5`) passed, `ITaskbarList3` COM `Taskbar active True`, idle rAF `241 fps` (median `4.2 ms`), and PNG card roundtrip verified (`253,284 B`).
- **GitHub Actions Windows CI (`windows-latest`):** Verified green on `main` — [Run #49161139971](https://github.com/youuma1/cleanup-studio/actions/runs/49161139971) (`npm ci`, `svelte-check` 0 errors, `vite build`, `dotnet build`, `dotnet test`, and `Test.ps1` 225/225).
- **UI & Packaging:** `svelte-check` reported 0 errors and 0 warnings. Clean `Source.zip` rebuild (`npm ci` + `npm run build` + `CoreAndBridge.Tests`) passed. `Build.ps1 -Runtime all` produced `Standalone-x64.zip`, `Standalone-arm64.zip`, `Lite-x64.zip`, `Lite-arm64.zip`, `Source.zip` (0 `.local/`/build artifacts), and unified `SHA256SUMS.txt`.
- **Visible startup (`--visible-timing`, x64, `visible: true`):**
  - `Lite-x64`: `readyAt` `386–474 ms` (`total` `457–546 ms`; post-polish check `397.5 ms` / `465.5 ms`).
  - `Standalone-x64`: `readyAt` `443–512 ms` (`total` `511–584 ms`).
- **Published release & WinGet manifest:** Published as [`v1.0.0`](https://github.com/youuma1/cleanup-studio/releases/tag/v1.0.0) on `youuma1/cleanup-studio` with all 6 verified assets. `packaging/winget/CleanupStudio.yaml` is populated with the final `youuma1.CleanupStudio` identity, release URLs, and published SHA-256 hashes (`Standalone-x64.zip`: `14f5d702c21a7f4a89778d0744143fd5c12d90bf383eb7f32ffbe51817dc7d9c`; `Standalone-arm64.zip`: `b346ae5c5380da597f51a6def1e94f338ec55138d82e8ccfd318ee0c7c161437`).
