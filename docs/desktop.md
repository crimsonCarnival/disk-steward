# Disk Steward desktop guide

Run `dotnet run --project src/DiskSteward.App` from the repository with the .NET 10 SDK, or start the published DiskSteward.exe with the .NET 10 Desktop Runtime. The [CLI reference](cli.md) covers the separate console program.

Use the left navigation to switch pages and **Language** to switch between English and Spanish. The folder picker and UAC follow Windows. Start as your normal user. **Restart as administrator** closes and relaunches Disk Steward for restricted operations, on the page and tab you were on. Supplying another account's credentials changes the profile, history and bin you see. Starting a second main window normally brings the existing one forward.

Right-click a row, or press Shift+F10 on it, for a menu with the actions that fit it. The menu acts on that row only, not on ticked rows; in **Folder scan** it acts on the whole selection when the row is part of one. Actions that remove or change something still ask first.

## Dashboard

Use **Refresh** or press **F5** on any main page. Refresh updates the selected page or subtab. If a page needs a folder before it can scan, pick the folder first. The navigation rail collapses to icons in a narrow window. The language picker stays next to Refresh.

- Choose a drive to see used and free space. **See what fills this drive** runs a scan. Inspect the colored drive map and choose an area to investigate developer data, apps, AI files, downloads, the bin or other files. Scan again after changes.
- **Where you can free space** links to recommendations, large files, duplicates, Downloads, developer caches and Docker, the bin and Windows-managed space. Open a source to measure or review it. Sources overlap, so adding their estimates can double-count files.
- **Optimize** prepares a cleanup preview. Review each selection before applying. **Move files to another drive** opens the move dialog.
- Check live processor, memory and disk activity and the leading consumers of CPU, memory and I/O. Recent alerts list the busiest processes around each event. Process I/O includes network and other reads and writes.
- Enable alerts and set CPU and memory thresholds, the duration they must persist and a low free-space threshold. The app can notify you from the notification area. Enable the desktop widget, move it by dragging or with Alt + arrow keys and optionally start it at sign-in. Use its controls to open Disk Steward, preview cleanup or close the widget. Monitoring requires the app or widget to remain open.

## Storage

Choose a drive or browse to a folder, then start the scan. Progress shows file count, bytes and current location. Cancel stops the work and leaves partial results. On a local NTFS drive, **Fast scan** uses the file table and needs administrator access. The app can fall back to a normal scan. Verify surprising totals with a normal scan.

The strip at the top shows a bar, a percentage and sizes or counts for work that can be measured: drive scans, comparing duplicates, downloading and installing drivers, deleting from the Recycle Bin, undoing a run, and Windows component cleanup. Other work shows a running clock, because Windows or the tool doing it does not say how far it is.

| View | What to do |
| --- | --- |
| Folders and categories | Expand the folder tree, compare logical sizes and review file types. Select a folder or file for **About this item**, including the likely purpose, risk of removal and recovery options. |
| Large files | Adjust the minimum size for this session. Select files for review or move them to another drive. |
| Duplicate files | Set the minimum size and choose **Find duplicates** after scanning. Inspect each group and keep a copy. Hard links to the same data count as one copy. Review the extras. Disk Steward checks the keeper again before removal. |
| Recommendations | Looks for things to clean up when you open it. **Analyze** looks again. User and Windows temporary files and crash dumps qualify after seven days without modification. Downloaded EXE and MSI installers qualify after thirty days and start unchecked. Review the individual paths. |
| Changes | Scan the same root twice. Choose older and newer summaries to see growth, shrinkage, appearances and disappearances. Delete the older summary to remove its measurements only. Summaries store the root and folders of at least 10 MiB. The first and newest 30 per location are retained. Partial reads and folders crossing the threshold can affect comparisons. |
| Skipped locations | Check access errors, read failures, links and online-only cloud items before interpreting totals. |

Sizes count hard-linked files once per path and can exceed used space. Links and junctions are skipped. Locally stored cloud files count toward totals. Online-only content is counted separately. Large files, duplicate groups and skipped lists display at most 500 each.

