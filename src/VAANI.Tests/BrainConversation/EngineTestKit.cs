// W3Aa test kit: scripted fakes for the conversation engine (no network, no GPU, no model).
using System.Text.Encodings.Web;
using System.Text.Json;
using VAANI.Brain.Conversation;
using VAANI.Brain.Ears;
using VAANI.Core.Models;

namespace VAANI.Tests.BrainConversation;

internal sealed class ListTriggerLog : ITriggerLog
{
    private readonly object _gate = new();
    private readonly List<TriggerLogEntry> _entries = new();

    public IReadOnlyList<TriggerLogEntry> Entries { get { lock (_gate) return _entries.ToList(); } }

    public void Record(TriggerLogEntry entry) { lock (_gate) _entries.Add(entry); }
}

internal sealed class ThrowingTriggerLog : ITriggerLog
{
    public void Record(TriggerLogEntry entry) => throw new IOException("disk full");
}

internal sealed class ScriptedPlanner : IConversationPlanner
{
    private readonly Func<string, ConversationContext, CancellationToken, Task<PlannerResult>> _f;
    private int _calls;

    public ScriptedPlanner(Func<string, ConversationContext, CancellationToken, Task<PlannerResult>> f) => _f = f;

    public int Calls => Volatile.Read(ref _calls);

    public Task<PlannerResult> PlanAsync(string userText, ConversationContext context, CancellationToken ct)
    {
        Interlocked.Increment(ref _calls);
        return _f(userText, context, ct);
    }
}

internal static class Kit
{
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static readonly (LanguageCode Lang, string Wire)[] Langs =
        { (LanguageCode.English, "english"), (LanguageCode.Hindi, "hindi"), (LanguageCode.Hinglish, "hinglish") };

    /// <summary>Model delegate that always answers <paramref name="answer"/> and counts its calls.</summary>
    public static Func<ModelRequest, CancellationToken, Task<string>> Model(string answer, Action? onCall = null) =>
        (_, _) => { onCall?.Invoke(); return Task.FromResult(answer); };

    public static ConversationContext Ctx(LanguageCode hint = LanguageCode.Auto, StandingInstruction[]? instructions = null,
        RunningWork[]? running = null, string? pending = null, bool speaking = false, RecentTurn[]? recent = null) =>
        new(recent ?? Array.Empty<RecentTurn>(), pending, running ?? Array.Empty<RunningWork>(), instructions ?? Array.Empty<StandingInstruction>(), hint, speaking);

    public static string Ser(Dictionary<string, object?> d) => JsonSerializer.Serialize(d, Json);

    public static Dictionary<string, object?> Base(string kind, string lang, double confidence = 0.9) => new()
    {
        ["kind"] = kind,
        ["language"] = lang,
        ["confidence"] = confidence,
        ["needs_big_brain"] = false,
        ["big_brain_reason"] = "",
        ["privacy"] = "normal",
        ["clarifying_question"] = false,
        ["standing_instruction_id"] = null,
    };

    public static string Reply(string lang, string text, double confidence = 0.9, bool clarifying = false)
    {
        var d = Base("reply", lang, confidence);
        d["reply"] = text;
        d["clarifying_question"] = clarifying;
        return Ser(d);
    }

    public static string Act(string lang, string action, string target, double confidence = 0.9, string why = "the user asked to open it",
        string? instruction = null, Dictionary<string, string>? args = null, string? reply = null)
    {
        var d = Base("act", lang, confidence);
        d["action"] = new Dictionary<string, object?> { ["action"] = action, ["target"] = target, ["args"] = args ?? new Dictionary<string, string>() };
        d["why"] = why;
        d["standing_instruction_id"] = instruction;
        if (reply is not null) d["reply"] = reply;
        return Ser(d);
    }

    public static string Work(string lang, string goal, string category = "research", string size = "large", int tokens = 4000,
        double confidence = 0.9, bool needsBig = true, string reason = "long research report", string privacy = "normal",
        string why = "the user asked for a report", string? instruction = null)
    {
        var d = Base("work", lang, confidence);
        d["work"] = new Dictionary<string, object?> { ["goal"] = goal, ["category"] = category, ["size"] = size, ["estimated_output_tokens"] = tokens };
        d["needs_big_brain"] = needsBig;
        d["big_brain_reason"] = reason;
        d["privacy"] = privacy;
        d["why"] = why;
        d["standing_instruction_id"] = instruction;
        return Ser(d);
    }

    public static string Remember(string lang, string text, string topic = "preferences", double confidence = 0.9, string why = "the user asked me to remember it")
    {
        var d = Base("remember", lang, confidence);
        d["memory"] = new Dictionary<string, object?> { ["text"] = text, ["topic"] = topic };
        d["why"] = why;
        return Ser(d);
    }

    public const string EarsTask = "{\"addressed\":\"yes\",\"act\":\"task\",\"target\":null,\"confidence\":0.9,\"reason\":\"a request\"}";
    public const string EarsStopAll = "{\"addressed\":\"yes\",\"act\":\"stop_all\",\"target\":null,\"confidence\":0.95,\"reason\":\"stop everything\"}";
    public const string EarsStopAllLow = "{\"addressed\":\"yes\",\"act\":\"stop_all\",\"target\":null,\"confidence\":0.6,\"reason\":\"maybe stop\"}";
    public const string EarsStopSpeech = "{\"addressed\":\"yes\",\"act\":\"stop_speech\",\"target\":null,\"confidence\":0.9,\"reason\":\"be quiet\"}";

    public static string EarsCancel(string id) => $"{{\"addressed\":\"yes\",\"act\":\"cancel_one\",\"target\":\"{id}\",\"confidence\":0.9,\"reason\":\"cancel that one\"}}";

    public static EarsService Ears(string answer, Action? onCall = null) =>
        new((_, _) => { onCall?.Invoke(); return Task.FromResult(answer); });

    public static ConversationEngine Engine(string plannerAnswer, ITriggerLog log, EarsService? ears = null, double threshold = ConversationEngine.DefaultClarifyThreshold)
        => new(new ModelConversationPlanner(Model(plannerAnswer)), log, ears, null, threshold);
}
