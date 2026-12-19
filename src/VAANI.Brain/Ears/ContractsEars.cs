// Brain-Ears shared contract (A4a). 
//   lines 20-26  ACTS / SCREEN_ACTS / ADDRESSED / CONTROL_ACTS enums + clip helper  -> EarsAct, EarsAddressed, EarsWire, EarsText.Clip
//   lines 62-75  buildVoiceContext                                                   -> EarsContext.Build
// A spoken turn is READ by a language-model call that returns a validated packet (closed enums, confidence); a pure policy then decides.
// Differences from the JS source (deliberate, documented):
//   - a blank / whitespace-only pending question becomes null (JS kept "" for a whitespace string); null list entries are skipped instead of throwing.
//   - recent "who": "you" / "person" / "user" map to "person", everything else to "assistant" (JS: who==='you' || role==='user').
using System.Globalization;
using System.Text;

namespace VAANI.Brain.Ears;

/// <summary>What a spoken sentence asks for (closed set; wire names in <see cref="EarsWire.Act"/>).</summary>
public enum EarsAct { StopAll, StopSpeech, CancelOne, AnswerPending, ScreenExplain, OverlayClear, Task, Question, Chat, NotForMe, Unclear }

/// <summary>Is the sentence meant for the assistant at all.</summary>
public enum EarsAddressed { Yes, No, Unsure }

/// <summary>How the turn reached the ears.</summary>
public enum EarsVia { Unknown, FollowUp, Wake, Button }

/// <summary>The three equal languages.</summary>
public enum EarsLanguage { English, Hinglish, Hindi }

/// <summary>What the policy decided for this turn.</summary>
public enum EarsDecisionKind { ControlStopAll, ControlStopSpeech, ControlCancelOne, ScreenExplain, OverlayClear, Drop, Unclear, Confirm, Pass }

/// <summary>One model call: system prompt, user prompt, token budget.</summary>
public sealed record EarsRequest(string System, string Prompt, int MaxTokens);

/// <summary>A task that is running right now (the only legal cancel_one targets).</summary>
public sealed record RunningTask(string Id, string Title);

/// <summary>A recent conversation line. <c>Who</c> is "person" or "assistant".</summary>
public sealed record RecentLine(string Who, string Text);

/// <summary>Raw input from the voice layer (unbounded, untrusted).</summary>
public sealed record EarsInput
{
    public string Text { get; init; } = "";
    public EarsVia Via { get; init; } = EarsVia.Unknown;
    public bool Explicit { get; init; }
    public bool Speaking { get; init; }
    public IReadOnlyList<RunningTask> Running { get; init; } = [];
    public string? Pending { get; init; }
    public IReadOnlyList<RecentLine> Recent { get; init; } = [];
    public string? Language { get; init; }
    public double? AsrConfidence { get; init; }
}

/// <summary>The bounded situation block the model judges (port of buildVoiceContext).</summary>
public sealed record EarsContext(string Sentence, EarsVia Via, bool Explicit, bool Speaking,
    IReadOnlyList<RunningTask> Running, string? Pending, IReadOnlyList<RecentLine> Recent, string? Language, double? AsrConfidence)
{
    public const int SentenceMax = 400, RunningMax = 6, IdMax = 40, TitleMax = 80, PendingMax = 200, RecentMax = 4, RecentTextMax = 120;

    /// <summary>An empty situation (no sentence, nothing running, nothing pending).</summary>
    public static EarsContext Empty { get; } = new("", EarsVia.Unknown, false, false, [], null, [], null, null);

    /// <summary>Bounds and normalises raw input. Never throws; null input gives <see cref="Empty"/>.</summary>
    public static EarsContext Build(EarsInput? input)
    {
        if (input is null) return Empty;
        try
        {
            var via = Enum.IsDefined(input.Via) ? input.Via : EarsVia.Unknown;

            var running = new List<RunningTask>();
            foreach (var r in (input.Running ?? []).Take(RunningMax))
            {
                if (r is null) continue;
                var id = EarsText.Slice(r.Id ?? "", IdMax);
                if (id.Length == 0) continue;
                running.Add(new RunningTask(id, EarsText.Clip(r.Title, TitleMax)));
            }

            string? pending = null;
            if (!string.IsNullOrWhiteSpace(input.Pending))
            {
                var p = EarsText.Clip(input.Pending, PendingMax);
                pending = p.Length == 0 ? null : p;
            }

            var src = (input.Recent ?? []).Where(x => x is not null).ToList();
            var recent = src.Skip(Math.Max(0, src.Count - RecentMax))
                .Select(x => new RecentLine(NormalizeWho(x.Who), EarsText.Clip(x.Text, RecentTextMax)))
                .ToList();

            double? asr = null;
            if (input.AsrConfidence is double a && double.IsFinite(a) && a > 0)
                asr = Math.Floor(a * 100 + 0.5) / 100;   // JS Math.round(x*100)/100 (half rounds up)

            return new EarsContext(EarsText.Clip(input.Text, SentenceMax), via, input.Explicit, input.Speaking,
                running, pending, recent, input.Language, asr);
        }
        catch (Exception)
        {
            // Build is documented never to throw: an unusable input is an empty situation, not a crash of the voice loop.
            return Empty;
        }
    }

    private static string NormalizeWho(string? who) =>
        who is not null && (who.Equals("you", StringComparison.OrdinalIgnoreCase) || who.Equals("person", StringComparison.OrdinalIgnoreCase)
            || who.Equals("user", StringComparison.OrdinalIgnoreCase)) ? "person" : "assistant";
}