## Folder scan

Choose a folder or drop it onto the page. Cancel if needed. Compare treemap areas and list rows, resize the panels and open a folder from the map or by double-clicking the list. Enter opens the selection and Backspace goes up. Use **Up** or the breadcrumb trail to return. **Show in Explorer** reveals the item. Scan again to see changes made elsewhere.

The map draws 40 tiles at a time. The grey **smaller items** tile stands for the rest: select it to draw them, and **Up** to come back.

The buttons above the map narrow the list to files at any depth: 100 MB or more, unchanged for 6 months, changed in the last 7 days, or one of the four largest file types. **Find duplicates** compares the contents of files of 64 KB or more and lists only the extra copies. The oldest copy stays.

Select items (Ctrl or Shift for several) and choose **Review and delete...** or press Delete. Dependency and build folders the app recognizes go as one item. Any other folder goes file by file, up to 5,000 files, and its empty folders stay. In AI tool folders, chat history less than seven days old, plugin files and files the app does not recognize start unticked.

To use less memory, the scans of **Storage**, **Folder scan** and **Old files** are cleared after 10 minutes in which their page was not on screen, including while the window is minimized. Refresh the page to scan again. A scan with ticked files is kept.

Selecting a file shows its NTFS file ID. When the app runs as administrator it also shows the disk address: the byte offset on the volume where the file starts, and how many pieces it is in. This is not a memory address; only data a program has loaded has one.

## Review, move and recover files

1. Choose **Review selected** from a results page. Inspect the paths, sizes, reasons, risks and recovery options. Use individual checkboxes, **Select all** or **Select none**.
   Sort the list by largest or smallest first; work runs in the order shown.
2. **Send to Recycle Bin** keeps eligible items recoverable while the bin retains them. Check space warnings first. Recycling frees no disk space until purged. Windows may evict older items. Only fixed drives support recycling here.
3. **Permanently delete selected items** requires separate confirmation. There is no undo. Canceling work stops remaining operations. A folder being deleted permanently stops partway: what is already deleted stays deleted. An item that fails says why and, when a program is in the way, which program and file. The rest continue. Check each outcome for files already processed, protected, changed, locked or inaccessible.
4. For a move, add files, choose a destination folder on another drive and check available space. When a name is taken, choose **Keep both** for a numbered name or leave the conflict out. **Move selected** copies and verifies the data before removing the original. An interruption can leave a `.winopt-partial` file. Check both paths before removing any leftovers.

### Recycle Bin

Compare the whole bin with **Recycled by this app**. Filter the latter by all ages, older than 7 days or older than 30 days. Confirm **Remove these permanently** for the listed app items or **Empty whole Recycle Bin** for everything including other programs' files. Both are irreversible. Use the buttons on an item to **Restore** it to its original folder or delete only that item.

### History

Filter by name, path, operation or outcome. Inspect a run and choose **Undo change** for one item or **Undo reversible changes** for a run. Check each result. Restoring needs a free original path and an intact bin item or unchanged moved file. Settings may require administrator access and individual confirmation. On startup Disk Steward checks interrupted operations without repeating them. **Clear history** removes records and the ability to undo through Disk Steward. It leaves the files themselves alone.

## Developer

