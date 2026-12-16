# 成员接入 / Agent connections

[中文概览](../README.md) · [English overview](../README.en.md) · [操作指南](../README.zh-CN.md)

进入「成员与连接」→「添加成员」，按名称搜索或选择分类。目录有 56 个接入选项，包含不同地域、协议和通用入口。相同服务可以添加多次，给不同模型或分工取不同名称。

1. 选择编程客户端时，指定已登录的本机程序。选择 API 时，填写账户可用的模型 ID，再填写密钥或设置下表中的环境变量。
2. 「已配置」表示输入完整。保存不会测试账户或发送任务。已保存的密钥优先于环境变量。更换接口地址后需要重新录入保存的密钥。
3. 回到「协作台」勾选成员。点击「开始协作」核对接收方和预计调用次数，确认后才发送。程序仅处理文本，服务商可能收取费用。

Open **Connections → Add agent** and search by provider, tool or category. The 56 options include regional endpoints, protocol variants and generic connectors. Each profile has its own name, role and model settings. For cloud APIs, use a model ID enabled on your account. Saved keys take priority over the variables listed below. Saving a profile never initiates a request. Review recipients and the number of calls before confirming a live task.

![接入方式选择器 / Connection picker](providers.zh.png)

## 编程工具 / Coding tools

先在原客户端安装、登录并启用对应能力。Codex 和 Claude Code 选择本机 EXE。其余具名 ACP 预设支持本机 EXE 或同名 CMD 启动器，应用自动附上表中参数。自行配置 ACP 时使用可信 EXE，固定参数每行一个，不要填入密钥。模型留空可沿用客户端选择。

Install and sign in through each client. Codex uses read-only ephemeral sessions and Claude Code uses print mode with tools disabled. Named ACP launchers accept an EXE or the matching CMD with fixed arguments. For other ACP servers, choose a trusted EXE with one argument per line. ACP permission requests are declined. Previously granted permissions may still apply.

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

本地自动测试覆盖目录搜索与筛选、分区地址生成、请求格式、认证头、模拟 API 响应、ACP 启动参数和进程间通信。两个独立测试进程会完成一次共 5 步的协作。测试也覆盖超时、取消、重试、历史目录切换和 Windows 密钥保护。

运行测试不需要真实商业账户。实际客户端版本、登录状态、模型权限、频率限制、区域和费用由服务商决定。测试未对每一家服务进行付费实调。请仅使用有权访问的模型和可信的工作目录。

Tests cover the picker, region and workspace addresses, authentication headers, synthetic HTTP responses, fixed launch arguments, independent CLI and ACP fixture processes, a five-step collaboration, cancellation, timeouts and retries. No live provider credentials are required. These checks do not validate paid accounts, third-party versions or regional availability.
