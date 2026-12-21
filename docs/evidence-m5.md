# M5 acceptance evidence (games)

Windows 11 Home 10.0.26300 x64, 2026-12-20, not elevated. `dotnet test`: 171 passed. Build: 0 warnings.

| Requirement | Evidence |
| --- | --- |
| GAME-01 readings and readiness | Games page rendered with live processor, graphics, memory and disk; Game Mode, power plan, top programs |
| GAME-02 temporary profiles | `GameTests` (apply and restore, one at a time, recovery after a crash, outside change kept) against fake settings |
| GAME-03 frame figures and comparison | `GameTests` (statistics, other programs ignored, unusable files, mismatch flags); page rendered with generated captures |

**Not verified:** a session with a real game, the automatic restore when the game closes, a real PresentMon file (PresentMon is not installed on this PC), graphics readings against Task Manager.

**Limits:** captures are imported from a PresentMon CSV; the app does not start PresentMon itself. This replaces the design note that it would when installed.

**Seen once:** `Ending_checks_that_it_is_still_the_same_process` failed in one of four consecutive runs; cause not established.
