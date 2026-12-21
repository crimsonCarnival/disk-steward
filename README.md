# Stewardex

Local, offline Windows 11 utility for one person's own PC. English and Spanish.

**Status:** M1 to M5 are built. M6, the full acceptance run, is incomplete: see `docs/evidence-m6.md` for what still needs a person, administrator rights or a test machine.

## Build, test, run

Requires the .NET 10 SDK.

```powershell
dotnet build
```

```powershell
dotnet test
```

```powershell
dotnet run --project src/WinOptimizer.App
```

The app asks for administrator access through UAC. If you decline, it runs with limited access.
To skip the prompt during development:

```powershell
dotnet run --project src/WinOptimizer.App -- --no-elevate
```

Build the single-file app (needs the .NET 10 Desktop Runtime to run):

```powershell
dotnet publish src/WinOptimizer.App -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o dist
```

## What it does

- Drive capacity, folder sizes, category breakdown, large files, exact duplicates.
- Recommendations (your temp, Windows temp, crash dumps, old installers) and a one-click preview.
- Recycle Bin cleanup, separately confirmed permanent deletion, local history with undo.
- Verified moves of files to another drive, with undo.
- Recycle Bin: permanently remove only what the app recycled, or empty the whole bin.
- Developer cleanup: npm, pnpm, NuGet, pip and uv caches; npx, Gradle, Cargo, VS Code, Playwright and Electron download folders; `node_modules`, `bin`, `obj`, Rust `target`, web build output and Python virtual environments; unused Rust toolchains; Docker containers, build cache and images (never volumes). Docker and WSL disks are reported.
- Drive map: after a scan, the dashboard shows what fills the drive in one colour per area.
- Changes: compare two scans of the same place to see what grew.
- About this item: what a selected file or folder is, what removing it risks, how to get it back.
- System: power plan and sleep, animations and transparency, advertising ID, optional Windows features, with history and undo.
- Live processor, memory and disk on the dashboard, optional alerts and desktop widget.
- Games: temporary per-game profiles that are undone when the game closes, and before/after frame figures from PresentMon files.
- Fast scan (optional, administrator, NTFS): reads the file table of the drive.
- Storage Sense: shows current values; you change them in Windows Settings.
- Folder scan: pick or drop a folder, drill down through a treemap and list.
- Unused: files not modified for months, and installed apps by size with their uninstallers.
- AI files: instruction, skill, memory and chat-history files of Claude, Codex, Gemini and others.
- Tasks: running processes, startup apps and scheduled tasks.

## Recovery behaviour

| Situation | What happens |
| --- | --- |
| Recycled file | Undo moves it back, unless the path is occupied or the bin was emptied. |
| Permanently deleted file | Not recoverable. |
| Moved file | Undo moves it back if it is unchanged and the original path is free. |
| Move fails or is interrupted | The original stays. A crash can leave a `.winopt-partial` file at the destination. |
| Recycle Bin emptied from the app | Not recoverable. History says so. |
| Package cache cleared | Not undoable; the tool downloads packages again. |
| Folder deleted permanently (too big for the bin) | Not recoverable; rebuild or download it again. |
| Docker or Rust toolchain removal | Not undoable. |
| Bin unavailable for a file | The file is left untouched and reported. |
| App closed or crashed mid-run | At next launch the disk is checked and nothing is repeated. |
| History cleared | Records are deleted; files are not touched; undo is no longer possible. |

History is stored in `%LOCALAPPDATA%\stewardex\history`.

## Limitations

- Recycling frees no space until you empty the Recycle Bin.
- Links, junctions and cloud placeholders (including online-only OneDrive files) are not scanned.
- Totals are logical sizes. Hard-linked files count once per path, so `C:\` can total more than the volume reports as used.
- Only fixed drives can recycle. Network and removable drives are refused.
- Moves are read back and hash-compared, but the read may come from the Windows cache.
- When elevated (the default), developer tool commands are copied, not run.
- A virtual environment is offered when a dependency file sits beside it. That file may not list everything installed.
- `dist` and `build` are offered only when the project `.gitignore` lists them.
- Large-file, duplicate and skipped lists show at most 500 entries or groups.
- A full `C:\` scan of 2.4 million files peaks around 600 MB of memory.
- If UAC elevates into a *different* administrator account, temp folders, history and the Recycle Bin are that account's.
- Folder picker and UAC prompt follow the Windows language, not the app language.
- "Possibly unused" comes from undocumented Explorer records. No record means nothing.
- Monitoring and alerts run only while the app or widget is open.
- Game captures are imported from PresentMon CSV files; the app does not start PresentMon.
- The fast NTFS scan has not yet been tried on a real volume.
- The published exe is not code-signed, so SmartScreen may warn. Keep it under `C:\Program Files`: it asks for administrator rights, so it should not sit where any program can replace it.
