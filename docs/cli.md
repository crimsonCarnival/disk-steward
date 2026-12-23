# Disk Steward CLI reference

Use the console on Windows 11 with .NET 10. The [desktop guide](desktop.md) covers the interactive controls, including operations that require a dialog or administrator approval. Both programs use DiskSteward.Core and the same Windows account's history. The console uses English command names and JSON property names. Results print as tables, with coloured bars for shares and usage and a live progress line on long scans, on comparing duplicates and on moving a file (size, total and percentage); output sent to a pipe or file is plain text.

## Install the terminal command

Run these commands from the repository root with the .NET 10 SDK. The tool is installed for your Windows account.

```powershell
.\Install-Cli.ps1
disksteward
disksteward drives
```

Running `disksteward` by itself asks whether to open the desktop app. Enter `y` to launch it or press Enter to exit. The prompt requires an interactive terminal. Use `disksteward -h` or `disksteward --help` for commands and examples. The installer publishes both programs under `%LOCALAPPDATA%\DiskSteward\cli` and adds that directory to your user PATH. To uninstall, remove that directory from your user PATH and delete the `cli` subfolder. The command used to be `stewardex` under `%LOCALAPPDATA%\Stewardex\cli`; the installer drops that PATH entry, and you can delete the old folder.

## Run without installing

From the repository root with the .NET 10 SDK, try a read-only report first.

```powershell
dotnet run --project src/DiskSteward.Cli -- scan . --limit 5
dotnet publish src/DiskSteward.Cli -c Release -o dist/disk-steward/cli
dotnet publish src/DiskSteward.App -c Release -o dist/disk-steward/desktop
$cli = ".\dist\disk-steward\cli\disksteward-cli.exe"
& $cli --help
& $cli help duplicates
& $cli large "$HOME\Downloads" --min-mb 250 --limit 10
$report = & $cli scan "$HOME\Documents" --compact | ConvertFrom-Json
$report.Items | Format-Table Path, Bytes, Share
```

Keep the `cli` and `desktop` directories side by side under `dist/disk-steward` so the CLI can open the desktop app from its prompt. The CLI needs the .NET 10 runtime, and the graphical app needs the .NET 10 Desktop Runtime. With `dotnet run`, the standalone `--` passes subsequent arguments to the CLI.

## Commands

