// Conversation engine shared contract (W3Aa, 2026-12-12). Consumed by W3Ab (escalation) and, later, by VAANI.App / VAANI.Agents.
// PLAN_2026-12-12.md sections 2, 3, 10, 12: a turn is reply | act | work | remember (no "mission" object); understanding comes only from a
// validated model packet (closed enums, confidence); every act / work / remember carries the trigger it was based on (gate G12).
// The positional members below are the agreed contract; members added on top of it are init-only properties (constructor calls of the
// agreed shape keep compiling).
using VAANI.Brain.Ears;
using VAANI.Core.Models;

namespace VAANI.Brain.Conversation;

/// <summary>What one turn turns into.</summary>
public enum TurnKind { Reply, Act, Work, Remember }

/// <summary>May the data of this turn leave the machine. Private work is never sent to an outside provider.</summary>
public enum PrivacyClass { Private, Normal }

/// <summary>The planner's size estimate of a piece of work.</summary>
public enum TaskSize { Small, Medium, Large }

/// <summary>What kind of work a work brief is.</summary>
public enum WorkCategory { None, Code, Research, Document, Reasoning, Chat, Control, Memory, ScreenExplain }

/// <summary>Where a decision came from (PLAN section 12: only the user's words or a standing instruction the user gave).</summary>
public enum TriggerSource { UserWords, StandingInstruction }

/// <summary>The user's words (clipped) or the id of a standing instruction present in the context.</summary>
public sealed record Trigger(TriggerSource Source, string Value);

/// <summary>A direct action. <c>Action</c> is a snake_case identifier; <c>Args</c> are bounded string pairs.</summary>
public sealed record ActionRequest(string Action, string Target, IReadOnlyDictionary<string, string> Args);

/// <summary>A piece of background work for the work layer / heavy-brain gateway.</summary>
public sealed record WorkBrief(string Goal, WorkCategory Category, TaskSize Size, int EstimatedOutputTokens)
{
    // EXA-02: the planner's escalation fields travel with the brief so the work layer can ask EscalationPolicy (never parsed from text).
    /// <summary>The planner said the big brain is needed.</summary>
    public bool NeedsBigBrain { get; init; }
    /// <summary>The planner's short reason (log echo only).</summary>
    public string BigBrainReason { get; init; } = "";
    /// <summary>May the work leave the machine. Default Private (safe): only a plan that says Normal may use an outside provider.</summary>
    public PrivacyClass Privacy { get; init; } = PrivacyClass.Private;
    /// <summary>The planner's confidence (0..1). Default 1.</summary>
    public double PlannerConfidence { get; init; } = 1.0;
    /// <summary>2026-12-14 (FW work class): the planner's short title in the person's reply language ("Solar energy par report"); null = none given
    /// (the work list then builds one from the goal, cut at a word boundary).</summary>
    public string? Title { get; init; }

    /// <summary>SK 2026-12-14 (skills): the delimited, lower-authority guidance block of the imported skill chosen for this work (null = none). The work
    /// agents read it as method / checklists only; it never grants permission and never changes a tier.</summary>
    public string? SkillGuidance { get; init; }
}

/// <summary>Something to remember.</summary>
public sealed record MemoryItem(string Text, string Topic);

/// <summary>A validated planner output. <c>By</c> is "model" for <see cref="ModelConversationPlanner"/>.</summary>
public sealed record ConversationPlanPacket(
    TurnKind Kind, LanguageCode Language, string? ReplyText, ActionRequest? Action, WorkBrief? Work, MemoryItem? Memory,
    double Confidence, bool NeedsBigBrain, string BigBrainReason, PrivacyClass Privacy, bool IsClarifyingQuestion, string By)
{
    /// <summary>The standing instruction the plan says it acts under (must be present in the turn's context), or null for the user's words.</summary>
    public string? StandingInstructionId { get; init; }

    /// <summary>The plain reason for an act / work / remember decision (G12 "why"). May be null on a reply.</summary>
    public string? Why { get; init; }

    /// <summary>The emotion the model proposes for the avatar face (closed enum, unknown -> Neutral). Null = the model gave none. Not yet policy-constrained: see <see cref="EmotionPolicy"/>.</summary>
    public AvatarEmotion? Emotion { get; init; }

    /// <summary>The proposed intensity, clamped to [0,1]. Null = none given.</summary>
    public double? EmotionIntensity { get; init; }

    /// <summary>2026-12-14 (Jarvis contract, ladder): the act must be confirmed by the person before it runs, whatever its tier (every act the
    /// small self brain proposes: it picked the wrong act for 5 of 15 must-not-act sentences in the SB bench). Default false.</summary>
    public bool MustConfirm { get; init; }

    /// <summary>2026-12-17 (owner's open list, item 6: "usne kaha notepad kholo" opened Notepad): a MODEL read the sentence as NOT the person's own order
    /// (someone else's words, a question about an order, a hypothetical). The act is held for the person's yes EVERY time, like an ask-each-time action:
    /// no standing grant and no running task session covers it. Default false.</summary>
    public bool AlwaysAsk { get; init; }
}

