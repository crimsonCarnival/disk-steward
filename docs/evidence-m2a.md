# M2A acceptance evidence (storage insight)

Windows 11 Home 10.0.26300 x64, 2026-12-20, not elevated. `dotnet test`: 142 passed. Build: 0 warnings.

| Requirement | Evidence |
| --- | --- |
| STO-08 saved scans and comparison | `InsightTests` (save, delete, grew/shrank/appeared/gone, different roots refused); Changes tab rendered |
| STO-09 explanations, unknown never called safe | `InsightTests` (known places, unknown, markers required) |
| STO-10 treemap | Folder scan page; "Show as treemap" opens a storage scan without scanning again |
| STO-11 fast NTFS scan | `NtfsScannerTests`, against a volume image built in the test |

**Not verified:** the fast scan on a real volume (needs administrator rights). It is off by default. To compare it with the standard scan, both read-only, run the built app as `Stewardex.exe --compare-scans C:\`; the report gives time, memory, files, bytes and skipped items. Keyboard drill-down was not exercised by hand.

**Known differences of the fast scan:** it lists folders the standard scan cannot open, and it needs the file table to be described in its first record, otherwise the standard scan is used.
