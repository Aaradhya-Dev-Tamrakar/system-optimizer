# Storage scan exclusions (#154)

**Intent.** The read-only pilot scanner must refuse links, stream syntax, sensitive names and profile state before it reads them, and must not print paths when something fails.

**Scope.** `dev-logs/storage-cleaner/preview.py` and its tests. No engine (#152), no classification (#153), no hard-link handling (#161), no cleanup action.

## Approaches

| Approach | Trade-off |
| --- | --- |
| Hold each folder open while listing it (chosen) | Windows refuses renaming it or its parents for that moment. A few lines of `ctypes`. |
| Check again after listing | Simpler, but a swap and swap-back gets through. |
| Rewrite in C# | Belongs to #152. |

## Rules

- **Starting folder.** Refused when it is a UNC or device path, uses stream syntax, is reached through a link (mapped and `subst` drives count), is `Users` or a whole profile, is under `AppData` (except `AppData\Local\Temp`), `ProgramData` or the Windows folder, or has, anywhere in its path below the drive or profile folder, a name the traversal would skip. 8.3 short names are expanded first. Ordinary folders and drive roots are allowed.
- **Traversal.** Each folder is opened without following links and held while listed. The opened object must be the path that was asked for. Delete sharing is denied. Read and write sharing stay allowed so other programs can still save files inside.
- **After listing.** Results are dropped if the folder became a link in place, which write sharing permits for an empty folder.
- **Drive roots.** Windows marks some hidden and system; those two bits are ignored for a drive root only.
- **Failures.** Output holds counts and a generic message or exception type. No paths, including in argument errors.