- Caches are measured and `node_modules` folders searched when you first open their tab. The buttons do it again.
- **Measure caches** checks npm, pnpm, NuGet, pip and uv. Clear with the tool when available or copy its command for a normal terminal. Clearing pnpm removes only packages no project uses; when every package is in use, there is nothing to clear. Elevated sessions offer commands to copy. Cleared packages must be downloaded again.
- **node_modules** finds the folders of npm, pnpm, Yarn and Bun projects on every fixed drive. Only projects with a lockfile are listed, which leaves out installed programs. Folders in your profile that start with a dot are skipped, because tools keep extensions there. Tick folders and choose **Remove selected** to review them. pnpm and Bun share files between projects, so removing one copy can free less than its size.
- Review npx, Yarn, Bun, Gradle, Cargo registry, VS Code extension installers, Playwright and Electron folders. Close tools before removing caches. When a running program keeps a folder, nothing is removed and the review names the program, its process ID and what started it. Check Rust toolchains for active use before confirming removal. Toolchain removal has no undo.
- **Choose projects folder** finds generated folders such as node_modules, bin, obj, Rust target, web output and Python environments. Check last activity, size and rebuild command before review. Build and dist need a matching ignore entry. A neighboring dependency file can omit packages installed manually.
- The Docker tab checks Docker when you open it. If Docker is off, **Start Docker** opens Docker Desktop and waits for it; the app never starts it by itself. **Check Docker** reads it again. Images, containers, volumes and build cache have a tab each, which lists every item with its size, use and dates, and shows what Docker calls reclaimable beside each cleanup. An image size includes layers it shares with others, so the images can add up to more than their total. Build cache entries show the base image or the step and its instruction, without the command, which can hold secrets. **Start** and **Stop** act on one container. **Delete** removes one image or one stopped container after you confirm; a container loses the data written inside it outside a volume, and its volumes are kept. Deleting a volume destroys the data in it, such as a database, and nothing can bring it back. Docker keeps an image or volume while any container uses it, even a stopped one; the list names the containers to remove first. Confirm only the category you intend to prune. Container-local data can be lost. Volumes are never cleared together. Docker and WSL virtual disk sizes are informational. Pruning may leave the host disk file the same size.

## AI files

Select a provider badge to scan that tool's local folder in **Folder scan**. The button beside the title, or Alt+Left, goes back. The treemap and file list show the sizes of subfolders and individual files. These totals include local tool data beyond the instructions, skills, memory, and history shown on the AI files page. Refresh the page to update badge totals after files change. Provider marks are bundled for offline use.

Refresh the recognized tool folders or add a projects folder. Search by name, project or tool and filter by instructions, skills, memory or chat history. History age choices are 7, 30 and 90 days. Inspect the preview, open the file or reveal it in Explorer. **Select all shown** applies to the current results. Check the list before **Review removal**. Plugin-managed items are view-only and history less than seven days old is excluded from removal. Back up custom instructions and conversations first.

## Old files

- Scan a chosen folder for items unchanged for 3, 6 or 12 months. Cancel the scan or select candidates for review. A file can be used daily without its modification date changing.

## Apps

- Lists desktop and Store apps with their icons. Search, or sort by size, name or time since a recorded launch. Compare the reported size with measurements from the last scan. Store apps and some installers report no size, so their folder is measured when the list loads; data kept elsewhere is not included. A launcher such as Steam includes the games in its folder. The size stays unknown when no folder belongs to the app alone. Missing Explorer usage records do not establish inactivity.
- **Uninstall** removes the app from here after a confirmation. Windows Installer, Windows Package Manager and Store apps, and apps that recorded a quiet command, go without more questions. Any other app opens its own uninstaller. Windows may ask for administrator permission. Elevated sessions do not run per-user uninstallers. An uninstall is not in History and cannot be undone here.
- **Files already gone** marks an entry whose folder and uninstaller no longer exist. Uninstall then only removes the entry from Windows' list and frees no space. A copy is kept in the registry under `Software\DiskSteward\RemovedEntries`, for all users or for you as the entry was, and the app shows the command that puts it back.
- **Review its folder** appears when an app has no usable uninstaller but its folder remains outside protected locations. It opens the folder in Folder scan.

## Tasks

**Running** refreshes every two seconds. Sort by CPU, memory or name. Select a process for its PID, image, publisher, window or services and path when available. Command lines are excluded. **End task** requires confirmation and can lose unsaved work. Some processes cannot be ended here.

**Startup** distinguishes user and machine registry entries, 32-bit entries and startup folders. Confirm a toggle to disable or restore an entry. Machine-wide changes can require elevation. Open Windows Startup apps for entries disabled in Task Manager. When an app adds itself back, inspect the current entry before discarding the saved copy. This discard cannot be undone. Administrator access enables recent startup times from the boot log and comparisons around startup changes.

