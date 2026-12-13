# Changelog

## 1.0.0 · 2026-12-13

First release with Standalone and Lite Windows `x64` and `ARM64` packages.

- **AI & ML Storage Radar:** Read-only discovery of local Ollama models (with live shared-blob protection across manifests), HuggingFace Hub models and `.incomplete` downloads (excluding `datasets--*`), LM Studio, GGUF/ComfyUI weights, and ML/AI IDE caches, plus size + SHA-256 duplicate detection, active process checks, reversible Quarantine, and PNG Share Card support.
- **Storage Forecast & Smart Downloads Sweeper:** Linear regression disk usage forecast on Dashboard and Disk Space (at ≥ 3 daily snapshots with snapshot growth driver), plus configurable Smart Downloads Sweeper for forgotten installers, disc images, and heavy archives (quarantine-only, never touching documents, photos, or code).
- **Trust & Security Center + Opt-in Release Checker:** Live security invariants dashboard (`FileGuard ACL 0x500D0156`, WebView2 zero-network & non-admin, zero telemetry, Portable/Standard), `FileGuard`-protected local audit log with Privacy Mode export, transparent "never touches" list, and strictly opt-in manual GitHub Releases check (0 startup network calls, strict `https://github.com/` URL validation).
- **C# PNG Share Card & Resilient Undo Center:** Guaranteed Windows STA clipboard PNG write (`Clipboard.SetDataObject` + `"PNG"` stream) and `FileGuard`-verified PNG save up to 2 MiB, plus graceful Undo Center status handling on externally deleted quarantine entries or manually edited registry tweaks.
- **Disk, Caches, Dev Space, Games & Windows Tools:** HiDPI Canvas Treemap, 5 themes (`Light`, `Dark`, `Midnight`, `Graphite`, `AMOLED`), `EN`/`RU`, Privacy Mode, HTML/JSON reports, CLI `--version`/`--dry-run`/`--diagnostics-json`/`--clean-caches`, and unified `SHA256SUMS.txt` across `Standalone-x64.zip`, `Lite-x64.zip`, `Standalone-arm64.zip`, `Lite-arm64.zip`, and `Source.zip`.
