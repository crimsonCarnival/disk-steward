# Disk Steward performance audit and overhaul prompt

You are working in the Disk Steward repository. Audit and improve the Windows desktop app and any shared Core or CLI paths that materially contribute to resource use. The goal is to use as little CPU, memory, disk I/O, and background activity as practical while preserving functionality, safety, and responsiveness. Start by measuring the current build. Then implement and verify the changes with the largest measured benefit.

## Starting observation

Measured on **December 20, 2026 at 11:15 p.m. local time** using the running Release desktop executable at `dist/disk-steward/desktop/DiskSteward.exe`. Windows build 26300, 12 logical processors. The process had been running for roughly three minutes. This was a 30.5-second observation with 31 samples spaced about one second apart.

| Metric | Approximate baseline |
| --- | --- |
| CPU time | 0.438 CPU seconds in 30.5 seconds |
| Average CPU | 0.12% of total logical CPU capacity, or 1.43% of one logical processor |
| Highest one-second CPU sample | 4.66% of one logical processor |
| Working set | 242.3 MiB average (240.7–244.4 MiB) |
| Private memory | 172.7 MiB average (171.1–175.0 MiB) |
| Threads and handles | 15 → 13 threads, 1,171 → 1,165 handles |
| Disk I/O | Process I/O counters were unavailable in this capture |

The app was left untouched during sampling. The selected page, minimized or visible state, and individual background activities were not independently verified. The counters cover the desktop process only.

Use this as an approximate reference from one running process. Establish a fresh, controlled baseline on your test machine before judging improvements.

## What to measure

Use Release builds and compare the same machine, power mode, display configuration, runtime, test data, and app state. Record the machine and Windows build, runtime version, commit or working tree, app settings, window state, and what was visible. Use isolated temporary data and store benchmark output outside the scan roots.

| Scenario | Measure |
| --- | --- |
| Launch and first usable window | Startup time, first input response, memory at steady state, and work begun before the window becomes usable |
| Dashboard idle with default settings | Process CPU time, logical-processor equivalent and machine-normalized CPU, private bytes, working set, memory drift, handles, threads, allocations, GC, and wakeups or I/O when available |
| Idle on another page, minimized app, and widget-only | The same counters, plus which monitoring or background features continue running |
| Page switches and repeated navigation | Input latency, dispatcher delays, whether timers or subscriptions accumulate, and retained memory after repeated visits |
| Folder and drive scans, AI Files, Developer, and duplicate detection | Time, peak memory, allocations, bytes or files per second, cancellation latency, and accuracy |
| Cleanup preview, Recycle Bin, and History | Time to first feedback, responsiveness while work is running, cancellation behavior, and memory for large result sets |

After a warm-up period, sample idle at one-second intervals for at least two minutes and repeat representative runs. Report medians and ranges. For interaction latency, report p50 and p95 when you have enough samples. Track process CPU as CPU seconds divided by elapsed seconds. Divide by the number of active logical processors for machine-normalized CPU. Distinguish private committed memory from resident working set, and process I/O counters from physical disk I/O. Record which metrics are unavailable.

## Where to investigate first

- Startup in `App.xaml.cs` and page loading in `MainWindow`. Check for disk or registry work on the UI thread and data loaded before a page needs it.
- Timers and monitoring in `MonitorViewModel`, `TasksPage`, game-session watching, and the widget. Check for duplicate sampling, unnecessary refreshes while pages are hidden, and callbacks that keep objects alive. Keep enabled alerts and active game-session restoration correct.
- Scans in `DriveScanner`, `FolderMap`, duplicate detection, and AI tool totals. Look for repeated enumeration, allocations proportional to unneeded results, and excessive dispatcher updates. Separate aggregate-only work from requests that need individual file rows.
- WPF lists, treemaps, and charts. Verify virtualization with realistic result counts. Look for layout churn, one-by-one notifications, heavyweight visual trees, and rebuilding whole views for small changes.
- History, settings, resource images, and background handles. Check for repeated disk reads, image decoding larger than the displayed size, and undisposed resources.

## Guardrails

- Keep existing user-facing features, English and Spanish, keyboard navigation, accessibility, CLI behavior, and responsiveness. Preserve correct results, snapshots, history, and undo.
- Keep path protections, Windows link and junction checks, elevation restrictions, confirmation steps, cancellation, and the safeguards around file changes intact.
- Use temporary fixtures for write and cleanup tests. Avoid modifying live Windows settings or personal data during the audit.
- Prefer eliminating redundant work or deferring work until it is needed. Bound concurrency and memory. Avoid forced GC, CPU pinning, or changing benchmark conditions to make numbers look better.
- Treat this as an implementation task. Make and test improvements, and document any larger changes you leave out and why.

## Deliverables

1. A repeatable measurement script or runbook, plus the raw baseline and after-change measurements.
2. A ranked list of bottlenecks with the profiling evidence for each one.
3. The implemented changes and a before/after table showing absolute values, percentage changes, variability, and any tradeoffs. Separate verified gains from hypotheses.
4. Release build results, test results, and checks for scan accuracy, cancellation, review feedback, and undo. Note limitations and the next highest-value improvements.
