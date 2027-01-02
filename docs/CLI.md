# Cleanup Studio CLI Reference

Cleanup Studio runs CLI diagnostics and automation without launching WebView2. Check each command’s side effects before scheduling it.

## Local build notes

The desktop packs one JavaScript chunk of less than 580,000 bytes into the executable. Set `CLEANUP_BUNDLE_REPORT=1` at build time to list the largest modules before minification. LiteLayout measures the embedded Brotli asset separately. The browser demo emits one offline HTML file.

## Local diagnostics

The Audit Timeline displays read-only capacity (`count / limit`, `%`), warns at `>= 80%` and shows a pause banner at `100%` with a one-click jump to manual retention controls (90 / 180 days). It removes only confirmed old completed entries, preserves rollback-linked rows and keeps Undo Center unaffected even when audit logging is paused.

The opt-in CatalogSigSmoke.ps1 script calls the installed executable with its offline trust verifier. It reports whether Windows can verify the system binary using its local trust cache, accepts a separately supplied `MultiSignedFile`, and counts embedded Authenticode signatures offline via the PE security directory. This smoke check stays outside fixture runs.

## Offline, read-only diagnostics

Use the standard installation, with no `--portable` flag or `portable.marker` beside the executable. The portable launcher can probe whether its data folder is writable. The commands below read local data. Export writes only the new report file explicitly requested with `--output`.

| Command | Result |
| --- | --- |
| `--self-check --json --privacy` | Aggregate diagnostics for local Cleanup Studio data. |
| `--path-audit-json --privacy` | Local User and System PATH analysis with private paths and secrets masked. |
| `--audit-export --format json --privacy --silent --output <new.json>` | Write the Audit Timeline to a new file without stdout. Omit both `--silent` and `--output` to print to stdout. |
| `--sig-check <file> --json` | Signature status and publisher when available from the offline Windows trust cache. No CRL or OCSP requests. |

`--audit-export --format csv|json|html [--privacy] [--output <file>] [--silent]` exports the complete local Audit Timeline. Exports omit free text, identifiers and rollback links. HTML has a restrictive content security policy.

`--self-check [--json] [--privacy] [--silent]` checks local Cleanup Studio data.
It emits aggregate rows (`key`, `state`, `count`, `bytes`, `resettable`). States include `valid`, `near-limit`, `paused`, `missing`, `hash-mismatch`, `corrupt` and `unavailable`. The first detected fault per store determines its status. A missing optional store with zero entries is normal. Exit codes are 0 for success, 2 for invalid arguments, 3 for corruption, a digest mismatch or a missing indexed item, and 4 for inaccessible data. `--silent` suppresses the report.

Audit diagnostics report `skipped` for damaged rows and `count` for readable entries. New journals use `audit.jsonl`. Existing `audit-log.json` arrays are still supported. Manual pruning previews the number of completed entries to remove and the distinct Undo Center links to keep. If the journal changes before confirmation, run the preview again. Pruning keeps damaged JSONL rows in the file.

