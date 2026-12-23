<h1>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/brand/disk-steward-dark.png">
    <img src="docs/brand/disk-steward-light.png" alt="Disk Steward" width="440">
  </picture>
</h1>

Disk Steward is a local, offline Windows 11 utility for one person's own PC. English and Spanish. Source: [github.com/crimsonCarnival/disk-steward](https://github.com/crimsonCarnival/disk-steward).

- [Desktop guide](docs/desktop.md) covers each page, recovery, search syntax and launch switches.
- [CLI reference](docs/cli.md) lists all commands, flags, defaults, JSON output and exit codes.
- Brand assets are available as PNGs. [Light wordmark](docs/brand/disk-steward-light.png) · [Dark wordmark](docs/brand/disk-steward-dark.png) · [Cap badge](docs/brand/cap-badge.png) · [Cat face](docs/brand/disk-steward-cat.png) · [Original full-body mascot](docs/brand/steward-cat.png)

## CLI quick start

Install both apps and add `disksteward` to your Windows user PATH. Run the installer from PowerShell with the .NET 10 SDK.

```powershell
.\Install-Cli.ps1
disksteward
disksteward --help
disksteward folders "~\Downloads" --depth 2 --limit 20
disksteward large "~\Downloads" --min-mb 250
```

Add `-PresentMon` to also set up the frame rate recorder: `.\Install-Cli.ps1 -PresentMon`. This runs `Install-PresentMon.ps1`, which release downloads also include. It asks for administrator permission, installs Intel PresentMon if it is missing, and puts a copy signed by Intel in `C:\Program Files\Disk Steward\PresentMon`, where only administrators can change it. Run `Install-PresentMon.ps1` again after PresentMon is updated.

