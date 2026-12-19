// Pure validation of a planner model answer into a ConversationPlanPacket (W3Aa). A model answer becomes a packet only when it is exactly
// the contract; it is never guessed into shape. Never throws.
// Strictness (deliberate, documented):
//   - input > MaxRawChars, no JSON object, a root that is not an object (arrays included), prose around the object, JSON nesting deeper
//     than MaxJsonDepth, duplicate keys at any level -> rejected. <think> blocks and one ``` / ```json fence around the object are removed first.
//   - closed enums: exact lower-case wire names only (ConversationWire). Booleans must be JSON booleans, confidence a finite JSON number in [0,1].
//   - payload must match kind: reply -> "reply" text; act -> "action"; work -> "work"; remember -> "memory"; a payload of another kind
//     (non-null) -> rejected. "reply" is optional for act / work / remember (a short spoken line).
//   - action / arg names are snake_case identifiers; target, arg values, goal, memory text and reply text are cleaned (control, bidi,
//     zero-width chars removed, whitespace collapsed) and REJECTED when still over their cap (an action or a reply is never cut silently).
//     Only explanatory fields ("why", "big_brain_reason") are clipped.
//   - a cited standing_instruction_id must be present in the context; otherwise rejected.
//   - missing privacy -> Private (fail-safe: nothing leaves the machine); missing needs_big_brain / clarifying_question -> false.
//   - an act must name an entry of the ACTION CATALOGUE (VAANI.Brain.Actions.ActionCatalog) with a target / args that fit its schema; this is
//     checked LAST (after every structural rule) and the rejection carries a typed code (PlanValidation.Rejection) so the engine asks the
//     person instead of guessing or saying it cannot think (2026-12-14: the model used to invent names like open_calculator / decline).
//   - unknown fields are ignored. Prompt-injection text inside a string field stays plain text in that field: it cannot change the kind, add a
//     payload, or cite an instruction that is not in the context.
using System.Text.Json;
using VAANI.Core.Models;

namespace VAANI.Brain.Conversation;

public sealed record PlanValidation(ConversationPlanPacket? Packet, string? Reason)
{
    public bool Ok => Packet is not null;

    /// <summary>Set when the only problem is the act against the action catalogue (unknown name, missing / bad target or argument).</summary>
    public VAANI.Brain.Actions.ActionCheckCode? Rejection { get; init; }

    /// <summary>The language the rejected answer was written in (the question to the person uses it).</summary>
    public LanguageCode? RejectedLanguage { get; init; }
}

public static class ConversationPlanValidator
{
    public const int MaxRawChars = 32 * 1024;
    public const int MaxJsonDepth = 4;
    public const int ReplyMax = 1200, ActionNameMax = 40, TargetMax = 300, ArgKeyMax = 40, ArgValueMax = 300, ArgCountMax = 8,
        GoalMax = 1000, TitleMax = 80, MemoryTextMax = 500, TopicMax = 80, ReasonMax = 200, WhyMax = 200, InstructionIdMax = 64;
    public const int EstimatedTokensMax = 200_000;
    public const string ByModel = "model";

    private static readonly JsonDocumentOptions JsonOptions = new() { MaxDepth = MaxJsonDepth, AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow };

    public static PlanValidation Validate(string? raw, ConversationContext? context) => ValidateGuarded(raw, context, unwrap: true);

    /// <summary>The same checks for ONE object that <see cref="PlanReplyNormalizer"/> already cut out of the reply (no &lt;think&gt; / fence unwrapping: a
    /// "&lt;think&gt;" inside one of its strings is content). The text must still be exactly one {...}.</summary>
    public static PlanValidation ValidateObject(string? json, ConversationContext? context) => ValidateGuarded(json, context, unwrap: false);

    private static PlanValidation ValidateGuarded(string? raw, ConversationContext? context, bool unwrap)
    {
        try
        {
            return ValidateCore(raw, context ?? ConversationContext.Empty, unwrap);
        }
        catch (Exception)
        {
            // JsonException, depth overflow, out-of-memory-sized strings: an unusable answer is "no plan", never a crash of the turn.
            return Fail("unparseable answer");
        }
    }

