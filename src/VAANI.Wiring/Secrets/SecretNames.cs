// Names of the secrets the settings UI and the gateway know (openrouter_key / gemini_key / claude_key / openai_key).
namespace VAANI.Wiring.Secrets;

public static class SecretNames
{
    public const string OpenAiKey = "openai_key";
    public const string ClaudeKey = "claude_key";
    public const string GeminiKey = "gemini_key";
    /// <summary>FX 2026-12-14: the OpenRouter key (DPAPI store only; never shown, logged or sent anywhere but openrouter.ai in the Authorization header).</summary>
    public const string OpenRouterKey = "openrouter_key";

    /// <summary>The key of the "Custom OpenAI-compatible endpoint" card (LM Studio / Ollama / vLLM / Groq / Together / Mistral / DeepSeek ...). Optional for a server on this PC.</summary>
    public const string CustomKey = "custom_key";

    public static readonly IReadOnlyList<string> All = new[] { OpenRouterKey, GeminiKey, ClaudeKey, OpenAiKey, CustomKey };

    public static bool IsKnown(string? name) =>
        name is not null && All.Contains(name, StringComparer.Ordinal);
}
