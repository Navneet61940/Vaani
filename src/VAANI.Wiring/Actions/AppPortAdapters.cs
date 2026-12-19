// Adapters from the action ports to the existing guarded App services (no new OS access is created here).
// Action names are the planner's closed snake_case names; args are the planner's bounded string pairs.
// MemoryItem name clash: Conversation.MemoryItem is only seen by the executor; this file uses Core.Models through MemoryFacade
// (arguments are plain strings) so the two never meet.
using System.Globalization;
using VAANI.App.Core;
using VAANI.App.Interact;
using VAANI.App.Work;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;

namespace VAANI.Wiring.Actions;

internal static class Args
{
    public static string Get(ActionRequest r, string key) =>
        r.Args.TryGetValue(key, out var v) ? v ?? "" : "";
    public static bool TryInt(ActionRequest r, string key, out int v) =>
        int.TryParse(Get(r, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out v);
}

/// <summary>window_state: target = fullscreen | alwaysOnTop | minimizeToTray | normal | hardRefresh (WindowService).</summary>
public sealed class WindowActionHandler(WindowService windows) : IActionHandler
{
    public string Name => "window_state";
    public PermissionTier Tier => PermissionTier.Level2Assist;
    public string Actor => "window-agent";
    public string Describe(ActionRequest r) => $"change the window state to '{r.Target}'";
    public Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, CancellationToken ct)
    {
        var o = windows.Apply(r.Target);
        return Task.FromResult(o.Ok ? new ActionHandlerResult(true, "window changed") : new ActionHandlerResult(false, o.Error!.Message));
    }
}

/// <summary>screen_click: args x, y.</summary>
public sealed class ScreenClickHandler(ScreenActionService screen) : IActionHandler
{
    public string Name => "screen_click";
    public PermissionTier Tier => PermissionTier.Level3Execute;
    public string Actor => "screen-agent";
    public bool AsksEachTime => true;   // EXB-21: screen input is guarded at Level 4 by ScreenActionService: ask for the yes every time
    public string Describe(ActionRequest r) => $"click on the screen at ({Args.Get(r, "x")}, {Args.Get(r, "y")})";
    public async Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, CancellationToken ct)
    {
        if (!Args.TryInt(r, "x", out var x) || !Args.TryInt(r, "y", out var y))
            return new(false, "the click position (x, y) is missing or not a number");
        var o = await screen.ExecuteAsync(new ScreenActionRequest(ScreenActionKind.Click, x, y, null, userApproved), ct).ConfigureAwait(false);
        return new(o.Succeeded, o.Succeeded ? o.Detail : $"{o.Refusal}: {o.Detail}");
    }
}

/// <summary>screen_type: text in args["text"] (or target).</summary>
public sealed class ScreenTypeHandler(ScreenActionService screen) : IActionHandler
{
    public string Name => "screen_type";
    public PermissionTier Tier => PermissionTier.Level3Execute;
    public string Actor => "screen-agent";
    public bool AsksEachTime => true;   // EXB-21: screen input is guarded at Level 4 by ScreenActionService: ask for the yes every time
    private static string TextOf(ActionRequest r) => Args.Get(r, "text") is { Length: > 0 } t ? t : r.Target;
    public string Describe(ActionRequest r) => $"type this text on the screen: {TextOf(r)}";
    public async Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, CancellationToken ct)
    {
        var text = TextOf(r);
        if (string.IsNullOrEmpty(text)) return new(false, "there is no text to type");
        var o = await screen.ExecuteAsync(new ScreenActionRequest(ScreenActionKind.Type, 0, 0, text, userApproved), ct).ConfigureAwait(false);
        return new(o.Succeeded, o.Succeeded ? o.Detail : $"{o.Refusal}: {o.Detail}");
    }
}

/// <summary>screen_click_named: target = the control's accessible name ("Save"), args control_type (optional). The guarded backend refuses password fields / sensitive windows.</summary>
public sealed class ScreenClickNamedHandler(ScreenActionService screen) : IActionHandler
{
    public string Name => "screen_click_named";
    public PermissionTier Tier => PermissionTier.Level3Execute;
    public string Actor => "screen-agent";
    public bool AsksEachTime => true;   // EXB-21: screen input is guarded at Level 4 by ScreenActionService: ask for the yes every time
    private static string NameOf(ActionRequest r) => Args.Get(r, "name") is { Length: > 0 } n ? n : r.Target;
    public string Describe(ActionRequest r) => $"click the '{NameOf(r)}' control on the screen";
    public async Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, CancellationToken ct)
    {
        var name = NameOf(r);
        if (string.IsNullOrWhiteSpace(name)) return new(false, "the name of the control to click is missing");
        var type = Args.Get(r, "control_type");
        var o = await screen.ExecuteAsync(new ScreenActionRequest(ScreenActionKind.ClickNamed, 0, 0, null, userApproved,
            ControlName: name, ControlType: string.IsNullOrWhiteSpace(type) ? null : type), ct).ConfigureAwait(false);
        return new(o.Succeeded, o.Succeeded ? o.Detail : $"{o.Refusal}: {o.Detail}");
    }
}

