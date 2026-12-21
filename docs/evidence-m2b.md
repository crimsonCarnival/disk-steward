# M2B acceptance evidence

Features added on request: folder scan page, AI files manager, unused files and apps, task management.

Machine: Windows 11 Home 10.0.26300 x64. Date: 2026-12-20. Runs were not elevated. `dotnet test`: 122 passed, 0 failed. App build: 0 warnings, 0 errors.

| Check | Evidence |
| --- | --- |
| Folder drill-down and shares | `Folder_map_lists_subfolders_and_direct_files_largest_first_with_shares` |
| Treemap areas, bounds, overlap | `Treemap_*` |
| AI files are an allowlist; logins and keys never listed | `Ai_files_are_listed_by_kind_and_nothing_else_ever_appears` |
| Plugin files are view only; links not followed | `Installed_plugin_files_are_marked_managed_and_links_are_not_followed` |
| History never previewed; recent history kept | `History_has_no_preview_and_recent_history_cannot_be_removed` |
| Old files skip tool folders | `Old_files_are_those_unchanged_for_the_period_outside_tool_folders` |
| Uninstall commands | `Uninstall_commands_are_split_safely`, `Unclear_uninstall_commands_are_not_run`, `An_elevated_app_never_runs_a_command_the_user_account_could_have_written` |
| Ending a process | `Only_the_users_own_ordinary_processes_can_be_ended`, `Ending_checks_that_it_is_still_the_same_process` (real process) |
| Startup off and on | `UnusedAndTaskTests`, against disposable registry keys and folders |
| Windows tasks untouched | `Windows_own_scheduled_tasks_are_neither_listed_nor_changed` |
| Drive map sorting and segments | `DriveMapTests` |
| Drive map on the real C: drive (read only) | 2.37 million files, 65 to 117 s for scan and map; Developer 110.5 GB, Apps 107.0 GB, AI 10.1 GB |
| Screens in both languages | Rendered with real lists read from this PC |

**Not verified:** a real uninstall, turning a real startup entry or scheduled task off and on, ending a real user app, drag and drop, opening a file in an editor, keyboard-only use, and increased display scaling. The new build has not been launched as a normal app.

## Deviations

- At M2B, startup and scheduled-task changes were not in History; turning an entry back on was the undo. Superseded in M3: both are now recorded and undone through History (see evidence-m3, REC-01).
- The treemap shows the 40 largest items and groups the rest.
