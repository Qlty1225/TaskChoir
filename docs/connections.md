# Agent connections / 成员接入

[English overview](../README.md) · [中文概览](../README.zh-CN.md)

## Local clients

- **[Codex CLI](https://developers.openai.com/codex/noninteractive/)** uses `codex.exe` in non-interactive, ephemeral, read-only mode. Prompts go through standard input. The adapter accepts the final agent message only after successful completion.
- **[Claude Code](https://code.claude.com/docs/en/headless)** requires the local `claude.exe`. It runs in print mode with tools disabled and no session persistence.
- **[DeepSeek Harness](https://github.com/deepseek-ai/deepseek-harness/blob/master/packages/acp/acp/README.md)** uses the ACP profile. Configure the runtime first. Click **Find installed Harness** or select its `dsh.cmd` or `dsh.exe`. TaskChoir supplies `--profile acp`. The app does not start Harness when it launches or when you save settings.
- **[ACP](https://agentclientprotocol.com/protocol/prompt-turn)** uses a trusted local `.exe` with one fixed argument per line and JSON-RPC over standard I/O. Only a completed text answer from the current session is accepted. Permission requests are declined. Previously authorized tools may remain available. Leave the model override empty if your provider does not support model selection.

先在原客户端完成安装、配置和登录。Codex 使用临时只读会话，Claude Code 使用无工具模式。DeepSeek Harness 可通过手动查找或浏览定位。其他 ACP 服务需要支持 ACP v1 标准输入输出，每行一个固定参数。模型 ID 可留空沿用客户端设置。只选择可信程序。启动参数明文保存，切勿填入密钥。

## Model APIs

| Profile | Optional environment variable | Protocol |
| --- | --- | --- |
| [Gemini](https://ai.google.dev/gemini-api/docs/openai) | `GEMINI_API_KEY` | Chat Completions |
| [Grok](https://docs.x.ai/developers/rest-api-reference/inference/chat-completions) | `XAI_API_KEY` | Chat Completions |
| [DeepSeek](https://api-docs.deepseek.com/api/create-chat-completion) | `DEEPSEEK_API_KEY` | Chat Completions |
| [OpenAI](https://platform.openai.com/docs/api-reference/chat) | `OPENAI_API_KEY` | Chat Completions |

Enter the exact model ID granted to your account. An encrypted key saved in the profile takes priority over its environment variable. For a compatible endpoint, enter the full request URL including `/chat/completions`. HTTPS is required except on loopback. Redirects are disabled. A compatible local service can run without an API key.

使用服务商账户实际支持的模型 ID。可直接填写密钥或使用上表中的环境变量。已保存的密钥优先。兼容服务需要填写完整接口，例如 `http://127.0.0.1:11434/v1/chat/completions`。请自行启动对应模型服务。除回环地址外使用 HTTPS。更换兼容接口地址时需重新填写密钥。

## What was tested

The test suite exercises the native UI, offline execution, a five-call CLI and ACP collaboration using two independent fixture processes, response parsing, key encryption, cancellation, timeouts and retries. API tests use local responses. These checks do not validate a particular paid account or guarantee compatibility with future provider releases.

自动测试使用独立测试进程和模拟 API 响应，覆盖真实进程间通信和桌面交互流程。测试不向商业模型提交请求。不同版本的外部工具、模型和账户需在真实使用时确认。
