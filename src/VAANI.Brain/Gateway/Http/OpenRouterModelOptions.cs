// FX 2026-12-14 (D, tester OR measured through Vaani's planner path): PER-MODEL request options of the OpenRouter provider.
//   - reasoning ("thinking") models eat the whole answer budget and return EMPTY text (meta/muse-ember-1.1:free 0/3, deepseek-v4-flash empty at
//     finish=length); with reasoning {effort:"minimal", exclude:true} muse-ember is 20/20 valid, median 1.8-1.9 s. effort "none" is refused (HTTP 400
//     "Reasoning is mandatory"), so it is NEVER sent;
//   - unknown models get NOTHING extra (a plain chat request);
//   - a model that answers empty text with finish=length gets ONE automatic retry with minimal reasoning, and that model id is remembered (learned) in
//     the person's profile so the next call starts right.
using System.Collections.Concurrent;
using System.Text.Json;

namespace VAANI.Brain.Gateway.Http;

public sealed class OpenRouterModelOptions
{
    /// <summary>Known reasoning models (prefixes / exact ids, lower case): minimal reasoning is applied from the first call.</summary>
    public static readonly IReadOnlyList<string> KnownReasoningPrefixes = new[]
    {
        "meta/muse-", "deepseek/deepseek-v4-flash", "deepseek/deepseek-r1", "openai/o1", "openai/o3", "openai/o4", "qwen/qwq", "x-ai/grok-3-mini", "google/gemini-2.5-flash-thinking",
    };

    private readonly ConcurrentDictionary<string, byte> _learned = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Models that ignored "minimal" and still spent the whole answer budget on thinking: they get a hard cap on the thinking tokens (reasoning.max_tokens) and a larger answer budget.</summary>
    private readonly ConcurrentDictionary<string, byte> _capped = new(StringComparer.OrdinalIgnoreCase);
    private const string CapPrefix = "@cap:";
    /// <summary>The thinking-token cap sent for a capped model, and the answer budget of that call.</summary>
    public const int CappedReasoningTokens = 256, CappedMaxTokens = 4096;
    private readonly string? _file;
    private readonly object _io = new();

    /// <param name="file">The profile file of learned reasoning models (null = in memory only).</param>
    public OpenRouterModelOptions(string? file = null)
    {
        _file = file;
        try
        {
            if (_file is not null && File.Exists(_file))
                foreach (var id in JsonSerializer.Deserialize<List<string>>(File.ReadAllText(_file)) ?? new())
                {
                    if (id is not null && id.StartsWith(CapPrefix, StringComparison.Ordinal) && IsPlainId(id[CapPrefix.Length..])) { _capped[id[CapPrefix.Length..]] = 0; _learned[id[CapPrefix.Length..]] = 0; }
                    else if (IsPlainId(id)) _learned[id] = 0;
                }
        }
        catch (Exception) { /* a broken file = nothing learned yet */ }
    }

    /// <summary>Ids that say so themselves ("...-reasoning", "...-thinking"): generic, so a new thinking model is handled from its first call.</summary>
    private static readonly string[] ReasoningMarkers = { "reasoning", "thinking" };

    public static bool IsKnownReasoning(string? model) =>
        model is { Length: > 0 } m && (KnownReasoningPrefixes.Any(p => m.StartsWith(p, StringComparison.OrdinalIgnoreCase))
            || ReasoningMarkers.Any(w => m.Contains(w, StringComparison.OrdinalIgnoreCase)));

    /// <summary>True when minimal reasoning is sent for this model (known, or learned from an empty answer).</summary>
    public bool NeedsMinimalReasoning(string? model) => IsKnownReasoning(model) || (model is not null && _learned.ContainsKey(model));

    public bool IsLearned(string? model) => model is not null && _learned.ContainsKey(model);

    /// <summary>True when this model needs the hard thinking cap (learned from an empty answer that "minimal" did not fix).</summary>
    public bool NeedsCappedReasoning(string? model) => model is not null && _capped.ContainsKey(model);

    /// <summary>Remembers a model that stayed empty at finish=length even with minimal reasoning (written to the profile file).</summary>
    public void LearnCapped(string model)
    {
        if (!IsPlainId(model) || !_capped.TryAdd(model, 0)) return;
        _learned[model] = 0;
        Save();
    }

    private void Save()
    {
        if (_file is null) return;
        lock (_io)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                var all = _learned.Keys.Where(k => !_capped.ContainsKey(k)).Concat(_capped.Keys.Select(k => CapPrefix + k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
                File.WriteAllText(_file, JsonSerializer.Serialize(all));
            }
            catch (Exception) { /* remembered for this run */ }
        }
    }

    /// <summary>Remembers a model that answered empty text at finish=length (written to the profile file).</summary>
    public void Learn(string model)
    {
        if (!IsPlainId(model) || !_learned.TryAdd(model, 0)) return;
        Save();
    }

    /// <summary>The reasoning object for a model, or null (= send nothing extra). Never effort "none".</summary>
    public System.Text.Json.Nodes.JsonObject? ReasoningFor(string? model) =>
        NeedsCappedReasoning(model) ? CappedReasoning() : NeedsMinimalReasoning(model) ? MinimalReasoning() : null;

    /// <summary>A hard cap on the thinking tokens (OpenRouter reasoning.max_tokens; effort and max_tokens are never sent together). The thinking is not returned.</summary>
    public static System.Text.Json.Nodes.JsonObject CappedReasoning() => new() { ["max_tokens"] = CappedReasoningTokens, ["exclude"] = true };

    public static System.Text.Json.Nodes.JsonObject MinimalReasoning() => new() { ["effort"] = "minimal", ["exclude"] = true };

    private static bool IsPlainId(string? id) => id is { Length: > 2 and <= 200 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '.' or '_' or '-' or ':');
}