    /// <summary>Consistency check for a packet from ANY planner (the engine runs it again). Null when the packet is acceptable.</summary>
    public static string? CheckPacket(ConversationPlanPacket? p, ConversationContext? context)
    {
        if (p is null) return "no plan";
        if (!Enum.IsDefined(p.Kind)) return "unknown kind";
        if (p.Language is not (LanguageCode.English or LanguageCode.Hindi or LanguageCode.Hinglish)) return "language must be english, hindi or hinglish";
        if (!double.IsFinite(p.Confidence) || p.Confidence is < 0 or > 1) return "confidence must be finite and in [0,1]";
        if (!Enum.IsDefined(p.Privacy)) return "unknown privacy";
        switch (p.Kind)
        {
            case TurnKind.Reply:
                if (string.IsNullOrWhiteSpace(p.ReplyText)) return "reply without reply text";
                if (p.Action is not null || p.Work is not null || p.Memory is not null) return "reply with an action / work / memory payload";
                break;
            case TurnKind.Act:
                if (p.Action is null || !ConversationText.IsIdentifier(p.Action.Action, ActionNameMax)) return "act without a valid action";
                if (p.Work is not null || p.Memory is not null) return "act with a work / memory payload";
                break;
            case TurnKind.Work:
                if (p.Work is null || string.IsNullOrWhiteSpace(p.Work.Goal) || !Enum.IsDefined(p.Work.Category) || !Enum.IsDefined(p.Work.Size)) return "work without a valid brief";
                if (p.Action is not null || p.Memory is not null) return "work with an action / memory payload";
                break;
            case TurnKind.Remember:
                if (p.Memory is null || string.IsNullOrWhiteSpace(p.Memory.Text)) return "remember without a memory";
                if (p.Action is not null || p.Work is not null) return "remember with an action / work payload";
                break;
        }
        if (p.IsClarifyingQuestion && p.Kind != TurnKind.Reply) return "a clarifying question must be a reply";
        if (p.NeedsBigBrain && string.IsNullOrWhiteSpace(p.BigBrainReason)) return "needs_big_brain without a reason";
        if (p.StandingInstructionId is not null && FindInstruction(p.StandingInstructionId, context) is null)
            return "cited standing instruction is not in the context";
        return null;
    }

    /// <summary>The standing instruction with exactly this id in the context, or null.</summary>
    public static StandingInstruction? FindInstruction(string? id, ConversationContext? context)
    {
        if (string.IsNullOrEmpty(id)) return null;
        foreach (var s in (context?.StandingInstructions ?? []))
            if (s is not null && string.Equals(s.Id, id, StringComparison.Ordinal)) return s;
        return null;
    }

