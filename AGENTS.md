# Cleanup Studio 2.4.0

## Stack

- C# / .NET 10 (`net10.0-windows`, C# 14), Windows desktop app with WinForms host and a WebView2 UI.
- Svelte 5 + TypeScript + Vite UI in `ui/`, embedded into the desktop executable as packed resources.
- `src/Core` is the zero-dependency core library (no NuGet package references). `src/App` references `src/Core` and the WebView2 package.
- The application manifest requests `asInvoker` (no elevation, no UI access).
- 9 locales in `locales/` (`en`, `ru`, `de`, `es`, `fr`, `zh-CN`, `ja`, `pt-BR`, `cs`), embedded as Brotli dictionaries by `locales/pack.mjs`.
- Browser demo is generated to `docs/demo/index.html` from `ui/demo/`.

## Build, test and package

Run these from the repository root in Windows PowerShell:

```powershell
npm.cmd --prefix ui ci
.\Build.ps1                        # full local build + packaging (x64 by default; -Runtime all for both)
.\Test.ps1                         # C# console test suite (uses disposable test fixtures)
.\Test.ps1 -Live -TestRoot "$PWD\_testroot"   # optional native WebView2 matrix
.\tests\Lite.ps1                   # verify Lite-x64 archive size/manifest/contents
```

For UI-only changes:

```powershell
npm.cmd --prefix ui run build      # both svelte-check --fail-on-warnings runs + Vite build
node tests/progress.mjs
node tests/rpc.mjs
```

Rebuild the browser demo after any UI or locale change (from `ui/`):

```powershell
.\node_modules\.bin\svelte-check.cmd --tsconfig demo/tsconfig.json --fail-on-warnings
.\node_modules\.bin\vite.cmd build --config demo/vite.config.mjs
```

Then run the demo suites from the repository root:

```powershell
python tests/keyboard_demo.py
python tests/tweaks_demo.py
```

Always run `.\Test.ps1` after any C# change and report only failures if all pass. Do not commit builds, generated artifacts or personal logs. Keep changes consistent with the surrounding code style.

## Token-saving defaults

Skip generated, cached, third-party and scratch trees unless the task specifically needs them:
`artifacts/`, `bin/`, `obj/`, `ui/node_modules/`, `ui/dist/`, `ui/bundle/`, `ui/artifacts/`, `release/`, `.local/`, `docs/demo/index.html`, `habr-v2-pack/`, `promo-v1.6.0/`, `__pycache__/`, `TestResults/`, and local logs/dumps (`*.log`, `CleanupE2E-*/`).
Do not read all 9 `locales/*.json` files in full when translations are not involved; use `locales/en.json`, a targeted key lookup, or `locales/catalog.mjs`.

## Critical rules

- Never modify `habr-v2-pack/` or `promo-v1.6.0/`.
- Do not change the release version `2.4.0`; never rewrite existing release tags (`v2.2.0`, `v2.3.0`, `v2.4.0`) or force-push `main`.
- Preserve `asInvoker` in `src/App/app.manifest` and keep `src/Core` zero-dependency.
- Preserve extended-length (`\\?\`) path handling and system directory protections in `FileGuard.cs` and `Exclusions.cs`.
- Keep 32-bit/64-bit registry view handling intact in `LeftoverScanner.cs`.
- Keep locale keys in English order and identical across all 9 dictionaries; update the demo HTML (`docs/demo/index.html`) with UI or locale changes. Use `locales/catalog.mjs` and `tests/LocalizationTests.cs` to catch duplicate or case-colliding keys.
- For file-operation changes, test reparse points, protected paths, locked files and stale selections; never test destructive changes against live user data.
- Do not push, open PRs or create releases unless explicitly requested.