/// <summary>screen_hotkey: target = the chord, e.g. "ctrl+s".</summary>
public sealed class ScreenHotkeyHandler(ScreenActionService screen) : IActionHandler
{
    public string Name => "screen_hotkey";
    public PermissionTier Tier => PermissionTier.Level3Execute;
    public string Actor => "screen-agent";
    public bool AsksEachTime => true;   // EXB-21: screen input is guarded at Level 4 by ScreenActionService: ask for the yes every time
    private static string ChordOf(ActionRequest r) => Args.Get(r, "chord") is { Length: > 0 } c ? c : r.Target;
    public string Describe(ActionRequest r) => $"press the keys {ChordOf(r)}";
    public async Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, CancellationToken ct)
    {
        var chord = ChordOf(r);
        if (string.IsNullOrWhiteSpace(chord)) return new(false, "the keys to press are missing");
        var o = await screen.ExecuteAsync(new ScreenActionRequest(ScreenActionKind.Hotkey, 0, 0, null, userApproved, Chord: chord), ct).ConfigureAwait(false);
        return new(o.Succeeded, o.Succeeded ? o.Detail : $"{o.Refusal}: {o.Detail}");
    }
}

/// <summary>create_document: target = title, args format (docx|csv|xlsx|pdf), body.</summary>
public sealed class DocumentHandler(DocumentService documents) : IActionHandler
{
    public string Name => "create_document";
    public PermissionTier Tier => PermissionTier.Level3Execute;
    public string Actor => "document-agent";
    public string Describe(ActionRequest r) => $"create a {Args.Get(r, "format")} document titled '{r.Target}'";
    public async Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, CancellationToken ct)
    {
        if (!Enum.TryParse<DocumentFormat>(Args.Get(r, "format"), ignoreCase: true, out var fmt) || !Enum.IsDefined(fmt))
            return new(false, "the document format is missing or unknown (docx, csv, xlsx, pdf)");
        var o = await documents.CreateAsync(new DocumentCreateRequest(fmt, r.Target, Args.Get(r, "body"), ExplicitUserApproved: userApproved), ct).ConfigureAwait(false);
        return new(o.Succeeded, o.Succeeded ? o.FilePath : $"{o.Refusal}: {o.Evidence}");
    }
}

/// <summary>run_sandbox: args tool, arguments, source_dir (SandboxService; ephemeral, guarded).</summary>
public sealed class SandboxHandler(SandboxService sandbox) : IActionHandler
{
    public string Name => "run_sandbox";
    public PermissionTier Tier => PermissionTier.Level3Execute;
    public string Actor => "sandbox-agent";
    public string Describe(ActionRequest r) => $"run '{Args.Get(r, "tool")} {Args.Get(r, "arguments")}' in the sandbox";
    public async Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, CancellationToken ct)
    {
        var tool = Args.Get(r, "tool");
        if (string.IsNullOrWhiteSpace(tool)) return new(false, "no tool was given for the sandbox");
        var src = Args.Get(r, "source_dir");
        var o = await sandbox.RunAsync(new SandboxRunRequest(string.IsNullOrWhiteSpace(src) ? null : src, tool, Args.Get(r, "arguments"), userApproved), ct).ConfigureAwait(false);
        return new(o.Succeeded, o.Succeeded ? o.Detail : $"{o.Refusal}: {o.Detail}");
    }
}

/// <summary>Memory port over MemoryFacade (key = topic, else the first 40 characters of the text; layer default user_preference).</summary>
public sealed class MemoryFacadePort(MemoryFacade facade) : IMemoryPort
{
    public async Task<ActionHandlerResult> SaveAsync(string topic, string text, CancellationToken ct)
    {
        var key = string.IsNullOrWhiteSpace(topic) ? (text.Length <= 40 ? text : text[..40]) : topic;
        // EXD-09 (Wave 7): a key / password / OTP typed into a "remember" sentence is never stored in plain text
        key = VAANI.Security.SecretRedactor.Redact(key);
        text = VAANI.Security.SecretRedactor.Redact(text);
        var o = await facade.AddAsync(key, text, null, MemorySource.UserExplicit, ct).ConfigureAwait(false);
        return new(o.IsOk, o.IsOk ? "saved" : o.Message ?? o.Error.ToString());
    }
}

