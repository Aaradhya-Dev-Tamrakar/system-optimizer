# WinGovernor Agent & Contributor Guidelines

## 1. Repository Workflow, Build & Sync

- **Never run raw `git add`, `git commit`, or `git push`.** Always synchronize through `.\sync.bat` (or `.\sync.ps1`), which enforces verification gates, secret scanning, and conventional commit formatting:
  - `.\sync.bat -PullOnly` — safely rebase/pull remote changes.
  - `.\sync.bat -WhatIf` — dry-run preview without modifying Git state.
  - `.\sync.bat -m "type(scope): summary (#<ID>)"` — verify, stage, commit, and push.
- **Issue anchoring & branch isolation:** Every commit must reference a tracked GitHub issue (`#<ID>`). Create isolated branches off `main` named `<type>/<short-slug>-#<ID>` (`feat/`, `fix/`, `docs/`, `chore/`, `test/`, `refactor/`). Never use `agent/`, `bot/`, `tmp/`, or `codex/` branch prefixes.
- **Required local verification before committing:**
  - `python scripts/verify.py`
  - `ruff check scripts tests`
  - `python -m unittest tests/test_recovery_kit.py -v`
  - `dotnet test tests/WinGovernor.Tests -c Release`
  - `dotnet test tests/WinGovernor.Diagnostics.Tests -c Release`
- **Validation & evidence:** Follow [`docs/testing/validation.md`](docs/testing/validation.md) and [`docs/testing/compatibility-matrix.md`](docs/testing/compatibility-matrix.md) when gathering VM or physical-device evidence.

---

## 2. Release & GitHub Pages Synchronization (Mandatory)

Every Stable release (`vX.Y.Z` tag matching `<Version>` in [`WinGovernor.csproj`](WinGovernor.csproj), published by [`.github/workflows/release.yml`](.github/workflows/release.yml)) is **incomplete** until the live GitHub Pages site ([`https://aaradhyadt.github.io/WinGovernor/`](https://aaradhyadt.github.io/WinGovernor/), hosted in `AaradhyaDT/AaradhyaDT.github.io` at `WinGovernor/index.html`) reflects the release and all newly shipped features.

Before closing any `[Release]` issue, complete this checklist in order:

1. **Pre-tag validation gate:** Confirm Stable release criteria and required VM/physical-device evidence in [`docs/testing/validation.md`](docs/testing/validation.md) and [`docs/testing/compatibility-matrix.md`](docs/testing/compatibility-matrix.md).
2. **Release artifacts:** Confirm [`.github/workflows/release.yml`](.github/workflows/release.yml) published all expected binaries (`WinGovernor.exe`, and `WinGovernor-x86.exe` once shipped) alongside matching `.sha256` checksum assets on GitHub Releases.
3. **Repository docs:** Update [`README.md`](README.md) with the new version, download links, requirements, and feature documentation.
4. **GitHub Pages update (`AaradhyaDT/AaradhyaDT.github.io` → `WinGovernor/index.html`):**
   - Update version references, release highlights / what's-new summary, and feature cards to reflect every user-facing feature added since the previous Stable release.
   - Keep download links (`WinGovernor.exe`, `WinGovernor-x86.exe`, `.sha256` checksums, and release notes), architecture notes, SmartScreen/SHA-256 verification steps, and install/uninstall instructions accurate to the shipped release.
   - Sync `AaradhyaDT/AaradhyaDT.github.io` via its `.\sync.ps1` workflow and verify the live page at `https://aaradhyadt.github.io/WinGovernor/` renders the updated release before closing the release issue.

---

## 3. Public Repository & Safety Invariants

- **Zero personal leakage or synthetic SHAs:** Never commit local machine paths, personal identifiers, credentials, or placeholder/synthetic commit SHAs (`scripts/verify.py` enforces zero synthetic SHAs).
- **No AI attribution:** Never add `Co-Authored-By` trailers or AI attribution lines to commits, PR descriptions, or issue comments.
- **Protected install & recovery invariants:** Preserve administrator-protected Program Files ACL checks (`Services/ManagedInstall.cs`, `install.ps1`) and retryable recovery records (`Services/TweakSnapshot.cs`, `Services/PausedServices.cs`) across installer, updater, and uninstaller changes.
