<p align="center">
  <img src="docs/mark.png" width="76" alt="TaskChoir">
</p>

<h1 align="center">TaskChoir</h1>

<p align="center">
  <strong>在 Windows 上把一个目标交给多个 AI Agent，随时查看进度、补充要求或接管。</strong>
</p>
<p align="center">
  <a href="https://github.com/Qlty1225/TaskChoir/releases/download/v1.0.7/TaskChoir-1.0.7-win-x64.zip"><strong>下载 v1.0.7 · Windows x64</strong></a>
  · <a href="https://github.com/Qlty1225/TaskChoir/releases/tag/v1.0.7">发布说明</a>
  · <a href="README.zh-CN.md">中文指南</a>
  · <a href="README.en.md">English</a>
  · <a href="docs/connections.md">接入指南</a>
  · <a href="LICENSE">MIT</a>
</p>

把 Codex、Claude Code、支持 ACP 的客户端、云端 API 和本地模型放在同一张协作台上。写一次任务说明，选出参与成员。主控负责拆解、分派和复核，你可以在发送前核对每个人会收到什么。

**v1.0.7 · 任务恢复与队列操作**　保存任务时，工作台会先记录调用编号，再启动客户端。写入失败时，尚未启动的请求会暂停。恢复目录后可单独补存，补存不会重发。长队列分页显示，停止时先通知正在执行的任务。[历史与故障摘要](README.zh-CN.md#历史与故障摘要)

**主控自动分派**　选好团队，点「开始协作 → 授权本次自动执行」。主控按目标分工，工作台直接调用对应成员，主控复核后汇总。需要逐步查看时，取消「分工后自动执行、复核与汇总」。[主控协作](README.zh-CN.md#交给主控) · [Coordinator](README.en.md#coordinator)

**从目标到交付**　可以让 Agent 画销量排名图，在任务里放大、修改或补图。选择「仅文字」或「直接出图」后可先核对提示。多份大表先显示预览，复制和导出保留完整答复。使用 DeepSeek Harness 时，发送前可以核对账户通道和推理档位。[生成图片](README.zh-CN.md#让-agent-直接出图) · [排版与失败恢复](README.zh-CN.md#排版阅读与失败恢复) · [更新记录](CHANGELOG.md)

![用三位示例成员核对免邮订单，右侧分别设置模型和推理强度](docs/workspace-goal-zh.png)

<p align="center"><sub>实际应用界面，使用模拟成员和示例任务。文档中的测试目录已缩写。</sub></p>

## 安装方法

1. 下载 [Windows x64 压缩包](https://github.com/Qlty1225/TaskChoir/releases/download/v1.0.7/TaskChoir-1.0.7-win-x64.zip)，解压，打开其中的 `TaskChoir.exe`。包内含 .NET 运行时。
2. 想先试用，点右上角 **本地示例 → 运行本地示例**。内置示例无需账号、密钥或网络。把 `pageSize` 从 20 改成 10，再看两页之间的重复记录如何从 19 条变成 9 条。
3. 要接入自己的 Agent，打开 **成员与连接 → 添加成员**，选择已安装的程序或配置 API。回到协作台，勾选成员，填写目标，确认发送范围。

<details>
<summary>校验下载文件</summary>

Windows 程序尚未数字签名。可在下载目录打开 PowerShell，运行下列命令，将结果与同一版本的 [SHA-256 校验文件](https://github.com/Qlty1225/TaskChoir/releases/download/v1.0.7/TaskChoir-1.0.7-win-x64.zip.sha256) 对照。

```powershell
Get-FileHash -Algorithm SHA256 .\TaskChoir-1.0.7-win-x64.zip
```

</details>

## 让主控分工

> 3 件商品，每件 40 元。运费 6 元，满 100 元免邮。请列出计算过程，给出最终应付金额。

新建任务选中两位以上成员时，默认使用主控协作。一位负责主控，其余是执行候选。主控可以只选需要的成员，独立工作可并行，有依赖的工作按顺序执行。

| 你做什么 | 这个订单示例里发生了什么 |
| --- | --- |
| 写下目标，点 **开始协作** 或 **交给主控** | 查看主控、候选成员和调用上限。授权本次自动执行后，常规转交无需再次确认。 |
| 核对分工 | 主控安排一位成员算小计，另一位根据小计判断运费。 |
| 点 **接管并补充** | 当前已发请求继续。可以只给运费步骤补一句“核对免邮门槛，标明金额单位”。保存后仍需确认转交。 |
| 查看结果 | 模拟首稿多算了 6 元运费。主控复核后安排一次返工，汇总得到 **3 × 40 + 0 = 120 元**。 |

该示例使用可重复的测试答复，共 6 次模拟调用。真实模型的计划、用量和结果会有差异。[查看主控配置](README.zh-CN.md#交给主控) · [查看补充要求](README.zh-CN.md#接管和补充要求)

<details>
<summary>展开查看分工调整和最终汇总</summary>

![选中一个未发出的步骤，并补充金额单位](docs/team-amend-zh.png)

![六步完成，返工一次，最终应付 120 元](docs/team-result-zh.png)

</details>

## 桌面助手

在主窗口按 **Ctrl+J** 打开置顶助手。可以一边看其他窗口，一边口述问题、框选画面，或查看团队正在进行的步骤。

<p align="center">
  <img src="docs/desk-answer-zh.png" width="300" alt="助手用圆圈指出示例工时表中超出计划的 8 小时">
  <img src="docs/team-live-zh.png" width="354" alt="查看主控规划进度、接管并输入补充要求">
</p>

- **说出问题**。普通听写只生成可编辑文字。语音对话另行授权，限定一个成员、两分钟内最多三次调用。每个问题说完后停顿，再单独说“请回答”。可以开启本机朗读。
- **看屏幕**。自己框选，先在本机预览和遮挡隐私。确认后向支持图片的成员发送这一帧。实时预览留在本机，语音对话只可在首问附上已核对的图片。
- **指出位置**。点击预览图标记关注点。对未遮挡选区，可在本机重新核对画面，短暂圈出位置。单步导航依赖目标应用的 Windows 控件支持，逐次确认后可翻页、聚焦、展开或收起控件、选择页签。
- **打断并接管**。点红色按钮或在应用内按 **Ctrl+.**，停止助手、请求取消当前团队调用并暂停队列。已提交的请求仍可能完成或计费。只想暂停后续分工时，使用 **接管并补充**。

语音识别需要对应的 Windows 语音组件和麦克风权限，可能听错口令。请以屏幕上的状态为准。[语音对话和朗读](README.zh-CN.md#语音对话和朗读) · [指向屏幕与单步导航](README.zh-CN.md#指向屏幕与单步导航)

## 按任务选择协作方式

| 想完成的事 | 入口 |
| --- | --- |
| 让几位成员独立作答、互审，或按顺序接力 | [手动分工](README.zh-CN.md#怎样协作) |
| 核对每一步的接收方、指令和转交材料 | [发送前检查](README.zh-CN.md#发送前先看指令) |
| 对比同一份项目的修改，按预设条件验收，再决定是否写回 | [项目验收](README.zh-CN.md#项目验收) · [离线演练](README.zh-CN.md#文件协作演练) |
| 变更需求，查看依赖，复用可保留的成果 | [需求版本](README.zh-CN.md#需求版本与局部重跑) · [项目变更](README.zh-CN.md#以当前项目为准变更需求) |
| 让下一次任务记住已确认的要求 | [项目纠错规则](README.zh-CN.md#项目纠错规则) |
| 核对请求模型、回报模型、重试、用量和等待情况 | [调用记录](README.zh-CN.md#核对调用和原生会话) |
| 预览 Word、Excel、PowerPoint 中的文字，导出成果 | [文件内容](README.zh-CN.md#审阅文件内容) · [Word、HTML、Markdown 和纯文本](README.zh-CN.md#导出可编辑的文档和独立网页) |

## 接入与隐私

**连接目录提供 56 个选项**，包括不同地区的接口、协议变体和自定义连接。一次任务可选 1 至 6 位参与成员。CLI 和 ACP 使用本机已安装的客户端。API 需要可用的服务地址、模型 ID 和相应权限。可使用 [连接清单](docs/connections.md) 查找支持的方式，或导入 [团队模板](examples)。

- **模型和推理**。在每位成员旁点「模型」调整本次选择。可用档位因协议、模型和账户而异。使用客户端默认时，实际型号和强度由客户端决定。接口没有回报的信息会保留为未知。
- **工作目录和记录目录**。按 `Ctrl+,` 打开偏好设置，两者可分别修改。队列中的任务保留原目录。项目验收使用独立副本。本机客户端仍有自身的文件权限，工作目录不提供安全隔离。
- **数据去向**。普通协作发送任务和所选文字。主控、复核、接力和汇总可能转交前序答复。项目验收发送明确选中的文件。桌面助手的图片需要另行确认。外部客户端和服务可能留存内容或产生费用。
- **本机记录**。普通任务可选明文、当前 Windows 账户加密或临时会话。项目验收使用加密记录或临时会话。导出文件不继承记录加密。桌面助手对话不写入 TaskChoir 历史，带回协作台的文字按新任务处理。

运行本机验收程序可能执行候选代码。请先核对程序、参数、权限和选中文件。详见 [安全与数据边界](SECURITY.md)。

## 常用快捷键

| 快捷键 | 操作 |
| --- | --- |
| `Ctrl+K` | 搜索功能和最近任务 |
| `Ctrl+M` | 在协作台打开语音输入，在助手中切换听写 |
| `Ctrl+Shift+Enter` | 从主控草稿直接核对交办范围 |
| `Ctrl+Shift+S` | 在桌面助手中框选屏幕区域 |
| `Ctrl+Alt+.` | 助手打开且全局快捷键注册成功时，从其他应用打断 |
| `F1` | 查看主窗口快捷键 |

## 从源码运行

在 Windows 上安装 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)，在仓库根目录运行下列命令。

```powershell
dotnet run --project TaskChoir -c Release
dotnet run --project TaskChoir.Tests -c Release
```

使用 PowerShell 7 运行 `pwsh -File tools/release.ps1 -CheckCollaboration` 可构建 Windows x64 自包含包、核对示例协作并验证解压后的程序。开发测试使用模拟成员，不需要真实 API 密钥。

[贡献与测试](CONTRIBUTING.md) · [更新记录](CHANGELOG.md) · [报告问题](https://github.com/Qlty1225/TaskChoir/issues) · [MIT 许可证](LICENSE)
