// Ported from the earlier prototype core/reflex-lane.mjs lines 13-24 (QUICK_ACK_MS, ACKS, quickAck, QUICK_ACK_PHRASES) and the
// activity grouping of core/working-notes.mjs (activityOf: think / web / build / work). The ack is a two-word line,
// never a result, never claims anything is done. Think line per the Vaani brief: "One moment." / "Ek minute." / "एक मिनट।".
using VAANI.Core.Models;

namespace VAANI.Brain.Reflex;

public enum AckKind { Think, Web, Build, Work }

public interface IQuickAckProvider
{
    string Get(LanguageCode language, AckKind kind = AckKind.Think);
}

public sealed class QuickAckProvider : IQuickAckProvider
{
    /// <summary>An answer ready within this time is spoken alone; a longer one gets ONE short line at this point (prototype wave 3A).</summary>
    public const int QuickAckMs = 2_500;

    private static readonly Dictionary<LanguageCode, Dictionary<AckKind, string>> Lines = new()
    {
        [LanguageCode.English] = new() { [AckKind.Think] = "One moment.", [AckKind.Web] = "Let me check.", [AckKind.Build] = "On it.", [AckKind.Work] = "On it." },
        [LanguageCode.Hinglish] = new() { [AckKind.Think] = "Ek minute.", [AckKind.Web] = "Abhi dekhti hoon.", [AckKind.Build] = "Abhi banati hoon.", [AckKind.Work] = "Abhi karti hoon." },
        [LanguageCode.Hindi] = new() { [AckKind.Think] = "एक मिनट।", [AckKind.Web] = "अभी देखती हूँ।", [AckKind.Build] = "अभी बनाती हूँ।", [AckKind.Work] = "अभी करती हूँ।" },
    };

    /// <summary>Auto (unknown) falls back to English, as the prototype noteLang does for any language other than hindi/hinglish.</summary>
    public string Get(LanguageCode language, AckKind kind = AckKind.Think)
        => Lines[Lines.ContainsKey(language) ? language : LanguageCode.English][kind];

    private static readonly Dictionary<LanguageCode, string> StillLines = new()
    {
        [LanguageCode.English] = "Still working on it.",
        [LanguageCode.Hinglish] = "Abhi kaam chal raha hai.",
        [LanguageCode.Hindi] = "अभी काम चल रहा है।",
    };

    /// <summary>Owner 2026-12-19: a long job must not look like sleep. The line spoken every few seconds while the answer is still being worked on (never a result).</summary>
    public static string StillWorking(LanguageCode language) => StillLines[StillLines.ContainsKey(language) ? language : LanguageCode.English];

    /// <summary>Every fixed phrase, so the voice service can pre-render them.</summary>
    public static IReadOnlyList<string> AllPhrases { get; } = Lines.Values.SelectMany(d => d.Values).ToList();
}
