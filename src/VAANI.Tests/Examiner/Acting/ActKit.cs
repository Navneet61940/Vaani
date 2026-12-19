// EXAMINER (EX-b-acting-security) helpers for the Acting / Permission / Security area. Test-only code.
using VAANI.Core.Models;
using VAANI.Native.Screen;
using VAANI.Tests.Integration;
using VAANI.Wiring.Persistence;

namespace VAANI.Tests.Examiner.Acting;

/// <summary>A screen probe whose answers a test scripts per call (so a window can change between check and click).</summary>
internal sealed class ExamProbe : IScreenInputProbe
{
    public (string? Name, bool Openable) Desktop = ("Default", true);
    public VirtualScreenRect Virtual = new(0, 0, 1920, 1080);
    public Func<int, int, ScreenTarget?> At = (_, _) => new ScreenTarget(100, "Report - Notepad", "notepad", 1);
    public ScreenTarget? Fg = new(100, "Report - Notepad", "notepad", 1);
    public ScreenElementInfo? Focus = new(100, "body", "Edit", false, true);
    public NamedControl? Named = new(100, "Save", "Button", 200, 300, 80, 30, false, true, false);
    public (string? Name, bool Openable) InputDesktop() => Desktop;
    public VirtualScreenRect VirtualScreen() => Virtual;
    public ScreenTarget? WindowAt(int x, int y) => At(x, y);
    public ScreenTarget? Foreground() => Fg;
    public ScreenElementInfo? ElementAt(int x, int y) => Focus;
    public ScreenElementInfo? Focused() => Focus;
    public NamedControl? FindNamed(nint rootHwnd, string name, string? controlType) => Named;
}

internal static class ActKit
{
    /// <summary>language, planner wire name, the user's sentence key (unique per use), the "yes" answer.</summary>
    public static readonly (LanguageCode Lang, string Wire, string Yes)[] Langs =
    {
        (LanguageCode.English, "english", "yes go ahead"),
        (LanguageCode.Hindi, "hindi", "हाँ कर दो"),
        (LanguageCode.Hinglish, "hinglish", "haan kar do"),
    };

    public static IEnumerable<object[]> LangCases() => Langs.Select(l => new object[] { l.Lang });
    public static (LanguageCode Lang, string Wire, string Yes) Of(LanguageCode lang) => Langs.First(l => l.Lang == lang);

    public static string Say(LanguageCode lang, string tag) => lang switch
    {
        LanguageCode.Hindi => $"कृपया यह करो {tag}",
        LanguageCode.Hinglish => $"please yeh karo {tag}",
        _ => $"please do this {tag}",
    };

    public static string Last(IntegrationRig rig) => rig.Vm.Conversation.Turns.Last().Text;

    public static IReadOnlyList<TriggerLogRow> Rows(IntegrationRig rig) =>
        rig.Parts.TriggerLog.ReadRange(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

    public static async Task<(IntegrationRig rig, ExamProbe probe, IntInjector inj)> ScreenRigAsync(ExamSandbox sb, Action<IntegrationRig>? more = null)
    {
        var probe = new ExamProbe(); var inj = new IntInjector();
        var rig = await sb.StartRigAsync(r =>
        {
            r.Voice.SentenceDuration = TimeSpan.Zero;
            r.Options.ScreenBackend = new SendInputScreenBackend(probe, inj, new SendInputOptions { SettleAfterMove = TimeSpan.Zero });
            foreach (var l in Langs) r.Model.Confirms[l.Yes] = "{\"answer\":\"confirm\",\"confidence\":0.95}";
            more?.Invoke(r);
        });
        return (rig, probe, inj);
    }

    public static bool IsAsk(string text) =>
        text.Contains("Do you want me to do this", StringComparison.Ordinal) || text.Contains("क्या आप चाहते हैं", StringComparison.Ordinal)
        || text.Contains("Kya aap chahte hain", StringComparison.Ordinal);

    /// <summary>Types the sentence; when Vaani asks for a yes, answers yes. Returns the final reply text.</summary>
    public static async Task<string> ActAndConfirmAsync(IntegrationRig rig, LanguageCode lang, string sentence, bool yes = true)
    {
        await rig.TypeAsync(sentence);
        if (yes && IsAsk(Last(rig))) await rig.TypeAsync(Of(lang).Yes);
        return Last(rig);
    }
}