/// <summary>One model call.</summary>
public sealed record ModelRequest(string System, string Prompt, int MaxTokens);

/// <summary>The bounded situation of one turn.</summary>
public sealed record ConversationContext(IReadOnlyList<RecentTurn> Recent, string? PendingQuestion, IReadOnlyList<RunningWork> Running,
    IReadOnlyList<StandingInstruction> StandingInstructions, LanguageCode LanguageHint, bool Speaking)
{
    /// <summary>Nothing recent, nothing pending, nothing running, no standing instructions, language unknown.</summary>
    public static ConversationContext Empty { get; } = new([], null, [], [], LanguageCode.Auto, false);

    /// <summary>REAL facts (clock, battery, volume) for the planner's situation block. Null = the engine reads them itself right before the
    /// planner call (ConversationEngine with its SituationFactsReader).</summary>
    public VAANI.Brain.Actions.SituationFacts? Facts { get; init; }

    /// <summary>What the person asked Vaani to remember (newest first, short "topic: text" lines, already redacted at write time). Without this a saved fact was never
    /// seen by any model (QA 2026-12-17 TC-TXT-06: "mera naam kya hai" right after "yaad rakhna ki mera naam ..." was answered "I cannot check").</summary>
    public IReadOnlyList<string> Memories { get; init; } = [];

    /// <summary>True when this sentence was spoken (speech-to-text) rather than typed.</summary>
    public bool InputIsVoice { get; init; }

    /// <summary>The speech-to-text confidence of a spoken sentence (null = unknown / typed). A known low value keeps the fast path out.</summary>
    public double? InputConfidence { get; init; }

    /// <summary>2026-12-14 (FW speed class): a short per-turn tag written FIRST in the planner's user message ("Turn: 3fa9c1d2"). The main brain reuses the
    /// prompt state it holds only up to a snapshot taken where two prompts first differ; a tag that differs every turn makes that point the same every
    /// turn (right after the byte-identical system prompt), so from the third turn on only the turn itself is prefilled (measured: 6.0 s -> 1.0 s).
    /// Carries no words of the person. Null = not written (tests, direct use).</summary>
    public string? TurnTag { get; init; }

    /// <summary>SK 2026-12-14 (skills): the JSON shortlist of imported skills that may fit THIS sentence (ids + one line each, VAANI.Skills, at most 500
    /// characters with its header). Null = no confident hit: the prompt then says nothing about skills.</summary>
    public string? SkillShortlist { get; init; }

    /// <summary>OA 2026-12-14 (OS atlas): the few atlas entries that fit THIS sentence, one line each ("id(args) - summary [asks]"), at most 600 characters
    /// (VAANI.OsAtlas.OsAtlasService.Shortlist). Null = no hit: the prompt then says nothing about OS actions (the atlas itself is never in the prompt).</summary>
    public string? OsAtlasShortlist { get; init; }

    /// <summary>SK 2026-12-14 (skills): the skill the planner chose with use_skill, loaded for this turn: lower-authority guidance (never permission).</summary>
    public VAANI.Core.Skills.SkillGuidance? SkillGuidance { get; init; }

    /// <summary>FX 2026-12-14: short facts for THIS turn only (one per line, at most <see cref="ConversationPrompt.TurnHintsMax"/> characters), written into the
    /// turn's user message, never the system text (it is at its 9,000-character budget): Vaani's last own settings change (so "pehle jaisa kar do" is the
    /// undo), the hidden settings that fit the sentence (the cloud model). Null = none.</summary>
    public string? TurnHints { get; init; }
}

/// <summary>A recent line. <c>Who</c>: "person" (the user) or "vaani".</summary>
public sealed record RecentTurn(string Who, string Text);

/// <summary>A work item running right now.</summary>
public sealed record RunningWork(string Id, string Title);

/// <summary>A standing instruction the user gave ("every morning run this research").</summary>
public sealed record StandingInstruction(string Id, string Text);

/// <summary>Who produced the turn result. <c>Rules</c> = the labelled degraded path (no model reachable / unusable answer).
/// <c>SelfBrain</c> (2026-12-14) = the failure ladder answered with Vaani's own small local brain (or its internet / question rung) because the main brain
/// brain could not.</summary>
public enum TurnOutcomeBy { Reflex, Ears, Model, Rules, SelfBrain }