**Scheduled** lists tasks outside the Windows Microsoft branch. Inspect actions, author, sign-in or boot triggers and last and next run times before enabling or disabling a task.

One search applies across the tabs. Every word must match. Quotes group spaces, a leading minus excludes a term, and case and accents are ignored. Try `publisher:microsoft cpu>5 -edge` or `mem>=500mb`. Numeric comparisons accept `=`, `>`, `<`, `>=` and `<=` with optional kb, mb, gb or %.

| Tab | Search fields |
| --- | --- |
| Running | name, image/exe, company/publisher, window/title, service/services, path, pid/id, cpu, mem/memory/ram, io |
| Startup | name, command/path, state, source |
| Scheduled | name, command/path, author/publisher, state |

## Windows space

Use **Check again** to remeasure. Missing and unmeasured values differ from zero. Restart as administrator for restricted controls.

| Source | Available action and recovery |
| --- | --- |
| Component store | **Analyze** reads the Windows recommendation. Use **Clean up with Windows** when available. Maintenance is recorded without undo. |
| Delivery Optimization | Clean the download cache through Windows. Content may download again. No undo. |
| Previous Windows installation | Open Windows Settings to review removal. Removing the previous installation can eliminate the option to roll back. |
| Hibernation file | Choose reduced for Fast Startup only or full for hibernation support. Restore full or use History. When hibernation is off there is no file to resize. |
| Graphics shader caches | Review individual files. Games can rebuild them and may be slower on the first run. |

## Storage Sense

Compare **Now** with **You want** for enablement, cadence, temporary files, bin retention and Downloads retention. Choose **Apply Storage Sense settings** and review the confirmation. Disk Steward saves changed preferences for the current Windows account, verifies the saved values, and records them in History. Known previous values can be restored there if policy still allows it. Group policy takes precedence. Windows runs the cleanup even while Disk Steward is closed. Keep Downloads retention at **Never** to prevent Storage Sense from deleting downloaded files. Changes use the Windows 11 per-user preferences, whose internal storage can change in a Windows update.

