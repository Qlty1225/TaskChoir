# Working on TaskChoir

Thanks for trying the app. The most useful report describes a concrete task, how you assigned it, what each step did, and what you expected.

## Reproduce a problem

- Include the Windows build, TaskChoir version, interface language and adapter type.
- Share a small fictional brief. Replace prompts, client configuration, personal paths, API keys, tokens and session identifiers before posting.
- If the app won't open, run the noninteractive check from its folder in PowerShell.

```powershell
$check = Start-Process -FilePath .\TaskChoir.exe -ArgumentList '--verify' -WindowStyle Hidden -Wait -PassThru
$check.ExitCode
```

A zero exit code means the app loaded its resources, prepared the tray menu, ran the built-in C# pagination exercise and verified a cold and warm SQLite catalog in an isolated temporary folder.

## Focused checks

Run a specific check with `dotnet run --project TaskChoir.Tests -c Release -- <option>`. The regular offline suite is described below.

- `--check-resilience` covers failed pre-send writes, independent drafts, stopping and reordering the queue, lock contention, restored histories, images, split code and large tables. It uses isolated synthetic data and is included in the regular suite.
- When changing the history index, test a restored file with unchanged size and timestamp, an interrupted record with queued siblings, and both immediate and exclusive SQLite locks. An unavailable index must never authorize another call.

- `--check-direct` covers delegation and consent. `--check-takeover` checks the assistant progress display, paused dispatch, selected edits and the next approval.
- `--check-navigation` exercises a synthetic screen region and consent. `--check-navigation-native` uses a test window and supported Windows UI Automation controls.
- `--check-speech-files` uses local audio files and installed Windows speech components. It does not test a physical microphone or speakers.

- Run `--check-folders` to check independent working and history settings, disk loss, overrides and restart. An optional absolute directory is used only as the launch folder for two echo fixtures that report their current path and the ACP session path. The test store stays in the test sandbox.
- Run `--check-history` to exercise status migration, filtered pages, interruptions and damaged caches. `--bench-history` measures a full scan of 10,000 summaries with no matches. Each query batch binds up to 128 session IDs and releases its cursor before searching the original records.

- Run `--check-exercise` for the temporary file demo. It checks both languages, three subtotals, two fault modes and both revision settings. The desktop executable's `--verify` mode checks the threshold case without a configured agent.

- Run `--check-leader` for file assignment, scope enforcement, manual takeover, restart, the thirteen-call cap and the desktop workflow. `--check-verifier` also runs a five-call CLI fixture with a price and terms mismatch. The package check uses `tools/Test-LedEvidence.ps1` to replay its assignments, digests and 24 local assertions from `.led.json`. All fixture files and prompts are synthetic.
- Use `--check-memory` for local correction suggestions, `--check-arena` for same-input scoring and `--check-teams` for time-ordered team evaluation. `tools/Test-TeamEvidence.ps1` independently checks the synthetic proposals in `.teams.json`.

- Run `--check-project-versions` for three generations of real file edits with synthetic agents, queue conflicts, retained assertions, rollback and desktop review. `--check-verifier` also compiles a revised implementation against the original seven regression cases.

- `--check-verifier` needs Windows AppContainer and the Windows .NET Framework 4.x C# compiler. It runs a synthetic, isolated C# regression on the original, two CLI fixtures and a single correction. Packaging with `-CheckCollaboration` runs it and checks `.regression.json` with `tools/Test-RegressionEvidence.ps1`. The script recomputes the expected 28 cases and file hashes without executing anything from the evidence.

- `Core/ProjectFiles.cs`, `ProjectJudge.cs`, `ProjectRun.cs` and `ProjectWrite.cs` cover file scope, independent checks, execution and rollback. Run `dotnet run --project TaskChoir.Tests -c Release -- --check-project` in a local Windows environment with hard-link support. The fixture creates its own UTF-8 files and tests file sharing, revision limits, recovery, UI consent and undo.

- `Core/Coordination.cs`, `Core/DirectorPlan.cs` and `DirectorViews.cs` handle bounded planning and takeover. Run `dotnet run --project TaskChoir.Tests -c Release -- --check-director` to check dependency routing, manual approvals, interrupted records, the 13-step limit via a mock HTTP handler and both WPF languages.

## Project map

