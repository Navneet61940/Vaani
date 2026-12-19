// Owner 2026-12-16 (docs/PLAN_WORKTRAIL_WINDOWDESK_2026-12-15.md Part 3, tier T2): "the large model only for large programming / research". A planner that asks the
// SELF BRAIN in its SCREEN MODE (ScreenBrainPrompt) first. It only ever turns the model's decision into an ACT of the closed screen / window set; EVERYTHING else
// (reply, ask, handoff, an unusable or slow answer, an unknown action, an undo with nothing to undo, any fault) goes to the inner planner (the normal brain / ladder)
// exactly as before, so a failure here can only cost the time of one small call, never an answer.
// The act is returned as a self-brain plan, so the engine ASKS the person first (MustConfirm) like every self-brain act: measured 2026-12-16 on the sealed
// holdout the 14B acted on 2 of 9 must-not-act sentences (one was a plain question), so no unconfirmed act is taken from the small brain yet.
// Off by default (ScreenFirstOptions.Enabled). The decision "is this window work?" is the model's (kind handoff), never a word list.
using System.Text.Json;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Language;
using VAANI.Core.Models;

namespace VAANI.Brain.SelfBrain;

/// <summary>What the screen mode is told: the windows, and the work trail's state (so "undo that" with nothing to undo is not acted on).</summary>
public sealed record ScreenSituation(IReadOnlyList<ScreenWindowFact> Windows, int TrailSteps, bool CanBack, bool CanForward);

public sealed class ScreenFirstPlanner : IConversationPlanner
{
    public static readonly TimeSpan DefaultBudget = TimeSpan.FromSeconds(10);

    private readonly IConversationPlanner _inner;
    private readonly Func<SelfBrainRequest, CancellationToken, Task<string>> _screenBrain;
    private readonly Func<ScreenSituation> _situation;
    private readonly Func<bool> _enabled;
    private readonly TimeSpan _budget;
    private readonly TimeProvider _time;

    /// <summary>Called with a short step label ("screen.act", "screen.handoff", "screen.fault") for the diagnostics; never carries the person's words.</summary>
    public Action<string>? OnStep { get; init; }

    public ScreenFirstPlanner(IConversationPlanner inner, Func<SelfBrainRequest, CancellationToken, Task<string>> screenBrain, Func<ScreenSituation> situation,
        Func<bool> enabled, TimeSpan? budget = null, TimeProvider? time = null)
    {
        _inner = inner; _screenBrain = screenBrain; _situation = situation; _enabled = enabled;
        _budget = budget is { } b && b > TimeSpan.Zero ? b : DefaultBudget; _time = time ?? TimeProvider.System;
    }

    public async Task<PlannerResult> PlanAsync(string userText, ConversationContext context, CancellationToken ct)
    {
        PlannerResult? plan;
        var hit = TakePrefetch(userText);
        if (hit is not null)
        {
            // Skydive S5 (speculative PLANNING, never speculative acting): the same words were already read while the person was still speaking
            Step("screen.prefetch_hit");
            try { plan = await hit.WaitAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { plan = null; }
        }
        else plan = await TryScreenAsync(userText, context, ct).ConfigureAwait(false);
        return plan ?? await _inner.PlanAsync(userText, context, ct).ConfigureAwait(false);
    }

    // ---- Skydive S5 streaming start, honest form. Starting an ACT before the sentence is final is refused by the executor's voice-confidence rule (a partial has no
    // speech-to-text confidence, so it can never act). What CAN start early is the READING: the small model plans the stable partial while the person is still
    // finishing / the endpoint silence runs. The plan is used ONLY when the final sentence is the same words; it is never executed from here, so every gate
    // (confidence, session, confirmation, kill switch) still runs on the final turn exactly as before.
    public static readonly TimeSpan PrefetchMaxAge = TimeSpan.FromSeconds(8);
    private readonly object _pfLock = new();
    private string? _pfKey;
    private Task<PlannerResult?>? _pfTask;
    private DateTimeOffset _pfAt;

    /// <summary>Plans the words heard so far in the background. A second call with the same words does nothing; different words replace the earlier one (its answer is dropped).</summary>
    public void Prefetch(string partialText, ConversationContext context)
    {
        var key = Normalize(partialText);
        if (key.Length == 0) return;
        lock (_pfLock)
        {
            if (_pfKey == key && _time.GetUtcNow() - _pfAt < PrefetchMaxAge) return;
            _pfKey = key; _pfAt = _time.GetUtcNow();
            _pfTask = Task.Run(() => TryScreenAsync(partialText, context, CancellationToken.None));
        }
    }

    private Task<PlannerResult?>? TakePrefetch(string finalText)
    {
        var key = Normalize(finalText);
        lock (_pfLock)
        {
            var t = _pfTask;
            var ok = t is not null && _pfKey == key && key.Length > 0 && _time.GetUtcNow() - _pfAt < PrefetchMaxAge;
            _pfKey = null; _pfTask = null;          // used once, or dropped when the words differ
            return ok ? t : null;
        }
    }

    /// <summary>Lower case, single spaces, no trailing punctuation: "Windows ko Left-Right kar do." == "windows ko left-right kar do".</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var sb = new System.Text.StringBuilder(text.Length);
        var space = false;
        foreach (var ch in text.Trim().ToLowerInvariant())
        {
            if (char.IsWhiteSpace(ch)) { space = sb.Length > 0; continue; }
            if (space) { sb.Append(' '); space = false; }
            sb.Append(ch);
        }
        return sb.ToString().TrimEnd('.', ',', '!', '?', ';', ':', '\u0964', ' ');
    }

