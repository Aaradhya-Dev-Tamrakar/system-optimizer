# WinGovernor validation roadmap

The [storage pilot](dev-logs/storage-cleaner/README.md) records read-only measurements and tracks follow-up work separately from release validation.

[Issue #140](https://github.com/Aaradhya-Dev-Tamrakar/system-optimizer/issues/140) tracks the validation program. Feedback from Suryodaya B. Shahi during an in-person demonstration inspired this work.

| Milestone | Deliverable |
| --- | --- |
| Recovery and lifecycle | Rehearse VM snapshot restoration. Verify install, sign-in, upgrade, rollback, and uninstall before expanding the pilot. |
| Security and release integrity | Review elevated operations, signing, update integrity, and the evidence required to promote a Stable candidate. |
| Hardware compatibility | Start with the maintainer’s Windows 11 laptop and local VMs. Record verified OS, architecture, driver, and hardware combinations by feature. |
| Field testing | Run repeatable workload benchmarks and invite authorized volunteers after the pilot. Offer a local, reviewable report with optional sharing. |
| Cross-platform research | Benchmark native Linux and macOS tools and document whether each platform has a measurable gap before proposing new controls. |

See the [validation runbook](docs/testing/validation.md) for the pilot, evidence template, and Stable release criteria.