| Location | Responsibility |
| --- | --- |
| `TaskChoir/Core/Conductor.cs` | Stages, dependencies, concurrency, cancellation, retry and prompt boundaries |
| `TaskChoir/Core/CallWatch.cs`, `TaskChoir/Waiting.cs` | Per-call deadlines, progress signals, reminders and partial output |
| `TaskChoir/Core/TextLimits.cs`, `TaskChoir/TextMaterials.cs` | Complete reply limits, segment selection and digest-checked handoffs |
| `TaskChoir/Core/Store.cs` | Local settings, history, key protection and report export |
| `TaskChoir/Core/SessionQueue.cs`, `DesktopTray.cs` | FIFO scheduling, checkpoints, background work and exit |
| `TaskChoir/Core/UserFeedback.cs`, `FeedbackViews.cs` | Opt-in blind review, per-reply assessments and evidence bindings |
| `TaskChoir/Core/MemberProfiles.cs`, `PairHistory.cs`, `ProfileViews.cs` | On-demand aggregates, denominators and comparisons using only earlier decisions |
| `TaskChoir/Core/CorrectionRule.cs`, `RuleBook.cs`, `RuleFindings.cs`, `RuleViews.cs` | Project correction scope, local Windows protection, user-confirmed recurrence and explicit draft insertion |
| `TaskChoir/Core/RequirementVersion.cs`, `VersionAudit.cs`, `VersionViews.cs` | Saved requirements, excerpt dependencies, selective reruns and version comparisons |
| `TaskChoir/Core/HistoryCatalog.cs`, `HistoryIndex.cs`, `HistoryOrder.cs`, `AttemptPages.cs` | Optional Windows SQLite index, bounded fallback ordering, paged history and receipt queries |
| `TaskChoir/Core/FailureJournal.cs` | Rotating protected summaries without task identifiers |
| `TaskChoir/Core/PaginationDemo.cs` | Offline reproduction, patch and boundary checks for the C# example |
| `TaskChoir/Core/PageContract.cs`, `PageTrial.cs`, `TrialViews.cs` | Locked case definitions, simulated submissions, replay and comparison UI |
| `TaskChoir/Core/TeamFile.cs` | Versioned, portable role templates |
| `TaskChoir/Core/Providers.cs` | Provider directory, search and regional endpoint configuration |
| `TaskChoir/Adapters` | Local CLI, ACP and model API transports |
| `TaskChoir/Workbench.cs`, `Compose.cs`, `Results.cs` | WPF navigation, session editor and results |
| `TaskChoir.Tests` | Offline checks, subprocess fixtures and offscreen WPF renders |
| `tools/release.ps1` | Windows x64 packaging and verification |

For Windows development, use a .NET 10 SDK. Run `dotnet run --project TaskChoir.Tests -c Release`. Set `TASKCHOIR_SNAPSHOTS` to a temporary output directory to capture the interface with only test data. Inspect every candidate image, including inactive windows behind dialogs and read-only fields. Exclude any file listed in `exclude-paths.txt` and all real prompts, paths or session history.

The regular suite uses a controlled clock for long intervals and real WPF controls for changes, retries and fragment lookup. To exercise the former ten-minute cutoff with two real fixture processes, run `dotnet run --project TaskChoir.Tests -c Release -- --check-long-wait`. Allow about 613 seconds. The test uses the test executable as both clients.

Optional tests use generated data in fresh temporary directories.

- `dotnet run --project TaskChoir.Tests -c Release -- --check-collaboration` runs two CLI fixtures with the same prompt and separate copies of a synthetic C# bug. It compiles a clean program for the original and each allowed edit. The judge uses row positions to compute expected IDs and compares its output to the built-in checker. No worker code or user input is passed to the SDK. Package with `-CheckCollaboration` to save the JSON evidence beside the ZIP. It includes local test process IDs and timings.

- `dotnet run --project TaskChoir.Tests -c Release -- --check-versions` exercises selective reruns, approval boundaries and the WPF editor with synthetic data. Packaging with `-CheckCollaboration` also saves `.versions.json` and runs `tools/Test-VersionEvidence.ps1` to recompute the item subtotal, delivery, final totals, eight receipt bindings and the three text checks independently.
- `dotnet run --project TaskChoir.Tests -c Release -- --bench-history` measures empty, cold and warm WPF processes with 10,000 histories, including 200 Windows-protected files. The idle measurements precede forced collection. It checks page 400, decoded receipts and private and working-set deltas of at most 100 MB. After the warm launch measurements, it times an explicit profile scan and checks that all unrated replies remain unrated.
- `dotnet run --project TaskChoir.Tests -c Release -- --bench-cache` creates 65,553 small JSON files in a fresh sandbox. With the optional index disabled it checks the 1.5 MiB key payload limit, overflow behavior, tied timestamps and the oldest page. The regular suite exercises the same branches with a smaller limit.
- `dotnet run --project TaskChoir.Tests -c Release -- --check-models` verifies model and effort settings, adapter payloads, process arguments, receipts and queue isolation. Use `--check-directory` for local file selection, model directories and an actual 20-second timeout. These tests use local fixture clients and synthetic responses.
- `dotnet run --project TaskChoir.Tests -c Release -- --soak-minutes 60` exercises the WPF queue, checkpoints and two local fixture transports. Choose 1–1440 minutes. The host starts a cycle every 30 seconds for an hour, then every three minutes. Odd cycles run explicit Codex and ACP model selections, even cycles use defaults and every queued follow-up uses defaults. Samples report host and client memory separately in bytes. A client that exits before sampling has a missing measurement. Inspect the time series before drawing conclusions about growth. A short run only describes the interval tested.

For one exported soak log in PowerShell 7, use `./tools/Measure-QueueSoak.ps1 -Log ./soak.log -MinimumMinutes 60 | ConvertTo-Json -Depth 8`. It checks cycle order, session and receipt counts, duration and completion markers. It keeps missing client samples separate. For a stopped run use `-AllowPartial`. Review the reported sampling gaps and intervals. A slope alone cannot identify a leak.

For an isolated local package use `pwsh -File tools/release.ps1 -OutputDirectory artifacts/local`. The script tests, unpacks and runs `--verify` before writing the ZIP and checksum. Only `-ReplaceRootExe` also replaces the executable at the repository root.

When proposing an adapter, identify its transport, show how the user can see the destination before sending, and include cases for cancellation, bad responses and partial results. Avoid unattended model calls. Keep both Chinese and English labels usable at laptop screen sizes.

TaskChoir is distributed under the [MIT License](LICENSE). Release bundles also include the runtime licenses and third-party notices.
