<p align="center">
  <img alt="TaskChoir" src="docs/mark.png" width="72">
</p>

<h1 align="center">TaskChoir</h1>
<p align="center"><strong>在一个 Windows 桌面窗口里，让多个 Agent 分工、互审并汇总同一项任务。</strong></p>
<p align="center">
  <a href="https://github.com/Qlty1225/TaskChoir/releases/latest">下载 Windows x64 版</a> ·
  <a href="README.en.md">English</a> ·
  <a href="README.zh-CN.md">中文操作指南</a> ·
  <a href="docs/connections.md">接入说明</a> ·
  <a href="examples">团队模板</a>
</p>

## 项目解决什么问题

修复一个缺陷时，你可能希望一个 Agent 定位根因，另一个复现问题，第三个补回归测试。TaskChoir 让它们在同一份任务说明上协作，省去在多个窗口间复制背景和转发答复的步骤。你可以逐项检查每位成员的结论，决定哪些结果进入下一轮。

![TaskChoir 协作台，三位成员分别负责后端开发、代码审查和测试](docs/workspace.zh.png)

*截图使用三个测试配置。图中选择了交叉复核且未指定汇总者，预计调用 6 次。*

## 主要功能

| 协作方式 | 成员能看到什么 | 适合的任务 |
| --- | --- | --- |
| 并行分工 | 共同任务和自己的分工 | 分别检查功能、性能和测试覆盖 |
| 交叉复核 | 先独立作答，再分别核对第一轮的全部答复 | 相互检查补丁和回归测试 |
| 顺序接力 | 共同任务和排在自己之前的全部成果 | 定义接口 → 提出实现 → 编写测试 |

- **控制分工和调用次数**　每项任务可选 1 至 6 位成员。可调并发上限、接力顺序和最终汇总者。交叉复核与顺序接力至少需要两位成员。
- **连接自己的工具**　搜索编程客户端、模型 API、托管平台和本地服务。可为同一个模型建立多个成员，分别设置角色和默认分工。
- **处理单个步骤**　可停止一项或整个任务，单独重试失败或取消的步骤。上游成功后可继续尚未发送的依赖步骤。
- **复用结果**　并排查看答复，勾选部分结果带入新草稿，搜索本机记录，导出 Markdown 或文本，保存和分享团队模板。界面可切换简体中文和英文。

## 可以接入哪些 AI

「成员与连接」→「添加成员」提供 **56 个接入选项**。数量包含地区和协议版本，以及通用入口。下面列出常用选项，完整清单、认证方式和官方文档见[接入指南](docs/connections.md)。

| 分类 | 接入示例 |
| --- | --- |
| 编程工具 | Codex CLI、DeepSeek Harness、Claude Code、Gemini CLI、GitHub Copilot CLI、Cursor CLI、OpenCode、Qwen Code、Kimi Code、Kilo Code |
| 国内模型 | DeepSeek、通义千问、豆包、Kimi、智谱 GLM、MiniMax、腾讯混元、百度文心、讯飞星火、阶跃星辰、小米 MiMo、百川、零一万物 |
| 国际模型 | OpenAI GPT、Anthropic Claude、Google Gemini、Grok、Perplexity、Mistral、Cohere，以及部分模型的国际接口 |
| 模型平台 | OpenRouter、硅基流动、Azure OpenAI、Amazon Bedrock、Groq、Hugging Face、NVIDIA NIM 等 |
| 本地模型 | Ollama、LM Studio、llama.cpp、vLLM，可用于已加载的 Llama、Gemma 等模型 |
| 自定义接口 | Chat Completions、Responses、Messages，另可在编程工具中添加通用 ACP 服务 |

<details>
<summary>查看模型与编程工具选择器</summary>

![可按名称和分类搜索接入方式](docs/providers.zh.png)

</details>

真实调用需要已配置的客户端或 API 权限。只接入文本交互，程序不会代替用户注册账号、购买额度或登录网页。

## 安装方法