    private static PlanValidation ValidateCore(string? raw, ConversationContext ctx, bool unwrap)
    {
        if (raw is null) return Fail("no answer");
        if (raw.Length > MaxRawChars) return Fail("answer too large");
        var trimmed = raw.Trim();
        var json = unwrap ? Unwrap(raw) : trimmed.Length >= 2 && trimmed[0] == '{' && trimmed[^1] == '}' ? trimmed : null;
        if (json is null) return Fail("the answer is not one JSON object");

        using var doc = JsonDocument.Parse(json, JsonOptions);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return Fail("root is not an object");
        var f = Fields(root);
        if (f is null) return Fail("duplicate key");

        if (!TryString(f, "kind", out var kindS) || !ConversationWire.TryParseKind(kindS, out var kind)) return Fail("kind is not a closed value");
        if (!TryString(f, "language", out var langS) || !ConversationWire.TryParseLanguage(langS, out var lang)) return Fail("language is not a closed value");

        if (!f.TryGetValue("confidence", out var confEl) || confEl.ValueKind != JsonValueKind.Number || !confEl.TryGetDouble(out var conf)
            || !double.IsFinite(conf) || conf is < 0 or > 1)
            return Fail("confidence must be a finite number in [0,1]");

        var privacy = PrivacyClass.Private;
        if (f.TryGetValue("privacy", out var privEl) && privEl.ValueKind != JsonValueKind.Null)
        {
            if (privEl.ValueKind != JsonValueKind.String || !ConversationWire.TryParsePrivacy(privEl.GetString(), out privacy)) return Fail("privacy is not a closed value");
        }

        if (!TryBool(f, "needs_big_brain", out var needsBig)) return Fail("needs_big_brain must be a boolean");
        if (!TryBool(f, "clarifying_question", out var clarifying)) return Fail("clarifying_question must be a boolean");
        if (!TryOptionalString(f, "big_brain_reason", out var bigReasonRaw)) return Fail("big_brain_reason must be a string");
        var bigReason = ConversationText.Clip(bigReasonRaw, ReasonMax);
        if (!TryOptionalString(f, "why", out var whyRaw)) return Fail("why must be a string");
        var why = ConversationText.Clip(whyRaw, WhyMax);

        // reply text
        if (!TryOptionalString(f, "reply", out var replyRaw)) return Fail("reply must be a string");
        string? reply = null;
        if (replyRaw is not null)
        {
            reply = ConversationText.CleanStrict(replyRaw, ReplyMax);
            if (reply is null) return Fail("reply text too long");
            if (reply.Length == 0) reply = null;
        }

        // payloads: present = a non-null value
        var hasAction = Present(f, "action");
        var hasWork = Present(f, "work");
        var hasMemory = Present(f, "memory");

        ActionRequest? action = null;
        WorkBrief? work = null;
        MemoryItem? memory = null;
        switch (kind)
        {
            case TurnKind.Reply:
                if (hasAction || hasWork || hasMemory) return Fail("reply with an action / work / memory payload");
                if (reply is null) return Fail("reply without reply text");
                break;
            case TurnKind.Act:
                if (hasWork || hasMemory) return Fail("act with a work / memory payload");
                if (!hasAction) return Fail("act without an action");
                action = ReadAction(f["action"], out var aErr);
                if (action is null) return Fail(aErr);
                break;
            case TurnKind.Work:
                if (hasAction || hasMemory) return Fail("work with an action / memory payload");
                if (!hasWork) return Fail("work without a brief");
                work = ReadWork(f["work"], out var wErr);
                if (work is null) return Fail(wErr);
                break;
            case TurnKind.Remember:
                if (hasAction || hasWork) return Fail("remember with an action / work payload");
                if (!hasMemory) return Fail("remember without a memory");
                memory = ReadMemory(f["memory"], out var mErr);
                if (memory is null) return Fail(mErr);
                break;
        }

        if (clarifying && kind != TurnKind.Reply) return Fail("a clarifying question must be a reply");
        if (needsBig && bigReason.Length == 0) return Fail("needs_big_brain without a reason");
        if (kind != TurnKind.Reply && why.Length == 0) return Fail("act / work / remember without a why");

        if (!TryOptionalString(f, "standing_instruction_id", out var siRaw)) return Fail("standing_instruction_id must be a string or null");
        string? siId = null;
        if (!string.IsNullOrEmpty(siRaw))
        {
            if (siRaw.Length > InstructionIdMax || FindInstruction(siRaw, ctx) is null) return Fail("cited standing instruction is not in the context");
            siId = siRaw;
        }

        // avatar emotion (AV-b): optional; an unknown name is Neutral, a non-number intensity is ignored, intensity is clamped to [0,1]
        AvatarEmotion? emotion = null;
        double? emotionIntensity = null;
        if (f.TryGetValue("emotion", out var emoEl) && emoEl.ValueKind != JsonValueKind.Null)
            emotion = emoEl.ValueKind == JsonValueKind.String ? EmotionWire.Parse(emoEl.GetString(), out _) : AvatarEmotion.Neutral;
        if (f.TryGetValue("emotion_intensity", out var eiEl) && eiEl.ValueKind == JsonValueKind.Number && eiEl.TryGetDouble(out var ei) && double.IsFinite(ei))
            emotionIntensity = Math.Clamp(ei, 0.0, 1.0);

        // the action catalogue, last: everything else about the answer is fine, so a rejection here is a typed "I can't do / didn't get that"
        if (action is not null && VAANI.Brain.Actions.ActionCatalog.Check(action) is { Ok: false } check)
            return new PlanValidation(null, check.Reason) { Rejection = check.Code, RejectedLanguage = lang };

        var packet = new ConversationPlanPacket(kind, lang, reply, action, work, memory, conf, needsBig, bigReason, privacy, clarifying, ByModel)
        {
            StandingInstructionId = siId,
            Why = why.Length == 0 ? null : why,
            Emotion = emotion,
            EmotionIntensity = emotionIntensity,
        };
        return new PlanValidation(packet, null);
    }

