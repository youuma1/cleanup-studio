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

Keep builds and personal logs out of commits. Include the risk, reproduction and regression test in a pull request. For UI work include screenshots in both languages when possible. For file operations test reparse points, protected paths, locked files and stale selections. Never test destructive changes against live user data. Report security issues privately under SECURITY.md.

Run `Build.ps1 -Runtime all` to generate release archives for `x64` and `arm64`, `Source.zip`, and `SHA256SUMS.txt`. Check the licenses against the actual runtime packs, verify the hashes, then test the extracted executables. Repository: `https://github.com/youuma1/cleanup-studio`.