/// <summary>Research work over ResearchService. The service has no per-source callback, so progress is "reading sources" (total unknown) until it finishes.</summary>
public sealed class ResearchWorkRunner(ResearchService research) : IWorkRunner
{
    public bool Supports(WorkCategory c) => c == WorkCategory.Research;
    public async Task<WorkRunResult> RunAsync(WorkBrief brief, LanguageCode language, Action<WorkProgress> report, CancellationToken ct)
    {
        report(new WorkProgress(0, 0));
        var o = await research.RunAsync(new ResearchRequest(brief.Goal, Language: language), ct).ConfigureAwait(false);   // the report is written in the user's language
        if (!o.Succeeded) return new(false, null, o.ErrorMessage ?? o.Status.ToString());
        return NoEvidence(o) ? new(false, null, NoEvidenceNote(language, o)) : new(true, o.FilePath, null);
    }

    /// <summary>QA 2026-12-18 HARD-05: a run with NO source at all (no local hit and no web citation) wrote an outline of open hypotheses, and the chat
    /// reported it as a finished research report ("here is the file"). That is not a research result: it is reported as what it is.</summary>
    public static bool NoEvidence(ResearchRunResult o) => o.LocalCitationCount == 0 && o.Web != WebResearchStatus.Used;

    public static string NoEvidenceNote(LanguageCode lang, ResearchRunResult o)
    {
        var webOff = o.Web is WebResearchStatus.Disabled or WebResearchStatus.NotConfigured;
        var file = string.IsNullOrWhiteSpace(o.FilePath) ? "" : o.FilePath;
        var en = webOff
            ? "I could not research this: internet search is switched off and my own library has nothing on it, so there are no facts to report. "
              + "Say \"web search on karo\" and I will ask you once, then redo it with real sources."
            : "I could not research this: the internet search gave no usable sources and my own library has nothing on it, so there are no facts to report. Shall I try again in a moment?";
        var hi = webOff
            ? "मैं इस पर रिसर्च नहीं कर पाई: इंटरनेट खोज बंद है और मेरी अपनी लाइब्रेरी में इसके बारे में कुछ नहीं है, इसलिए बताने लायक कोई तथ्य नहीं। "
              + "\"web search on karo\" बोलिए, मैं एक बार पूछकर असली स्रोतों के साथ दोबारा करूँगी।"
            : "मैं इस पर रिसर्च नहीं कर पाई: इंटरनेट खोज से कोई काम का स्रोत नहीं मिला और मेरी लाइब्रेरी में भी कुछ नहीं है, इसलिए बताने लायक कोई तथ्य नहीं। क्या मैं थोड़ी देर में फिर कोशिश करूँ?";
        var hg = webOff
            ? "Main is par research nahi kar payi: internet search band hai aur meri apni library mein iske baare mein kuch nahi hai, isliye batane layak koi fact nahi. "
              + "\"web search on karo\" boliye, main ek baar poochkar asli sources ke saath dobara karungi."
            : "Main is par research nahi kar payi: internet search se koi kaam ka source nahi mila aur meri library mein bhi kuch nahi hai, isliye batane layak koi fact nahi. Kya main thodi der mein phir koshish karun?";
        var text = L(lang, en, hi, hg);
        if (file.Length > 0)
            text += L(lang, $" (Only an empty outline of open questions was saved at {file}; it is not a research report.)",
                $" (सिर्फ़ खुले सवालों की एक खाली रूपरेखा {file} में रखी है; यह रिसर्च रिपोर्ट नहीं है।)",
                $" (Sirf khule sawalon ki ek khaali roop-rekha {file} mein rakhi hai; yeh research report nahi hai.)");
        return text;
    }

    private static string L(LanguageCode l, string en, string hi, string hg) => l switch { LanguageCode.Hindi => hi, LanguageCode.Hinglish => hg, _ => en };
}