    private static ActionRequest? ReadAction(JsonElement el, out string error)
    {
        error = "";
        if (el.ValueKind != JsonValueKind.Object) { error = "action must be an object"; return null; }
        var f = Fields(el);
        if (f is null) { error = "duplicate key in action"; return null; }
        if (!TryString(f, "action", out var name) || !ConversationText.IsIdentifier(name, ActionNameMax)) { error = "action name must be a snake_case identifier"; return null; }
        if (!TryOptionalString(f, "target", out var targetRaw)) { error = "target must be a string"; return null; }
        var target = ConversationText.CleanStrict(targetRaw ?? "", TargetMax);
        if (target is null) { error = "target too long"; return null; }

        var args = new Dictionary<string, string>(StringComparer.Ordinal);
        if (f.TryGetValue("args", out var argsEl) && argsEl.ValueKind != JsonValueKind.Null)
        {
            if (argsEl.ValueKind != JsonValueKind.Object) { error = "args must be an object"; return null; }
            foreach (var p in argsEl.EnumerateObject())
            {
                if (args.Count >= ArgCountMax) { error = "too many args"; return null; }
                if (!ConversationText.IsIdentifier(p.Name, ArgKeyMax)) { error = "arg name must be a snake_case identifier"; return null; }
                if (args.ContainsKey(p.Name)) { error = "duplicate key in args"; return null; }
                if (p.Value.ValueKind != JsonValueKind.String) { error = "arg values must be strings"; return null; }
                var v = ConversationText.CleanStrict(p.Value.GetString(), ArgValueMax);
                if (v is null) { error = "arg value too long"; return null; }
                args[p.Name] = v;
            }
        }
        return new ActionRequest(name!, target, args);
    }

    private static WorkBrief? ReadWork(JsonElement el, out string error)
    {
        error = "";
        if (el.ValueKind != JsonValueKind.Object) { error = "work must be an object"; return null; }
        var f = Fields(el);
        if (f is null) { error = "duplicate key in work"; return null; }
        if (!TryString(f, "goal", out var goalRaw)) { error = "work goal must be a string"; return null; }
        var goal = ConversationText.CleanStrict(goalRaw, GoalMax);
        if (goal is null) { error = "work goal too long"; return null; }
        if (goal.Length == 0) { error = "work goal is empty"; return null; }
        if (!TryString(f, "category", out var catS) || !ConversationWire.TryParseCategory(catS, out var cat)) { error = "work category is not a closed value"; return null; }
        if (!TryString(f, "size", out var sizeS) || !ConversationWire.TryParseSize(sizeS, out var size)) { error = "work size is not a closed value"; return null; }
        if (!f.TryGetValue("estimated_output_tokens", out var tokEl) || tokEl.ValueKind != JsonValueKind.Number || !tokEl.TryGetInt32(out var tokens)
            || tokens < 0 || tokens > EstimatedTokensMax)
        { error = "estimated_output_tokens must be an integer in [0, 200000]"; return null; }
        // optional short title in the reply language (FW work class): a bad / missing / over-long title is simply not used, never a rejection
        string? title = null;
        if (f.TryGetValue("title", out var titleEl) && titleEl.ValueKind == JsonValueKind.String)
            title = ConversationText.CleanStrict(titleEl.GetString(), TitleMax) is { Length: > 0 } t ? t : null;
        return new WorkBrief(goal, cat, size, tokens) { Title = title };
    }

