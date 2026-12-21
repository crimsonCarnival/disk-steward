# M2 acceptance evidence

Machine: Windows 11 Home 10.0.26300 x64, one fixed drive (`C:`), no VM or second account. Date: 2026-12-20. Runs were not elevated.

`dotnet test`: 82 passed, 0 failed. App build: 0 warnings, 0 errors.

## AC-03 (STO-04, STO-05)

The second drive is simulated: the volume lookup is injected, so one folder counts as another volume. Copy, hash and delete run for real on NTFS.

| Check | Evidence |
| --- | --- |
| Move verifies, then removes; times kept | `Moves_after_verifying_and_keeps_contents_and_times` |
| Name conflict, never overwritten | `Existing_destination_is_reported_and_never_overwritten`, `Destination_that_appears_after_the_preview_needs_a_new_decision` |
| Interrupted or corrupted copy keeps the source | `Bad_or_interrupted_copy_keeps_the_source_and_leaves_no_partial_file` |
| Source cannot be removed | `Source_that_cannot_be_removed_leaves_both_copies_and_says_so` |
| Undo and its conflicts | `Undo_moves_the_file_back_unless_something_took_its_place`, `Undo_keeps_an_edit_made_to_the_moved_file` |
| Crash between copy and delete | `Crash_between_copy_and_delete_is_reported_as_both_copies_present` |
| Storage Sense values and policy override | `StorageSenseTests` (values supplied by the test) |
| Storage Sense on this PC | Page rendered with the machine's real values |

**Not verified:** a real second drive (USB or virtual disk), exFAT or FAT32 destinations (the fallback file identity is untested), disk full, unplugging mid-copy, a policy-managed Storage Sense machine, and whether each shown value matches Windows Settings.

## AC-08 (STO-06, STO-07)

| Check | Evidence |
| --- | --- |
| Purge only app items; history updated | `Purging_removes_app_items_only_and_ends_undo` |
| No approval, no deletion | `Nothing_is_purged_without_approval` |
| Tampered history cannot delete outside the bin | `A_history_entry_pointing_outside_the_bin_is_never_purged` |
| Whole bin: approval and history | `Emptying_the_whole_bin_needs_approval_and_marks_history` (fake bin) |
| Junction targets survive recycle and purge | `Folder_recycle_keeps_link_targets_and_can_be_undone`, `Purging_a_recycled_folder_never_follows_its_links` |
| Unrecognized folder refused | `A_folder_that_is_not_a_known_project_folder_is_refused` |
| Tools need approval and no elevation | `Caches_are_cleaned_by_their_own_tool_only_with_approval_and_without_elevation` |
| Cache discovery with real tools | npm, pnpm, NuGet and pip measured on this PC (read only) |
| Rust, web and Python folder rules | `Rust_target_needs_the_tag_cargo_writes`, `Web_output_folders_are_offered_only_when_version_control_ignores_them`, `Virtual_environments_need_a_dependency_file_and_their_own_marker` |
| Permanent folder delete: approval, links, unknown folders | `Permanent_folder_delete_needs_approval_and_never_follows_links`, `Permanent_folder_delete_refuses_unknown_folders` |
| Only listed cache folders inside protected areas | `A_listed_cache_folder_can_be_removed_inside_a_protected_area_and_restored`, `The_fixed_cache_folders_are_allowed_by_the_real_guard` |
| Docker: approval, local engine only, no volumes | `Docker_reports_usage_and_prunes_only_with_approval`, `A_remote_docker_engine_is_never_pruned` (fake tool) |
| Rust toolchain in use is kept | `Rust_toolchains_in_use_cannot_be_removed` (fake tool) |

**Not verified:** the real `SHEmptyRecycleBin` call (it would empty the developer's own bin), a real cache clean, a real Docker prune (Docker was off), a real toolchain removal (only the active one exists), and the elevated path where commands are only copied.

## Deviations

- Storage Sense settings are not changed by the app. Microsoft documents no way to change one user's settings, so the app opens Windows Settings and re-reads (QR-03).
- Developer tools are not started when the app is elevated; the command is copied instead.
- STO-07 asks for a verified install location. Tools are resolved from absolute `PATH` entries only and the command is shown before it runs; signatures and folder permissions are not checked. Tools never run elevated, which limits the damage, but a `PATH` folder that another user can write to would still be a risk on a shared PC.
