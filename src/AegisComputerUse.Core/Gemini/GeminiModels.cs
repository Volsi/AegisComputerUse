using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using AegisComputerUse.Core.Native;

namespace AegisComputerUse.Core.Gemini;

public enum AiProviderKind
{
    GoogleGemini,
    OpenAI,
    Anthropic,
    DeepSeek,
    OpenRouter
}

public sealed record ProviderModelCatalogItem(
    AiProviderKind Provider,
    string ModelId,
    string DisplayName,
    int ContextLimit,
    string Notes);

public static class AiProviderCatalog
{
    private static readonly ConcurrentDictionary<string, int> DiscoveredContextLimits = new(StringComparer.OrdinalIgnoreCase);

    public static void RegisterDiscoveredContextLimits(IEnumerable<ProviderModelCatalogItem> items)
    {
        foreach (var item in items)
        {
            if (item.ContextLimit > 0)
            {
                DiscoveredContextLimits[$"{item.Provider}:{item.ModelId}"] = item.ContextLimit;
            }
        }
    }

    public static string GetProviderDisplayName(AiProviderKind provider) => provider switch
    {
        AiProviderKind.GoogleGemini => "Google (Gemini)",
        AiProviderKind.OpenAI => "OpenAI",
        AiProviderKind.Anthropic => "Anthropic (Claude)",
        AiProviderKind.DeepSeek => "DeepSeek",
        AiProviderKind.OpenRouter => "OpenRouter (Free/Cloud)",
        _ => provider.ToString()
    };

