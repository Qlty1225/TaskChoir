# 成员接入 / Agent connections

[中文概览](../README.md) · [English overview](../README.en.md) · [操作指南](../README.zh-CN.md)

进入「成员与连接」→「添加成员」，按名称搜索或选择分类。目录有 56 个接入选项，包含不同地域、协议和通用入口。相同服务可以添加多次，给不同模型或分工取不同名称。

1. 选择编程客户端时，指定已登录的本机程序。选择 API 时，填写账户可用的模型 ID，再填写密钥或设置下表中的环境变量。
2. 「已配置」表示输入完整。保存不会测试账户或发送任务。已保存的密钥优先于环境变量。更换接口地址后需要重新录入保存的密钥。
3. 回到「协作台」勾选成员。点击「开始协作」核对接收方和预计调用次数，确认后才发送。常规协作以文本为主。桌面助手另可向支持图片的成员发送经你确认的单帧画面。服务商可能收取费用。

Open **Connections → Add agent** and search by provider, tool or category. The 56 options include regional endpoints, protocol variants and generic connectors. Each profile has its own name, role and model settings. For cloud APIs, use a model ID enabled on your account. Saved keys take priority over the variables listed below. Saving a profile never initiates a request. Review recipients and the number of calls before confirming a live task. The desktop assistant can also send a reviewed still image to a supported agent. Provider charges may apply.

![接入方式选择器 / Connection picker](providers.zh.png)

直接点「浏览本机程序」可选择已安装的客户端。文件名只用于预选接入方式，保存前请核对来源和路径。其他 EXE 需支持 ACP v1。自定义 CMD 和模型权重文件不能作为通用客户端运行。

## 读取型号 / Listing models

在连接编辑器或协作台成员的「模型」中主动选择读取，核对程序与工作目录或完整的 GET 地址，再点「确认读取」。可随时停止。读取不会发送任务、附件或分工。列表仅供选择，不能保证所列型号支持当前任务、推理档位或账户权限。