With no arguments, `disksteward` asks whether to open the desktop app. Use `-h` or `--help` to see commands and examples. Paths starting with `~\` work from both PowerShell and Command Prompt.

The command was called `stewardex` before; `Install-Cli.ps1` removes the old PATH entry. The local data folder keeps its `stewardex` name so settings and history continue to work.

Results print as coloured tables with bars on a terminal and as plain text when redirected. Add `--json` (indented) or `--compact` (one line) for JSON, and set `NO_COLOR` to turn colours off.

The CLI provides storage analysis, system reports and shared desktop history. File moves, recycling and undo preview by default. Use `--apply` from a non-administrator terminal with the main desktop window closed to commit a change. Use the desktop app for bulk cleanup, permanent deletion and Windows settings changes.

**Status:** M1 to M5 are built, plus the SRS v1.4 amendments (see `docs/evidence-v1.4.md`). M6, the full acceptance run, is incomplete: see `docs/evidence-m6.md` for what still needs a person, administrator rights or a test machine.

## Build, test, run

Requires the .NET 10 SDK.

```powershell
git clone https://github.com/crimsonCarnival/disk-steward.git
cd disk-steward
```

```powershell
dotnet build
```

```powershell
dotnet test
```

```powershell
dotnet run --project src/DiskSteward.App
```

The app runs with your own permissions. The few features that need administrator rights (Windows Temp, machine-wide startup entries, the fast NTFS scan, restore points, Windows component cleanup, the boot log) offer **Restart as administrator**, which asks UAC once. `--no-elevate` from older shortcuts is still accepted and changes nothing.

## Publish to `dist`

Publish both Release builds under `dist/disk-steward` from the repository root.

```powershell
dotnet publish src/DiskSteward.Cli -c Release -o dist/disk-steward/cli
dotnet publish src/DiskSteward.App -c Release -o dist/disk-steward/desktop
.\dist\disk-steward\cli\disksteward-cli.exe --help
```

Run `disk-steward/cli/disksteward-cli.exe` or `disk-steward/desktop/DiskSteward.exe` from `dist`. Keep the two folders side by side so the CLI prompt can find the desktop app. The CLI needs the .NET 10 runtime, and the desktop app needs the .NET 10 Desktop Runtime. To refresh the copy on your PATH, run `Install-Cli.ps1` again.

For a single-file desktop build, use the following publish command.

```powershell
dotnet publish src/DiskSteward.App -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o dist/disk-steward/desktop
```

## Releases and versions

Download a build from [Releases](https://github.com/crimsonCarnival/disk-steward/releases). Versions follow `MAJOR.MINOR.PATCH` and come from git tags. `.\Release.ps1 1.2.0` tests, tags `v1.2.0`, publishes both apps into `dist\disk-steward`, zips them and creates the GitHub release (needs the GitHub CLI signed in). Untagged builds show the next patch with a pre-release suffix, such as `1.0.1-alpha.0.3`.

## What it does

- Drive capacity, folder sizes, category breakdown, large files, exact duplicates.
- Recommendations (your temp, Windows temp, crash dumps, old installers) and a one-click preview.
- Recycle Bin cleanup, separately confirmed permanent deletion, local history with undo.
- Verified moves of files to another drive, with undo.
- Recycle Bin: permanently remove only what the app recycled, or empty the whole bin.
- Developer cleanup: npm, pnpm, NuGet, pip and uv caches; every `node_modules` on the PC in one search; npx, Yarn, Bun, Gradle, Cargo, VS Code, Playwright and Electron download folders; `node_modules`, `bin`, `obj`, Rust `target`, web build output and Python virtual environments; unused Rust toolchains; Docker containers, images, build cache and single volumes, never all volumes at once. Docker and WSL disks are reported.
- Drive map: after a scan, the dashboard shows what fills the drive in one colour per area.
- Changes: compare two scans of the same place to see what grew.
- About this item: what a selected file or folder is, what removing it risks, how to get it back.
- System: power plan and sleep, animations and transparency, advertising ID, optional Windows features, with history and undo.
- Live processor, memory and disk on the dashboard, optional alerts and desktop widget.
- Games: installed games found from the common launchers with their size and last played date, folders Steam left behind, temporary per-game profiles that are undone when the game closes, starting a game with its profile, and before/after frame figures from PresentMon files.
- Drivers: installed drivers, and updates from Windows Update with a restore point first. Firmware is left to Windows Update.
- Fast scan (optional, administrator, NTFS): reads the file table of the drive.
- Storage Sense preferences and Windows Game Mode can be changed in Disk Steward. Storage Sense runs on the Windows schedule and respects managed policy.
- Folder scan: pick or drop a folder, drill down through a treemap and list.
- Old files: files not modified for months.
- Apps: installed desktop and Store apps with their icons, uninstalled from inside the app; entries whose files are already gone can be cleared.
- AI files: instruction, skill, memory and chat-history files of Claude, Codex, Gemini and others.
- Tasks: running processes by their program description and publisher, with their window title or hosted services and I/O per second (command lines are not read, as they can hold secrets), one search over every tab (words, `field:text` such as `publisher:microsoft` or `service:update`, numbers such as `cpu>5`, `mem>500mb`, `-word` to exclude), startup apps (re-added entries are detected), tasks that start at sign-in, and startup times from the Windows boot log (administrator).
- Windows space: component store, Delivery Optimization cache, previous Windows installation, hibernation file and graphics shader caches, measured and cleaned only with Windows' own tools.
- Where to free space: one dashboard list of every source with its size and how it can be recovered.
- Recent alerts: the busiest processes in the minutes before each alert.
- App sizes as reported by the installer and as measured from the last scan.
- Crash log: `%LOCALAPPDATA%\stewardex\logs` (paths and errors only, size-capped).
- Own title bar: round close, minimize and maximize buttons (Snap Layouts on maximize), the open page's name, what was scanned and the free space; dialogs use the same bar.

## Recovery behaviour

| Situation | What happens |
| --- | --- |
| Recycled file | Undo moves it back, unless the path is occupied or the bin was emptied. |
| Recycled file, bin full | The review warns before applying; Windows may delete it permanently instead. |
| Permanently deleted file | Not recoverable. |
| Moved file | Undo moves it back if it is unchanged and the original path is free. |
| Move fails or is interrupted | The original stays. A crash can leave a `.winopt-partial` file at the destination. |
| Recycle Bin emptied from the app | Not recoverable. History says so. |
| Package cache cleared | Not undoable; the tool downloads packages again. |
| Folder deleted permanently (too big for the bin) | Not recoverable; rebuild or download it again. |
| Docker or Rust toolchain removal | Not undoable. |
| Windows component cleanup or Delivery Optimization cache | Not undoable. Recorded in History as maintenance. |
| Hibernation file reduced | Undo, or choose Full again. |
| Setting undone while running as administrator | Restored at once only if this session recorded it; otherwise the exact value is shown and must be approved, because History is a file other programs can edit. "Undo all" skips such settings. |
| Item swapped for another at the moment it is recycled | Detected after recycling; the other item is put back and nothing is reported as recycled. |
| Saved copy of a re-added startup entry discarded | Not undoable and not recorded in History; confirmed first. |
| Bin unavailable for a file | The file is left untouched and reported. |
| App closed or crashed mid-run | At next launch the disk is checked and nothing is repeated. |
| History cleared | Records are deleted; files are not touched; undo is no longer possible. |

History is stored in `%LOCALAPPDATA%\stewardex\history`.

## Limitations

- Recycling frees no space until you empty the Recycle Bin. Results say what was measured, what went to the bin and what is approximate.
- Links and junctions are not followed. OneDrive files stored on this PC are counted; online-only files are counted apart and not read. Real OneDrive files were not available to test on the development PC.
- Totals are logical sizes. Hard-linked files count once per path, so `C:\` can total more than the volume reports as used.
- Only fixed drives can recycle. Network and removable drives are refused.
- Moves are read back and hash-compared, but the read may come from the Windows cache.
- When elevated, developer tool commands are copied, not run.
- A virtual environment is offered when a dependency file sits beside it. That file may not list everything installed.
- `dist` and `build` are offered only when the project `.gitignore` lists them.
- Large-file, duplicate and skipped lists show at most 500 entries or groups. The size limits for large files and duplicates can be changed per session.
- Scan snapshots keep the newest 30 per location plus the first one.
- Reading the hibernation file type assumes Windows stores 1 for reduced and 2 for full; every change is read back.
- Startup times need the boot log, which Windows opens only to administrators.
- I/O per process counts all reads and writes, not only disk.
- A full `C:\` scan of 2.4 million files takes the app to around 430 MB of memory. It is cleared after 10 minutes away from its page, unless files in it are ticked.
- If UAC elevates into a *different* administrator account, temp folders, history and the Recycle Bin are that account's.
- Folder picker and UAC prompt follow the Windows language, not the app language.
- "Possibly unused" comes from undocumented Explorer records. No record means nothing.
- Monitoring and alerts run only while the app or widget is open.
- Game captures are imported from PresentMon CSV files; the app can open an administrator PowerShell window that runs PresentMon, which is installed separately.
- The fast NTFS scan has not yet been tried on a real volume.
- The published exe is not code-signed, so SmartScreen may warn. Keep it under `C:\Program Files`: it asks for administrator rights, so it should not sit where any program can replace it.
