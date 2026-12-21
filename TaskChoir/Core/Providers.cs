using System.IO;
using System.Text.RegularExpressions;
using static TaskChoir.Words;

namespace TaskChoir;

internal enum Adapter
{
    Codex, Claude, DeepSeekHarness, Acp, OpenAi, DeepSeek, Gemini,
    Grok, Compatible, Actions, Risks, Metrics, GeminiCli, Copilot,
    Cursor, OpenCode, QwenCode, KimiCode, Kilo, OpenAiResponses, Anthropic,
    Perplexity, Mistral, Cohere, Qwen, Doubao, Kimi, Glm,
    MiniMax, Hunyuan, Ernie, Spark, StepFun, MiMo, Baichuan,
    Yi, QwenIntl, KimiIntl, Zai, MiniMaxIntl, OpenRouter, SiliconFlow,
    Azure, Bedrock, Groq, Together, Fireworks, HuggingFace, Nvidia,
    Cerebras, DeepInfra, Vercel, OllamaCloud, Ollama, LmStudio, LlamaCpp,
    Vllm, CustomResponses, CustomMessages,
}

internal enum ProviderGroup { Clients, China, Global, Platforms, Local, Custom }
internal enum Wire { Cli, Acp, Chat, Responses, Messages, AgentApi, Azure }

// For a local client, Address is the launcher name and Option is a fixed
// argument list. API presets use an endpoint and a provider-specific key name.
internal sealed record Provider(Adapter Kind, ProviderGroup Group, Wire Protocol, string Name,
    string Address, string Option, string ChineseName = "", string Aliases = "")
{
    public bool IsApi => Protocol is not (Wire.Cli or Wire.Acp);
    public bool CustomUrl => Group is ProviderGroup.Custom or ProviderGroup.Local;
    public bool HasResource => Kind is Adapter.Azure or Adapter.Bedrock or Adapter.Qwen or Adapter.QwenIntl;
    public bool HasLauncher => Protocol == Wire.Acp && Address.Length > 0;
    public string Title => ChineseName == "" ? Name : T(ChineseName, Name);
    public string Format => Protocol switch
    {
        Wire.Cli => "CLI", Wire.Acp => "ACP", Wire.Messages => "Messages",
        Wire.Responses => "Responses", Wire.AgentApi => "Agent API",
        Wire.Azure => "Azure v1", _ => "Chat Completions"
    };
    public string Summary => (Name + " " + ChineseName + " " + Aliases + " " + Format + " " + Address + " " + Providers.GroupName(Group));
    public string Resolve(string location)
    {
        if (!IsApi || CustomUrl) return location;
        if (!HasResource) return Address;
        if (Kind is Adapter.Qwen or Adapter.QwenIntl && location.Length == 0) return Address;
        if (!Regex.IsMatch(location, @"\A[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?\z")) return "";
        if (Kind is Adapter.Qwen or Adapter.QwenIntl)
        {
            string region = Kind == Adapter.Qwen ? "cn-beijing" : "ap-southeast-1";
            return $"https://{location}.{region}.maas.aliyuncs.com/compatible-mode/v1/chat/completions";
        }
        return Address.Replace("{id}", location);
    }
    public bool Allows(string endpoint) => IsApi && ApiAdapter.ValidEndpoint(endpoint) &&
        (Group != ProviderGroup.Local || new Uri(endpoint).IsLoopback);
    public string ModelHint => Kind switch
    {
        Adapter.Azure => T("部署名称", "Deployment name"),
        Adapter.Doubao => T("模型 ID 或已开通的推理接入点 ID", "Model ID or inference endpoint ID"),
        Adapter.Perplexity => T("Agent API 模型 ID，含提供商前缀", "Agent API model ID including provider prefix"),
        Adapter.Bedrock => T("此区域可用的推理模型 ID", "Model ID enabled for this region"),
        _ when Group == ProviderGroup.Local => T("本机服务加载的模型 ID", "ID of a locally served model"),
        _ when Group == ProviderGroup.Platforms => T("该平台模型目录里的完整 ID", "Full ID from the platform catalog"),
        _ => T("填写账户可用的模型 ID", "Enter a model ID available to your account")
    };
}

