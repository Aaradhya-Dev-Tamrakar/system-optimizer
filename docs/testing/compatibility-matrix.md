# WinGovernor Compatibility & Recovery Matrix

Generated from [`docs/testing/compatibility-matrix.json`](compatibility-matrix.json) via `scripts/validation/recovery_kit.py matrix render`.

## Coverage summary

| Status | Count |
| --- | --- |
| Pass | 11 |
| Fail | 0 |
| Skipped (Unsupported) | 0 |
| Untested | 25 |

## Target environments

| ID | Environment | OS & Build | Arch | Hardware Class | Notes |
| --- | --- | --- | --- | --- | --- |
| `win11-x64-vm` | Disposable Windows 11 x64 VM | Windows 11 (current build) | `x64` | Virtual Machine | Primary pilot snapshot-recovery environment |
| `win11-x64-laptop-26300` | Maintainer Windows 11 Laptop | Windows 11 Home Single Language (26300) | `x64` | Laptop (Intel Core Ultra 7 155H) | First physical reference device after VM pass |
| `win10-22h2-x64-vm` | Windows 10 22H2 x64 VM | Windows 10 22H2 (19045) | `x64` | Virtual Machine | x64 Windows 10 compatibility baseline |
| `win10-x86-vm` | Windows 10 x86 College-Lab VM | Windows 10 1607 (14393) / 22H2 (19045) | `x86` | Virtual Machine | Tracks 32-bit college-lab coverage (#138) |

## Feature coverage

| Feature | Tracking | `win11-x64-vm` | `win11-x64-laptop-26300` | `win10-22h2-x64-vm` | `win10-x86-vm` |
| --- | --- | --- | --- | --- | --- |
| **Clean install and ACL protection** (`clean-install-acl`) | #141 | Pass (2.6.5) | Untested | Untested | Untested |
| **Autostart task and sign-in** (`autostart-sign-in`) | #139 / #141 | Pass (2.6.5) | Untested | Untested | Untested |
| **In-app update and rollback** (`update-rollback`) | #119 / #141 | Pass (2.6.5) | Untested | Untested | Untested |
| **Quiet and interactive uninstall** (`uninstall-revert`) | #115 | Untested | Untested | Untested | Untested |
| **Tweak apply and snapshot revert** (`tweak-apply-revert`) | #141 | Pass (2.6.5) | Pass (2.6.5) | Untested | Untested |
| **Turbo Boost and service crash recovery** (`turbo-boost-recovery`) | #141 | Pass (2.6.5) | Pass (2.6.5) | Untested | Untested |
| **Hardware-specific skip behavior** (`hardware-skip`) | #141 | Pass (2.6.5) | Pass (2.6.5) | Untested | Untested |
| **Diagnostics CLI and MCP** (`diagnostics-cli-mcp`) | #138 / #141 | Untested | Untested | Untested | Untested |
| **Telemetry consent and redaction** (`telemetry-consent-privacy`) | #140 / #141 | Pass (2.6.5) | Pass (2.6.5) | Untested | Untested |
