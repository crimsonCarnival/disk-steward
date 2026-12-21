# M6 acceptance run

2026-12-20. Windows 11 Home 10.0.26300 x64, 12 logical cores, 15.2 GB RAM. Not elevated, unattended.
`dotnet test`: 171 passed. Release publish: framework-dependent single file, `dist/Stewardex.exe` (needs the .NET 10 Desktop Runtime). Not code-signed.

**The acceptance suite is not complete.** "Part" means the logic is covered by tests or rendered screens but a step that needs a person, administrator rights, a second machine or a disposable VM was not run.

| Criterion | Result | Covered | Still to do |
| --- | --- | --- | --- |
| AC-01 scan tree | Passed (M1) | Automated | |
| AC-02 preview, apply, undo | Passed (M1) | Automated, real Recycle Bin with disposable files | |
| AC-03 moves, Storage Sense | Part | Automated moves; settings read | Second drive, disk full, policy-managed PC |
| AC-04 changes, restore points, features | Part | Settings and startup preview, apply, undo and conflicts against fakes; feature list read | Real power change, restore-point failure, feature window, pending restart |
| AC-05 monitoring and widget | Part | Alert rules, real readings, widget start and settings | Known workloads, a visible notification, moving and restarting the widget, sign-in start |
| AC-06 games | Part | Apply, restore, crash recovery against fakes; comparison with generated captures | A real game and a real PresentMon file |
| AC-07 UAC, languages, keyboard, DPI | Part | Both languages rendered, key parity tested | UAC prompt and cancel, keyboard-only use, 150 % and 200 % scaling |
| AC-08 recycle bin, caches | Part (M2) | Automated with disposable data | Emptying the whole bin, real cache clean, Docker prune |
| AC-09 storage insight | Part | Comparisons, explanations, fast scanner on a built volume image | Fast scan on a real volume (`--compare-scans C:\`, as administrator), keyboard treemap |
| AC-10 folder scan, AI files, tasks, apps | Part (M2B) | Automated on disposable data | Real uninstall, real startup and task toggles, keyboard drill-down |

## Measured overhead (QR-01)

Release exe, dashboard open, 30 s after start-up: 1.6 s of processor time (5.4 % of one core, 0.45 % of the machine), working set 179 MB, private 105 MB. Widget alone: 1.4 s over 30 s, working set 149 MB.
A full scan of C: (about 2.37 million files) took 65 to 117 s in earlier runs.

## Smoke test of the built exe

Started with `--no-elevate`: window appeared, a second start handed over and exited, the window closed normally. Started with `--widget`: stayed running. No crash events in the Application log.

## Known risk

The app asks for administrator rights and the exe sits in a folder your own account can write to, so any program running as you could replace it and be elevated at the next launch. For regular use, copy it to a folder under `C:\Program Files`.