internal static class Providers
{
    public static readonly IReadOnlyList<Provider> All = [
        new(Adapter.Codex, ProviderGroup.Clients, Wire.Cli, "Codex CLI", "codex", "", "", "OpenAI GPT ChatGPT"),
        new(Adapter.DeepSeekHarness, ProviderGroup.Clients, Wire.Acp, "DeepSeek Harness", "dsh", "--profile acp", "", "dsh"),
        new(Adapter.Claude, ProviderGroup.Clients, Wire.Cli, "Claude Code", "claude", "", "", "Anthropic"),
        new(Adapter.GeminiCli, ProviderGroup.Clients, Wire.Acp, "Gemini CLI", "gemini", "--acp", "", "Google 谷歌"),
        new(Adapter.Copilot, ProviderGroup.Clients, Wire.Acp, "GitHub Copilot CLI", "copilot", "--acp --stdio", "", "微软 Microsoft"),
        new(Adapter.Cursor, ProviderGroup.Clients, Wire.Acp, "Cursor CLI", "agent", "acp", "", "Cursor Agent"),
        new(Adapter.OpenCode, ProviderGroup.Clients, Wire.Acp, "OpenCode", "opencode", "acp"),
        new(Adapter.QwenCode, ProviderGroup.Clients, Wire.Acp, "Qwen Code", "qwen", "--acp", "通义千问 Qwen Code", "阿里 Alibaba"),
        new(Adapter.KimiCode, ProviderGroup.Clients, Wire.Acp, "Kimi Code", "kimi", "acp", "", "月之暗面 Moonshot"),
        new(Adapter.Kilo, ProviderGroup.Clients, Wire.Acp, "Kilo Code", "kilo", "acp"),
        new(Adapter.Acp, ProviderGroup.Clients, Wire.Acp, "Other ACP server", "", "", "其他 ACP 客户端", "自定义 custom"),
        new(Adapter.OpenAiResponses, ProviderGroup.Global, Wire.Responses, "OpenAI Responses", "https://api.openai.com/v1/responses", "OPENAI_API_KEY", "", "ChatGPT GPT o-series"),
        new(Adapter.Anthropic, ProviderGroup.Global, Wire.Messages, "Anthropic Claude", "https://api.anthropic.com/v1/messages", "ANTHROPIC_API_KEY", "", "Opus Sonnet Haiku"),
        new(Adapter.Gemini, ProviderGroup.Global, Wire.Chat, "Google Gemini", "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions", "GEMINI_API_KEY", "", "谷歌 Gemma"),
        new(Adapter.Grok, ProviderGroup.Global, Wire.Responses, "Grok", "https://api.x.ai/v1/responses", "XAI_API_KEY", "", "xAI SpaceX"),
        new(Adapter.OpenAi, ProviderGroup.Global, Wire.Chat, "OpenAI Chat Completions", "https://api.openai.com/v1/chat/completions", "OPENAI_API_KEY", "", "ChatGPT GPT"),
        new(Adapter.Perplexity, ProviderGroup.Global, Wire.AgentApi, "Perplexity Agent", "https://api.perplexity.ai/v1/agent", "PERPLEXITY_API_KEY", "", "PPLX"),
        new(Adapter.Mistral, ProviderGroup.Global, Wire.Chat, "Mistral AI", "https://api.mistral.ai/v1/chat/completions", "MISTRAL_API_KEY", "", "Codestral Mixtral Le Chat"),
        new(Adapter.Cohere, ProviderGroup.Global, Wire.Chat, "Cohere", "https://api.cohere.ai/compatibility/v1/chat/completions", "COHERE_API_KEY", "", "Command"),
        new(Adapter.DeepSeek, ProviderGroup.China, Wire.Chat, "DeepSeek", "https://api.deepseek.com/chat/completions", "DEEPSEEK_API_KEY", "DeepSeek 深度求索", "深度求索"),
        new(Adapter.Qwen, ProviderGroup.China, Wire.Chat, "Qwen · Beijing", "https://dashscope.aliyuncs.com/compatible-mode/v1/chat/completions", "DASHSCOPE_API_KEY", "通义千问 · 北京", "阿里 通义 千问 Qwen Alibaba DashScope 百炼"),
        new(Adapter.Doubao, ProviderGroup.China, Wire.Chat, "Doubao · Ark", "https://ark.cn-beijing.volces.com/api/v3/chat/completions", "ARK_API_KEY", "豆包 · 火山方舟", "字节跳动 抖音 Doubao Seed ByteDance Volcengine"),
        new(Adapter.Kimi, ProviderGroup.China, Wire.Chat, "Kimi · China", "https://api.moonshot.cn/v1/chat/completions", "MOONSHOT_API_KEY", "Kimi · 国内", "月之暗面 Moonshot"),
        new(Adapter.Glm, ProviderGroup.China, Wire.Chat, "Zhipu GLM", "https://open.bigmodel.cn/api/paas/v4/chat/completions", "ZHIPUAI_API_KEY", "智谱 GLM", "智谱清言 智谱AI Zhipu ChatGLM BigModel"),
        new(Adapter.MiniMax, ProviderGroup.China, Wire.Chat, "MiniMax · China", "https://api.minimax.cn/v1/chat/completions", "MINIMAX_API_KEY", "MiniMax · 国内", "海螺 稀宇 Hailuo"),
        new(Adapter.Hunyuan, ProviderGroup.China, Wire.Chat, "Tencent Hunyuan", "https://api.hunyuan.cloud.tencent.com/v1/chat/completions", "HUNYUAN_API_KEY", "腾讯混元", "腾讯 元宝 Yuanbao Hunyuan"),
        new(Adapter.Ernie, ProviderGroup.China, Wire.Chat, "Baidu ERNIE", "https://qianfan.baidubce.com/v2/chat/completions", "QIANFAN_API_KEY", "文心 · 百度千帆", "百度 文心一言 ERNIE Qianfan"),
        new(Adapter.Spark, ProviderGroup.China, Wire.Chat, "iFLYTEK Spark", "https://spark-api-open.xf-yun.com/v1/chat/completions", "SPARK_API_PASSWORD", "讯飞星火", "科大讯飞 Spark"),
        new(Adapter.StepFun, ProviderGroup.China, Wire.Chat, "StepFun", "https://api.stepfun.com/v1/chat/completions", "STEPFUN_API_KEY", "阶跃星辰", "阶跃 StepFun 跃问"),
        new(Adapter.MiMo, ProviderGroup.China, Wire.Chat, "Xiaomi MiMo", "https://api.xiaomimimo.com/v1/chat/completions", "MIMO_API_KEY", "小米 MiMo", "小米 Xiaomi"),
        new(Adapter.Baichuan, ProviderGroup.China, Wire.Chat, "Baichuan", "https://api.baichuan-ai.com/v1/chat/completions", "BAICHUAN_API_KEY", "百川智能", "百川 Baichuan"),
        new(Adapter.Yi, ProviderGroup.China, Wire.Chat, "01.AI Yi", "https://api.lingyiwanwu.com/v1/chat/completions", "YI_API_KEY", "零一万物 Yi", "Lingyiwanwu 01.AI"),
        new(Adapter.QwenIntl, ProviderGroup.Global, Wire.Chat, "Qwen · Singapore", "https://dashscope-intl.aliyuncs.com/compatible-mode/v1/chat/completions", "DASHSCOPE_INTL_API_KEY", "通义千问 · 新加坡", "阿里 通义 Qwen 千问 DashScope 国际 百炼"),
        new(Adapter.KimiIntl, ProviderGroup.Global, Wire.Chat, "Kimi · Global", "https://api.moonshot.ai/v1/chat/completions", "MOONSHOT_INTL_API_KEY", "Kimi · 国际", "月之暗面 Moonshot"),
        new(Adapter.Zai, ProviderGroup.Global, Wire.Chat, "Z.AI GLM", "https://api.z.ai/api/paas/v4/chat/completions", "ZAI_API_KEY", "Z.AI GLM · 国际", "智谱 AI BigModel ChatGLM"),
        new(Adapter.MiniMaxIntl, ProviderGroup.Global, Wire.Chat, "MiniMax · Global", "https://api.minimax.io/v1/chat/completions", "MINIMAX_INTL_API_KEY", "MiniMax · 国际", "海螺 Hailuo"),
        new(Adapter.OpenRouter, ProviderGroup.Platforms, Wire.Chat, "OpenRouter", "https://openrouter.ai/api/v1/chat/completions", "OPENROUTER_API_KEY", "", "Meta Llama Gemma"),
        new(Adapter.SiliconFlow, ProviderGroup.Platforms, Wire.Chat, "SiliconFlow", "https://api.siliconflow.cn/v1/chat/completions", "SILICONFLOW_API_KEY", "硅基流动 SiliconFlow", "国内"),
        new(Adapter.Azure, ProviderGroup.Platforms, Wire.Azure, "Azure OpenAI", "https://{id}.openai.azure.com/openai/v1/chat/completions", "AZURE_OPENAI_API_KEY", "", "Microsoft 微软 GPT"),
        new(Adapter.Bedrock, ProviderGroup.Platforms, Wire.Chat, "Amazon Bedrock", "https://bedrock-mantle.{id}.api.aws/v1/chat/completions", "AWS_BEARER_TOKEN_BEDROCK", "", "AWS 亚马逊 Mantle"),
        new(Adapter.Groq, ProviderGroup.Platforms, Wire.Chat, "Groq", "https://api.groq.com/openai/v1/chat/completions", "GROQ_API_KEY", "", "Llama Meta"),
        new(Adapter.Together, ProviderGroup.Platforms, Wire.Chat, "Together AI", "https://api.together.ai/v1/chat/completions", "TOGETHER_API_KEY", "", "Llama Meta"),
        new(Adapter.Fireworks, ProviderGroup.Platforms, Wire.Chat, "Fireworks AI", "https://api.fireworks.ai/inference/v1/chat/completions", "FIREWORKS_API_KEY", "", "Llama Meta"),
        new(Adapter.HuggingFace, ProviderGroup.Platforms, Wire.Chat, "Hugging Face", "https://router.huggingface.co/v1/chat/completions", "HF_TOKEN", "", "HF Llama Meta Gemma"),
        new(Adapter.Nvidia, ProviderGroup.Platforms, Wire.Chat, "NVIDIA NIM", "https://integrate.api.nvidia.com/v1/chat/completions", "NVIDIA_API_KEY", "", "英伟达 Nemotron Llama"),
        new(Adapter.Cerebras, ProviderGroup.Platforms, Wire.Chat, "Cerebras", "https://api.cerebras.ai/v1/chat/completions", "CEREBRAS_API_KEY"),
        new(Adapter.DeepInfra, ProviderGroup.Platforms, Wire.Chat, "DeepInfra", "https://api.deepinfra.com/v1/openai/chat/completions", "DEEPINFRA_API_KEY", "", "Llama Meta"),
        new(Adapter.Vercel, ProviderGroup.Platforms, Wire.Chat, "Vercel AI Gateway", "https://ai-gateway.vercel.sh/v1/chat/completions", "AI_GATEWAY_API_KEY"),
        new(Adapter.OllamaCloud, ProviderGroup.Platforms, Wire.Chat, "Ollama Cloud", "https://ollama.com/v1/chat/completions", "OLLAMA_API_KEY", "Ollama 云端", "Llama"),
        new(Adapter.Ollama, ProviderGroup.Local, Wire.Chat, "Ollama", "http://127.0.0.1:11434/v1/chat/completions", "", "", "Llama Gemma 本地"),
        new(Adapter.LmStudio, ProviderGroup.Local, Wire.Chat, "LM Studio", "http://127.0.0.1:1234/v1/chat/completions", "", "", "Llama Gemma 本地"),
        new(Adapter.LlamaCpp, ProviderGroup.Local, Wire.Chat, "llama.cpp", "http://127.0.0.1:8080/v1/chat/completions", "", "", "Llama Meta 本地"),
        new(Adapter.Vllm, ProviderGroup.Local, Wire.Chat, "vLLM", "http://127.0.0.1:8000/v1/chat/completions", "", "", "本地"),
        new(Adapter.Compatible, ProviderGroup.Custom, Wire.Chat, "Custom Chat Completions", "", "", "自定义 Chat Completions", "兼容 OpenAI"),
        new(Adapter.CustomResponses, ProviderGroup.Custom, Wire.Responses, "Custom Responses", "", "", "自定义 Responses", "兼容 OpenAI"),
        new(Adapter.CustomMessages, ProviderGroup.Custom, Wire.Messages, "Custom Messages", "", "", "自定义 Messages", "兼容 Claude Anthropic"),
    ];
    private static readonly Dictionary<Adapter, Provider> ByKind = All.ToDictionary(p => p.Kind);
    public static Provider? Get(Adapter kind) => ByKind.GetValueOrDefault(kind);

