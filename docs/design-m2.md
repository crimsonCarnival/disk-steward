# M2 design: storage management

Covers STO-04, STO-05, STO-06, STO-07 and AC-03, AC-08. Builds on the M1 executor, journal and path guard.

## Moves (STO-04)

A move is a new `ChangeKind` in the same executor, so it gets the same intent journal, revalidation and reporting.

1. Pin the source (nobody can write or delete it) and check it still matches the preview.
2. Refuse protected paths, linked destinations, existing destinations and destinations on the same volume.
3. Copy to `<name>.winopt-partial`, flush, read it back and compare SHA-256.
4. Rename to the final name without overwriting.
5. Only then delete the source through the pinned handle.

Any failure before step 5 leaves the source untouched and removes the partial copy. A failure at step 5 keeps both and says where. Nothing is ever overwritten: an existing destination is skipped, or renamed `name (2)` if the user picks "keep both".

Limit: the read-back may be served by the Windows cache, so it proves the data reached the file system, not the platters or flash.

## Recycle Bin (STO-06)

Two separate, explicit actions. "Empty what this app recycled" deletes only `$R` items recorded in history, after checking they are in this user's bin and are still the same file. "Empty the whole Recycle Bin" calls `SHEmptyRecycleBin` and says it includes items the user deleted outside the app.

## Developer cleanup (STO-07)

- Caches are cleared by the tool itself (`npm cache clean --force`, `pnpm store prune`, `dotnet nuget locals all --clear`, `pip cache purge`), never by deleting files.
- Tools run only when the app is not elevated. Elevated, the app shows the command to copy. Starting a de-elevated process from an elevated one is possible but easy to get wrong and could not be verified here.
- Project folders (`node_modules` next to `package.json`, `bin` and `obj` next to a .NET project file) go to the Recycle Bin as a rename, so links inside are never followed and undo works.
- Docker and WSL disks are reported with manual steps only.

## Storage Sense (STO-05)

Microsoft documents a machine-wide policy, not a way to change one user's settings. The app therefore shows current values (user values are read from an undocumented registry location and labeled so), shows the effective value when a policy overrides them, lets the user pick a proposed value, opens `ms-settings:storagesense` and re-reads the result. It writes nothing.
