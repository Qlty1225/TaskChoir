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

A zero exit code means the app loaded its resources, ran the built-in C# pagination exercise and read the resulting record in an isolated temporary folder.

## Project map

| Location | Responsibility |
| --- | --- |
| `TaskChoir/Core/Conductor.cs` | Stages, dependencies, concurrency, cancellation, retry and prompt boundaries |
| `TaskChoir/Core/Store.cs` | Local settings, history, key protection and report export |
| `TaskChoir/Core/PaginationDemo.cs` | Offline reproduction, patch and boundary checks for the C# example |
| `TaskChoir/Core/TeamFile.cs` | Versioned, portable role templates |
| `TaskChoir/Core/Providers.cs` | Provider directory, search and regional endpoint configuration |
| `TaskChoir/Adapters` | Local CLI, ACP and model API transports |
| `TaskChoir/Workbench.cs`, `Compose.cs`, `Results.cs` | WPF navigation, session editor and results |
| `TaskChoir.Tests` | Offline checks, subprocess fixtures and offscreen WPF renders |
| `tools/release.ps1` | Windows x64 packaging and verification |

For Windows development, use a .NET 10 SDK. Run `dotnet run --project TaskChoir.Tests -c Release`. Set `TASKCHOIR_SNAPSHOTS` to a temporary output directory to capture the interface with only test data. Do not commit personal session history or screenshots of real prompts.

When proposing an adapter, identify its transport, show how the user can see the destination before sending, and include cases for cancellation, bad responses and partial results. Avoid unattended model calls. Keep both Chinese and English labels usable at laptop screen sizes.

TaskChoir is distributed under the [MIT License](LICENSE). Release bundles also include the runtime licenses and third-party notices.
