// Adapts the first IRuntimeProvider into the small model delegates used by the language and agent routers.
// A provider that is down or answers with an error yields a failure that the callers turn into their
// labelled rules fallback; nothing is invented here.
using VAANI.AI;
using VAANI.Core.Language;

namespace VAANI.App.Composition;

public static class ProviderModelAdapters
{
    public static Func<LanguageModelRequest, CancellationToken, Task<string>> ForLanguage(IRuntimeProvider provider) =>
        async (req, ct) =>
        {
            var r = await provider.GenerateAsync(
                new ChatCompletionRequest(req.Prompt, req.System, "en", ModelRole.GeneralChat, null, req.MaxTokens, 0.0), ct).ConfigureAwait(false);
            if (!r.Succeeded) throw new InvalidOperationException($"{provider.Name}: {r.ErrorMessage ?? r.ErrorCode ?? "generation failed"}");
            return r.Content;
        };

    /// <summary>Returns null when the provider is unavailable (the orchestrator then uses its rules router, By = "rules").</summary>
    public static Func<string, CancellationToken, Task<string?>> ForAgentRouting(IRuntimeProvider provider) =>
        async (prompt, ct) =>
        {
            var r = await provider.GenerateAsync(
                new ChatCompletionRequest(prompt, string.Empty, "en", ModelRole.GeneralChat, null, 256, 0.0), ct).ConfigureAwait(false);
            return r.Succeeded ? r.Content : null;
        };
}
