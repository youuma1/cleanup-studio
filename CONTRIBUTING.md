# Contributing

Use a Windows x64 machine with the .NET 10 SDK, Node.js 26, npm and WebView2. From the repository root in Windows PowerShell run the following.

~~~powershell
npm.cmd --prefix ui ci
npm.cmd --prefix ui run build
dotnet build Cleanup.slnx -c Release
dotnet test Cleanup.slnx -c Release --no-build
.\Test.ps1
~~~

The last step runs the console test harness even if test discovery finds nothing. Tests use disposable filesystem fixtures and temporary HKCU keys. Use a disposable user profile. The optional compatibility suite requires legacy files described in AUDIT.md.

CI and release builds set `RestoreLockedMode=true`. Regular builds use `packages.lock.json`. Single-file publishes use separate `packages.win-x64.lock.json` and `packages.win-arm64.lock.json` files in App and Core. To update dependencies or SDK-provided publishing tools, run `.\Build.ps1 -Runtime all` with locked mode unset, review all lock changes and rerun with locked mode enabled. Full builds regenerate `inputs.cdx.json` after publishing and hash it alongside the ZIP files. Release CI also compares it with the pre-restore inventory.

Keep builds and personal logs out of commits. Include the risk, reproduction and regression test in a pull request. For UI work include sanitized screenshots and list the languages you checked. See [Translating](docs/TRANSLATING.md) for locale changes. For file operations test reparse points, protected paths, locked files and stale selections. Never test destructive changes against live user data. Report security issues privately under SECURITY.md.

`Package.ps1` reads the working copies of files listed by `git ls-files -z`. Stage new source files before packaging. Outside Git, keep the `.source-files.txt` inventory included in `Source.zip`. Packaging stops if neither source of file names is available.

Run `Build.ps1 -Runtime all` to generate release archives for `x64` and `arm64`, `Source.zip`, and `SHA256SUMS.txt`. Use `-ReleaseDirectory artifacts/local-x64` to keep a single-architecture build separate from a complete set. Local publishes append `-local` to the executable product version. Only use GitHub release assets for distribution and package-manager hashes. Check the licenses against the actual runtime packs, verify the hashes, then test the extracted executables. Repository: `https://github.com/youuma1/cleanup-studio`.

## Browser demo

After installing the UI dependencies, run these commands from the repository root.

~~~powershell
Set-Location ui
.\node_modules\.bin\svelte-check.cmd --tsconfig demo/tsconfig.json
.\node_modules\.bin\vite.cmd build --config demo/vite.config.mjs
Set-Location ..
~~~

Open `docs/demo/index.html` offline and test at 390 and 1440 px. Check X-Ray, Treemap and a quarantine round trip. Reload to reset the simulation. Keep all fixtures synthetic and all desktop calls inside the demo adapter. Commit the generated HTML with UI or locale changes. The standard desktop build uses its own entry point.