    public static IReadOnlyList<ProviderModelCatalogItem> GetModelsForProvider(AiProviderKind provider) => provider switch
    {
        AiProviderKind.GoogleGemini =>
        [
            new(AiProviderKind.GoogleGemini, "gemini-3.5-flash-lite", "Gemini 3.5 Flash-Lite", 1_048_576, "Мгновенный отклик (~2 сек) + экран • бесплатная квота активна"),
            new(AiProviderKind.GoogleGemini, "gemini-3.1-flash-lite-preview", "Gemini 3.1 Flash-Lite Preview", 1_048_576, "Сверхбыстрая Vision-модель (~0.8 сек) + управление ПК"),
            new(AiProviderKind.GoogleGemini, "gemini-3.1-flash-lite", "Gemini 3.1 Flash-Lite", 1_048_576, "Стабильная Vision-модель + высокая бесплатная квота"),
            new(AiProviderKind.GoogleGemini, "gemini-flash-lite-latest", "Gemini Flash-Lite", 1_048_576, "Быстрая Vision-модель • стабильная бесплатная квота"),
            new(AiProviderKind.GoogleGemini, "gemini-helium", "Gemini Helium", 1_048_576, "Gemini Helium • зрение экрана и инструменты"),
            new(AiProviderKind.GoogleGemini, "gemini-4-helium", "Gemini 4 Helium", 1_048_576, "Gemini 4 Helium • быстрая и точная"),
            new(AiProviderKind.GoogleGemini, "gemini-4-hydrogen", "Gemini 4 Hydrogen", 1_048_576, "Gemini 4 Hydrogen • глубокий анализ экрана"),
            new(AiProviderKind.GoogleGemini, "gemini-robotics-er-2-preview", "Gemini Robotics ER 2", 1_048_576, "Пространственное зрение и точное наведение по координатам"),
            new(AiProviderKind.GoogleGemini, "gemma-4-26b-a4b-it", "Gemma 4 26B A4B (Google Direct)", 262_144, "Быстрая MoE Gemma 4 26B + Vision без ошибки 429 (~2.1 сек)"),
            new(AiProviderKind.GoogleGemini, "gemini-3-flash-preview", "Gemini 3 Flash", 1_048_576, "Полноценная Flash-модель с активным зрением экрана"),
            new(AiProviderKind.GoogleGemini, "gemini-3.6-flash", "Gemini 3.6 Flash", 1_048_576, "Сбалансированная мультимодальная модель"),
            new(AiProviderKind.GoogleGemini, "gemma-4-31b-it", "Gemma 4 31B (Google Direct)", 262_144, "Прямой доступ к Gemma 4 31B + Vision по вашему ключу"),
            new(AiProviderKind.GoogleGemini, "gemini-3.8-flash", "Gemini 3.8 Flash", 1_048_576, "Gemini 3.8 Flash")
        ],
        AiProviderKind.OpenAI =>
        [
            new(AiProviderKind.OpenAI, "gpt-5.4", "GPT-5.4", 1_000_000, "Флагман OpenAI + рассуждения"),
            new(AiProviderKind.OpenAI, "gpt-4.1", "GPT-4.1", 1_000_000, "Универсальная модель для кода и задач"),
            new(AiProviderKind.OpenAI, "gpt-5.2", "GPT-5.2", 400_000, "Продвинутая модель OpenAI"),
            new(AiProviderKind.OpenAI, "o3", "OpenAI o3", 200_000, "Глубокое пошаговое рассуждение"),
            new(AiProviderKind.OpenAI, "computer-use-preview", "OpenAI Computer Use", 200_000, "Агент управления экраном")
        ],
        AiProviderKind.Anthropic =>
        [
            new(AiProviderKind.Anthropic, "claude-opus-4-6", "Claude Opus 4.6", 200_000, "Максимальный интеллект + Extended Thinking"),
            new(AiProviderKind.Anthropic, "claude-sonnet-4-6", "Claude Sonnet 4.6", 200_000, "Оптимальный баланс скорости и качества"),
            new(AiProviderKind.Anthropic, "claude-haiku-4-5", "Claude Haiku 4.5", 200_000, "Быстрый отклик и экономия токенов"),
            new(AiProviderKind.Anthropic, "claude-3-7-sonnet-20250219", "Claude 3.7 Sonnet", 200_000, "Гибридные рассуждения + Computer Use")
        ],
        AiProviderKind.DeepSeek =>
        [
            new(AiProviderKind.DeepSeek, "deepseek-chat", "DeepSeek V3 (Chat)", 131_072, "Быстрая универсальная модель DeepSeek + инструменты"),
            new(AiProviderKind.DeepSeek, "deepseek-reasoner", "DeepSeek R1 (Reasoner)", 131_072, "Глубокое пошаговое рассуждение (Chain-of-Thought)")
        ],
        AiProviderKind.OpenRouter =>
        [
            new(AiProviderKind.OpenRouter, "nvidia/nemotron-3.5-super-vl:free", "NVIDIA: Nemotron 3.5 Super VL (free)", 1_000_000, "Бесплатный Nemotron 3.5 Super VL + инструменты (1M контекст)"),
            new(AiProviderKind.OpenRouter, "nvidia/nemotron-3-nano-omni-30b-a3b-reasoning:free", "NVIDIA: Nemotron 3 Nano Omni (free)", 256_000, "Быстрый мультимодальный Nemotron Omni + инструменты"),
            new(AiProviderKind.OpenRouter, "nvidia/nemotron-3.5-lightning:free", "NVIDIA: Nemotron 3.5 Lightning (free)", 1_000_000, "Сверхбыстрый бесплатный Nemotron 3.5 Lightning + инструменты"),
            new(AiProviderKind.OpenRouter, "liquid/lfm-3-1.7b:free", "LiquidAI: LFM3-1.7B (free)", 262_144, "Лёгкая и стабильная бесплатная модель LiquidAI + инструменты"),
            new(AiProviderKind.OpenRouter, "openrouter/free", "Free Models Router (OpenRouter)", 200_000, "Авто-роутер рабочих бесплатных моделей OpenRouter"),
            new(AiProviderKind.OpenRouter, "recursive/flint-v1.1:free", "Recursive: Flint 1.1 (free)", 262_144, "Бесплатная модель рассуждений и инструментов Flint 1.1"),
            new(AiProviderKind.OpenRouter, "google/gemma-4-31b-it:free", "Google: Gemma 4 31B (free)", 262_144, "Бесплатная Gemma 4 31B (с авто-резервом при очереди)"),
            new(AiProviderKind.OpenRouter, "google/gemma-4-26b-a4b-it:free", "Google: Gemma 4 26B A4B (free)", 262_144, "Бесплатная Gemma 4 26B MoE (с авто-резервом при очереди)"),
            new(AiProviderKind.OpenRouter, "deepseek/deepseek-r1:free", "DeepSeek R1 Free (OpenRouter)", 163_840, "Бесплатная модель рассуждений DeepSeek R1 через OpenRouter")
        ],
        _ => []
    };