    private async Task<PlannerResult?> TryScreenAsync(string userText, ConversationContext context, CancellationToken ct)
    {
        bool on;
        try { on = _enabled(); } catch (Exception) { return null; }
        if (!on || string.IsNullOrWhiteSpace(userText)) return null;
        try
        {
            var lang = VaaniLanguage.OrDefault(context.LanguageHint);
            var s = _situation();
            var recent = (context.Recent ?? Array.Empty<RecentTurn>()).Where(r => r is not null).Select(r => (r.Who ?? "person", r.Text ?? "")).ToList();
            var user = ScreenBrainPrompt.BuildUserPrompt(userText, ConversationWire.Language(lang), s.Windows, s.TrailSteps, s.CanBack, s.CanForward, recent);
            var req = new SelfBrainRequest(ScreenBrainPrompt.System, user, ScreenBrainPrompt.MaxTokens, ScreenBrainPrompt.Schema);

            using var budget = new CancellationTokenSource(_budget, _time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, budget.Token);
            string raw;
            try { raw = await _screenBrain(req, linked.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { Step("screen.fault"); return null; }                    // too slow, not running, any fault: the normal brain answers

            var act = Parse(raw, s);
            if (act is null) { Step("screen.handoff"); return null; }
            Step("screen.act");
            var packet = new ConversationPlanPacket(TurnKind.Act, lang, null, act, null, null, BrainLadder.SelfBrainConfidence, false, "", PrivacyClass.Private, false, SelfBrainNames.By)
            { Why = "the self brain's screen mode read this as window work", MustConfirm = VAANI.Brain.Actions.ActionCatalog.Find(act.Action)?.Tier != VAANI.Core.Models.PermissionTier.Level1Read };
            return new PlannerResult(packet, null) { Attempts = 1, LadderSteps = new[] { "screen" } };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { Step("screen.fault"); return null; }
    }

    private void Step(string s) { try { OnStep?.Invoke(s); } catch (Exception) { } }

    /// <summary>The act of a well-formed answer, or null (reply / ask / handoff / anything unusable). Never throws.</summary>
    public static ActionRequest? Parse(string? raw, ScreenSituation s)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("do", out var d) || d.ValueKind != JsonValueKind.String) return null;
            var name = d.GetString() ?? "";
            if (!ScreenBrainPrompt.ActNames.Contains(name, StringComparer.Ordinal)) return null;       // reply / ask / handoff / unknown
            if (name == "work_back" && !s.CanBack) return null;                                         // nothing to undo: the normal brain says so
            if (name == "work_forward" && !s.CanForward) return null;
            var target = r.TryGetProperty("target", out var t) && t.ValueKind == JsonValueKind.String ? (t.GetString() ?? "").Trim() : "";
            var args = new Dictionary<string, string>(StringComparer.Ordinal);
            if (r.TryGetProperty("args", out var a) && a.ValueKind == JsonValueKind.Object)
                foreach (var p in a.EnumerateObject())
                    if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { } v && v.Trim().Length > 0) args[p.Name] = v.Trim();   // empty values are "not given"
            var req = new ActionRequest(name, target, args);
            return ActionCatalog.Check(req).Ok ? req : null;
        }
        catch (JsonException) { return null; }
    }
}
