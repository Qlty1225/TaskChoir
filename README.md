<p align="center">
  <img alt="TaskChoir" src="docs/mark.png" width="72">
</p>

<h1 align="center">TaskChoir</h1>
<p align="center"><strong>Give one task to a team of agents. Decide what they share.</strong></p>
<p align="center">
  <a href="https://github.com/Qlty1225/TaskChoir/releases/latest">Download for Windows x64</a> ·
  <a href="README.zh-CN.md">简体中文</a> ·
  <a href="docs/connections.md">Connect an agent</a> ·
  <a href="examples">Team templates</a>
</p>

TaskChoir is a native Windows desktop app for running up to six agents on one brief. Assign different roles, control concurrency, compare answers side by side, and carry selected results into another round. Any configured agent can write the final synthesis. You can also keep just the independent answers.

![Peer review with three example roles in the native desktop app](docs/workspace.png)

*The screenshot uses three local test profiles to illustrate the workflow.*

## Try it in a minute

1. Download the ZIP from [Releases](https://github.com/Qlty1225/TaskChoir/releases/latest) and extract the folder. The Windows x64 build includes its .NET runtime.
2. Open **TaskChoir.exe**. Choose **Offline demo** in the top right, then **Run offline**.
3. Compare actions, risks and numbers extracted from the same meeting notes. Click **Use next** on just the results you want. **Next round** opens an editable draft.
4. For a live session, open **Connections** and set up your own tools or API keys. Review the recipients and permissions before sending.

The offline tools use local text rules. They need no model, account, browser, or network access. The desktop app starts no web server. This preview is unsigned. A SHA-256 checksum is published with the ZIP.

<details>
<summary>See the offline results</summary>

![Offline analysis of one set of meeting notes](docs/offline.png)

</details>

## Three ways to work

| Workflow | What each agent sees | Example with three agents |
| --- | --- | --- |
| Parallel | The shared brief and its own role | Three independent analyses |
| Peer review | Independent first pass, then every first-round answer | Three answers plus three reviews |
| Relay | The brief and all earlier contributions, in order | Research → drafting → verification |

An optional synthesis adds one call. You choose the member, including someone who already worked on the task. Review and synthesis wait for their inputs. If a dependency fails, its downstream steps are skipped. Retry that step to resume eligible work without repeating successful calls. You can also stop one member or the entire run.

**Try a concrete task.** Give an analyst and a critic a proposed release plan. Ask one to estimate effort and the other to identify failure modes. Choose **Peer review**, set concurrency to two, and assign the analyst to synthesize. That makes five calls. Inspect each one before using the conclusion.

## Bring your own agents

| Connection | Setup |
| --- | --- |
| Codex CLI, Claude Code | Choose a local executable and sign in through its own client |
| DeepSeek Harness, other ACP servers | Select a trusted executable or the Harness launcher |
| Gemini, Grok, DeepSeek, OpenAI | Supply a model ID and your provider key |
| Local models and compatible servers | Enter a complete Chat Completions endpoint |

See the [adapter guide and testing boundaries](docs/connections.md). A configured profile is not proof of successful authentication or remaining quota. Model providers can charge for live requests.

## Share a workflow

Save your team, then export a `.choir.json` file from **Teams**. It contains the workflow, role instructions, concurrency limit and optional synthesizer position. It excludes connection settings, session text, local agent IDs and paths. Review the role text itself before sharing.

Import a [launch review](examples/launch-review.choir.json), [code review](examples/code-audit.choir.json) or [editorial relay](examples/editorial-relay.choir.json). Assign each role to a different configured profile. Importing never sends a prompt.

## Data and limits

- TaskChoir stores session history, paths, drafts submitted for execution and role descriptions as local plain text under `%LOCALAPPDATA%\TaskChoir`. Saved API keys are encrypted for the current Windows user. The app has no usage analytics.
- Text attachments are inserted into the brief. Every selected member receives the shared text. Reviews, relays and synthesis also forward earlier answers. Local tools can have their own file, tool and network permissions.
- Only one session runs at a time, with up to six concurrent calls. Each step receives a fresh request. There is no permanent group chat or unattended retry.
- Completed text is shown per step. The current build targets analysis, review and planning. It does not merge edits or grant write permissions. Confirm the output before relying on it.
- Removing local history does not delete provider records. Stopping a request may not stop a remote job or its billing.

## Build on Windows

Use the .NET 10 SDK. The app and its test runner have no external NuGet library dependencies. The tests create isolated local fixtures and never need paid model calls.

```powershell
dotnet run --project TaskChoir.Tests -c Release
dotnet run --project TaskChoir -c Release
```

Run `pwsh -File tools/release.ps1` to publish a Windows x64 bundle, verify the unpacked executable and write a SHA-256 file. Running `TaskChoir.exe --verify` performs a hidden offline check with temporary data. Exit code zero indicates success.

See [contribution notes](https://github.com/Qlty1225/TaskChoir/blob/main/CONTRIBUTING.md) and [responsible reporting](https://github.com/Qlty1225/TaskChoir/blob/main/SECURITY.md). TaskChoir is an independent project built with AI assistance. Provider names identify integrations and do not imply endorsement.
