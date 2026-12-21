# M4 acceptance evidence (monitoring and widget)

Windows 11 Home 10.0.26300 x64, 2026-12-20, not elevated. `dotnet test`: 161 passed. Build: 0 warnings.

| Requirement | Evidence |
| --- | --- |
| MON-01 live processor, memory, disk | `MonitorTests` (real readings on this PC); dashboard card rendered with live values; missing values shown as "Not available" |
| MON-02 alerts | `MonitorTests` (sustained period, no repeats, recovery margin, missing reading, low space, off) |
| MON-03 widget | Rendered; off by default; position saved (`MonitorTests`); sign-in start is a separate choice |

**Not verified:** a notification actually appearing, dragging and Alt+arrow movement, the sign-in entry after a real sign-out, closing the main window while the widget shows.

**Limits:** monitoring runs only while the app or widget is open. Disk activity is not broken down per program.
