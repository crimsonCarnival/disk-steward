# Stewardex CLI reference

Use the console on Windows 11 with .NET 10. The [desktop guide](desktop.md) covers the interactive controls, including operations that require a dialog or administrator approval. Both programs use WinOptimizer.Core and the same Windows account's history. The console uses English command names and JSON property names.

## Install the terminal command

Run these commands from the repository root with the .NET 10 SDK. The tool is installed for your Windows account.

```powershell
.\Install-Cli.ps1
stewardex
stewardex drives
```

Running `stewardex` by itself asks whether to open the desktop app. Enter `y` to launch it or press Enter to exit. The prompt requires an interactive terminal. Use `stewardex -h` or `stewardex --help` for commands and examples. The installer publishes both programs under `%LOCALAPPDATA%\Stewardex\cli` and adds that directory to your user PATH. To uninstall, remove that directory from your user PATH and delete the `cli` subfolder.

## Run without installing

From the repository root with the .NET 10 SDK, try a read-only report first.

```powershell
dotnet run --project src/WinOptimizer.Cli -- scan . --limit 5
dotnet publish src/WinOptimizer.Cli -c Release -o dist/cli
dotnet publish src/WinOptimizer.App -c Release -o dist/desktop
$cli = ".\dist\cli\stewardex-cli.exe"
& $cli --help
& $cli help duplicates
& $cli large "$HOME\Downloads" --min-mb 250 --limit 10
$report = & $cli scan "$HOME\Documents" --compact | ConvertFrom-Json
$report.Items | Format-Table Path, Bytes, Share
```

Keep the files within each publish directory together. The CLI needs the .NET 10 runtime, and the graphical app needs the .NET 10 Desktop Runtime. Keep `dist/cli` and `dist/desktop` side by side so the published CLI can open the desktop app from its prompt. With `dotnet run`, the standalone `--` passes subsequent arguments to the CLI.

## Commands

Use `stewardex COMMAND [arguments] [--compact]`. Brackets mean optional. Names and flags are case-sensitive. Quote paths with spaces. Use an absolute path or prefix a relative filename beginning with a dash with `.\`. Pass flags after the command, once each, with a space before each number. Extra arguments and unknown flags are errors.

### Paths in PowerShell and Command Prompt

`~\` starts at your Windows user profile in either shell. Stewardex also resolves literal `$HOME\` and `%USERPROFILE%\` prefixes if the shell passes them through.

```text
stewardex large "~\Downloads" --min-mb 250
```

PowerShell expands `"$HOME\Downloads"`. Command Prompt expands `"%USERPROFILE%\Downloads"`. The `large` command reads file metadata using your current permissions. It does not require administrator rights. A missing directory error shows the resolved path. An access-denied error means Windows refused access. If access is denied inside the scan, check `Partial` and `Skipped` in the report.

| Command and supported options | Result |
| --- | --- |
| `drives` | Ready fixed drives, total and available bytes. |
| `scan DIR [--limit N]` | Totals, categories, largest immediate entries and skipped paths. |
| `folders DIR [--depth N] [--limit N] [--json]` | Show folder totals in MB as an indented tree, largest siblings first. |
| `large DIR [--min-mb N] [--limit N]` | Largest files, minimum 100 MiB by default. |
| `duplicates DIR [--min-mb N] [--limit N]` | Exact duplicate groups, minimum 1 MiB by default. |
| `old DIR [--months N] [--limit N]` | Files last modified over N months ago (default 6). |
| `recommendations` | Preview stale temporary files, dumps and old installers. |
| `projects DIR` | Generated project folders, sizes and rebuild commands. |
| `caches` | Known cache locations for this user. |
| `ai [DIR]` | AI file metadata in the profile and optional project tree. |
| `snapshots` | List saved desktop scans. |
| `compare BEFORE AFTER` | Compare two snapshot IDs for the same root. |
| `apps` | Registered desktop applications. |
| `processes` | One process sample without command lines. |
| `startup` | Startup entries and states. |
| `scheduled` | Scheduled tasks. |
| `monitor` | One resource sample after a one-second warmup. |
| `system` | System setting values and available choices. |
| `storage-sense` | Storage Sense user and policy values. |
| `windows-space` | Measure Windows space sources. |
| `games` | Saved profiles and captures. |
| `frames CSV EXE` | PresentMon statistics for one executable name. |
| `bin` | Recycle Bin item count and size. |
| `history` | Shared desktop runs and actions. |
| `recycle FILE [--apply]` | Preview recycling one file. Windows may purge items when space is low. |
| `move FILE DIR [--keep-both] [--apply]` | Preview a verified move to another drive. |
| `undo RUN ACTION [--apply]` | Preview restoring one file action by history IDs. |
| `help [COMMAND]` | Print all usage lines and examples or show help for COMMAND. |

## Flags and arguments

| Flag | Meaning |
| --- | --- |
| `-h`, `--help` | Use alone, before a command name or immediately after it. Help is plain text. |
| `--compact` | Any data command. Emit one JSON line instead of indented JSON. |
| `--limit N` | Return up to N items or groups and up to N skipped paths, independently. Default 50. The whole tree is still scanned. |
| `--depth N` | For `folders`, show N levels below the root. Default 2, maximum 32. |
| `--json` | For `folders`, show indented JSON with paths, depths, bytes and MB. `--compact` also selects JSON. |
| `--min-mb N` | Inclusive file size in MiB (1,048,576 bytes). Default 100 for large and 1 for duplicates. |
| `--months N` | Calendar months before the current UTC time. Default 6, maximum 12000. |
| `--keep-both` | When a move destination exists, choose an available numbered name. Without it a conflict stops the command. |
| `--apply` | Execute one move, recycle or undo. Omitting this switch previews the operation. |

N is a positive integer up to 2,147,483,647 unless a smaller maximum is listed. DIR is an existing directory, FILE is a single local file and CSV is a PresentMon file. EXE is the game image name such as `game.exe`. BEFORE and AFTER are snapshot GUIDs from `snapshots`, in comparison order. RUN and ACTION are the enclosing run's Id and one of its Actions' Id values from `history`.

## Reading reports

- Scan reports include logical bytes, file count, local cloud bytes, categories, skipped count, skipped paths and Items. Share is a fraction of total bytes. Check Partial for unreadable locations. Online-only files and links can be skipped without setting Partial. Duplicate copies can have multiple hard-link paths. ReclaimableBytes assumes one independent copy survives.
- Old files exclude paths under node_modules, .git and .venv. Recommendations use seven days since modification for temporary files and dumps, thirty for .exe and .msi downloads. Preselected describes desktop defaults. Neither command removes anything.
- CLI scans do not save snapshots. Compare reads the desktop's stored folder totals. Check both Partial values before interpreting changes.
- Caches lists known folder paths. Apps reads registry entries. Processes returns raw counters from one instant. Use the desktop for cache measurement, Store apps, per-process rates, live alerts and settings changes. Missing measurements can appear as null. Permissions affect visibility.
- AI lists metadata without the preview text. Reports may contain private paths, startup commands, uninstall strings and history. Review output before sharing.

## Examples by task

### Find what is taking up disk space

```powershell
stewardex drives
stewardex folders "~\Downloads" --depth 2 --limit 20
stewardex scan "$HOME\Downloads" --limit 10
stewardex large "$HOME\Downloads" --min-mb 500 --limit 20
stewardex duplicates "$HOME\Pictures" --min-mb 5
stewardex recommendations
```

Folder sizes include all descendants even when `--depth` hides them. The root is always shown and counts separately from the `--limit` cap on displayed folders. Use `--depth 1` to compare the largest immediate folders. One MB equals 1,000,000 bytes.

### Compare two scans of the same location

Scan the location twice in the desktop app. This example uses the newest two snapshots for the Documents folder.

```powershell
$scans = @(stewardex snapshots --compact | ConvertFrom-Json |
    Where-Object { $_.Root -eq "$HOME\Documents" } |
    Sort-Object TakenUtc -Descending)