1. 在 **Windows x64** 上打开 [GitHub Releases](https://github.com/Qlty1225/TaskChoir/releases/latest)，下载名称以 `-win-x64.zip` 结尾的文件。v1.0.0 的文件名为 `TaskChoir-1.0.0-win-x64.zip`。
2. 解压 ZIP，打开其中的 `TaskChoir` 文件夹，双击 **TaskChoir.exe**。程序自带 .NET 运行库，无需另装 SDK、启动网页服务或打开浏览器。
3. 左下角显示当前语言。点击「English」或「简体中文」可展开语言列表，勾号表示当前选择。也可以在「偏好设置」中切换，下次启动会保留选择。
4. 首次试用可直接点击右上角的「本地示例」→「运行本地示例」。这一步只运行内置的分页测试，无需注册、联网或填写密钥。

Windows 程序尚未做数字签名。可在下载目录用 PowerShell 运行下列命令，将结果和发布页的同名 `.sha256` 文件核对。

```powershell
Get-FileHash -Algorithm SHA256 .\TaskChoir-1.0.0-win-x64.zip
```

## 使用方法

以开发工程师与测试工程师共同修复分页错误为例。

1. 在「成员与连接」中配置两个不同的成员。例如，选择已登录的 Codex CLI 和 DeepSeek Harness，或填写能访问的 API 模型。详见[接入说明](docs/connections.md)。
2. 在「协作台」输入「修复 C# 分页查询。每页 20 条时，第二页有 19 条重复。请给出最小补丁和回归测试。」也可以用「添加文本」附上相关代码。任务和附件合计最多 64,000 个字符。
3. 勾选两位成员，分别指定「复现错误并给出最小补丁」和「检查补丁，编写边界测试」。选择「交叉复核」，并发上限设为 2，在「最终汇总」选择第一位成员。
4. 点击「开始协作」，检查接收方、工作目录和预计调用次数，再点「确认发送」。本例包含 2 次独立作答、2 次复核和 1 次汇总，共 **5 次调用**。
5. 对照原始答复和汇总。勾选有用的答复后点击「带入下一轮」，可先编辑草稿再发送，也可直接「导出」本轮报告。

也可在「团队预设」中导入[开发与测试双人复核模板](examples/bug-fix.zh.choir.json)，将两个角色分别绑定到本机成员。导入模板不会发送任务。

## 输入输出示例

切换到简体中文，选择「本地示例」→「运行本地示例」。下列输入和结果可以在没有模型账号的电脑上复现。

```text
开发任务 · 修复 C# 分页查询
任务 ID 从 1 到 45，按升序排列，页码从 1 开始。
int pageSize = 20;
var rows = tasks.Skip(page - 1).Take(pageSize);
第 2 页出现了第 1 页的记录。
请复现问题，给出最小补丁并验证分页边界。
```

| 本地工具 | 实际结果 |
| --- | --- |
| 问题复现 | 首页返回 ID 1–20，第二页返回 ID 2–21，重复了 19 条 |
| 代码修复 | 第二页应跳过 20 条记录，修复后返回 ID 21–40 |
| 回归测试 | 4/4 通过，覆盖首页、第二页、末页（ID 41–45）和空列表 |

修复建议将页码差值乘以每页条数。

```csharp
var rows = tasks.Skip((page - 1) * pageSize).Take(pageSize);
```

![分页示例输出，包含代码修复、问题复现和回归测试](docs/offline.zh.png)

把 `pageSize` 从 `20` 改为 `10` 后再运行，重复数会降为 9，修复后的第二页会变成 ID 11–20。内置练习支持每页 2 至 22 条。更改其余内容后，会切换为行动项、风险和数字提取。程序不会执行输入的代码。要分析自己的程序，请在「我的 Agent」中配置真实成员。

## 更改任务记录保存位置

打开「偏好设置」→「任务记录保存位置」→「更改位置」，浏览选择或输入已有文件夹，点击「确认切换」。切换后只显示该目录中的任务记录。需要带上已有记录时，勾选「复制当前的记录」。原文件会保留，遇到同名但内容不同的记录时会停止复制。点击「恢复默认」可切回默认目录。

## 数据和使用范围

- 同时运行一项任务。每个步骤发起独立请求，完成后显示文本。成员和角色由你指定。当前版本面向分析与评审，不会自动合并代码或修改项目文件。
- 任务、答复、路径和分工在记录目录以明文保存，默认目录为 `%LOCALAPPDATA%\TaskChoir\History`。使用共享或同步目录时请注意隐私。连接配置与预设留在本机，已保存的 API 密钥使用 Windows 当前用户的数据保护功能加密。
- 文本附件会并入共同任务，复核、接力和汇总还会把前序答复交给其他成员。本机程序保留自身权限。外部服务可能计费，停止请求不能保证远端立即停止计费。
- 自动测试使用独立的 CLI 和 ACP 测试进程及模拟 API 响应。实际登录、额度和客户端版本需在各自环境中确认。详见[测试范围](docs/connections.md#what-was-tested)与[安全说明](SECURITY.md)。

## 从源码运行

在 Windows 安装 .NET 10 SDK，在项目根目录执行以下命令。

```powershell
dotnet run --project TaskChoir.Tests -c Release
dotnet run --project TaskChoir -c Release
```

使用 PowerShell 7 运行 `pwsh -File tools/release.ps1` 可构建 Windows x64 发行包、执行解压自检并生成 SHA-256 校验文件。更多信息见[贡献指南](CONTRIBUTING.md)和[版本记录](CHANGELOG.md)。

## 许可证

TaskChoir 采用 [MIT 许可证](LICENSE)。发行包另附 .NET 运行库许可及第三方声明。本项目使用 AI 辅助开发，与所列服务商没有隶属关系。