Registry exports and scheduled-task XML are checked against SHA-256 values in their local journals. XML parsing prohibits DTDs and external resolution. Older XML files with a valid task document and no journal entry are reported as \`legacy-unhashed\`. Review the task manually before using its XML. A digest cannot detect simultaneous replacement of a file and its journal. Relocation checks inspect local directories and junction targets. Quarantine checks compare IDs, file types and file lengths without reading document contents. Only update and duplicate caches qualify for reset in the UI.

`--sig-check <file> [--json]` accepts one absolute path on a fixed local drive. It returns 0 for a verified signature, 2 for invalid arguments and 3 when trust cannot be confirmed.

Startup exports can compare two saved snapshots or compare Clean start with current entries. JSON and Markdown use numbered rows and omit commands, names and paths. PowerShell execution and registry restore remain separate desktop actions. Settings backups include update policy reasons and dates for review, with free-text reasons omitted in privacy exports. Applying appearance settings from a backup leaves package policy enforcement to the Update Center.

The desktop app can save a category selection for each cleanup profile. These selections apply only when restored in the review screen. They never alter CLI scans, scheduled reports or deletion permissions.

The local preview keeps custom folder rules, startup comparisons, verified model copies and environment imports in the desktop UI. No CLI command executes those rules or installs packages from an environment profile. The profile includes WinGet identifiers and supported masks such as `*.tmp`. It omits custom rule names and paths. Review package IDs before sharing.

Settings reads legacy schema 1 and exports schemaVersion 2. A mask imported through the UI starts disabled and requires a new folder. The optional Windows PowerShell 5.1 script contains selected missing package IDs only. It prompts before each WinGet installation. Saving it does not run it. No CLI switch applies a migration profile or restores registry values.

### Version & Help
```powershell
& ".\Cleanup Studio.exe" --version
& ".\Cleanup Studio.exe" --help
```
Both `--version` and `--help` execute immediately before elevation checks and perform zero disk writes.

### Machine-Readable Cleanup Scan (`--scan-json`)
Scans safe cache categories for the selected profile and prints a schema v2 JSON summary without deleting or moving any files.

```powershell
& ".\Cleanup Studio.exe" --scan-json
& ".\Cleanup Studio.exe" --scan-json --profile Developer --privacy
& ".\Cleanup Studio.exe" --scan-json --profile All --privacy --output C:\Reports\scan.json
```

Options:
- `--profile Basic|GamerMedia|Developer|All` (default: `Basic`)
- `--privacy` — redacts user data via `PrivacyPolicy` regardless of saved UI settings; static category IDs and labels remain intact
- `--output <path.json>` — writes to a brand-new file validated via `FileGuard` (refuses symlinks, junctions, and overwriting existing files)
- `--silent` — suppresses stdout output

### Quarantine Integrity Audit (`--quarantine-check`)
Checks every group in the committed manifest, including missing payloads. The audit checks SHA-256 digests, legacy directory counts and sizes, and original destination availability. It leaves recovery journals untouched. If JSON contains `"pendingRecovery": true`, open Quarantine and refresh after closing applications that hold these files.

```powershell
& ".\Cleanup Studio.exe" --quarantine-check
& ".\Cleanup Studio.exe" --quarantine-check --privacy --output C:\Reports\quarantine.json
```

Options:
- `--privacy` — masks original paths and quarantine IDs (`"••••"`, `"item-N"`)
- `--output <path.json>` — writes to a brand-new JSON file via `FileGuard`
- `--silent` — suppresses stdout output

### Retry interrupted quarantine operations (`--quarantine-retry`)

After closing applications that hold affected files, run `--quarantine-retry` once or refresh Quarantine. This may move files back and reconcile the manifest. Exit 0 means no pending move or restore journal remains. Exit 4 means a conflict remains. Exit 1 indicates an error such as a busy lock or unreadable journal. Preserve both copies and the journal if a conflict persists. Use `--quarantine-check` separately to verify integrity. The optional `--silent` flag suppresses output.

### Diagnostic Report Export (`--report`)
Reuses `ReportExporter` (schema v2) to export system storage history, reserves, startup/WinGet/Quarantine metadata, and Storage Forecast summary.

```powershell
& ".\Cleanup Studio.exe" --report --format json
& ".\Cleanup Studio.exe" --report --format html --privacy --output C:\Reports\cleanup-report.html
```

Options:
- `--format json|html` (required)
- `--privacy` — redacts user paths, names, and free-form fields via `PrivacyPolicy`
- `--output <path.json|path.html>` — writes to a brand-new file via `FileGuard`
- `--silent` — suppresses stdout output

Use an existing folder on a local fixed drive. Report, scan JSON and preset exports write to an exclusive temporary file in that folder, flush it, then rename it without replacing an existing file. A competing writer keeps its file. A process crash can leave a temporary file containing report data. Use a private folder and choose `--privacy` before sharing. Dates, byte totals and row counts remain visible.

### Local development build (unreleased)

With `--updates-json --privacy`, package environment labels are omitted and source environment lists are empty. The CLI support bundle excludes system event counts. In the desktop app you can opt in to sharing counts for the last 30 days when saving a bundle. No event messages or dumps are included. Managed updates for Go, Poetry and vcpkg require interactive confirmation in the app.

### Support diagnostics & Support Bundle (`--support-diagnostics`, `--support-bundle`)

```powershell
& ".\Cleanup Studio.exe" --support-diagnostics
& ".\Cleanup Studio.exe" --support-diagnostics --json --output "C:\Reports\sources.json"
& ".\Cleanup Studio.exe" --support-bundle "C:\Reports\support-bundle.zip" --silent
```

- `--support-diagnostics` describes the app build, OS, architecture and discovery status for 20 package sources. It omits package lists, raw commands and profile paths. The five system groups in Updates are separate. A missing tool differs from a failed online check. Review the report before sharing it.
- `--support-bundle <file.zip>` writes a brand-new, deterministic `.zip` archive via `FileGuard` containing `summary.txt`, `sources.json`, `settings-redacted.json`, `recent-audit.json` and `system-health.json` with personal paths, usernames, hostnames and token/secret patterns scrubbed (`[REDACTED]`). Add `--silent` to suppress stdout output.

### Local runtime snapshot (`--diagnostics-json`)
```powershell
& ".\Cleanup Studio.exe" --diagnostics-json
```

### Update sources and available packages

`--updates-json --privacy` can contact package indexes, refresh provider caches and accept WinGet source agreements. Privacy redacts report data. The command checks for updates without installing them.

In Security & Transparency, **Export audit script** saves a Windows PowerShell 5.1 script. The script creates a dated report folder and runs self-check, PATH audit and the update inventory. Run the offline commands individually when provider state must stay untouched. Schedule the script yourself if you want a recurring report.

```powershell
powershell.exe -NoProfile -File "C:\Audit scripts\CleanupStudio-Audit.ps1" -Executable "C:\Tools\Cleanup Studio.exe" -OutputDirectory "C:\Audit reports"
```

```powershell
& '.\Cleanup Studio.exe' --diagnose-sources --json --output sources.json --silent
& '.\Cleanup Studio.exe' --updates-json --privacy --output updates.json --silent
& '.\Cleanup Studio.exe' --path-audit-json --privacy --output path-audit.json --silent
& '.\Cleanup Studio.exe' --venv-scan-json C:\Projects --privacy --output venvs.json --silent
& '.\Cleanup Studio.exe' --settings-validate cleanup-studio-settings.json --json --silent
& '.\Cleanup Studio.exe' --support-diff bundle-before.zip bundle-after.zip --json --silent
```

- `--support-diff <a.zip> <b.zip>` compares two anonymized Support Bundle archives read-only. Differences cover settings, System Health, source status and timing, and the change in the audit entry count. The comparison rejects unexpected archive paths and oversized entries. Add `--json` for structured output. The same comparison is available in Security & Transparency.
- `--path-audit-json` inspects User and System `PATH` entries read-only, reporting duplicates, missing directories and shadowed developer binaries (including the `WindowsApps\python.exe` alias trap). Add `--privacy` to mask user paths and secrets.
- `--venv-scan-json <dir>` scans a project tree read-only for Python `.venv`/`venv`/`conda-meta` environments (size, `pyvenv.cfg` version, project linkage) with `--privacy` path masking.

Dev Space handles confirmed environment quarantine and grouped recovery. System reserves handles dead association review and command-value backup. The CLI commands above are read-only.

In Updates → Source diagnostics → Local package configuration, an on-demand check displays selected WinGet JSON settings and policy flags, locally readable WinGet source overrides, Scoop buckets and cache, and a redacted Chocolatey summary. Packaged WinGet source state may be unavailable to the file inspector. Support Bundle excludes raw manager configuration and source URLs.

The WinGet summary distinguishes MSIX settings in App Installer’s LocalState from standalone WinGet settings. Security & Transparency → Cleanup Studio health checks app-owned JSON and shows aggregate counts. Stale cache reset is available in the interface with confirmation. For native QA, use `Test.ps1 -Live -FixturesOnly -RendererSoak` to run fixtures, WebView2 and the renderer soak in separate processes.
- `--settings-validate <file.json>` validates a versioned Cleanup Studio settings backup (`schemaVersion: 1`) and exits `0` when clean or `2` on schema errors or secret-shaped values.
- `--diagnose-sources` inventories supported tools and Python environments. Python environments and WSL distributions use ordinal labels in JSON. Text output gives environment counts. Omit `--json` for text. A detected executable does not guarantee that its server is reachable.
- `--updates-json` checks WinGet and detected package managers. It can contact package indexes, accept WinGet source agreements and refresh manager caches. It does not install updates. Windows Update and the opt-in GitHub tracker are outside this command.
- Add `--include-unknown` to include unknown installed versions in WinGet. Use `--privacy` to replace package names and IDs and omit source error text. Versions and manager names remain visible.
- In schema version 1 inspect `sources` for failures, timeouts and truncated output before interpreting `packages`. A row without an available version is an inventory item. A successful export can contain partial results.

### Installed Apps & Startup Inventory (`--apps-json`, `--apps-export`, `--startup-json`)
Read-only exports of installed applications (JSON, sanitized CSV with formula-injection neutralization, or print-ready CSP-hardened HTML without private install paths) and startup entries (Run, Startup folders, RunOnce, Logon/Boot Scheduled Tasks with offline Authenticode signature status, read-only Explorer Shell Extensions, and read-only Chrome/Edge/Firefox extensions).

```powershell
& ".\Cleanup Studio.exe" --apps-json --output C:\Reports\apps.json
& ".\Cleanup Studio.exe" --apps-export --format csv --output C:\Reports\apps.csv
& ".\Cleanup Studio.exe" --apps-export --format html --privacy --silent --output C:\Reports\apps-redacted.html
& ".\Cleanup Studio.exe" --startup-json --output C:\Reports\startup.json
& ".\Cleanup Studio.exe" --startup-json --privacy --silent --output C:\Reports\startup-redacted.json
```

### Offline Environment Profile Validation (`--validate-profile`)
Validates an exported Cleanup Studio Environment Migration JSON profile (schema v1 or v2) completely offline without modifying any packages, pins, or settings. Returns exit code `0` for a valid profile, `3` for an invalid/unreadable profile, or `2` for invalid CLI flags.

```powershell
& ".\Cleanup Studio.exe" --validate-profile C:\Profiles\workstation.json --json
```

### Developer Storage & Custom Rules Dry-Run (`--dev-json`, `--rules-json`)
Read-only JSON diagnostics for Docker (`docker system df`), WSL2 `.vhdx` virtual disks, developer package caches (`pnpm`, `npm`, `uv`, `pip`, `Cargo`, `NuGet`, `Gradle`), and dry-run previews of saved custom cleanup rules (zero deletions).

```powershell
& ".\Cleanup Studio.exe" --dev-json --output C:\Reports\dev-storage.json
& ".\Cleanup Studio.exe" --dev-json --privacy --silent --output C:\Reports\dev-redacted.json
& ".\Cleanup Studio.exe" --rules-json --output C:\Reports\rules-preview.json
& ".\Cleanup Studio.exe" --dry-run --profile Developer --json
```

Options:
- `--privacy` — replaces app/entry names with ordinals and omits publishers
- `--output <path.json>` — writes to a brand-new JSON file via `FileGuard`
- `--silent` — suppresses stdout output

### Dry Run (`--dry-run`)
```powershell
& ".\Cleanup Studio.exe" --dry-run --profile Basic --json
```

## Scheduled Cache Quarantine
```powershell
& ".\Cleanup Studio.exe" --clean-caches --silent --profile Basic
```
Moves eligible safe caches to reversible Quarantine (respecting `Exclusions` and `FileGuard`).

## Exit Codes
- `0` — Success
- `1` — Runtime/IO error or partial cleanup failure
- `2` — Invalid CLI arguments
- `3` — Exclusions file is unavailable or requires recovery (fail-closed)
- `4` — Quarantine integrity check found unverified groups or a pending journal. A retry also returns 4 if recovery remains incomplete.
- `5` — Refused to start elevated (non-admin WebView2 invariant)

## Space Watch

Run `& ".\Cleanup Studio.exe" --snapshot` to record available bytes and capacity for the Windows volume. It runs as the current user without WebView2, scanning or cleanup. Repeated calls on the same local day keep the first sample and return 0. The private local history retains 30 days per volume. Settings can optionally schedule this command at 09:00 daily while signed in. Removing the task keeps the history.

## Scriptable Read-Only Subcommands (`--snapshot scan|diff|ai-report`)

All subcommands run without administrator rights, make zero network requests, and never modify scanned user files. Note for automation: `--snapshot scan` records a snapshot JSON entry inside Cleanup Studio's private local `disk-snapshots` history directory (`--snapshot diff` and `--snapshot ai-report` perform no history writes). With `--format json` and no `--output`, `stdout` emits strictly valid JSON (errors and warnings go to `stderr` only). `--output` writes UTF-8 without BOM via `FileGuard.WriteNewText` (refuses overwriting existing files, symlinks, and junctions).

```powershell
& ".\Cleanup Studio.exe" --snapshot scan --root C:\ --format json --redact
& ".\Cleanup Studio.exe" --snapshot scan --root C:\ --format markdown --top 15 --output .\disk-scan.md
& ".\Cleanup Studio.exe" --snapshot diff --a "Before" --b "After" --format json --redact
& ".\Cleanup Studio.exe" --snapshot ai-report --format json --redact
& ".\Cleanup Studio.exe" --snapshot ai-report --format markdown --output .\ai-report.md
```

- `--redact` (alias `--privacy`) masks the Windows username, model/folder names, and local paths in both `json` and `markdown` outputs.
- JSON output identifies the subcommand via the `"mode"` field (`"snapshot.scan"`, `"snapshot.diff"`, `"snapshot.ai-report"`). `"command"` is intentionally avoided because `PrivacyPolicy.FilterJson` redacts `"command"` values.
- Ambiguous snapshot names for `--a` / `--b` exit with code `2` and print an error to `stderr` (pass a snapshot GUID instead).
- Elevated execution keeps returning exit code `5`.
