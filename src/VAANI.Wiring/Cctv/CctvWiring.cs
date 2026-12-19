// Owner 2026-12-15 (CCTV + camera): wiring. The planner sees the camera actions only as an OFFERED action line for a turn
// (ConversationPrompt.ActionLinePrefix, never the system text) when the sentence is about CCTV / a camera / who came, or while a camera is waiting
// for its password. The line names the cameras Vaani has, so "gate wale camera ki photo" can be matched; the model still decides.
using System.Text.RegularExpressions;
using VAANI.Brain.Conversation;
using VAANI.Wiring.Secrets;

namespace VAANI.Wiring.Cctv;

/// <summary>The person's last sentence about the camera (for camera_capture's question; 2 minutes).</summary>
public sealed class CameraSentences(TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly object _sync = new();
    private (string Text, DateTimeOffset At)? _last;
    public void Offer(string s) { lock (_sync) _last = (s, _time.GetUtcNow()); }
    public string? Last() { lock (_sync) return _last is { } l && _time.GetUtcNow() - l.At <= TimeSpan.FromMinutes(2) ? l.Text : null; }
}

public static partial class CctvWiring
{
    [GeneratedRegex(@"\b(cctv|cc\s*tv|cameras?|cam|kamer[ae]|kemer[ae]|hikvision|nvr|dvr|webcam|ip\s*cam\w*)\b|कैमरा|कैमरे|कैमरों|सीसीटीवी|वेबकैम", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CameraWords();

    [GeneratedRegex(@"\b(who\s+(came|come|was\s+(here|there)|is\s+(at|there))|anyone\s+(came|come|there|at)|someone\s+(came|at)|kaun\s+aa?ya|koi\s+aa?ya|kon\s+aa?ya|visitors?|nigrani|nazar\s+rakh\w*|watch\s+(the\s+)?(gate|door|house|ghar))\b|कौन\s+आया|कोई\s+आया|निगरानी|नज़र\s+रख", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WatchWords();

    [GeneratedRegex(@"\b(password|passwd|pwd|pass\s*word)\b|पासवर्ड", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PasswordWord();

    // remembering / forgetting / naming a face ("is photo mein Rahul hai, yaad rakho", "Rahul ka chehra bhool jao", "kis kis ko pehchanti ho")
    [GeneratedRegex(@"\b(yaad\s+rakh\w*|remember\w*|pehchan\w*|pehchaan\w*|recogni[sz]\w*|face|faces|chehr[ae]|bhool\s+ja\w*|bhula\s+do|forget|known\s+people|photo\s+mein\s+\w+\s+(hai|h)|this\s+is\s+\w+)\b|याद\s+रख|पहचान|चेहर|भूल\s+जा", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FaceWords();

    /// <summary>The offered actions for this sentence, or null.</summary>
    public static string? Hint(string? sentence, CctvServices? cctv, CameraSentences? camera)
    {
        if (string.IsNullOrWhiteSpace(sentence)) return null;
        var cams = cctv?.Registry.All ?? Array.Empty<CameraEntry>();
        var draft = cctv?.Drafts.Current;
        var aboutCamera = CameraWords().IsMatch(sentence);
        var aboutWatch = cams.Count > 0 && (WatchWords().IsMatch(sentence) || cams.Any(c => sentence.Contains(c.Name, StringComparison.OrdinalIgnoreCase)));
        var aboutFaces = cctv?.Vision is not null && FaceWords().IsMatch(sentence);
        var completesDraft = draft is not null && (PasswordWord().IsMatch(sentence) || Regex.IsMatch(sentence, @"\b\d{1,3}(\.\d{1,3}){3}\b"));
        if (!aboutCamera && !aboutWatch && !completesDraft && !aboutFaces) return null;
        camera?.Offer(sentence);
        var lines = new List<string>();
        if (completesDraft)
            lines.Add(ConversationPrompt.ActionLinePrefix + $"cctv_add target \"{draft!.Name}\" (args {(draft.Host is null ? "host, " : "")}password): completes the camera \"{draft.Name}\" that waits for its "
                + (draft.Host is null ? "address and " : "") + "password; put the person's password in args.password exactly (stored encrypted here, never sent out).");
        if (cctv is not null && (aboutCamera || aboutWatch))
        {
            var names = cams.Count == 0 ? "none yet" : string.Join(", ", cams.Take(8).Select(c => "\"" + c.Name + "\""));
            lines.Add(ConversationPrompt.ActionLinePrefix + "CCTV (Hikvision) actions: cctv_add target <camera name> (args host, password, user?, port?, channel?) adds a camera "
                + "(password stays encrypted on this PC; asks first); cctv_remove target <name> (asks); cctv_list; cctv_test target <name|all>; cctv_snapshot target <name>; "
                + "cctv_watch target start|stop (watch all cameras, tell when a person comes; start asks); cctv_status (watch state, cameras, who came). Cameras: " + names + ".");
        }
        if (aboutFaces)
            lines.Add(ConversationPrompt.ActionLinePrefix + "Faces: cctv_enroll target <person's name> (args photo? = a picture path; default the last photo I showed"
                + (cctv!.LastPhoto is { } lp ? " (" + Path.GetFileName(lp) + ")" : "") + ") remembers that face (asks); cctv_forget target <name> (asks); cctv_people = whose faces I know.");
        if (aboutCamera)
            lines.Add(ConversationPrompt.ActionLinePrefix + "camera_capture (args question?): one photo with THIS PC's own webcam; with question, I read the text in the photo and answer it.");
        return string.Join("\n", lines);
    }

    /// <summary>Joins this note IN FRONT of the other per-turn notes.</summary>
    public static Func<string, string?> WithHint(Func<string, string?>? other, CctvServices? cctv, CameraSentences camera) => text =>
    {
        string? mine = null, theirs = null;
        try { mine = Hint(text, cctv, camera); } catch (Exception) { }
        try { theirs = other?.Invoke(text); } catch (Exception) { }
        var both = string.Join("\n", new[] { mine, theirs }.Where(x => !string.IsNullOrWhiteSpace(x)));
        return both.Length == 0 ? null : both;
    };

    /// <summary>The CCTV services over &lt;data&gt;\cctv (cameras, DPAPI passwords, events, snapshots) and the alert sink.</summary>
    /// <summary>Where the person / face models are looked for: VAANI_VISION_MODELS, &lt;data&gt;\models\vision, &lt;app&gt;\models\vision.</summary>
    public static IReadOnlyList<string?> ModelFolders(string dataRoot) => new[]
    {
        Environment.GetEnvironmentVariable("VAANI_VISION_MODELS"), Path.Combine(dataRoot, "models", "vision"), Path.Combine(AppContext.BaseDirectory, "models", "vision"),
    };

    public static CctvServices Create(string dataRoot, ISecretProtector protector, Action<CctvEvent> sink, TimeProvider? time = null, CctvMonitorOptions? options = null,
        Func<IReadOnlyList<string?>>? modelFolders = null)
    {
        var dir = Path.Combine(dataRoot, "cctv");
        var registry = new CameraRegistry(dir, protector);
        var t = time ?? TimeProvider.System;
        var vision = new CctvVision(new KnownPeople(dir, protector), modelFolders ?? (() => ModelFolders(dataRoot)));
        return new CctvServices
        {
            Registry = registry,
            // an alert's photo becomes "this photo" for the next sentence ("is photo mein Rahul hai, yaad rakho")
            Monitor = new CctvMonitor(registry, dir, sink, t, options) { Vision = vision },
            Dir = dir,
            Time = t,
            Drafts = new CctvDrafts(t),
            Vision = vision,
            WatchState = new CctvWatchState(dir),
        };
    }

    /// <summary>The turn Vaani runs by herself at app start when the watch was on (no card: the owner's decision 2026-12-15; the kill switch still
    /// refuses it in the executor). Null when there is nothing to start.</summary>
    public static TurnResult? AutoStartTurn(CctvServices? cctv, VAANI.Core.Models.LanguageCode lang) =>
        cctv is null || !cctv.WatchState.On || cctv.Registry.All.Count == 0 || cctv.Monitor.Running ? null
        : new TurnResult(TurnKind.Act, lang, null, new ActionRequest("cctv_watch", "start", new Dictionary<string, string> { ["resume"] = cctv.AutoStartToken }), null, null,
            new Trigger(TriggerSource.StandingInstruction, "the CCTV watch was on when Vaani last closed (owner 2026-12-15: it starts by itself with the app)"),
            "the watch starts by itself with the app", TurnOutcomeBy.Rules, false, null, null, null);

    /// <summary>All the CCTV handlers (bound by name to the catalogue).</summary>
    public static VAANI.Wiring.Actions.IActionHandler[] Handlers(CctvServices? cctv) => new VAANI.Wiring.Actions.IActionHandler[]
    {
        new CctvAddHandler(cctv), new CctvRemoveHandler(cctv), new CctvListHandler(cctv), new CctvTestHandler(cctv),
        new CctvSnapshotHandler(cctv), new CctvWatchHandler(cctv), new CctvStatusHandler(cctv),
        new CctvEnrollHandler(cctv), new CctvForgetHandler(cctv), new CctvPeopleHandler(cctv),
    };

    /// <summary>Turns a watch event into what the person sees and hears: a person, or a camera that went away / came back / refused the login.
    /// A motion that was not a person and a visit's end are only written to the log (status / "who came" shows them).</summary>
    public static (string Screen, string Spoken)? AlertText(CctvEvent e, VAANI.Core.Models.LanguageCode lang) => e.Kind switch
    {
        CctvEventKind.Person => (CctvText.PersonScreen(lang, e), CctvText.PersonSpoken(lang, e)),
        CctvEventKind.Identified => (CctvText.IdentifiedScreen(lang, e), CctvText.IdentifiedSpoken(lang, e)),
        CctvEventKind.Offline or CctvEventKind.Online or CctvEventKind.AuthFailed => (CctvText.HealthScreen(lang, e), CctvText.HealthSpoken(lang, e)),
        _ => null,
    };
}