/// <summary>A validated understanding of one turn. <c>By</c>: "model" (model) or "rules" (labelled degraded fallback).</summary>
public sealed record EarsPacket(EarsAddressed Addressed, EarsAct Act, string? Target, double Confidence, string Reason, string By, bool InvalidTarget = false);

/// <summary>What the pure policy decided for this turn.</summary>
public sealed record EarsDecision(EarsDecisionKind Do, string Reason, string? Target = null, EarsAct? Act = null);

/// <summary>The outcome of reading one turn. <c>By</c>: "model" | "rules" | "none".</summary>
public sealed record EarsResult(EarsPacket? Packet, EarsContext Context, string By, long Ms, string? Error);

/// <summary>snake_case wire names used in the model JSON and the sealed set.</summary>
public static class EarsWire
{
    private static readonly string[] ActNames =
        ["stop_all", "stop_speech", "cancel_one", "answer_pending", "screen_explain", "overlay_clear", "task", "question", "chat", "not_for_me", "unclear"];
    private static readonly string[] AddressedNames = ["yes", "no", "unsure"];
    private static readonly string[] ViaNames = ["unknown", "follow-up", "wake", "button"];
    private static readonly string[] DecisionNames =
        ["control_stop_all", "control_stop_speech", "control_cancel_one", "screen_explain", "overlay_clear", "drop", "unclear", "confirm", "pass"];

    public static IReadOnlyList<EarsAct> AllActs { get; } = Enum.GetValues<EarsAct>();

    public static string Act(EarsAct a) => Name(ActNames, (int)a, nameof(a));

    /// <summary>Exact, case-sensitive member of the closed set only.</summary>
    public static bool TryParseAct(string? s, out EarsAct act)
    {
        var i = s is null ? -1 : Array.IndexOf(ActNames, s);
        act = i >= 0 ? (EarsAct)i : default;
        return i >= 0;
    }

    public static string Addressed(EarsAddressed a) => Name(AddressedNames, (int)a, nameof(a));

    public static bool TryParseAddressed(string? s, out EarsAddressed a)
    {
        var i = s is null ? -1 : Array.IndexOf(AddressedNames, s);
        a = i >= 0 ? (EarsAddressed)i : default;
        return i >= 0;
    }

    public static string Via(EarsVia v) => Name(ViaNames, (int)v, nameof(v));

    /// <summary>"follow-up" / "wake" / "button"; anything else is Unknown.</summary>
    public static EarsVia ParseVia(string? s) => s switch
    {
        "follow-up" => EarsVia.FollowUp,
        "wake" => EarsVia.Wake,
        "button" => EarsVia.Button,
        _ => EarsVia.Unknown,
    };

    public static string Decision(EarsDecisionKind d) => Name(DecisionNames, (int)d, nameof(d));

    public static bool IsControl(EarsAct a) => a is EarsAct.StopAll or EarsAct.StopSpeech or EarsAct.CancelOne;

    public static bool IsScreen(EarsAct a) => a is EarsAct.ScreenExplain or EarsAct.OverlayClear;

    private static string Name(string[] names, int i, string param) =>
        i >= 0 && i < names.Length ? names[i] : throw new ArgumentOutOfRangeException(param, i, "not a member of the closed set");
}

/// <summary>Text bounding helpers (port of <c>clip</c>, voice-understand.mjs line 25).</summary>
public static class EarsText
{
    /// <summary>
    /// Exactly <c>String(s).replace(/\s+/g,' ').trim().slice(0,max)</c>: collapse every whitespace run to one space, trim, then cut to
    /// <paramref name="max"/> UTF-16 units (a cut may end on the single collapsed space, as in the JS source). Linear, stops early.
    /// </summary>
    public static string Clip(string? s, int max)
    {
        if (string.IsNullOrEmpty(s) || max <= 0) return "";
        var sb = new StringBuilder(Math.Min(s.Length, max));
        var pendingSpace = false;
        foreach (var ch in s)
        {
            if (char.IsWhiteSpace(ch) || ch == '﻿') { pendingSpace = sb.Length > 0; continue; }
            if (pendingSpace) { sb.Append(' '); pendingSpace = false; if (sb.Length >= max) break; }
            sb.Append(ch);
            if (sb.Length >= max) break;
        }
        return sb.ToString();
    }

    /// <summary>Plain prefix cut (ids are not whitespace-collapsed, as in the JS source).</summary>
    public static string Slice(string s, int max) => s.Length <= max ? s : s[..max];

    internal static string Fixed2(double c) => c.ToString("0.00", CultureInfo.InvariantCulture);
}
