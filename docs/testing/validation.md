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

Record the evidence in the release PR. The [release workflow](../../.github/workflows/release.yml) still publishes on a matching tag, so review the evidence before pushing the tag until an automated approval gate is implemented.
