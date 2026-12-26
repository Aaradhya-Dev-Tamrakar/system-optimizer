# Windows storage pilot

[Tracking issue #151](https://github.com/Aaradhya-Dev-Tamrakar/system-optimizer/issues/151) covers this historical experiment. WinGovernor has no cleanup action from this pilot. No files were deleted. The public record omits paths, profile identifiers, raw logs, inventory fingerprints and per-profile measurements.

## What the scans showed

A project-only pass identified about 0.8 GiB, mostly installed dependencies. A subsequent volume pass inspected about 400,000 files and classified roughly 24 GiB by logical length. Exclusions and filesystem allocation prevent a direct comparison with volume usage. Hard links can be counted more than once.

| Area | Evidence | Decision |
| --- | --- | --- |
| Python environments | Roughly 6 GiB overall. Five had no observed writes for at least 90 days. All had an interpreter and configuration. | Check actual usage. Missing project markers do not prove abandonment. |
| Build output | About 270 MiB of older project output. All 66 groups with matching relative names and sizes involved installed dependencies. | Preserve dependency trees. No content hashes were computed. |
| Caches | Roughly 0.7 GiB aged at least 90 days and 1.9 GiB aged 30–89 days, based on the newest included file modification. | Review ownership first. Reads do not refresh modification time. |
| Other artifacts | Archives, media, models, installers, logs and temporary data were inventoried separately. | No removals proposed. |

The ownership pass found source code in directories named cache. Preserve source, database journals and generated analysis results that may cost money to recreate. Some bytecode had no confirmed source counterpart. Separate test and lint caches from persistent application state.

## Redacted dry-run manifest

| Scope | Approximate logical size | Decision |
| --- | ---: | --- |
| Backup HTTP and preview caches | 2.46 GiB | Candidate for a disposable restore experiment only |
| Shared dictionaries and indexes | 11 MiB | Keep together |
| Authentication, settings, cookies, local databases, offline state and anything unlisted | Outside review | Preserve |

The targeted scan left a small difference of under 2 KiB against the wider inventory. Leave unmatched data untouched. Cached responses can matter offline. No restoration test or physical space recovery has been demonstrated.

Before any future removal, test a synthetic copy offline, compare restored behavior and verify rollback. Require explicit approval tied to the reviewed file identities. Stop on changes, links, unreadable entries or unexpected layouts. This report cannot authorize removal.

## Local timing evidence

| Local execution | First run (s) | Second run (s) |
| --- | ---: | ---: |
| One thread | 5.54 | 6.48 |
| Six threads | 7.76 | 7.64 |
| One partitioned process | 6.76 | 4.87 |
| Six partitioned processes | 2.13 | 2.84 |

Six processes averaged 2.48 seconds, about 2.34 times faster than one partitioned process. File counts and stale-cache bytes matched. Directory totals varied by one on the live volume. Two trials on one host cannot predict cold-cache performance. No live Fleet worker ran because initialization would load credentials. No AI service cost or speed comparison can be inferred.

## Reproduce the traversal on Windows

Run `preview.bat synthetic-fixture --workers 6` from this directory with a disposable local directory you control. Repeat with one worker. Run `python -m pytest -q` here for the isolated tests.

[The portable prototype](preview.py) retains the traversal and aggregate counting portions of the pilot. It omits the private ownership rules, aging analysis and machine-specific launchers. It prints counts and selected logical byte totals only. It reads directory metadata, skips sensitive name patterns and filters links and protected attributes. No mutation mode exists.

### Exclusions

It refuses a starting folder that is a network or device path, uses stream syntax, is reached through a link (mapped and `subst` drives count), is `Users` or a whole profile, lies under `AppData` (except `AppData\Local\Temp`), `ProgramData` or the Windows folder, or has, anywhere in its path below the drive or profile folder, a name the traversal would skip. Each folder is held open while listed, so it cannot be swapped for a link through its parents. Failures print counts or an error type, never a path.

Name heuristics cannot guarantee detection of every secret, and they over-match: a folder such as `keyboard` is skipped because it contains `key`. Hard links are still counted once per name, and a name other than the one last written through can show an old size. Labels come from folder names alone, so source kept in a folder named `cache` is counted as cache. Use only synthetic fixtures without sensitive data.

## Remaining work

- [#152](https://github.com/Aaradhya-Dev-Tamrakar/system-optimizer/issues/152) Implement the six-process storage inventory engine
- [#153](https://github.com/Aaradhya-Dev-Tamrakar/system-optimizer/issues/153) Classify storage by application and distinguish source folders from caches
- [#154](https://github.com/Aaradhya-Dev-Tamrakar/system-optimizer/issues/154) Enforce storage scan exclusions for secrets and protected state
- [#155](https://github.com/Aaradhya-Dev-Tamrakar/system-optimizer/issues/155) Design reviewed cleanup manifests, quarantine and rollback
- [#156](https://github.com/Aaradhya-Dev-Tamrakar/system-optimizer/issues/156) Validate application backup cache exclusions on disposable fixtures
- [#157](https://github.com/Aaradhya-Dev-Tamrakar/system-optimizer/issues/157) Identify unused Python environments without relying on age alone
- [#158](https://github.com/Aaradhya-Dev-Tamrakar/system-optimizer/issues/158) Detect redundant build outputs and duplicate files
- [#159](https://github.com/Aaradhya-Dev-Tamrakar/system-optimizer/issues/159) Add a read-only storage view to WinGovernor
- [#160](https://github.com/Aaradhya-Dev-Tamrakar/system-optimizer/issues/160) Benchmark deterministic scanning against live Fleet orchestration
- [#161](https://github.com/Aaradhya-Dev-Tamrakar/system-optimizer/issues/161) Build storage safety regression tests and Windows fixtures
