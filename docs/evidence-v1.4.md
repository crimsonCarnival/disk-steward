# SRS v1.4 amendments and UI pass

2026-12-20. Windows 11 Home 10.0.26300 x64, 15.2 GB RAM. Not elevated, unattended.
`dotnet build`: no errors; the only warnings are the two CS0675 in `NtfsScannerTests.cs` that predate this work.
`dotnet test`: 244 passed. `dotnet test --filter "Category!=System"`: 147 passed (tests that touch real user state are tagged `System`).

Source: the product audit of 2026-12-20 (gaps G1 to G13, proposals P1 to P12). Every gap has code, tests or a documented limit below.

| Gap | Requirement | What was built | How it was checked |
| --- | --- | --- | --- |
| G1 elevation | SRS §1, QR-03 | Runs as invoker; "Restart as administrator" where a feature needs it | Smoke launch unelevated; buttons rendered on Dashboard, Storage, Windows space |
| G2 freed space | STO-15 | Free space measured before and after; recycled, permanent and approximate amounts reported apart; bin overflow warned | `SpaceAccountingTests` |
| G3, G4 partial scans, cloud files | STO-16 | Links and online-only files counted apart and no longer make a scan "partial"; OneDrive files on disk counted; on-disk size for large files | `CloudFilesTests` (real reparse tags on test folders) |
| G5 Windows-managed space | STO-17 | Component store, Delivery Optimization, Windows.old, hibernation file, shader caches | `WindowsSpaceTests` with a fake tool runner; real measurement read-only |
| G5 navigation | STO-18 | Dashboard "Where you can free space" list | `FreeSpaceOverviewTests`; rendered |
| G6 outcomes | REC-03 | Specific failure reasons, undo summary, history grouped by run with a filter | `ChangeTests` |
| G7 crashes | QR-08 | Local size-capped log of paths and errors | `DiagnosticsTests` |
| G8 slow startup | SYS-01, SYS-05 | Re-added entries detected; sign-in tasks; boot times before and after the last startup change | `StartupTimesTests`, `UnusedAndTaskTests` |
| G9 spikes | MON-05 | 10-minute ring of process samples, I/O per second, busiest processes per alert | `SpikeRecorderTests` |
| G10 game comparisons | GAME-02, GAME-03 | Several runs per side, median and range, "within noise" verdict below 3 runs or on overlap | `GameTests` |
| G11 restore prompts | REC-02 | Prompt only where the app cannot undo; shows the newest restore point | `SettingsTests` |
| G12 accessibility | QR-06 | Dialog and new pages named for screen readers; heading levels; labelled pickers | Rendered; UI Automation walk of all 12 pages |
| G13 hygiene | none | git; `System` test category; view-model tests (`ViewModelTests`); snapshot pruning; history evidence corrected (evidence-m2b) | Tests listed |
| P10 apps | SYS-03 | Store apps (`Get-AppxPackage`), measured app size from the last scan | `StoreAppTests`; 40 Store apps read on this PC |

## UI pass

Every rail page was screenshotted and fixed where needed:

- **Folder scan.** The empty-state hint sat on the edge of an empty list box. The map, list and breadcrumbs are now hidden until a scan exists.
- **Rail.** The Spanish "Almacenamiento de W" was cut off. The rail is 16 px wider, labels end with an ellipsis and a tooltip, and the page is renamed to "Windows space" / "Espacio de Windows".
- **Page frame.** Page titles now share one margin and left alignment; before, they sat at three different offsets.
- **Page tabs.** The selected tab header is shown in the accent colour. Only the header changes, because a first attempt also coloured everything on the tab.
- **Tasks.** The process list has column headers. Each process shows its program description and publisher (from version info, cached per file), its window title or hosted services, and I/O per second. Command lines are not read, because they can hold tokens (`ProcessDetailsTests`; seen on this PC: "Windows Explorer · … · dist - File Explorer"). One search box filters every Tasks list by words, `field:text` or number comparisons with units (`SearchQueryTests`, `ProcessRowSearchTests`; checked live with `publisher:microsoft cpu>0`).
- **Games.** The power-plan label no longer touches its box, and the empty profile list explains what a profile does.
- **Windows space.** Each card says "Needs administrator" instead of repeating the page's restart sentence.
- **Primary actions.** The first action on empty pages is the accent button.

Not changed, noted: a System setting that cannot be changed does not say why (not elevated, or hibernation off); Storage shows its tabs before a scan.

## Assumptions

- HiberFileType: 2 is full, observed on this PC (6.5 GB file, 16 GB RAM). 1 is taken as reduced, which is not documented. Every change is read back.
- Delivery Optimization cache is `%WINDIR%\ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache`. It is measured only; cleaning uses `Delete-DeliveryOptimizationCache`.
- Scan snapshots: the newest 30 per location plus the first are kept.
- A game comparison needs at least 3 runs per side.

## Not verified on this PC

- Real OneDrive files: `%OneDrive%` is set but empty and not a sync root. Cloud classification was tested with real reparse tags on test folders, and the API probe agreed.
- DISM component cleanup, the Delivery Optimization cache clean and `powercfg /hibernate /type`: irreversible or machine-wide. They were run only through fakes, which check the tool path (System32), the arguments (never `/ResetBase`) and the history record.
- Boot times: `wevtutil` reported "Access is denied" without administrator rights. Parsing was tested on recorded event XML.
- Keyboard-only use, 150 % and 200 % scaling, Narrator and high contrast: still open (AC-07).
