# Design: M2A to M6

Built unattended on request ("finish all milestones", "work auto"). Each choice below was made without asking; change any of them.

## Rules for this run

- No commits, no elevation, no downloads.
- No real system change on this PC: power plans, restore points, features, startup, settings and process ending are tested on fakes or disposable items only.
- Logic goes in `Core` with tests first. Pages follow the existing pattern: hand-written view model plus page.

## Choices

| Area | Choice | Why |
| --- | --- | --- |
| Saved scans (STO-08) | Keep folders of 10 MB or more, as JSON beside the history | A full drive has hundreds of thousands of folders |
| Explanations (STO-09) | Fixed rules shipped in code, matched by path; anything else says "not recognised" | Never guess that something is safe |
| Treemap (STO-10) | The folder scan page, which can now open a storage scan without scanning again | Already built with keyboard and list |
| Fast scan (STO-11) | Read the NTFS file table of the volume; off by default | Only way to be much faster; relies on the on-disk format and is unproven on a real volume until run elevated |
| Restore points (REC-02) | `SRSetRestorePoint`, then confirm it is listed | Documented; creation is not trusted on its return code alone |
| Settings (SYS-02) | Power plan and sleep via `powercfg`, effects via `SystemParametersInfo`; privacy values shown, changed in Windows Settings | No documented writer for most privacy values |
| Features (SYS-03) | List via WMI, change in Windows' own "Windows features" window | Supported hand-off, nothing run elevated by us |
| Monitor (MON-01/02) | Windows API and PDH counters; alerts while the app runs, as tray notifications | No services, no packages |
| Widget (MON-03) | Window of the same app; start at sign-in runs without elevation | No UAC prompt at every sign-in |
| Game profiles (GAME-02) | Power plan and visual effects only | Documented and reversible |
| Frame capture (GAME-03) | Run PresentMon only when installed under Program Files, else import its CSV | An elevated app must not run an exe a user process could replace |
| Exe (M6) | Single file, needs the .NET 10 Desktop Runtime | Self-contained would require downloading runtime packs |