    // File names help choose an editor only. Opening a file never launches it
    // and does not grant trust. Preserve the runner's strict CMD allowlist.
    internal static Provider ForProgram(string path)
    {
        var selected = All.FirstOrDefault(p => p.Group == ProviderGroup.Clients && p.Address.Length > 0 &&
            p.Address.Equals(Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase)) ?? ByKind[Adapter.Acp];
        if (!ProcessAdapter.Allowed(new Agent { Kind = selected.Kind, Location = path }) || !File.Exists(path))
            throw new InvalidOperationException(T("请选择可信的本机 EXE，或受支持客户端的同名 CMD 启动器。模型文件需先用本地服务加载。",
                "Select a trusted local EXE or a supported client's matching CMD launcher. Load model files in a local service first."));
        return selected;
    }
    private static readonly Adapter[] Featured = [
        Adapter.Codex, Adapter.DeepSeekHarness, Adapter.OpenAiResponses, Adapter.Anthropic,
        Adapter.DeepSeek, Adapter.Qwen, Adapter.Gemini, Adapter.Grok, Adapter.Kimi, Adapter.Doubao,
        Adapter.Claude, Adapter.GeminiCli, Adapter.Copilot, Adapter.Cursor
    ];
    public static string GroupName(ProviderGroup group) => group switch
    {
        ProviderGroup.Clients => T("编程工具", "Coding tools"),
        ProviderGroup.China => T("国内模型", "China APIs"),
        ProviderGroup.Global => T("国际模型", "Global APIs"),
        ProviderGroup.Platforms => T("模型平台", "Platforms"),
        ProviderGroup.Local => T("本地模型", "Local models"),
        _ => T("自定义接口", "Custom APIs")
    };
    public static IEnumerable<Provider> Search(string text, ProviderGroup? group = null)
    {
        var terms = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var matches = All.Where(p => (!group.HasValue || p.Group == group) &&
            terms.All(t => p.Summary.Contains(t, StringComparison.OrdinalIgnoreCase)));
        if (group != null) return matches;
        return matches.OrderBy(p =>
        {
            int index = Array.IndexOf(Featured, p.Kind);
            return index < 0 ? Featured.Length : index;
        });
    }
}
