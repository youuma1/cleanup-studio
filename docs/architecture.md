# Cleanup Studio architecture

Cleanup Studio is a Windows desktop application. A .NET host serves a Svelte UI from embedded resources and owns the operating system handles. The [browser demo](demo/) uses synthetic data and a separate RPC adapter.

```text
Svelte UI (WebView2)  <-->  Bridge / RPC  <-->  Native operation coordinator
                              |                         |
                       source + schema             IDs and plans
                                                        |
                                       +----------------+----------------+
                                       |                                 |
                                 Core / FileGuard                TweakHistoryStore
                                       |                                 |
                                QuarantineStore                  Exact Snapshot Undo
                                       |                                 |
                              payload + manifest                 HKCU + local journal
```

## From a click to a change

1. [Program](../src/App/Program.cs) handles standalone help and version requests before checking privileges. The UI requires a known non-elevated token. Dedicated worker entry points return before WebView2 initialization.
2. [Bridge](../src/App/Bridge.cs) serves only embedded GET resources from the exact application origin. It disables host objects, frames, downloads and browser permissions. [RPC](../src/App/Rpc.cs) validates the sender, message size, depth, method and parameters. Treat every renderer request as untrusted.
3. For planned actions the host resolves IDs against native state. A preview describes the selection. Execution consumes a short-lived plan and rechecks mutable state. A renderer confirmation flag alone cannot establish user intent against a compromised renderer.
4. Results, progress and cancellation travel through the host. The UI presents quarantine separately from space actually reclaimed.

Disk history reads do not own the active cancellation token. If the disk changes during a history read, the host discards the old result. On `RenderProcessExited`, the host cancels active work, drains in-flight requests up to a bounded 5-second timeout, and reloads `Rpc.Page` on the existing controller (falling back to controller teardown if navigation fails). On `BrowserProcessExited`, the host tears down the controller and environment before attempting recreation; if in-flight requests do not drain within the deadline, the host closes cleanly rather than hanging. The host never retries a mutation automatically. WinGet upgrades and HKCU tweak plans require native confirmation.

## Two recovery paths

**Files.** [FileGuard](../src/Core/FileGuard.cs) checks paths, parents and file handles. Checks depend on the operation and include reparse points, identity, stream state and hashes. [QuarantineStore](../src/Core/QuarantineStore.cs) records payloads and original paths. [Recovery journals](../src/Core/QuarantineJournal.cs) track interrupted transfers. Restore refuses an occupied destination. Emptying an existing Recycle Bin is separate from moving scanned items into it.

Interrupted directory restores require a matching digest of the combined source and destination trees before rollback. An unexpected file keeps the journal pending. The CLI integrity audit and report export read the committed manifest without replaying recovery. A vault refresh attempts recovery under the store mutex. A pending move or restore blocks new moves, restores and purges. An updater recovery marker protects its own staging directory and backup across later updates; after a subsequent successful update swap, superseded non-reparse recovery backup copies are cleared automatically without touching unrelated files.

**Registry.** [Tweak transactions](../src/Core/TweakTransactions.cs) bind a preview to the build, privacy setting and previous values. The host journals the intended operation before writing, verifies changes and attempts compensation in reverse order on failure. Undo compares current values with saved states. A conflicting value requires review. Windows AI policy inspection is read-only. Registry and filesystem operations have independent recovery paths.

## Build and review

- Vite emits HTML, CSS and JavaScript for App. Core embeds Brotli dictionaries. The framework-dependent Lite package relies on the installed .NET Desktop Runtime and WebView2.
- [CI](../.github/workflows/ci.yml) and [release](../.github/workflows/release.yml) enforce `RestoreLockedMode=true` across separate NuGet locks for regular builds and `win-x64`/`win-arm64` single-file publishes, then check the packaged Lite x64 binary, manifest, native loader and size budget. The release includes a separate CycloneDX inventory of committed NuGet and npm inputs, including optional build dependencies. It excludes the OS and SDK runtime packs.
- Review [trust boundaries and signing policy](../SECURITY.md) before changing an RPC method, worker, file mutation or journal format. Build provenance identifies the workflow and source commit. Signing requires a separate approval.
