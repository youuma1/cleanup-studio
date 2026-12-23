## Summary

- What changed and why?
- Link related issues or discussions (if any).

## Risk & Safety

- [ ] No unintended changes to destructive cleanup paths, protected roots, reparse points, or cloud-only placeholders.
- [ ] No telemetry, background network calls, or admin elevation added to the UI.
- [ ] No personal paths, usernames, secrets, or local build artifacts included in commits or screenshots.

## Verification

- [ ] `npm.cmd --prefix ui run build` (0 warnings / 0 errors)
- [ ] `dotnet build Cleanup.slnx -c Release` and `.\Test.ps1`
- [ ] If UI or locales changed: all 9 locales synced and `docs/demo/index.html` rebuilt (`python tests/keyboard_demo.py`, `python tests/tweaks_demo.py`)
- [ ] If dependencies or lock files changed: verified with `RestoreLockedMode=true` and `node .github/sbom.mjs`

## Screenshots (if UI changed)

Attach sanitized screenshots (with Privacy Mode enabled or synthetic demo data).