Use `disksteward COMMAND [arguments] [--json | --compact]`. Brackets mean optional. Names and flags are case-sensitive. Quote paths with spaces. Use an absolute path or prefix a relative filename beginning with a dash with `.\`. Pass flags after the command, once each, with a space before each number. Extra arguments and unknown flags are errors.

### Paths in PowerShell and Command Prompt

`~\` starts at your Windows user profile in either shell. Disk Steward also resolves literal `$HOME\` and `%USERPROFILE%\` prefixes if the shell passes them through.

```text
disksteward large "~\Downloads" --min-mb 250
```

PowerShell expands `"$HOME\Downloads"`. Command Prompt expands `"%USERPROFILE%\Downloads"`. The `large` command reads file metadata using your current permissions. It does not require administrator rights. A missing directory error shows the resolved path. An access-denied error means Windows refused access. If access is denied inside the scan, check `Partial` and `Skipped` in the report.

| Command and supported options | Result |
| --- | --- |
| `drives` | Ready fixed drives, total and available bytes. |
| `scan DIR [--limit N]` | Totals, categories, largest immediate entries and skipped paths. |
| `folders DIR [--depth N] [--limit N]` | Show folder totals as an indented tree with share bars, largest siblings first. |
| `large DIR [--min-mb N] [--limit N]` | Largest files, minimum 100 MiB by default. |
| `duplicates DIR [--min-mb N] [--limit N]` | Exact duplicate groups, minimum 1 MiB by default. |
| `old DIR [--months N] [--limit N]` | Files last modified over N months ago (default 6). |
| `recommendations [--limit N]` | Preview stale temporary files, dumps and old installers, with the largest files of each. |
| `projects DIR` | Generated project folders, sizes and rebuild commands. |
| `node-modules [DIR]` | node_modules of projects with a lockfile, on all fixed drives or under DIR, largest first. |
| `caches` | Known cache locations for this user. |
| `docker [--start]` | Images, containers, volumes and build cache of a local Docker engine, with sizes. Removes nothing. |
| `remove-image IMAGE [--apply]` | Preview deleting one Docker image by name or ID. Images a container uses are kept. It cannot be undone. |
| `remove-volume NAME [--apply]` | Preview deleting one Docker volume and all data in it, by its full name. Volumes a container uses are kept. It cannot be undone. |
| `container ACTION NAME [--apply]` | Preview `start`, `stop` or `remove` of one Docker container by name or ID. Only stopped containers are removed, without their volumes. Removing cannot be undone. |
| `ai [DIR]` | AI file metadata in the profile and optional project tree. |
| `snapshots` | List saved desktop scans. |
| `compare BEFORE AFTER` | Compare two snapshot IDs for the same root. |
| `apps` | Installed desktop and Store apps. |
| `processes` | One process sample without command lines. |
| `startup` | Startup entries and states. |
| `scheduled` | Scheduled tasks. |
| `monitor` | One resource sample after a one-second warmup. |
| `system` | System setting values and available choices. |
| `storage-sense` | Storage Sense user and policy values. |
| `windows-space` | Measure Windows space sources. |
| `games` | Saved profiles and captures. |
| `remove-capture ID [--apply]` | Preview removing one imported capture, by its ID in `games`. Its CSV file is kept. |
| `frames CSV EXE` | PresentMon statistics for one executable name. |
| `bin` | Recycle Bin item count and size. |
| `history [RUN] [--limit N]` | Shared desktop runs, newest first, or every action of one run. |
| `recycle PATH [--apply]` | Preview recycling one file, generated project folder or known cache. Windows may purge items when space is low. |
| `move FILE DIR [--keep-both] [--apply]` | Preview a verified move to another drive. |
| `undo RUN [ACTION] [--apply]` | Preview restoring one file or folder action. ACTION is needed only when the run has several to undo. |
| `help [COMMAND]` | Print all usage lines and examples or show help for COMMAND. |

## Flags and arguments

| Flag | Meaning |
| --- | --- |
| `-h`, `--help` | Use alone, before a command name or anywhere after it. The command does not run. Help is plain text. |
| `--compact` | Any data command. Emit one JSON line instead of a table. |
| `--limit N` | Return up to N items or groups and up to N skipped paths, independently. Default 50. The whole tree is still scanned. `folders` keeps the largest folders at any level. `recommendations` shows 10 files per kind by default, and its totals always cover all files. For `history` and `recommendations`, JSON is complete unless you pass a limit. |
| `--depth N` | For `folders`, show N levels below the root. Default 2, maximum 32. |
| `--json` | Any data command. Emit indented JSON instead of a table. Use `--json` or `--compact`, not both. |
| `--min-mb N` | Inclusive file size in MiB (1,048,576 bytes). Default 100 for large and 1 for duplicates. |
| `--months N` | Calendar months before the current UTC time. Default 6, maximum 12000. |
| `--keep-both` | When a move destination exists, choose an available numbered name. Without it a conflict stops the command. |
| `--start` | For `docker`, open Docker Desktop if it is off and wait up to 3 minutes for it. Not when running as administrator. |
| `--apply` | Execute one move, recycle, undo, image or volume deletion, capture removal, or container action. Omitting this switch previews the operation. |

N is a positive integer up to 2,147,483,647 unless a smaller maximum is listed. DIR is an existing directory, FILE is a single local file and CSV is a PresentMon file. EXE is the game image name such as `game.exe`. BEFORE and AFTER are snapshot IDs from `snapshots`, in comparison order. RUN is a run ID from `history`, and ACTION is an action ID from `history RUN`. Tables show the first 8 characters of an ID, JSON the whole ID. Commands accept either, or any unambiguous start of at least 4 characters. For `undo`, RUN can also be `last`, the newest run. When that run has nothing to undo, the command stops and does not look further back.

## Reading reports

- Scan reports include logical bytes, file count, local cloud bytes, categories, skipped count, skipped paths and Items. Share is a fraction of total bytes. Check Partial for unreadable locations. Online-only files and links can be skipped without setting Partial. Duplicate copies can have multiple hard-link paths. ReclaimableBytes assumes one independent copy survives.
- Old files exclude paths under node_modules, .git and .venv. Recommendations use seven days since modification for temporary files and dumps, thirty for .exe and .msi downloads. Preselected describes desktop defaults. Neither command removes anything.
- Tables of apps, Docker items, processes, scheduled tasks, system settings and Windows space show the main columns. JSON has every property.
- CLI scans do not save snapshots. Compare reads the desktop's stored folder totals. Check both Partial values before interpreting changes.
- Caches lists known folder paths. Apps reads registry entries, and Store packages. Sizes are what each installer reported, or the measured app folder when it reported none (`Measured` in JSON). Processes returns raw counters from one instant. Use the desktop for cache measurement, per-process rates, live alerts and settings changes. Missing measurements can appear as null. Permissions affect visibility.
- AI lists metadata without the preview text. Reports may contain private paths, startup commands, uninstall strings and history. Review output before sharing.

## Examples by task

### Find what is taking up disk space

```powershell
disksteward drives
disksteward folders "~\Downloads" --depth 2 --limit 20
disksteward scan "$HOME\Downloads" --limit 10
disksteward large "$HOME\Downloads" --min-mb 500 --limit 20
disksteward duplicates "$HOME\Pictures" --min-mb 5
disksteward recommendations
```

Folder sizes include all descendants even when `--depth` hides them. The root is always shown and counts separately from the `--limit` cap on displayed folders. Use `--depth 1` to compare the largest immediate folders. One MB equals 1,000,000 bytes.

### Compare two scans of the same location

Scan the location twice in the desktop app. This example uses the newest two snapshots for the Documents folder.

```powershell
$scans = @(disksteward snapshots --compact | ConvertFrom-Json |
    Where-Object { $_.Root -eq "$HOME\Documents" } |
    Sort-Object TakenUtc -Descending)
