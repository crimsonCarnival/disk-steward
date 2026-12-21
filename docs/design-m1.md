# M1 design: storage analysis and reviewed cleanup

Source of truth: the SRS (STO-01..03, CTL-01..02, REC-01, UX-01, QR-01..07).

## Stack

C# / WPF / .NET 10 LTS, MVVM written by hand (no MVVM package). xUnit for tests.
The app has no third-party runtime dependencies.

```
src/WinOptimizer.Core   file system, analysis, cleanup, history (no UI)
src/WinOptimizer.App    WPF views, view models, localization
tests/WinOptimizer.Tests
```

## Approaches considered

| Decision | Options | Chosen and why |
| --- | --- | --- |
| Recycling | VB `FileSystem.DeleteFile`; `SHFileOperation`; `IFileOperation` + progress sink | `IFileOperation`. The first two can delete permanently when the bin is unavailable. The sink sees whether a delete will recycle and vetoes it otherwise, and returns the `$R` path used by undo. |
| Size totals | Logical size; allocated size per file | Logical. Allocation needs one handle per file on the whole drive. The UI states the metric and the difference from volume usage. |
| History | SQLite; one JSON file per run | JSON, atomic replace with write-through. No dependency, readable, enough for one user. |
| Elevation | `requireAdministrator` manifest; self-relaunch with `runas` | Relaunch, so a declined prompt can be handled. Declined means limited mode. |

## Safety rules

- Only two mutations exist: recycle a file, permanently delete a file. Never directories.
- A change stores the file identity, length and last write time seen at preview. All three are re-checked at execution.
- The resolved final path must equal the requested path, so junctions, symlinks, `subst` and 8.3 aliases are refused.
- Windows, Program Files, ProgramData, AppData and drive-root system files are protected. Explicit cleanup roots (temp, crash dumps) are the exception.
- A duplicate can be removed only while a verified keeper is held open and is not itself selected.
- Permanent deletion needs its own approval set; it deletes through the verified handle.
- Intent for every item is on disk before the first change. Interrupted runs are reconciled by observation and never replayed.
- Undo accepts only a `$R` file inside the current user's Recycle Bin, on the same volume, restored to an unprotected, unoccupied path.

## Assumed defaults (change if wrong)

| Value | Default |
| --- | --- |
| Temp file is stale after | 7 days since last write |
| Large file | 100 MB or more |
| Smallest duplicate considered | 1 MB |

## Out of M1

Cross-drive moves, Storage Sense, startup, settings, apps, monitor, gaming.
Their navigation entries are hidden until delivered.