Microsoft documents the [Storage Sense schedule and retention policies](https://learn.microsoft.com/en-us/windows/configuration/storage/storage-sense).

## Games

1. Check graphics activity and memory-heavy programs. Turn **Windows Game Mode** on or off under **Before you play**. This applies to your Windows account and is recorded in History. **Installed games** lists what Steam, Epic Games, GOG, Xbox, Rockstar Games, Ubisoft Connect, EA, Battle.net and Riot Games recorded on this PC, plus each game in a folder named Games, Game or Juegos on a drive or in your user folder, and programs Windows recognized as games. Steam does not mark tools as such, so its apps appear too. **Make a profile** fills in the program; check it, because it can be a guess. You can also choose the game executable yourself. Keep or select a power plan, optionally disable animations and transparency, then add the profile. A profile can also use the best performance power mode while plugged in, the high-performance graphics card for that game, Windows' optimizations for windowed games, and turn background recording off. Remove obsolete profiles from the list.
2. Choose **Play** to apply the profile and start the game, through Steam or Epic Games where it belongs to one. Or confirm **Start session**, then launch the game yourself. The graphics card and windowed settings only count for a game started afterwards. Only one profile can be active. Disk Steward watches for the game and restores settings when it exits. Use **End and restore** to finish manually. If closing with a session active, follow the prompt to keep watching or restore. Check History if restoration fails.
3. **Guided test** answers whether a profile helps. It opens an administrator PowerShell window that records three 60-second runs without the profile, applies the profile and starts the game, records three more, imports them and compares both sets. Set the recorder up first by running `Install-PresentMon.ps1` from the Disk Steward folder. PresentMon runs as administrator, so the app only uses the copy that script checks and puts in `C:\Program Files\Disk Steward\PresentMon`; installing PresentMon with winget is not enough. Run the script again after PresentMon is updated. Recordings are saved in `C:\Program Files\Disk Steward\captures`, where other programs cannot redirect them; deleting them needs administrator rights. To do it by hand, record PresentMon CSVs separately. Enter the game and scenario and import captures. Supported frame-time columns are `MsBetweenPresents` and `FrameTime` in milliseconds. When present, Application must match the executable name.
4. Select before and after runs and compare average FPS, 1% low FPS, median and 99th-percentile frame times and recorded duration. Higher FPS and lower frame times are preferable. Match the game, scenario and capture method. Avoid runs below 30 seconds or durations differing by over 20%. Use at least three runs per set for a verdict. **Remove selected captures** takes captures off the list and keeps their CSV files. Overlapping ranges can indicate normal variation.

Sort **Installed games** by size or by how long ago you played. The date comes from Steam and from what Windows recorded; no record does not prove that a game was never played. **Uninstall** hands over to Steam or the Apps page. A game from another launcher has to be removed there, and one without an uninstaller opens in Folder scan.

**Leftover folders** lists folders in Steam's game folder that no installed game claims. Steam leaves files it did not install, which can be saves, mods or settings, so nothing is ticked for you. A folder that still contains a program is marked, because it can be a copy that works without Steam. Removed folders go through the usual review to the Recycle Bin and can be restored from History. If any of Steam's records cannot be read, that library is skipped.

## Drivers

Opening the page reads the installed drivers and then asks Windows Update for newer ones, once per run of the app. Windows Update receives your device IDs, as in its own searches. **Installed drivers** puts those with an update first, with the installed and the offered version, then the ones without. **Updates** lists the same updates with their size, plus any for devices that have no driver yet. **Check for updates** asks again. Nothing is installed on its own. Compare the versions, tick what you want, or use **Select all drivers**, and choose **Install selected**. This needs administrator access and offers a restore point first. Drivers are installed one after another; canceling stops before the next one. Firmware and drivers with a licence to accept are shown but left to Windows Update.

If everything works, updating is optional. If a new driver causes trouble, use **Open Device Manager**, the device's Properties, Driver, **Roll Back Driver**. Graphics makers often publish newer versions than Windows Update; the buttons open their own pages.

## System

Review the current value and whether each choice applies to your account, the PC or is managed by policy. Change the active power plan, display and sleep timeouts on AC or battery, animations, minimize effects, transparency and advertising ID where available. Tailored experiences and diagnostics are read-only here. Open the corresponding Windows privacy page to change them. Review recorded changes in History.

Under **Windows features**, filter to enabled features or show all. Restart as administrator, select an entry and choose **Change selected feature**. Review the confirmation and restore-point result. Windows servicing applies the change and reports whether a restart is needed. Disk Steward leaves the restart to you. To reverse a feature change, select the feature again and change it back.

Microsoft documents [Windows feature servicing with DISM](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/enable-or-disable-windows-features-using-dism).

Disk Steward provides Windows links for diagnostic privacy controls, previous-installation cleanup, and apps or startup entries that it cannot safely manage directly. System Restore and vendor uninstall dialogs still run through Windows or the vendor.

When Disk Steward offers a restore point, check whether creation succeeded and the newest available date before deciding to continue. **Open System Restore** is for Windows system files and settings. Keep a separate backup of personal files.

## Desktop startup switches and local data

These switches belong to `DiskSteward.exe`. Use the [CLI](cli.md) for console output.

| Invocation | Behavior |
| --- | --- |
| `DiskSteward.exe` | Open or activate the main window. |
| `DiskSteward.exe --preview` | Request a cleanup preview. |
| `DiskSteward.exe --widget` | Start the standalone widget. |
| `DiskSteward.exe --compare-scans C:\` | Diagnostic comparison of standard and fast NTFS scans. Run as administrator. Displays results and writes scan-comparison.txt under the local data folder. |
| `DiskSteward.exe --no-elevate` | Legacy shortcut switch with no effect. |
| `--for-user SID` | Internal account identifier passed during an elevated restart. Let Disk Steward supply it. |

Local data lives under `%LOCALAPPDATA%\stewardex`. The history and scans folders hold action records and folder summaries. If a crash is detected, open the size-limited error log under logs or dismiss the notice. Paths and error messages may contain personal information.
