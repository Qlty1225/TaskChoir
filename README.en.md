<p align="center">
  <img alt="TaskChoir" src="docs/mark.png" width="72">
</p>

<h1 align="center">TaskChoir</h1>
<p align="center"><strong>Give one task to a team of agents. Decide what they share.</strong></p>
<p align="center">
  <a href="https://github.com/Qlty1225/TaskChoir/releases/latest">Download for Windows x64</a> ·
  <a href="README.md">简体中文</a> ·
  <a href="docs/connections.md">Connect an agent</a> ·
  <a href="examples">Team templates</a>
</p>

TaskChoir brings up to six agents into a native Windows desktop window. Write the brief once, assign roles and compare answers without copying text between separate clients. You decide which results to carry into another round and who, if anyone, writes the final synthesis.

![Peer review with three example roles in the native desktop app](docs/workspace.png)

*The screenshot uses three local test profiles to illustrate the workflow.*

## Try it in a minute

1. Download the ZIP from [Releases](https://github.com/Qlty1225/TaskChoir/releases/latest) and extract the folder. The Windows x64 build includes its .NET runtime.
2. Open **TaskChoir.exe**. The lower-left selector shows the current language. Click it to choose **English** or **简体中文**. The app remembers your selection. Choose **Offline demo** in the top right, then **Run offline**.
3. Compare the proposed C# patch, bug reproduction and regression checks. Click **Use next** on just the results you want. **Next round** opens an editable draft.
4. For a live session, open **Connections** and set up your own tools or API keys. Review the recipients and permissions before sending.

The offline demo runs a built-in pagination exercise. They need no model, account, browser, or network access. The desktop app starts no web server. The executable is unsigned. Compare the output of `Get-FileHash -Algorithm SHA256 .\TaskChoir-1.0.0-win-x64.zip` with the `.sha256` file on the v1.0.0 release page.

## Example input and output

In the English interface, run the built-in **Offline demo** with its original text.

```text
Development task · Fix C# pagination
Task IDs run from 1 to 45 in order. Pages start at 1.
int pageSize = 20;
var rows = tasks.Skip(page - 1).Take(pageSize);
Page 2 repeats records from page 1.
Reproduce the issue, propose a minimal patch and test the boundaries.
```

| Tool | Result |
| --- | --- |
| Reproduction | Pages 1 and 2 return IDs 1–20 and 2–21. They share 19 records. |
| Patch | `tasks.Skip((page - 1) * pageSize).Take(pageSize)` returns IDs 21–40 on page 2. |
| Regression tests | 4/4 checks pass for the first, second and last pages and an empty list. |

Change only `pageSize` to a value between 2 and 22. At 10, the overlap drops to 9 records and the corrected page returns IDs 11–20. Editing other text switches to offline action, risk and number extraction. The app runs only its built-in logic and never executes pasted source code.

<details>
<summary>See the offline results</summary>

![Patch, reproduction and regression tests for the C# pagination example](docs/offline.png)

</details>

## Three ways to work

| Workflow | What each agent sees | Example with three agents |
| --- | --- | --- |
| Parallel | The shared brief and its own role | Three independent analyses |
| Peer review | Independent first pass, then every first-round answer | Three answers plus three reviews |
| Relay | The brief and all earlier contributions, in order | Define an interface → propose a patch → write tests |

An optional synthesis adds one call. You choose the member, including someone who already worked on the task. Review and synthesis wait for their inputs. If a dependency fails, its downstream steps are skipped. Retry that step to resume eligible work without repeating successful calls. You can also stop one member or the entire run.

**Try a concrete task.** Ask a developer for a minimal fix and a tester for a regression case. Choose **Peer review**, set concurrency to two, and assign the developer to synthesize. That makes five calls. Inspect each one before using the conclusion.

## Bring your own agents

Open **Connections → Add agent** to search 56 connection options, including regional and protocol variants.

| Category | Examples |
| --- | --- |
| Coding clients | Codex, Claude Code, DeepSeek Harness, Gemini CLI, GitHub Copilot CLI, Cursor, OpenCode, Kimi Code, Qwen Code, Kilo Code |
| Model APIs | OpenAI GPT, Anthropic Claude, Gemini, Grok, Perplexity, Mistral, Cohere, DeepSeek, Qwen, Doubao, Kimi, GLM, MiniMax, MiMo |
| Hosting platforms | OpenRouter, SiliconFlow, Azure OpenAI, Amazon Bedrock, Groq, Hugging Face, NVIDIA NIM |
| Local servers | Ollama, LM Studio, llama.cpp, vLLM |
| Custom endpoints | Chat Completions, Responses, Messages and local ACP v1 servers |

![Search the connection catalog by name or category](docs/providers.png)

See the [adapter guide and testing boundaries](docs/connections.md). A configured profile is not proof of successful authentication or remaining quota. Model providers can charge for live requests.

## Share a workflow

Save your team, then export a `.choir.json` file from **Teams**. It contains the workflow, role instructions, concurrency limit and optional synthesizer position. It excludes connection settings, session text, local agent IDs and paths. Review the role text itself before sharing.

Import a [bug fix](examples/bug-fix.choir.json), [code review](examples/code-audit.choir.json) or [feature development relay](examples/feature-relay.choir.json). Assign each role to a different configured profile. Importing never sends a prompt.

## Data and limits

- Use **Settings → History folder → Change folder** to choose an existing folder. History lists only the sessions there. Copying current sessions is optional and preserves the originals. Select **Restore default** to return to `%LOCALAPPDATA%\TaskChoir\History`.
- Briefs, answers, paths and roles are stored as plain text. Choose a trusted private folder. Settings and API keys stay on this PC. Saved keys are encrypted for the current Windows user. The app has no usage analytics.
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

See [contribution notes](CONTRIBUTING.md), [release history](CHANGELOG.md) and [responsible reporting](SECURITY.md). TaskChoir is an independent project built with AI assistance. Provider names identify integrations and do not imply endorsement.

## License

TaskChoir is available under the [MIT License](LICENSE). Windows bundles include separate .NET runtime licenses and third-party notices.
