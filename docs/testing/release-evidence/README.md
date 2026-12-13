# Stable Release Evidence Manifests

Each Stable release (`vX.Y.Z`) requires a matching manifest at `docs/testing/release-evidence/vX.Y.Z.json` before [`.github/workflows/release.yml`](../../../.github/workflows/release.yml) promotes the candidate binaries to a public Stable release.

## Promotion Workflow

1. **Build Stable candidate:** Trigger `Release` workflow via `workflow_dispatch` with `mode=candidate` (and `candidate_version` matching `<Version>` in [`WinGovernor.csproj`](../../../WinGovernor.csproj)). This builds `WinGovernor.exe`, `WinGovernor-x86.exe`, and their `.sha256` files into a hidden **Draft** release `vX.Y.Z`.
2. **Validate exact candidate binaries:** Download the draft assets, run the disposable VM and physical-device checks from [`validation.md`](../validation.md), and record verified rows in [`compatibility-matrix.json`](../compatibility-matrix.json).
3. **Commit evidence manifest:** Copy [`template.json`](template.json) to `docs/testing/release-evidence/vX.Y.Z.json` with the tested commit SHA, approved SHA-256 digests, and VM + physical evidence entries. Verify locally:
   ```powershell
   python scripts/validation/release_gate.py verify-manifest `
     --version X.Y.Z `
     --manifest docs/testing/release-evidence/vX.Y.Z.json `
     --csproj WinGovernor.csproj `
     --matrix docs/testing/compatibility-matrix.json `
     --base-ref vPREVIOUS `
     --head-ref HEAD
   ```
4. **Promote via tag:** Push tag `vX.Y.Z`. The release workflow re-runs `release_gate.py` against the draft candidate assets (`--artifact-dir`) and promotes that exact draft release only when every SHA-256 and evidence check passes.
