# M1 acceptance evidence

Machine: Windows 11 Home 10.0.26300 x64, AMD Ryzen 7 7445HS, 15.2 GB RAM, Samsung NVMe SSD, .NET SDK 10.0.405.
Date: 2026-12-19 and 20. Runs were not elevated.

`dotnet build`: 0 warnings, 0 errors. `dotnet test`: 37 passed, 0 failed.
The interface uses the built-in WPF Fluent theme (`ThemeMode`, still marked experimental in .NET 10).

## AC-01 (STO-01, STO-03, QR-01, QR-02)

| Check | Evidence |
| --- | --- |
| Nested folders, totals | `Scan_rolls_nested_folder_sizes_up` |
| Junction not followed | `Scan_does_not_follow_junctions_and_reports_them` |
| Inaccessible path, partial result | `Scan_reports_inaccessible_folder_as_partial` |
| Cancellation | `Scan_canceled_up_front_returns_partial_result` (token canceled before start, not mid-scan) |
| Duplicates and hard links | `Duplicates_require_identical_content`, `Hard_links_are_one_copy_and_reclaim_nothing` |
| Protected paths | `Path_guard_protects_system_locations` |

## AC-02 (STO-02, CTL-01, CTL-02, REC-01)

Core tests use the real Recycle Bin with disposable files. A scratch harness also ran this sequence
through the app's view models: three files previewed, one deselected, one edited after preview.

| Step | Observed |
| --- | --- |
| Apply | Selected file recycled; edited file reported as changed and kept; deselected file kept |
| Undo run | Recycled file restored |
| Permanent delete with approval | File deleted |
| Permanent delete without approval | Refused (`Permanent_delete_needs_its_own_approval`) |
| Bin unavailable | File untouched (`Unavailable_recycle_bin_leaves_the_file_untouched`, simulated recycler) |

## AC-07, applicable parts

| Check | Evidence |
| --- | --- |
| Both locales | Windows rendered to images in `en` and `es`; key and placeholder parity tests |
| Minimum window size | Rendered at 900x600 in `es`, dark theme |
| Themes and scaling | Rendered light and dark; real window captured in dark theme at 125% scaling (150% and 200% still pending) |
| Large preview | 20,000 rows: loaded in 2.4 s, shown in 0.6 s with 10 or fewer row controls created, select all in under 20 ms |
| Recovery after interruption | `Interrupted_run_is_reconciled_from_disk_without_replaying` |
| Clearing history leaves files | `Clearing_history_removes_records_and_touches_no_file` |
| App launch | Built exe started, responded and closed with `--no-elevate` |

## Scan overhead (QR-01)

| Workload | Time | CPU | Memory |
| --- | --- | --- | --- |
| 20,000 files in 200 folders (`ScanOverheadTests`, warm cache) | 58 to 97 ms | 62 to 94 ms | 9.4 MB allocated |
| `C:\`, 2,364,456 files, read only, Release | 58 s | 56 s | 606 MB peak working set |

The first `C:\` run took 191 s and peaked at 1,130 MB. Paths are now stored once per folder.
The time difference is probably file system cache, not that change.

## Not verified, needs you at the PC

1. UAC prompt: accept it, then launch again and decline it.
2. Elevated run: recycle and undo one disposable file.
3. Recycle Bin disabled: in Recycle Bin properties choose "Don't move files to the Recycle Bin" for C:,
   try to recycle a disposable file, confirm it stays, then restore the setting. The shell veto that
   backs this up has not been observed firing.
4. Keyboard only: Tab, arrows, Space and Enter through every page and dialog.
5. Windows display scaling at 150% and 200%.
6. The permanent-delete confirmation dialog: cancel and confirm by hand.
7. A large real cleanup (thousands of files): time and cancel behaviour are unmeasured.

## Known risk

Between the last check and a recycle or undo move there is a very short window in which another
program running as you could swap a folder for a junction. Permanent deletion does not have it,
because it checks and deletes through one handle.