/// <summary>The outcome of one turn. Act / Work / Remember always carry <c>Trigger</c> and a non-empty <c>Why</c>.</summary>
public sealed record TurnResult(TurnKind Kind, LanguageCode Language, string? ReplyText, ActionRequest? Action, WorkBrief? Work,
    MemoryItem? Memory, Trigger? Trigger, string? Why, TurnOutcomeBy By, bool Degraded, string? Error, EarsDecision? Control, ConversationPlanPacket? Plan)
{
    /// <summary>True when the reply is ONE short clarifying question (low confidence, or the plan itself asked).</summary>
    public bool IsClarifyingQuestion { get; init; }

    /// <summary>What the voice should say when it differs from <see cref="ReplyText"/> (reflex time: words instead of "2:05"). Null = speak the reply text.</summary>
    public string? SpokenText { get; init; }

    /// <summary>The emotion the avatar face shows for this turn, ALREADY constrained by <see cref="EmotionPolicy"/> (the face never contradicts the words). Neutral when nothing is known.</summary>
    public AvatarEmotion Emotion { get; init; }

    /// <summary>Intensity of <see cref="Emotion"/>, 0..<see cref="EmotionPolicy.MaxIntensity"/>.</summary>
    public double EmotionIntensity { get; init; }

    /// <summary>A degraded turn whose model reply could not be used: its shape class (<see cref="PlanReplyShapes"/>, never text). Null otherwise.</summary>
    public string? UnusableShape { get; init; }

    /// <summary>The act must be confirmed by the person first, whatever its tier (copied from <see cref="ConversationPlanPacket.MustConfirm"/>: every
    /// self-brain act). The executor holds it for a yes like a Level-3 ask-each-time action.</summary>
    public bool MustConfirm { get; init; }

    /// <summary>The ladder steps this turn went through (e.g. "brain:unreachable", "selfbrain:reply", "web:offered", "question"). Empty = the first brain answered.</summary>
    public IReadOnlyList<string> LadderSteps { get; init; } = Array.Empty<string>();

    /// <summary>The short ladder line said in front of the turn's words (the runtime prefixes the spoken / shown reply with it). Null = none.</summary>
    public string? LeadIn { get; init; }
}

/// <summary>Reads one turn into a plan. Implementations never throw; failures come back as <see cref="PlannerResult.Error"/>.</summary>
public interface IConversationPlanner
{
    Task<PlannerResult> PlanAsync(string userText, ConversationContext context, CancellationToken ct);
}

/// <summary>Either <c>Plan</c> or <c>Error</c> (one of <see cref="PlannerErrors"/>). <c>Detail</c> is a short diagnostic, never a secret.</summary>
public sealed record PlannerResult(ConversationPlanPacket? Plan, string? Error)
{
    public string? Detail { get; init; }

    /// <summary>The shape class of the model reply that could not be used (<see cref="PlanReplyShapes"/>), or null. Set on an unusable answer and on a
    /// plan that normalisation rescued.</summary>
    public string? Shape { get; init; }

    /// <summary>True when the plan only passed after <see cref="PlanReplyNormalizer"/> (the raw reply failed the strict check).</summary>
    public bool Rescued { get; init; }

    /// <summary>How many model calls this plan took (1, or 2 after the one bounded retry). 0 = no call.</summary>
    public int Attempts { get; init; }

    /// <summary>Set when the model's answer was well-formed but its act is not in the action catalogue or breaks the action's schema: the engine
    /// then asks the person ONE short question instead of guessing (never a degraded "cannot think" line).</summary>
    public VAANI.Brain.Actions.ActionCheckCode? Rejection { get; init; }

    /// <summary>The language of the rejected answer (the question to the person uses it). Null = the person's setting.</summary>
    public LanguageCode? RejectedLanguage { get; init; }

    /// <summary>The failure-ladder steps this plan went through (BrainLadder), in order. Empty = the first brain answered.</summary>
    public IReadOnlyList<string> LadderSteps { get; init; } = Array.Empty<string>();

    /// <summary>Set by the ladder when nothing at all could run: the engine shows THIS line (it names what is needed) instead of the generic degraded one.</summary>
    public string? DegradedReply { get; init; }

    /// <summary>The short spoken ladder line ("Apne main dimaag tak nahi pahunch paayi, isliye apne dimaag se dekh rahi hoon.") said in front of whatever the turn says. Null = none.</summary>
    public string? LeadIn { get; init; }
}

/// <summary>The typed planner error values.</summary>
public static class PlannerErrors
{
    public const string NoModel = "no_model";
    public const string Timeout = "timeout";
    public const string Invalid = "invalid";
    public const string Cancelled = "cancelled";
    public const string ModelFailed = "model_failed";
}

/// <summary>One decision with its trigger (gate G12).</summary>
public sealed record TriggerLogEntry(DateTimeOffset At, TurnKind Kind, Trigger Trigger, string Why, string Summary);

/// <summary>Where every act / work / remember decision is recorded. Implemented by the app (persistent log).</summary>
public interface ITriggerLog
{
    void Record(TriggerLogEntry entry);
}
