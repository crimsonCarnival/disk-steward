# M3 acceptance evidence (restore points, settings, features)

Windows 11 Home 10.0.26300 x64, 2026-12-20, not elevated. `dotnet test`: 154 passed. Build: 0 warnings.

| Requirement | Evidence |
| --- | --- |
| REC-02 restore point before marked actions | `SettingsTests` (counted only when a new point is listed). Marked actions: opening Windows features, switching off a startup entry for all users |
| SYS-02 power, effects, privacy | `SettingsTests` against a fake powercfg, registry test keys and fake effects (read in another language, allowlist, policy, re-read after change, undo, outside change preserved); page rendered with this PC's values, read only |
| SYS-03 optional features | `WindowsReadTests` (real list, read only); hand-off to OptionalFeatures.exe and before/after comparison |
| REC-01 for settings, startup entries, scheduled tasks | `SettingsTests` (recorded and undone through history) |

**Not verified:** creating a restore point, changing any real setting, the Windows features window and pending-restart report. These need a test machine or VM; none was changed on this PC.

**Limits:** privacy values other than the advertising ID are shown and changed in Windows Settings. Undo of a scheduled task was not exercised.