if ($scans.Count -ge 2) {
    stewardex compare $scans[1].Id $scans[0].Id
}
```

### Check startup entries and resource usage

```powershell
stewardex startup
stewardex scheduled
stewardex monitor --compact | ConvertFrom-Json | Format-List
```

### Inspect development files and game captures

```powershell
stewardex projects "$HOME\source"
stewardex ai "$HOME\source"
stewardex frames ".\captures\before.csv" game.exe
```

## Preview, apply and undo

```powershell
stewardex recycle "$HOME\Downloads\example.tmp"
stewardex move "$HOME\Videos\example.mp4" "D:\Archive" --keep-both
# After checking the preview, execute the move and inspect its recorded status.
$run = stewardex move "$HOME\Videos\example.mp4" "D:\Archive" --keep-both --apply --compact | ConvertFrom-Json
$run.Actions | Format-Table Id, Status, Detail, Destination
stewardex undo $run.Id $run.Actions[0].Id
# Add --apply to the undo command to restore the file.
```

Close the main desktop window and use a non-administrator terminal to apply changes. Each invocation plans again against current files. Preview does not reserve a name or guarantee success. Moves require another drive and verify the copy before removing the source. Recycling requires a fixed drive. The CLI refuses known insufficient bin room, but capacity can be unknown and Windows can purge files. Keep backups. There is no permanent-delete flag.

Undo accepts an eligible move or recycled file in a completed run. An occupied original path, changed destination or missing bin item can prevent recovery. Use desktop History for folder and setting actions or interrupted runs.

## Exit codes

| Code | Meaning |
| --- | --- |
| 0 | Desktop prompt answered, help displayed, preview or report completed, or change succeeded. Check partial results. |
| 1 | Operation failed or was skipped. Inspect stderr or the returned action Status and Detail. |
| 2 | Invalid usage or no interactive input for the desktop prompt. See stderr and help. |
| 130 | Cancellation requested with Ctrl+C. Some operations finish before stopping. Check history before retrying. |
