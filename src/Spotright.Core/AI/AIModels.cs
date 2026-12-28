namespace Spotright.Core.AI;

/// <summary>Supported AI backend provider protocol families.</summary>
public enum AIProviderKind
{
    OpenAI,
    Anthropic,
    Gemini,
    OpenRouter,
    OpenAICompatible,
    Ollama,
    InstalledCli,
}

/// <summary>Configuration for a single AI provider or local CLI integration.</summary>
public sealed record AIProviderConfig(
    string Id,
    string Name,
    AIProviderKind Kind,
    string BaseUrl,
    string DefaultModel,
    string? CliExecutable = null,
    string? CliArgsTemplate = null,
    bool Enabled = true)
{
    /// <summary>Curated built-in provider configurations for Spotright.</summary>
    public static IReadOnlyList<AIProviderConfig> BuiltInDefaults() =>
    [
        new(
            Id: "openai",
            Name: "OpenAI",
            Kind: AIProviderKind.OpenAI,
            BaseUrl: "https://api.openai.com/v1",
            DefaultModel: "gpt-4o"),
        new(
            Id: "anthropic",
            Name: "Anthropic",
            Kind: AIProviderKind.Anthropic,
            BaseUrl: "https://api.anthropic.com/v1",
            DefaultModel: "claude-sonnet-4-5"),
        new(
            Id: "gemini",
            Name: "Google Gemini",
            Kind: AIProviderKind.Gemini,
            BaseUrl: "https://generativelanguage.googleapis.com/v1beta",
            DefaultModel: "gemini-2.5-flash"),
        new(
            Id: "openrouter",
            Name: "OpenRouter",
            Kind: AIProviderKind.OpenRouter,
            BaseUrl: "https://openrouter.ai/api/v1",
            DefaultModel: "anthropic/claude-sonnet-4-5"),
        new(
            Id: "ollama",
            Name: "Local Ollama",
            Kind: AIProviderKind.Ollama,
            BaseUrl: "http://localhost:11434",
            DefaultModel: "llama3.2"),
        new(
            Id: "codex-cli",
            Name: "Codex CLI",
            Kind: AIProviderKind.InstalledCli,
            BaseUrl: string.Empty,
            DefaultModel: "codex",
            CliExecutable: "codex",
            CliArgsTemplate: "exec {prompt}"),
        new(
            Id: "claude-cli",
            Name: "Claude CLI",
            Kind: AIProviderKind.InstalledCli,
            BaseUrl: string.Empty,
            DefaultModel: "claude",
            CliExecutable: "claude",
            CliArgsTemplate: "-p {prompt}"),
    ];
}

/// <summary>Conversation turn role.</summary>
public enum AIRole
{
    System,
    User,
    Assistant,
    Tool,
}

/// <summary>Source citation attached to an assistant response.</summary>
public sealed record AICitation(
    int Index,
    string Title,
    string Url,
    string? Snippet = null);

/// <summary>Structured tool invocation emitted by an AI model.</summary>
public sealed record AIToolCallRequest(
    string Id,
    string ToolName,
    string ArgumentsJson);

/// <summary>Single persisted message within an AI chat session.</summary>
public sealed record AIChatMessage(
    string Id,
    AIRole Role,
    string Content,
    string? ThinkingContent,
    IReadOnlyList<AICitation> Citations,
    IReadOnlyList<string> SuggestedReplies,
    string? Model,
    int TokensIn,
    int TokensOut,
    DateTimeOffset CreatedAtUtc);

/// <summary>Reusable system prompt and sampling preset for AI chat.</summary>
public sealed record AIChatPreset(
    string Id,
    string Name,
    string SystemPrompt,
    string? Model,
    double Temperature = 0.7,
    bool WebSearchEnabled = false)
{
    /// <summary>Built-in starter presets shipped with Spotright.</summary>
    public static IReadOnlyList<AIChatPreset> BuiltInPresets() =>
    [
        new(
            Id: "preset-general",
            Name: "General Assistant",
            SystemPrompt: "You are a helpful, concise assistant inside Spotright. Answer clearly and directly.",
            Model: null,
            Temperature: 0.7,
            WebSearchEnabled: false),
        new(
            Id: "preset-coding",
            Name: "Code Assistant",
            SystemPrompt: "You are a senior software engineer. Provide accurate, minimal, idiomatic code with brief explanations of tradeoffs and edge cases.",
            Model: null,
            Temperature: 0.2,
            WebSearchEnabled: false),
        new(
            Id: "preset-writing",
            Name: "Writing Editor",
            SystemPrompt: "You are a crisp editor. Improve clarity, flow, and tone while preserving the author's original meaning and voice.",
            Model: null,
            Temperature: 0.5,
            WebSearchEnabled: false),
        new(
            Id: "preset-translator",
            Name: "Translator",
            SystemPrompt: "You are a professional bilingual translator. Produce natural, accurate translations while preserving structure and technical terms.",
            Model: null,
            Temperature: 0.3,
            WebSearchEnabled: false),
        new(
            Id: "preset-research",
            Name: "Web Researcher",
            SystemPrompt: "Research the user's question thoroughly, synthesize key facts concisely, and cite authoritative sources whenever available.",
            Model: null,
            Temperature: 0.4,
            WebSearchEnabled: true),
    ];
}

/// <summary>Persisted AI chat conversation containing ordered messages.</summary>
public sealed record AIChatSession(
    string Id,
    string Title,
    string? PresetId,
    string Model,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    IReadOnlyList<AIChatMessage> Messages);

/// <summary>Aggregated usage counters for a single provider and model pair.</summary>
public sealed record AIModelUsage(
    string ProviderId,
    string Model,
    int RequestCount,
    long TokensIn,
    long TokensOut,
    double EstimatedCostUsd)
{
    public long TotalTokens => TokensIn + TokensOut;
}

/// <summary>Aggregated token and cost usage summary since a UTC timestamp.</summary>
public sealed record AIUsageSummary(
    DateTimeOffset SinceUtc,
    int TotalRequests,
    long TotalTokensIn,
    long TotalTokensOut,
    double TotalEstimatedCostUsd,
    IReadOnlyList<AIModelUsage> ByModel)
{
    public long TotalTokens => TotalTokensIn + TotalTokensOut;
}
