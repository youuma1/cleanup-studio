# Cleanup Studio vX.Y.Z

> **One-sentence summary:** concise human summary of the biggest improvements in this release.

<!-- For recovery changes, describe what can be undone, what remains read-only and what needs confirmation. Keep unpublished features out of the download table. -->

## Download

| Your Windows PC | File | Recommended when |
| --- | --- | --- |
| **Windows 10/11 (x64)** — **Recommended** | **[CleanupStudio-X.Y.Z-Setup-x64.exe](https://github.com/youuma1/cleanup-studio/releases/download/vX.Y.Z/CleanupStudio-X.Y.Z-Setup-x64.exe)** | Standard installer (per-user without UAC by default, optional all-users, Start Menu shortcuts, modern light/dark wizard) |
| **Windows on ARM (ARM64)** | **[CleanupStudio-X.Y.Z-Setup-arm64.exe](https://github.com/youuma1/cleanup-studio/releases/download/vX.Y.Z/CleanupStudio-X.Y.Z-Setup-arm64.exe)** | ARM64 installer (CI-built and attested) |
| **Portable x64** (self-contained) | **[Standalone-x64.zip](https://github.com/youuma1/cleanup-studio/releases/download/vX.Y.Z/Standalone-x64.zip)** | Extract and run `Cleanup Studio.exe` — bundles .NET 10, requires WebView2 |
| **Portable ARM64** (self-contained) | **[Standalone-arm64.zip](https://github.com/youuma1/cleanup-studio/releases/download/vX.Y.Z/Standalone-arm64.zip)** | Self-contained portable ARM64 archive |
| **Lite x64** (~1.2 MB) | **[Lite-x64.zip](https://github.com/youuma1/cleanup-studio/releases/download/vX.Y.Z/Lite-x64.zip)** | Requires pre-installed .NET 10 Desktop Runtime (x64) + WebView2 |
| **Lite ARM64** (~1.1 MB) | **[Lite-arm64.zip](https://github.com/youuma1/cleanup-studio/releases/download/vX.Y.Z/Lite-arm64.zip)** | Requires pre-installed .NET 10 Desktop Runtime (ARM64) + WebView2 |

**Package managers:**

```powershell
# Scoop
scoop bucket add youuma1 https://github.com/youuma1/scoop-bucket
scoop install cleanup-studio
```

> **SmartScreen note:** binaries are not Authenticode-signed yet (`asInvoker`, zero telemetry). Verify SHA-256 checksums or GitHub Artifact Attestations below before first run.

---

## Highlights

- **Headline feature / fix 1:** clear user-facing benefit in one line.
- **Headline feature / fix 2:** clear user-facing benefit in one line.
- **Headline feature / fix 3:** clear user-facing benefit in one line.

---

## Verify downloads

```powershell
Get-FileHash -Algorithm SHA256 .\CleanupStudio-X.Y.Z-Setup-x64.exe
gh attestation verify .\CleanupStudio-X.Y.Z-Setup-x64.exe -R youuma1/cleanup-studio --signer-workflow youuma1/cleanup-studio/.github/workflows/release.yml
```

<details>
<summary>Technical details: SHA-256 checksums, CycloneDX SBOM, verification matrix &amp; changelog</summary>

### Checksums &amp; SBOM

- [`SHA256SUMS.txt`](https://github.com/youuma1/cleanup-studio/releases/download/vX.Y.Z/SHA256SUMS.txt) — SHA-256 digests for all 6 Windows packages, `Source.zip`, and `inputs.cdx.json`.
- [`inputs.cdx.json`](https://github.com/youuma1/cleanup-studio/releases/download/vX.Y.Z/inputs.cdx.json) — CycloneDX SBOM of all locked NuGet and npm dependencies.

### Verification summary

- Release build (`dotnet build -c Release`): 0 errors, 0 warnings
- UI &amp; offline demo (`svelte-check`, Vite): 0 errors, 0 warnings
- C# regression suite (`Test.ps1`) &amp; native WebView2 matrix (`Test.ps1 -Live`)
- Playwright demo suites (`keyboard_demo.py`, `tweaks_demo.py`) across 9 languages &amp; High Contrast
- Inno Setup 6.7.1 CI installers (`Setup-x64.exe`, `Setup-arm64.exe`) + GitHub Artifact Attestations

### Full changelog

See [`CHANGELOG.md`](https://github.com/youuma1/cleanup-studio/blob/main/CHANGELOG.md) and the full commit comparison:
`https://github.com/youuma1/cleanup-studio/compare/vPREV...vX.Y.Z`

</details>
