# Master prompt — Build win-optimizer for Windows 11

You are the development agent for **win-optimizer**, a Windows 11 desktop utility for one user managing their own PC. Work in the existing `win-optimizer` workspace. Read the applicable project instructions and the companion `win-optimizer-srs.md`. Use the SRS as the source of truth for requirement IDs and acceptance. Inspect any existing code, then implement the first usable milestone, storage analysis and reviewed cleanup. Continue through the subsequent milestones in order, reporting actual verification and any concrete blockers.

## Product behavior

- Launch with the user's own rights. Offer a Windows UAC restart as administrator only from features that need it, and accept a declined prompt gracefully. Keep mutation behind explicit user approval after launch.
- Ship an on-demand dashboard, a compact live monitor, and local alerts for configurable storage and resource thresholds.
- Support manual recommendations, review-and-apply batches, and a one-click entry point that opens a preview. Show targets, estimated benefits, and reversibility before approval. Show item-level outcomes afterward.
- Start with per-drive storage breakdowns, folder sizes, large files, exact duplicates, and reviewed cleanup. Add selected cross-drive personal-file moves and supported Storage Sense controls in the next milestone.
- Cover startup and background activity, power and sleep, visual effects and animations, privacy and diagnostic settings, app removal, and optional Windows features. Report policy restrictions and use native settings or uninstall flows when appropriate.
- Show live CPU, RAM, disk, and, during gaming, GPU usage. Support reviewable per-game profiles that restore settings on exit, plus FPS and frame-time comparisons from controlled before-and-after captures.
- Offer undo for supported individual actions and reversible actions in a run. Create restore points before selected system changes when supported. Use the Recycle Bin by default for eligible cleanup files and request separate approval for permanent deletion.

## Implementation defaults

Use **C# with WPF on a supported .NET LTS release**, with MVVM, unless existing code establishes a viable Windows-native stack. Confirm the Windows build and CPU architecture of the target PC when available. Produce a reproducible personal-use Windows package and build instructions. Use local persistence for preferences, captures, and the operation journal. Keep the app offline-capable with no account, cloud dependency, or telemetry. Use documented Windows APIs or native tools for each OS integration and verify their prerequisites, user scope, and failure behavior. Evaluate Intel PresentMon for frame capture and verify it on the target PC before committing to metric coverage.

Keep UI and operating-system actions separate. Model each proposed change as a typed record with the target, scope, preconditions, anticipated effect, recovery policy, and approval state. Represent file targets with enough identity information to detect replacement between approval and execution. Journal intent and recovery data before applying a change and record the verified result afterward. Revalidate each action at execution, serialize overlapping mutations, and reconcile interrupted work from observed state. Require separate consent for a permanent-delete action even inside a batch. If a file cannot be recycled, skip it unless an explicit permanent-delete action is approved. If a required restore point fails, keep dependent changes paused until the user skips or explicitly authorizes them. Respect managed Windows settings and preserve Windows security protections.

For cross-volume moves, verify the destination before attempting source removal. For duplicates, verify contents and check for hard links before counting space or suggesting cleanup. For gaming profile recovery, store baseline and applied values, restore only when safe, and make conflicts visible. Report measured values, estimates, missing data, and verification limits accurately.

## Localization

Configure English (`en`) and Spanish (`es`). Use stable semantic resource keys, localized date and number formatting, parity checks, and locale-aware layout verification. Use the keys below as the initial seed and extend both locales for each added screen, dialog, error, and notification.

| Key | English (`en`) | Spanish (`es`) |
| --- | --- | --- |
| `nav.dashboard` | Dashboard | Panel principal |
| `nav.storage` | Storage | Almacenamiento |
| `nav.startup` | Startup | Inicio de Windows |
| `nav.settings` | Windows settings | Configuración de Windows |
| `nav.apps` | Apps and features | Aplicaciones y características |
| `nav.monitor` | Resource monitor | Monitor de recursos |
| `nav.gaming` | Gaming | Juegos |
| `nav.history` | History | Historial |
| `storage.scan.start` | Scan drive | Analizar unidad |
| `storage.scan.partial` | Some locations could not be scanned. | No se pudieron analizar algunas ubicaciones. |
| `storage.files.large` | Large files | Archivos grandes |
| `storage.files.duplicates` | Duplicate files | Archivos duplicados |
| `optimization.preview.title` | Review changes | Revisar cambios |
| `optimization.apply.selected` | Apply selected changes | Aplicar cambios seleccionados |
| `cleanup.recycle` | Send to Recycle Bin | Enviar a la Papelera de reciclaje |
| `cleanup.delete.confirm` | Permanently delete selected items | Eliminar definitivamente los elementos seleccionados |
| `history.undo.action` | Undo change | Deshacer cambio |
| `history.undo.run` | Undo reversible changes | Deshacer los cambios reversibles |
| `recovery.restorePoint.unavailable` | A restore point could not be created. | No se pudo crear un punto de restauración. |
| `monitor.metric.unavailable` | Metric unavailable | Métrica no disponible |
| `gaming.capture.compare` | Compare captures | Comparar capturas |

## Milestones and deliverables

1. **M1 — Storage analysis and reviewed cleanup.** Deliver a runnable bilingual dashboard, drive and folder analysis, category breakdown, large and duplicate file review, manual recommendations, selective batches, one-click preview, Recycle Bin cleanup, separately confirmed permanent deletion, and local history with supported undo. Verify AC-01 and AC-02 and the applicable parts of AC-07 using disposable test data.
2. **M2 — Storage management.** Add verified cross-drive moves and Storage Sense controls. Verify AC-03.
3. **M3 — Startup, Windows settings, and installed apps.** Add startup and settings controls, native uninstall and optional-feature integration, restore points for designated changes, and recovery checks. Verify AC-04.
4. **M4 — Diagnostics.** Add live dashboard metrics, process attribution where available, compact monitor, and configurable alerts. Verify AC-05.
5. **M5 — Gaming.** Add resource metrics, reversible profiles, and comparable FPS and frame-time captures. Verify AC-06.
6. **M6 — Release.** Package a build for the target architecture, provide local build and launch instructions, run the complete SRS acceptance suite, and document verified Windows versions, unsupported operations, and recovery behavior.

After each milestone, report what runs, covered SRS IDs, test commands and results, and Windows-specific checks still pending. Use a disposable fixture, test account, or VM for destructive and system-changing integration checks. Run what the environment supports, record what needs a representative Windows 11 machine, and continue independent work where possible. Finish with a runnable build, source, and the acceptance evidence.