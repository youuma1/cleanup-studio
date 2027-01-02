# Contributing

Use Windows x64 with the SDK pinned by [global.json](global.json), the .NET 10 Desktop Runtime, Node.js 26.15.1, npm and WebView2. The SDK builds the project. The Desktop Runtime runs the Lite build and tests. From the repository root in Windows PowerShell run the following.

~~~powershell
npm.cmd --prefix ui ci
npm.cmd --prefix ui run build
dotnet build Cleanup.slnx -c Release
node tests/progress.mjs
node tests/rpc.mjs
.\Test.ps1
~~~

The last step runs the console assertions. The project is an executable, so a successful test discovery command alone does not establish that assertions ran. Tests use disposable filesystem fixtures and temporary HKCU keys. Use a disposable user profile. The optional compatibility suite requires legacy files described in AUDIT.md.

CI and release builds set `RestoreLockedMode=true`. Regular builds use `packages.lock.json`. Single-file publishes use separate `packages.win-x64.lock.json` and `packages.win-arm64.lock.json` files in App and Core. To update dependencies or SDK-provided publishing tools, run `.\Build.ps1 -Runtime all` with locked mode unset, review all lock changes and rerun with locked mode enabled. Full builds regenerate `inputs.cdx.json` after publishing and hash it alongside the ZIP files. Release CI also compares it with the pre-restore inventory.

Use Windows PowerShell 5.1 for packaging. Local verification, Windows CI and release CI use [tests/Lite.ps1](tests/Lite.ps1) to enforce the same exclusive 1,400,000-byte Lite x64 limit. The release job compares the SHA-256 from a second Lite x64 publish and uses Inno Setup 6.7.1 for installers. See [GitHub Pages](docs/PAGES.md) for the demo publishing source.

The local WinGet and Scoop manifests for v2.5.0 have all-F SHA-256 placeholders. Before distributing either manifest, replace each placeholder with the matching architecture's Standalone digest from the verified Actions release inventory.

The desktop build runs `ui/pack.mjs` after Vite to pack JavaScript and CSS into the intermediate directory. Tests decompress both resources and compare them byte for byte with the Vite output. The browser demo uses its own build.

Use `dotnet run --project tests -c Release --no-build -- --benchmark-storage` for the 20,000-file storage benchmark. Each workload warms up once, then reports median elapsed time and allocated bytes over five runs. Gen 0 counts cover all five runs. Handle counts bracket those runs. Peak working set is cumulative for the process. The test creates a temporary tree of logical files up to 20,000 bytes and a separate manifest. Run on an idle machine and keep the same build configuration for comparisons.

Use `dotnet run --project tests -c Release --no-build -- --benchmark-workshop` to measure classification after scanning 1,000 temporary Steam installs with one Workshop file each. Each pass checks that all subscriptions are accounted for once. Fixture creation and manifest parsing are outside the timed interval.

Use `dotnet run --project tests -c Release --no-build -- --benchmark-changes` to compare two in-memory snapshots with 20,000 recorded folders each. The benchmark excludes scanning and file I/O. It uses the same warmup and five-run reporting as the storage benchmark.

Use `dotnet run --project tests -c Release --no-build -- --benchmark-vault` for the synthetic 10,000-group summary benchmark. It measures the aggregation step only. On a Windows desktop, `.\Test.ps1 -Live -TestRoot "$PWD\_testroot"` exercises the native WebView2 matrix and replaces the clipboard with a test PNG. The recovery test sends `Page.crash` only to the WebView2 page with the isolated test profile. The main renderer recovers by loading the internal dashboard on its existing controller. When the browser process exits, the app recreates the controller and environment. Use `--renderer-soak` to verify 15 renderer recoveries and compare handle counts after the fifth cycle. Run `dotnet run --project tests -c Release --no-build -- --renderer-smoke` for that check alone, or `--renderer-soak` to repeat 15 renderer crash-and-restart cycles and verify bounded handles and flat managed heap. Run `dotnet run --project tests -c Release --no-build -- --vault-review` separately to open a native window using an isolated portable profile with three synthetic files. The check leaves the profile and a screenshot under `artifacts/vault-review`.

Keep builds and personal logs out of commits. Include the risk, reproduction and regression test in a pull request. For UI work include sanitized screenshots and list the languages you checked. See [Translating](docs/TRANSLATING.md) for locale changes. For file operations test reparse points, protected paths, locked files and stale selections. Never test destructive changes against live user data. Report security issues privately under SECURITY.md.

`Package.ps1` reads the working copies of files listed by `git ls-files -z`. Stage new source files before packaging. Outside Git, keep the `.source-files.txt` inventory included in `Source.zip`. Packaging stops if neither source of file names is available. Run packaging under Windows PowerShell 5.1 to match CI/release archive sizes; `pwsh` 7's default `Optimal` DEFLATE stream is ~15 KB larger on `Lite` (`SmallestSize` exists only on .NET 6+).

Run `Build.ps1 -Runtime all` to generate release archives for `x64` and `arm64`, `Source.zip`, and `SHA256SUMS.txt`. Local output defaults to `artifacts/local/all/` for a complete build and `artifacts/local/win-x64/` or `artifacts/local/win-arm64/` for a single architecture. Only CI explicitly targets `release/`. Choose a separate directory with `-ReleaseDirectory` for custom builds. A full build runs the updater checksum, extraction and architecture checks on its own four archives. To repeat these checks, run `dotnet run --project tests -c Release --no-build -- --update-packages "$PWD/artifacts/local/all"`. By default `Package.ps1 -SourceOnly` uses `artifacts/local/source` and `-LiteOnly` reads from the corresponding local build and writes to `artifacts/local/lite-<runtime>`. Local publishes append `-local` to the executable product version. Only use GitHub release assets for distribution and package-manager hashes. Check the licenses against the actual runtime packs, verify the hashes, then test the extracted executables. Repository: `https://github.com/youuma1/cleanup-studio`.

## Browser demo

After installing the UI dependencies, run these commands from the repository root.

~~~powershell
Set-Location ui
.\node_modules\.bin\svelte-check.cmd --tsconfig demo/tsconfig.json --fail-on-warnings
.\node_modules\.bin\vite.cmd build --config demo/vite.config.mjs
Set-Location ..
~~~

With Python Playwright and Edge already installed, run both suites from the repository root.

~~~powershell
python tests/keyboard_demo.py
python tests/tweaks_demo.py
~~~

CI rebuilds the demo and checks the tracked HTML for differences. The local desktop build runs the progress and concurrent RPC tests. For a release-equivalent local build, set $env:RestoreLockedMode to the string 'true' in the build shell. Packaging stages each archive, the SBOM and the checksum list separately. An ordinary write failure triggers cleanup of the current staging file. A hard process stop can leave a `.partial` file. Verify the complete checksum list before using a build.

Open `docs/demo/index.html` offline and test at 390 and 1440 px. Check X-Ray, Treemap and a quarantine round trip. Reload to reset the simulation. Keep all fixtures synthetic and all desktop calls inside the demo adapter. Commit the generated HTML with UI or locale changes. The standard desktop build uses its own entry point.