- [Codex app-server](https://developers.openai.com/codex/app-server/) 使用 `model/list`，按页读取可见型号与支持的推理档位，不开启任务线程。
- [ACP 会话选项](https://agentclientprotocol.com/protocol/v1/session-config-options) 由已安装客户端提供。客户端会创建空会话，可能读取工作目录、联网或保留会话。列表可按型号或显示名筛选。要确认另一型号支持哪些档位，先选定它，再次读取并核对空会话中要切换的型号。只有客户端列出的值才会用于这次会话切换。实际发送任务时会重新核对指定档位。
- API 查询会使用配置的凭据。支持 [OpenAI](https://developers.openai.com/api/reference/resources/models/methods/list)、[Gemini](https://ai.google.dev/gemini-api/docs/openai)、[Grok](https://docs.grok.com/developers/advanced-api-usage/regions)、[Anthropic](https://platform.claude.com/docs/en/api/models/list)、[DeepSeek](https://api-docs.deepseek.com/api/list-models/)、[Kimi 国内](https://platform.kimi.com/docs/api/list-models)、[Kimi 国际](https://platform.kimi.ai/docs/api/list-models)。本机和自定义服务需在同一地址前缀下提供兼容的 `/v1/models`，例如 [LM Studio](https://lmstudio.ai/docs/developer/openai-compat/models)。仅取一次 GET 返回的列表，不自动跟随重定向或翻页。
- 目录读取限时 20 秒，最多保留 2,048 个型号。适配器仅识别有限的档位值，遇到自定义值可沿用客户端默认值。手工输入和示例选项一直可用。列表不会落盘，明确保存的常用 ID 和任务选择会随设置或任务记录保存。

Choose **List client models** or **List API models** to review the destination. The lookup requires confirmation and carries no task content. Codex provides a paginated model list. An ACP client can retain an empty session. Select a model and read again to inspect levels specific to that model. API lists use one authenticated GET without redirects. You can cancel or enter an ID manually.

## 模型与推理 / Models and reasoning

「跟随默认」省略推理参数。模型 ID 可手填，CLI 与 ACP 可留空沿用客户端设置。保存常用型号不会启动客户端、检查账户或向服务请求模型列表。以下是工作台可发送的参数。服务端可按具体版本、模型和权限拒绝或更改设置。

| 接入方式 | 显式指定推理强度的方式 |
| --- | --- |
| [Codex CLI](https://learn.chatgpt.com/docs/developer-commands?surface=cli) | `--model` 与 `-c` 覆盖 [model_reasoning_effort](https://learn.chatgpt.com/docs/config-file/config-reference)。[示例型号](https://developers.openai.com/codex/models)可替换。 |
| [Claude Code](https://code.claude.com/docs/en/cli-reference) | `--model` 与 `--effort`。可填写版本 ID 或[客户端别名](https://code.claude.com/docs/en/model-config)。 |
| [ACP](https://agentclientprotocol.com/protocol/v1/session-config-options) 和 [DeepSeek Harness](https://github.com/deepseek-ai/deepseek-harness/blob/master/packages/acp/acp/README.md) | 未读取型号时，TaskChoir 为 Harness 提供常用档位 `off / low / high / max`。读取型号后，以对应型号的列表为准。先处理型号，再检查会话提供的 `thought_level` 选择器。若需要切换，发送 `session/set_config_option`。无法确认指定档位时，任务正文留在工作台。 |
| [OpenAI Responses](https://developers.openai.com/api/docs/guides/reasoning)、[Grok](https://docs.x.ai/docs/guides/reasoning) | `reasoning.effort` |
| [OpenAI Chat Completions](https://developers.openai.com/api/reference/resources/chat/subresources/completions/methods/create)、[Azure OpenAI](https://learn.microsoft.com/en-us/azure/foundry/openai/how-to/reasoning)、[Gemini 兼容接口](https://ai.google.dev/gemini-api/docs/openai) | `reasoning_effort`，可用值取决于模型。 |
| [DeepSeek API](https://api-docs.deepseek.com/guides/thinking_mode/) | 显式选择时启用 `thinking`，`reasoning_effort` 提供 low、high、max。型号可参考[官方目录](https://api-docs.deepseek.com/quick_start/pricing)。 |
| [Kimi 国内](https://platform.moonshot.cn/docs/api/chat) 与 [Kimi 国际](https://platform.kimi.ai/docs/api/chat) | 型号以 `kimi-k3` 开头时提供 `reasoning_effort` 的 low、high、max。 |
| [Anthropic Messages](https://platform.claude.com/docs/en/build-with-claude/effort) | `output_config.effort` |
| 自定义与本机服务 | 使用所选协议的对应字段。请先核对服务器是否实现该参数。其他尚未适配档位的预设仍可填写模型 ID。 |

The default sends no effort field. Access depends on the model, client version and account. An explicit ACP setting requires a matching session selection. Inspect the request, session configuration and returned values separately. Missing evidence stays unknown. The offline test switch `--check-models` uses test processes and HTTP fixtures.

## 编程工具 / Coding tools

先在原客户端安装、登录并启用对应能力。Codex 和 Claude Code 选择本机 EXE。其余具名 ACP 预设支持本机 EXE 或同名 CMD 启动器，应用自动附上表中参数。自行配置 ACP 时使用可信 EXE，固定参数每行一个，不要填入密钥。模型留空可沿用客户端选择。

Install and sign in through each client. Codex uses a read-only sandbox and Claude Code uses print mode with tools disabled. Named ACP launchers accept an EXE or the matching CMD with fixed arguments. For other ACP servers, choose a trusted EXE with one argument per line. ACP permission requests are declined. Previously granted permissions may still apply.

明文任务默认允许 Codex 和 Claude Code 保留原生会话。取消勾选、使用加密保存或临时会话时，工作台会分别加入 [Codex `--ephemeral`](https://developers.openai.com/codex/noninteractive/) 和 [Claude Code `--no-session-persistence`](https://code.claude.com/docs/en/cli-reference)。这两个开关不控制上游日志。查看[原生会话核对步骤](../README.zh-CN.md#核对调用和原生会话)。

Plain history permits native Codex and Claude Code sessions by default. Opting out or using encrypted or temporary history adds the nonpersistent flags above. Other clients control their own retention. A client may omit CLI sessions from its graphical history. [ACP session setup](https://agentclientprotocol.com/protocol/session-setup) and [config options](https://agentclientprotocol.com/protocol/session-config-options) can supply a session ID and selected model. TaskChoir distinguishes these settings from result metadata. For the two direct OpenAI endpoints, TaskChoir sends its local ID as [X-Client-Request-Id](https://developers.openai.com/api/reference/overview/) and records a returned request ID separately.

| 工具 / Client | 类型 / Mode | 程序 / Command |
| --- | --- | --- |
| [Codex CLI](https://developers.openai.com/codex/noninteractive/) | CLI | `codex` |
| [DeepSeek Harness](https://github.com/deepseek-ai/deepseek-harness/blob/master/packages/acp/acp/README.md) | ACP | `dsh --profile acp` |
| [Claude Code](https://code.claude.com/docs/en/headless) | CLI | `claude` |
| [Gemini CLI](https://geminicli.com/docs/cli/acp-mode/) | ACP | `gemini --acp` |
| [GitHub Copilot CLI](https://docs.github.com/en/copilot/reference/copilot-cli-reference/acp-server) | ACP | `copilot --acp --stdio` |
| [Cursor CLI](https://forum.cursor.com/t/cursor-is-now-available-in-jetbrains-ides/153584) | ACP | `agent acp` |
| [OpenCode](https://opencode.ai/docs/cli/acp) | ACP | `opencode acp` |
| [通义千问 Qwen Code](https://qwenlm.github.io/qwen-code-docs/en/users/configuration/settings/) | ACP | `qwen --acp` |
| [Kimi Code](https://moonshotai.github.io/kimi-cli/en/reference/kimi-command.html) | ACP | `kimi acp` |
| [Kilo Code](https://kilo.ai/docs/code-with-ai/platforms/cli-reference) | ACP | `kilo acp` |
| [其他 ACP 客户端 / Other ACP server](https://agentclientprotocol.com/protocol/prompt-turn) | ACP | EXE · ACP v1 |

## 国内模型 / China APIs

千问支持百炼业务空间 ID，留空使用公共域名。豆包使用火山方舟的模型 ID 或推理接入点 ID。星火使用 HTTP 接口对应的 API Password。不同地区的密钥分开设置。

| 服务与文档 / Provider | 接口 / Protocol | 可选环境变量 / Optional variable |
| --- | --- | --- |
| [DeepSeek 深度求索](https://api-docs.deepseek.com/api/create-chat-completion) | Chat Completions | `DEEPSEEK_API_KEY` |
| [通义千问 · 北京 / Qwen · Beijing](https://help.aliyun.com/zh/model-studio/compatibility-of-openai-with-dashscope) | Chat Completions | `DASHSCOPE_API_KEY` |
| [豆包 · 火山方舟 / Doubao · Ark](https://docs.volcengine.com/docs/ark/chat-api?lang=en) | Chat Completions | `ARK_API_KEY` |
| [Kimi · 国内 / Kimi · China](https://platform.moonshot.cn/docs/guide/start-using-kimi-api) | Chat Completions | `MOONSHOT_API_KEY` |
| [智谱 GLM / Zhipu GLM](https://docs.bigmodel.cn/cn/api/introduction) | Chat Completions | `ZHIPUAI_API_KEY` |
| [MiniMax · 国内 / MiniMax · China](https://platform.minimaxi.com/docs/api-reference/text-openai-api) | Chat Completions | `MINIMAX_API_KEY` |
| [腾讯混元 / Tencent Hunyuan](https://cloud.tencent.com/document/product/1729/111007) | Chat Completions | `HUNYUAN_API_KEY` |
| [文心 · 百度千帆 / Baidu ERNIE](https://cloud.baidu.com/doc/qianfan-api/s/wmwbl48n4) | Chat Completions | `QIANFAN_API_KEY` |
| [讯飞星火 / iFLYTEK Spark](https://www.xfyun.cn/doc/spark/HTTP%E8%B0%83%E7%94%A8%E6%96%87%E6%A1%A3.html) | Chat Completions | `SPARK_API_PASSWORD` |
| [阶跃星辰 / StepFun](https://platform.stepfun.com/) | Chat Completions | `STEPFUN_API_KEY` |
| [小米 MiMo / Xiaomi MiMo](https://platform.xiaomimimo.com/docs/en-US/usage-guide/passing-back-reasoning_content) | Chat Completions | `MIMO_API_KEY` |
| [百川智能 / Baichuan](https://platform.baichuan-ai.com/docs) | Chat Completions | `BAICHUAN_API_KEY` |
| [零一万物 Yi / 01.AI Yi](https://platform.lingyiwanwu.com/docs) | Chat Completions | `YI_API_KEY` |

## 国际模型 / Global APIs

OpenAI 提供 Responses 和 Chat Completions 两种入口。Perplexity 使用 Agent API 模型 ID。Claude Messages 的单次输出上限设置为 4,096 tokens。若模型需要其他参数或仅支持流式输出，本版本可能无法使用。

| 服务与文档 / Provider | 接口 / Protocol | 可选环境变量 / Optional variable |
| --- | --- | --- |
| [OpenAI Responses](https://developers.openai.com/api/reference/resources/responses/methods/create/) | Responses | `OPENAI_API_KEY` |
| [Anthropic Claude](https://platform.claude.com/docs/en/api/messages/create) | Messages | `ANTHROPIC_API_KEY` |
| [Google Gemini](https://ai.google.dev/gemini-api/docs/openai) | Chat Completions | `GEMINI_API_KEY` |
| [Grok](https://docs.grok.com/developers/model-capabilities/text/generate-text) | Responses | `XAI_API_KEY` |
| [OpenAI Chat Completions](https://developers.openai.com/api/reference/resources/chat/subresources/completions/methods/create/) | Chat Completions | `OPENAI_API_KEY` |
| [Perplexity Agent](https://docs.perplexity.ai/docs/agent-api/quickstart) | Agent API | `PERPLEXITY_API_KEY` |
| [Mistral AI](https://docs.mistral.ai/api/endpoint/chat) | Chat Completions | `MISTRAL_API_KEY` |
| [Cohere](https://docs.cohere.com/docs/compatibility-api) | Chat Completions | `COHERE_API_KEY` |
| [通义千问 · 新加坡 / Qwen · Singapore](https://www.alibabacloud.com/help/en/model-studio/compatibility-of-openai-with-dashscope) | Chat Completions | `DASHSCOPE_INTL_API_KEY` |
| [Kimi · 国际 / Kimi · Global](https://platform.moonshot.ai/docs/guide/start-using-kimi-api) | Chat Completions | `MOONSHOT_INTL_API_KEY` |
| [Z.AI GLM · 国际](https://docs.z.ai/api-reference/llm/chat-completion) | Chat Completions | `ZAI_API_KEY` |
| [MiniMax · 国际 / MiniMax · Global](https://platform.minimax.io/docs/api-reference/text-openai-api) | Chat Completions | `MINIMAX_INTL_API_KEY` |

## 模型平台 / Platforms

对于 Azure，填写资源名称和部署名称。对于 Amazon Bedrock，填写区域和可用模型 ID，使用 Bedrock API key。Llama、Gemma 等模型可通过相应的托管平台或本地服务接入，以账户实际模型列表为准。

Use the Azure resource name and deployment name, or an AWS region, Bedrock API key and supported model ID. Check your hosting platform for available models.

| 服务与文档 / Provider | 接口 / Protocol | 可选环境变量 / Optional variable |
| --- | --- | --- |
| [OpenRouter](https://openrouter.ai/docs/api/reference/overview) | Chat Completions | `OPENROUTER_API_KEY` |
| [硅基流动 SiliconFlow](https://docs.siliconflow.cn/docs/api/chat-completions-post) | Chat Completions | `SILICONFLOW_API_KEY` |
| [Azure OpenAI](https://learn.microsoft.com/en-us/azure/foundry/openai/latest) | Chat Completions · Azure v1 | `AZURE_OPENAI_API_KEY` |
| [Amazon Bedrock](https://docs.aws.amazon.com/bedrock/latest/userguide/inference-chat-completions.html) | Chat Completions | `AWS_BEARER_TOKEN_BEDROCK` |
| [Groq](https://console.groq.com/docs/api-reference) | Chat Completions | `GROQ_API_KEY` |
| [Together AI](https://docs.together.ai/docs/openai-api-compatibility) | Chat Completions | `TOGETHER_API_KEY` |
| [Fireworks AI](https://docs.fireworks.ai/api-reference/post-chatcompletions) | Chat Completions | `FIREWORKS_API_KEY` |
| [Hugging Face](https://huggingface.co/docs/huggingface_hub/main/guides/inference) | Chat Completions | `HF_TOKEN` |
| [NVIDIA NIM](https://docs.api.nvidia.com/nim/reference/llm-apis) | Chat Completions | `NVIDIA_API_KEY` |
| [Cerebras](https://inference-docs.cerebras.ai/api-reference/chat-completions) | Chat Completions | `CEREBRAS_API_KEY` |
| [DeepInfra](https://deepinfra.com/inclusionAI/Ling-3.2-flash/api) | Chat Completions | `DEEPINFRA_API_KEY` |
| [Vercel AI Gateway](https://vercel.com/docs/ai-gateway/ecosystem) | Chat Completions | `AI_GATEWAY_API_KEY` |
| [Ollama 云端 / Ollama Cloud](https://docs.ollama.com/api/openai-compatibility) | Chat Completions | `OLLAMA_API_KEY` |

## 本地模型 / Local models

先启动本机服务，填写已加载的模型 ID。可按实际端口修改完整回环地址。请确认本机服务自身是否会将请求转发至云端。

Start the server first and enter a loaded model ID. These presets accept loopback URLs only. The server itself may still forward requests.

| 服务 / Server | 协议 / Protocol | 默认地址 / Default URL |
| --- | --- | --- |
| [Ollama](https://docs.ollama.com/api/openai-compatibility) | Chat Completions | `http://127.0.0.1:11434/v1/chat/completions` |
| [LM Studio](https://lmstudio.ai/docs/developer/openai-compat) | Chat Completions | `http://127.0.0.1:1234/v1/chat/completions` |
| [llama.cpp](https://github.com/ggml-org/llama.cpp/blob/master/tools/server/README.md) | Chat Completions | `http://127.0.0.1:8080/v1/chat/completions` |
| [vLLM](https://docs.vllm.ai/en/latest/serving/online_serving/openai_compatible_server/) | Chat Completions | `http://127.0.0.1:8000/v1/chat/completions` |

## 自定义接口 / Custom APIs

输入完整请求 URL，包含接口路径。默认使用 HTTPS，只有回环地址可使用 HTTP。下表展示常用路径，具体以你的服务为准。自定义选项不会读取云服务商的环境变量。

Enter a full URL, including the path. HTTPS is required except on loopback. These entries do not inherit cloud API keys.

| 接口 / API | 认证 / Auth | 常用路径 / Example path |
| --- | --- | --- |
| 自定义 Chat Completions / Custom Chat Completions | Bearer | `/v1/chat/completions` |
| 自定义 Responses / Custom Responses | Bearer | `/v1/responses` |
| 自定义 Messages / Custom Messages | x-api-key | `/v1/messages` |

## What was tested

长任务默认只提醒。每个步骤可单独延长或取消时限。模拟响应覆盖 HTTP 中途暂停、CLI 和 ACP 进展、片段隔离和超时后的手动重试。详见[等待与重试](../README.zh-CN.md#等待与重试)。

Long calls use reminders by default. Tests cover paused HTTP bodies, CLI and ACP activity, separation of partial output, and manual retries after a timeout. See [Waiting and retries](../README.en.md#waiting-and-retries).

本地自动测试覆盖目录搜索与筛选、分区地址生成、请求格式、认证头、模拟 API 响应、ACP 启动参数和进程间通信。两个独立测试进程会完成一次共 5 步的协作。测试也覆盖超时、取消、重试、历史目录切换和 Windows 密钥保护。

运行测试不需要真实商业账户。实际客户端版本、登录状态、模型权限、频率限制、区域和费用由服务商决定。测试未对每一家服务进行付费实调。请仅使用有权访问的模型和可信的工作目录。

Tests cover the picker, region and workspace addresses, authentication headers, synthetic HTTP responses, fixed launch arguments, independent CLI and ACP fixture processes, a five-step collaboration, cancellation, timeouts and retries. No live provider credentials are required. These checks do not validate paid accounts, third-party versions or regional availability.