    public static bool IsExcludedNonChatUtilityModel(AiProviderKind provider, string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId)) return true;
        string id = modelId.Trim();

        if (provider == AiProviderKind.OpenRouter)
        {
            return id.Contains("lyria", StringComparison.OrdinalIgnoreCase) ||
                   id.Contains("nemotron-3-ultra-550b", StringComparison.OrdinalIgnoreCase) ||
                   id.Contains("gemma-3-27b-it:free", StringComparison.OrdinalIgnoreCase) ||
                   id.StartsWith("scaledown/toolcall", StringComparison.OrdinalIgnoreCase) ||
                   id.Contains("embedding", StringComparison.OrdinalIgnoreCase) ||
                   id.Contains("moderation", StringComparison.OrdinalIgnoreCase);
        }

        if (provider == AiProviderKind.GoogleGemini)
        {
            return id.Contains("-tts", StringComparison.OrdinalIgnoreCase) ||
                   id.Contains("transcribe", StringComparison.OrdinalIgnoreCase) ||
                   id.Contains("lyria", StringComparison.OrdinalIgnoreCase) ||
                   id.Contains("nano-banana", StringComparison.OrdinalIgnoreCase) ||
                   id.Contains("-image", StringComparison.OrdinalIgnoreCase) ||
                   id.Contains("imagen", StringComparison.OrdinalIgnoreCase) ||
                   id.Contains("veo", StringComparison.OrdinalIgnoreCase) ||
                   id.Contains("embedding", StringComparison.OrdinalIgnoreCase) ||
                   id.StartsWith("antigravity-preview", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    public static bool IsKnownRetiredOrZeroFreeQuotaModel(AiProviderKind provider, string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId)) return true;
        string id = modelId.Trim();

        if (IsExcludedNonChatUtilityModel(provider, id))
            return true;

        if (provider == AiProviderKind.GoogleGemini)
        {
            return string.Equals(id, "gemini-2.5-flash", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(id, "gemini-2.5-flash-lite", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(id, "gemini-2.5-pro", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(id, "gemini-2.0-flash", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(id, "gemini-4-argon", StringComparison.OrdinalIgnoreCase) ||
                   id.Contains("computer-use-preview", StringComparison.OrdinalIgnoreCase) ||
                   id.Contains("gemini-pro-latest", StringComparison.OrdinalIgnoreCase) ||
                   id.Contains("gemini-omni-", StringComparison.OrdinalIgnoreCase) ||
                   id.Contains("gemini-3.1-pro", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    public static int GetFreeTierPriorityScore(AiProviderKind provider, string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId)) return -1000;
        string id = modelId.Trim();

        if (IsExcludedNonChatUtilityModel(provider, id)) return -500;
        if (IsKnownRetiredOrZeroFreeQuotaModel(provider, id)) return -200;

        if (provider == AiProviderKind.GoogleGemini)
        {
            if (string.Equals(id, "gemini-3.5-flash-lite", StringComparison.OrdinalIgnoreCase)) return 1000;
            if (string.Equals(id, "gemini-flash-lite-latest", StringComparison.OrdinalIgnoreCase)) return 990;
            if (string.Equals(id, "gemini-helium", StringComparison.OrdinalIgnoreCase)) return 960;
            if (string.Equals(id, "gemini-3.1-flash-lite-preview", StringComparison.OrdinalIgnoreCase)) return 860;
            if (string.Equals(id, "gemini-robotics-er-2-preview", StringComparison.OrdinalIgnoreCase)) return 850;
            if (string.Equals(id, "gemini-4-hydrogen", StringComparison.OrdinalIgnoreCase)) return 820;
            if (string.Equals(id, "gemini-4-helium", StringComparison.OrdinalIgnoreCase)) return 810;
            if (string.Equals(id, "gemma-4-26b-a4b-it", StringComparison.OrdinalIgnoreCase)) return 740;
            if (string.Equals(id, "gemma-4-31b-it", StringComparison.OrdinalIgnoreCase)) return 730;
            if (id.Contains("flash-lite", StringComparison.OrdinalIgnoreCase)) return 840;
            if (id.Contains("flash", StringComparison.OrdinalIgnoreCase)) return 700;
            return 500;
        }

        if (provider == AiProviderKind.OpenRouter)
        {
            if (string.Equals(id, "nvidia/nemotron-3.5-super-vl:free", StringComparison.OrdinalIgnoreCase)) return 980;
            if (string.Equals(id, "nvidia/nemotron-3-nano-omni-30b-a3b-reasoning:free", StringComparison.OrdinalIgnoreCase)) return 975;
            if (string.Equals(id, "nvidia/nemotron-3.5-lightning:free", StringComparison.OrdinalIgnoreCase)) return 965;
            if (string.Equals(id, "liquid/lfm-3-1.7b:free", StringComparison.OrdinalIgnoreCase)) return 950;
            if (string.Equals(id, "openrouter/free", StringComparison.OrdinalIgnoreCase)) return 930;
            if (id.Contains("flint", StringComparison.OrdinalIgnoreCase)) return 900;
            if (id.Contains("gemma-4-31b", StringComparison.OrdinalIgnoreCase)) return 860;
            if (id.Contains("gemma-4-26b", StringComparison.OrdinalIgnoreCase)) return 855;
            if (id.EndsWith(":free", StringComparison.OrdinalIgnoreCase)) return 800;
            return 600;
        }

        return 750;
    }

    public static int ResolveContextLimit(AiProviderKind provider, string modelId)
    {
        if (DiscoveredContextLimits.TryGetValue($"{provider}:{modelId}", out int discovered) && discovered > 0)
            return discovered;

        foreach (var item in GetModelsForProvider(provider))
        {
            if (string.Equals(item.ModelId, modelId, StringComparison.OrdinalIgnoreCase))
                return item.ContextLimit;
        }
        return provider switch
        {
            AiProviderKind.Anthropic => 200_000,
            AiProviderKind.DeepSeek => 131_072,
            AiProviderKind.OpenRouter => 131_072,
            _ => 1_048_576
        };
    }
}

public enum ComputerUseToolMode
{
    Auto,
    NativeDesktop,
    FunctionCallingFallback
}

public sealed record AttachmentInput(
    string FileName,
    string MimeType,
    byte[] DataBytes,
    bool IsTextDocument = false);

public sealed record GeminiRequestOptions(
    string Model = "gemini-4-argon",
    string ThinkingLevel = "MEDIUM",
    ComputerUseToolMode ToolMode = ComputerUseToolMode.Auto,
    bool EnableComputerUse = true,
    bool EnableFileCreation = true,
    AiProviderKind Provider = AiProviderKind.GoogleGemini,
    Win32Interop.RECT? CaptureBounds = null);

public sealed record GeminiFunctionCall(
    string Name,
    JsonNode ArgsNode,
    string? CallId = null);

public sealed record GeminiUsageMetadata(
    int PromptTokens,
    int CandidatesTokens,
    int TotalTokens,
    int CachedTokens,
    int ThoughtsTokens);

public sealed record GeminiTurnResponse(
    string Text,
    IReadOnlyList<GeminiFunctionCall> FunctionCalls,
    JsonNode RawModelContent,
    string ThoughtText = "",
    GeminiUsageMetadata? Usage = null);

public sealed record ConfirmationRequest(
    string ActionName,
    string ActionSummary,
    string Reason,
    bool IsFromModelSafetyDecision);

public enum AgentEventKind
{
    Info,
    Progress,
    ModelThoughtOrText,
    ModelReasoning,
    UsageUpdated,
    ActionExecuted,
    ActionBlocked,
    FileCreated,
    SecurityWarning,
    Completed,
    Error
}

public sealed record AgentEvent(
    AgentEventKind Kind,
    string Message,
    string? Detail = null,
    GeminiUsageMetadata? Usage = null);