if ($scans.Count -ge 2) {
    disksteward compare $scans[1].Id $scans[0].Id
}
```

### Check startup entries and resource usage

```powershell
disksteward startup
disksteward scheduled
disksteward monitor --compact | ConvertFrom-Json | Format-List
```

### Inspect development files and game captures

```powershell
disksteward projects "$HOME\source"
disksteward ai "$HOME\source"
disksteward frames ".\captures\before.csv" game.exe
```

## Preview, apply and undo

```powershell
disksteward recycle "$HOME\Downloads\example.tmp"
disksteward move "$HOME\Videos\example.mp4" "D:\Archive" --keep-both
# After checking the preview, execute the move and inspect its recorded status.
$run = disksteward move "$HOME\Videos\example.mp4" "D:\Archive" --keep-both --apply --compact | ConvertFrom-Json
$run.Actions | Format-Table Id, Status, Detail, Destination
disksteward undo $run.Id $run.Actions[0].Id
# Add --apply to the undo command to restore the file.
# Or find the run in history and use the short IDs from the table.
disksteward history --limit 10
disksteward undo last
```

Close the main desktop window and use a non-administrator terminal to apply changes. Each invocation plans again against current files. Preview does not reserve a name or guarantee success. Moves require another drive and verify the copy before removing the source. Recycling requires a fixed drive. The CLI refuses known insufficient bin room, but capacity can be unknown and Windows can purge files. Keep backups. There is no permanent-delete flag.

Undo accepts an eligible move or recycled file or folder in a completed run. An occupied original path, changed destination or missing bin item can prevent recovery. Use desktop History for setting actions or interrupted runs.

## Exit codes

| Code | Meaning |
| --- | --- |
| 0 | Desktop prompt answered, help displayed, preview or report completed, or change succeeded. Check partial results. |
| 1 | Operation failed or was skipped. Inspect stderr or the returned action Status and Detail. |
| 2 | Invalid usage or no interactive input for the desktop prompt. See stderr and help. |
| 130 | Cancellation requested with Ctrl+C. Some operations finish before stopping. Check history before retrying. |