/// <summary>Code / document / reasoning work over AgentsService.Orchestrate (cancelling the token cancels the active agent runs).</summary>
public sealed class AgentsWorkRunner(AgentsService agents) : IWorkRunner
{
    public bool Supports(WorkCategory c) => c is WorkCategory.Code or WorkCategory.Document or WorkCategory.Reasoning;
    public async Task<WorkRunResult> RunAsync(WorkBrief brief, LanguageCode language, Action<WorkProgress> report, CancellationToken ct)
    {
        // EXD-13 (Wave 7): no global agents.Cancel() here any more - it stopped EVERY run; the orchestrator links this token to this run only
        report(new WorkProgress(0, 0));
        var o = await agents.OrchestrateAsync(new AgentOrchestrateRequest(brief.Goal, language switch { LanguageCode.Hindi => "hi", LanguageCode.Hinglish => "hinglish", _ => "en" },
            DeliverableMaxTokens: DeliverableBudget(brief)) { SkillGuidance = brief.SkillGuidance }, ct).ConfigureAwait(false);   // SK: a chosen skill's method
        var result = ResultOf(o, language);
        // FX 2026-12-14 (E4): a code deliverable is also written into Vaani's own work folder (Level 2: her folder, nothing run); running it asks separately
        if (result.Succeeded && WorkRoot is { Length: > 0 } root && result.Text is { Length: > 0 } text
            && (brief.Category == WorkCategory.Code || WorkFolder.CodeFiles(text).Count > 0)
            && WorkFolder.Save(root, brief.Title is { Length: > 0 } t ? t : brief.Goal, text, (Time ?? TimeProvider.System).GetLocalNow()) is { } saved)
        {
            VAANI.Diagnostics.VaaniLog.Info("work.saved", new { files = saved.Files.Count, level = "Level2Assist" });
            Report(Preview, saved, brief.Title is { Length: > 0 } tt ? tt : Path.GetFileName(saved.Folder), language);
            result = result with { Text = text + "\n\n" + SavedNote(language, saved) };
        }
        return result;
    }

    /// <summary>Vaani's work folder (&lt;data&gt;\work). Null = deliverables are only shown, not saved.</summary>
    public string? WorkRoot { get; init; }

    /// <summary>Owner 2026-12-15 (Live Preview): hears the code files written into the work folder. Null = nobody listens.</summary>
    public VAANI.Wiring.Preview.ICodeTaskObserver? Preview { get; init; }

    /// <summary>The saved deliverable as a code task for the observer: started, every written file (new), ended.</summary>
    public static void Report(VAANI.Wiring.Preview.ICodeTaskObserver? o, WorkFolderResult saved, string title, LanguageCode language)
    {
        if (o is null) return;
        var id = "wf-" + Path.GetFileName(saved.Folder);
        VAANI.Wiring.Preview.CodeTaskObserverExtensions.SafeStarted(o, new VAANI.Wiring.Preview.CodeTaskStart(id, saved.Folder, VAANI.Wiring.Preview.CodeTaskKind.WorkFolder, title, language));
        var step = 0;
        foreach (var f in saved.Files)
            VAANI.Wiring.Preview.CodeTaskObserverExtensions.SafeFileChanged(o, new VAANI.Wiring.Preview.CodeFileChange(id, saved.Folder, f, null, true, 1, ++step));
        VAANI.Wiring.Preview.CodeTaskObserverExtensions.SafeFinished(o, new VAANI.Wiring.Preview.CodeTaskEnd(id, "Saved", saved.Files));
    }
    public TimeProvider? Time { get; init; }

    /// <summary>"Files saved in ... (nothing was run)" in the person's language.</summary>
    public static string SavedNote(LanguageCode lang, WorkFolderResult saved)
    {
        var list = string.Join(", ", saved.Files.Take(8)) + (saved.Files.Count > 8 ? ", ..." : "");
        return L(lang,
            $"I saved it in my work folder: {saved.Folder} ({list}). Nothing was run or installed; to run it I will ask you first.",
            $"मैंने इसे अपने काम के फ़ोल्डर में सेव किया: {saved.Folder} ({list})। कुछ भी चलाया या इंस्टॉल नहीं किया; चलाने से पहले मैं आपसे पूछूँगी।",
            $"Maine ise apne work folder mein save kiya: {saved.Folder} ({list}). Kuch bhi chalaya ya install nahi kiya; chalane se pehle main aapse poochungi.");
    }

    /// <summary>The deliverable step's answer budget from the planner's estimate: 768..3072 tokens (about 90 s on the local hosting at most).</summary>
    public static int DeliverableBudget(WorkBrief brief) => Math.Clamp(brief?.EstimatedOutputTokens ?? 0, 768, 3072);

