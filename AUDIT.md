# Cleanup Studio 1.0.0 · Windows x64 release audit

Local checks on 13 December 2026. Scope covers next and read-only comparisons to 14.0. This is a source review and regression run, not independent security certification.

## 1. IPC and WebView2

Fixed the root document URL and UTF-8 byte accounting. Checked exact sender equality in the bridge, embedded GET resource mapping, navigation and frame restrictions and CSP connect-src 'none'. The parser rejects duplicate properties, extra fields, invalid IDs and excessive depth. Only tools.prepare and hub.prepare qualify for the elevated payload limit. Tests cover 64 KiB, 64 KiB plus one, 1 MiB, 1 MiB plus one, wrong origins, a non-root document and 10,000 copies with keepers. No innerHTML, Svelte raw HTML directive or eval calls in the project's Svelte and TypeScript sources. No live hostile-renderer test.

## 2. Privilege separation

No arbitrary worker path, script or argument input found. StorageWorker uses a closed string allowlist (analyze, cleanup, vss), checks three arguments, elevation and GUID format, uses the system directory and an output-only client pipe with Identification impersonation level. Reviewed fixed DISM and VSS command construction. Checked AppX identity patterns, eligible names, publisher restrictions and fresh inventory checks. No real elevated maintenance or package removal was performed. These results cannot exclude every local privilege escalation.

All ten tweaks passed apply, conflict detection, preservation of a manual edit and rollback after the conflict was resolved under isolated HKCU keys. Typed values, shared keys and previously absent keys have separate coverage. A conflict intentionally prevents automatic rollback.

## 3. Filesystem and scan completeness

Windows PowerShell tests/Compatibility.ps1 uses the sibling 14.0 executable and Source/CleanupCatalog.cs outside this distribution. Both engines walked the same temporary tree with Unicode names, an empty file, an alternate stream, a junction and a symbolic link to an outside directory. Both links were created. Four files and 41 primary-stream bytes matched. Compared walk results, DiskAnalyzer totals and snapshot, verified the alternate stream and compared normalized catalog source. No broader deletion scope observed in these fixtures. This does not compare deletion of live user data.

Regression checks cover FileGuard protection, quarantine restore collisions and old manifests, duplicate keeper replacement, content changes and streams, Dev Space project evidence, Git and junctions, uninstall parsing and protected leftovers. No live uninstall was performed.

Both release binaries reported Chrome and Edge as partial in the default dry run. Both processes were running. Both categories had busy=true, zero errors, no limit and zero skipped roots. CleanupCore skips blocked browser categories before enumeration. Added partialCategories to the JSON output for diagnosis.

## 4. Games, reports and lifecycle

Replaced permissive Steam field extraction with structured parsing and rejected duplicate Epic JSON keys. Exercised malformed and escaped manifests and checked that game data remained untouched. Fixed free-text disclosure in private HTML and JSON rows. Tested hostile names, paths and error strings with synthetic rows. The live report covers Startup, WinGet and Quarantine. It does not currently export the game inventory. HTML table text uses HtmlEncode and SVG dimensions use numeric data.

A real deny ACL on a temporary Data directory triggered the LocalAppData fallback. Fixed tray menu and timer disposal. Checked repeated tray disposal and instance signaling. The event handle and polling timer have scoped lifetimes. No TaskbarProgress implementation was found. No sustained handle profiling or exhaustive shutdown race testing was performed.

## Verification

* Test.ps1 ran 153 assertions. The compatibility run passed 160 including those 153. CoreAndBridge.Tests is a console runner, so dotnet test alone is insufficient.
* svelte-check reported zero errors and warnings. Vite built the embedded UI. Both editions returned 1.0.0, dry-run JSON and diagnostics JSON with exit code zero. CPU was null in the initial diagnostics sample.
* Six --visible-timing starts per edition reported a visible window and exited successfully. Milliseconds in run order, with a pause between runs in the second group.

| Edition | First three | Second three | Median |
| --- | --- | --- | --- |
| Lite | 461.61, 5433.74, 474.55 | 502.50, 464.45, 461.60 | 469.50 |
| Standalone | 536.34, 521.30, 530.82 | 551.71, 526.91, 548.45 | 533.58 |

The slow Lite start spent about 5.13 seconds initializing WebView2. Visibility was measured by the application, not by a human usability review. These measurements are machine-specific.

Before distribution review third-party terms, signing, the private reporting channel and WinGet placeholders. No remote CI run or publication is implied.