    private static MemoryItem? ReadMemory(JsonElement el, out string error)
    {
        error = "";
        if (el.ValueKind != JsonValueKind.Object) { error = "memory must be an object"; return null; }
        var f = Fields(el);
        if (f is null) { error = "duplicate key in memory"; return null; }
        if (!TryString(f, "text", out var textRaw)) { error = "memory text must be a string"; return null; }
        var text = ConversationText.CleanStrict(textRaw, MemoryTextMax);
        if (text is null) { error = "memory text too long"; return null; }
        if (text.Length == 0) { error = "memory text is empty"; return null; }
        if (!TryOptionalString(f, "topic", out var topicRaw)) { error = "memory topic must be a string"; return null; }
        var topic = ConversationText.CleanStrict(topicRaw ?? "", TopicMax);
        if (topic is null) { error = "memory topic too long"; return null; }
        return new MemoryItem(text, topic);
    }

    // ---- helpers ----

    private static PlanValidation Fail(string reason) => new(null, reason);

    /// <summary>Strip &lt;think&gt; blocks and one markdown fence; the rest must be exactly one {...} (no prose around it).</summary>
    internal static string? Unwrap(string raw)
    {
        var s = raw;
        var close = s.LastIndexOf("</think>", StringComparison.Ordinal);
        if (close >= 0) s = s[(close + "</think>".Length)..];
        else if (s.Contains("<think>", StringComparison.Ordinal)) return null;   // unclosed thinking: no answer yet
        s = s.Trim();
        if (s.StartsWith("```", StringComparison.Ordinal))
        {
            var nl = s.IndexOf('\n');
            if (nl < 0 || !s.EndsWith("```", StringComparison.Ordinal) || s.Length < nl + 4) return null;
            var lang = s[3..nl].Trim();
            if (lang.Length > 0 && !lang.Equals("json", StringComparison.OrdinalIgnoreCase)) return null;
            s = s[(nl + 1)..^3].Trim();
        }
        return s.Length >= 2 && s[0] == '{' && s[^1] == '}' ? s : null;
    }

    /// <summary>Property map of one object; null when any key is duplicated.</summary>
    private static Dictionary<string, JsonElement>? Fields(JsonElement obj)
    {
        var d = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var p in obj.EnumerateObject())
            if (!d.TryAdd(p.Name, p.Value)) return null;
        return d;
    }

    private static bool Present(Dictionary<string, JsonElement> f, string key) =>
        f.TryGetValue(key, out var v) && v.ValueKind != JsonValueKind.Null;

    private static bool TryString(Dictionary<string, JsonElement> f, string key, out string? value)
    {
        value = null;
        if (!f.TryGetValue(key, out var v) || v.ValueKind != JsonValueKind.String) return false;
        value = v.GetString();
        return value is not null;
    }

    /// <summary>Missing or null -> true with null; a string -> true; anything else -> false.</summary>
    private static bool TryOptionalString(Dictionary<string, JsonElement> f, string key, out string? value)
    {
        value = null;
        if (!f.TryGetValue(key, out var v) || v.ValueKind == JsonValueKind.Null) return true;
        if (v.ValueKind != JsonValueKind.String) return false;
        value = v.GetString();
        return true;
    }

    /// <summary>Missing or null -> false; true / false -> that value; anything else -> invalid.</summary>
    private static bool TryBool(Dictionary<string, JsonElement> f, string key, out bool value)
    {
        value = false;
        if (!f.TryGetValue(key, out var v) || v.ValueKind == JsonValueKind.Null) return true;
        if (v.ValueKind == JsonValueKind.True) { value = true; return true; }
        if (v.ValueKind == JsonValueKind.False) return true;
        return false;
    }
}
