# Cleanup Studio CLI Reference

Cleanup Studio provides a non-UI, read-only and automation command-line interface that runs without launching WebView2.

## Read-Only Commands (Zero Mutations)

### Version & Help
```powershell
& "Cleanup Studio.exe" --version
& "Cleanup Studio.exe" --help
```
Both `--version` and `--help` execute immediately before elevation checks and perform zero disk writes.

### Machine-Readable Cleanup Scan (`--scan-json`)
Scans safe cache categories for the selected profile and prints a schema v2 JSON summary without deleting or moving any files.

```powershell
& "Cleanup Studio.exe" --scan-json
& "Cleanup Studio.exe" --scan-json --profile Developer --privacy
& "Cleanup Studio.exe" --scan-json --profile All --privacy --output C:\Reports\scan.json
```

Options:
- `--profile Basic|GamerMedia|Developer|All` (default: `Basic`)
- `--privacy` — redacts user data via `PrivacyPolicy` regardless of saved UI settings; static category IDs and labels remain intact
- `--output <path.json>` — writes to a brand-new file validated via `FileGuard` (refuses symlinks, junctions, and overwriting existing files)
- `--silent` — suppresses stdout output

### Diagnostic Report Export (`--report`)
Reuses `ReportExporter` (schema v2) to export system storage history, reserves, startup/WinGet/Quarantine metadata, and Storage Forecast summary.

```powershell
& "Cleanup Studio.exe" --report --format json
& "Cleanup Studio.exe" --report --format html --privacy --output C:\Reports\cleanup-report.html
```

Options:
- `--format json|html` (required)
- `--privacy` — redacts user paths, names, and free-form fields via `PrivacyPolicy`
- `--output <path.json|path.html>` — writes to a brand-new file via `FileGuard`
- `--silent` — suppresses stdout output

Use an existing folder on a local fixed drive. Report, scan JSON and preset exports write to an exclusive temporary file in that folder, flush it, then rename it without replacing an existing file. A competing writer keeps its file. A process crash can leave a temporary file containing report data. Use a private folder and choose `--privacy` before sharing. Dates, byte totals and row counts remain visible.

### Live Telemetry Snapshot (`--diagnostics-json`)
```powershell
& "Cleanup Studio.exe" --diagnostics-json
```

### Dry Run (`--dry-run`)
```powershell
& "Cleanup Studio.exe" --dry-run --profile Basic --json
```

## Scheduled Cache Quarantine
```powershell
& "Cleanup Studio.exe" --clean-caches --silent --profile Basic
```
Moves eligible safe caches to reversible Quarantine (respecting `Exclusions` and `FileGuard`).

## Exit Codes
- `0` — Success
- `1` — Runtime/IO error or partial cleanup failure
- `2` — Invalid CLI arguments
- `3` — Exclusions file is unavailable or requires recovery (fail-closed)
- `5` — Refused to start elevated (non-admin WebView2 invariant)

## Space Watch

Run `cleanup-studio --snapshot` to record available bytes and capacity for the Windows volume. It runs as the current user without WebView2, scanning or cleanup. Repeated calls on the same local day keep the first sample and return 0. The private local history retains 30 days per volume. Settings can optionally schedule this command at 09:00 daily while signed in. Removing the task keeps the history.