    /// <summary>2026-12-14 (FW work class, owner acceptance run2): the work result is the DELIVERABLE the person asked for (the step that wrote it), never
    /// the policy security review that runs last ("Rakshak Security Audit Report" was shown as a report); when there is no deliverable the failure is an
    /// honest sentence in the person's language that says why and asks ONE question - never an internal English error line.</summary>
    public static WorkRunResult ResultOf(AgentOrchestrateResult o, LanguageCode lang)
    {
        if (o.Plan?.Deliverable is { Length: > 0 } d) return new(true, d, null);
        if (o.ErrorCode == AgentsErrorCode.Cancelled) throw new OperationCanceledException("the work was cancelled");
        var blocked = o.Plan?.Steps.FirstOrDefault(s => s.Status == "Blocked");
        if (o.ErrorCode == AgentsErrorCode.Blocked || blocked is not null)
        {
            var who = blocked is null ? null : blocked.AgentName;
            return new(false, null, L(lang,
                $"one step ({who ?? "an agent"}) needs your permission for a Level 3 action, and work started from the chat does not have it, so I made nothing. Shall I write the plan and the main code here in the chat instead?",
                $"एक चरण ({who ?? "एक एजेंट"}) को लेवल 3 की अनुमति चाहिए थी, जो चैट से शुरू हुए काम में नहीं होती, इसलिए मैंने कुछ नहीं बनाया। क्या मैं इसकी योजना और ज़रूरी कोड यहीं चैट में लिख दूँ?",
                $"ek step ({who ?? "ek agent"}) ko Level 3 ki ijaazat chahiye thi, jo chat se shuru hue kaam mein nahi hoti, isliye maine kuch nahi banaya. Kya main iska plan aur zaroori code yahin chat mein likh doon?"));
        }
        if (o.Plan is { RouteFailure: { Length: > 0 } })
            return new(false, null, L(lang,
                "I could not work out which of my agents should do this, so nothing was made. Could you say in one line what the result should be?",
                "मैं तय नहीं कर पाई कि यह काम कौन सा एजेंट करे, इसलिए कुछ नहीं बना। क्या आप एक पंक्ति में बताएँगे कि नतीजा क्या होना चाहिए?",
                "Main tay nahi kar payi ki yeh kaam kaunsa agent kare, isliye kuch nahi bana. Kya aap ek line mein batayenge ki result kya hona chahiye?"));
        if (o.Succeeded || o.ErrorCode == AgentsErrorCode.None)
            return new(false, null, L(lang,
                "the agents finished but none of them wrote the result itself, so I have nothing to show. Shall I try once more?",
                "एजेंट पूरे हो गए पर किसी ने नतीजा खुद नहीं लिखा, इसलिए दिखाने को कुछ नहीं है। क्या मैं एक बार फिर कोशिश करूँ?",
                "agents poore ho gaye par kisi ne result khud nahi likha, isliye dikhane ko kuch nahi hai. Kya main ek baar phir koshish karun?"));
        // the real reason goes to the log (never the prompt / key): the sentence below only says what the person can act on
        VAANI.Diagnostics.VaaniLog.Info("work.failed", new { code = o.ErrorCode.ToString(), reason = Clip(o.Error, 300) });
        return new(false, null, L(lang,
            "my thinking model stopped answering while writing it, so nothing was made. Shall I try again in a moment?",
            "लिखते समय मेरा दिमाग़ (मॉडल) जवाब नहीं दे पाया, इसलिए कुछ नहीं बना। क्या मैं थोड़ी देर में फिर कोशिश करूँ?",
            "likhte waqt mera dimaag (model) jawab nahi de paya, isliye kuch nahi bana. Kya main thodi der mein phir koshish karun?"));
    }

    private static string L(LanguageCode l, string en, string hi, string hg) => l switch { LanguageCode.Hindi => hi, LanguageCode.Hinglish => hg, _ => en };
    private static string Clip(string? s, int n) => string.IsNullOrEmpty(s) ? "" : s.Length <= n ? s : s[..n];
}

/// <summary>Picks the first runner that supports the category.</summary>
public sealed class CompositeWorkRunner(IReadOnlyList<IWorkRunner> runners) : IWorkRunner
{
    public bool Supports(WorkCategory c) => runners.Any(r => r.Supports(c));
    public Task<WorkRunResult> RunAsync(WorkBrief brief, LanguageCode language, Action<WorkProgress> report, CancellationToken ct)
    {
        var r = runners.FirstOrDefault(x => x.Supports(brief.Category));
        return r is null ? Task.FromResult(new WorkRunResult(false, null, $"no runner for {brief.Category}")) : r.RunAsync(brief, language, report, ct);
    }
}
