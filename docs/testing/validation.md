# WinGovernor validation runbook

## Pilot

Start on a disposable Windows VM. Confirm that a clean snapshot can be restored before running install, update, startup, service, or rollback tests. Record the state of services, startup entries, registry settings, and power settings relevant to the feature. Compare them after recovery and again after reboot. Use the maintainer’s Windows 11 laptop for the first physical run after the VM checks pass.

| Scenario | Pass condition |
| --- | --- |
| Clean install and sign-in | Installed app launches through the expected entry point and starts at sign-in only when configured. |
| Upgrade and rollback | Settings and startup preferences survive upgrade. A rejected or interrupted update leaves a usable installation or a verified recovery path. |
| Uninstall and interrupted changes | Supported restoration returns affected settings to their recorded values. Any remaining recovery steps are visible and retryable. |
| Hardware-specific change | The supported operation succeeds. An unavailable service, setting, or adapter causes the change to be skipped. |
| Permission and privacy | Standard users cannot write protected state. Usage telemetry respects consent and reports omit sensitive identifiers. |

## Benchmark protocol

Compare the OS baseline, WinGovernor running with automatic optimizations disabled, and one optimization enabled. Use the same workload, OS build, drivers, and power source across each comparison. Alternate run order, perform one warm-up and five measured runs per condition, and report the median and range. Track workload completion or responsiveness alongside resource counters. Mark results inconclusive when the variation obscures the effect.

## Evidence template

- Feature, scenario, and issue link
- Commit SHA, release channel, executable version, and SHA-256
- OS edition, build, architecture, hardware class, and relevant driver versions
- VM or physical device, workload, power source, and test settings
- Expected result, observed result, and pass, fail, or untested status
- Recovery steps and result, with sanitized logs or screenshots if relevant

## Stable release criteria

For changes to optimization, startup, installation, or updates, require relevant VM and physical-device results for the Stable candidate. Match the published executable to the tested SHA-256. Hold promotion on an attributable crash, data loss, failed recovery, or unexpected persistent state change. Review any measurable regression before approval.

Promotion is enforced automatically by [`scripts/validation/release_gate.py`](../../scripts/validation/release_gate.py) and [`.github/workflows/release.yml`](../../.github/workflows/release.yml):

1. Build a hidden Draft candidate via `workflow_dispatch` (`mode=candidate`) so exact binaries are produced before testing.
2. Record passing VM and physical-device evidence, approved SHA-256 digests, and matrix results in `docs/testing/release-evidence/vX.Y.Z.json` (see [release evidence guide](release-evidence/README.md) and [trust boundaries](../security/trust-boundaries.md)).
3. Pushing tag `vX.Y.Z` verifies `release_gate.py` against both the evidence manifest and the downloaded Draft candidate binaries (`--artifact-dir`) before promoting the exact tested draft release. Missing or mismatched evidence or checksums fails the promotion gate.

## Local recovery and compatibility test kit

The validation kit lives under [`scripts/validation/`](../../scripts/validation/) and separates read-only state collection on clean Windows VMs (built-in PowerShell 5.1) from verification and reporting (Python 3 stdlib).

| Tool | Purpose |
| --- | --- |
| `scripts/validation/Invoke-WinGovernorSnapshot.ps1` | Captures sanitized JSON of OS/drivers, install ACLs, shortcuts, scheduled tasks, registry tweaks, recovery records, paused services, active power scheme, and crash/hang log counts. |
| `scripts/validation/Run-RecoveryRehearsal.ps1` | Guided harness for `-Mode SnapshotRehearsal`, `-Mode InterruptedOps`, and `-Mode Endurance`. Refuses mutating modes without `-AllowSystemMutation` and blocks physical hosts unless `-ForcePhysicalHost` is passed. |
| `scripts/validation/recovery_kit.py` | Verifies snapshot restoration (`rehearse-snapshot`), recovery and post-reboot diffs (`diff`), progressive endurance checkpoints (`endurance-check`), coverage ledger (`matrix`), and sanitized PR reports (`render-evidence`). |

`endurance-check` requires WinGovernor to be running at every checkpoint, and `--max-memory-growth-mb` requires memory samples (`-DiagnosticsExe`). A directory argument reads only `checkpoint-*.json`. Status changes of BITS, DoSvc and edgeupdate, and Automatic/Manual start type changes of BITS and DoSvc, are not counted as drift because Windows makes them by itself.

### Hypervisor options

- **Windows 11 Pro / Enterprise:** Use Hyper-V (`Restore-VMSnapshot`).
- **Windows 11 Home (no native Hyper-V):** Use VirtualBox (`VBoxManage snapshot restore`), VMware Workstation Pro (`vmrun revertToSnapshot`), or QEMU/KVM. Always write `SnapshotRehearsal` output to a host-shared folder outside the VM snapshot so baseline and mutated artifacts survive the rollback.

### Coverage ledger

Track verified and `untested` combinations in [`docs/testing/compatibility-matrix.json`](compatibility-matrix.json) and regenerate [`docs/testing/compatibility-matrix.md`](compatibility-matrix.md) with:

```powershell
python scripts/validation/recovery_kit.py matrix --file docs/testing/compatibility-matrix.json render --output docs/testing/compatibility-matrix.md
```

