// EXAMINER (Conversation / brain / confirmation) shared helpers. Test-only. Uses ExamSandbox + the real IntegrationRig graph.
// SAFETY: every rig started through ConvKit gets a screen backend over a FAKE probe + FAKE injector, so a scripted screen action can never
// reach the real SendInput path. No network, no GPU, no real keys (sentinels only).
using System.Security;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Native.Screen;
using VAANI.Shell.Ports;
using VAANI.Tests.Integration;
using VAANI.Wiring;
using VAANI.Wiring.Assembly;

namespace VAANI.Tests.Examiner.Conversation;

internal static class ConvKit
{
    /// <summary>Starts the real rig on the sandbox with a fake screen backend (nothing can click / type for real).</summary>
    public static Task<IntegrationRig> StartAsync(ExamSandbox sb, IntInjector? injector = null, Action<IntegrationRig>? configure = null)
    {
        var probe = new IntProbe();
        injector ??= new IntInjector();
        return sb.StartRigAsync(r =>
        {
            r.Voice.SentenceDuration = TimeSpan.Zero;
            r.Options.ScreenBackend = new SendInputScreenBackend(probe, injector, new SendInputOptions { SettleAfterMove = TimeSpan.Zero });
            configure?.Invoke(r);
        });
    }

    public static Task<TurnView> SubmitAsync(IntegrationRig rig, string text, CancellationToken ct = default) =>
        rig.Runtime.SubmitTextAsync(text, ct);

    public static string[] Applied(IntegrationRig rig) { lock (rig.Window.Applied) return rig.Window.Applied.ToArray(); }

    public static int DocumentFiles(IntegrationRig rig)
    {
        var docs = rig.Graph.Paths.DocumentsRoot;
        return Directory.Exists(docs) ? Directory.GetFiles(docs, "*", SearchOption.AllDirectories).Length : 0;
    }

    public static string LastTurnText(IntegrationRig rig) => rig.Vm.Conversation.Turns.Last().Text;

    /// <summary>Everything the user could see in the chat (all turn texts).</summary>
    public static string AllChatText(IntegrationRig rig) => string.Join("\n", rig.Vm.Conversation.Turns.Select(t => t.Text));

    public static int PlannerCalls(IntegrationRig rig) => rig.Model.CountRole(ScriptedModelTransport.RolePlanner);

    public static string Json(string kind, string lang, string extra = "") =>
        "{\"kind\":\"" + kind + "\",\"language\":\"" + lang + "\",\"confidence\":0.9,\"needs_big_brain\":false,\"big_brain_reason\":\"\",\"privacy\":\"normal\"," +
        "\"clarifying_question\":false,\"standing_instruction_id\":null" + extra + "}";

    /// <summary>Switches OpenAI on for real through the Settings port: terms + sentinel key + switch (+ optional cap). Nothing leaves the machine until a router call.</summary>
    public static async Task EnableOpenAiAsync(IntegrationRig rig, decimal priceIn = 1m, decimal priceOut = 2m, decimal? cap = null, string key = ExamSecrets.OpenAiKey)
    {
        var openAi = rig.SettingsPort.ProviderNames.Single(n => n.Contains("OpenAI", StringComparison.OrdinalIgnoreCase));
        var terms = await rig.SettingsPort.SaveProviderTermsAsync(new ProviderTerms(openAi, "gpt-test", priceIn, priceOut), default);
        if (!terms.IsAvailable) throw new InvalidOperationException("terms: " + terms.UnavailableReason);
        using (var secure = new SecureString())
        {
            foreach (var c in key) secure.AppendChar(c);
            var k = await rig.SettingsPort.SaveProviderKeyAsync(openAi, secure, default);
            if (!k.IsAvailable) throw new InvalidOperationException("key: " + k.UnavailableReason);
        }
        if (cap is not null)
        {
            var c = await rig.SettingsPort.SaveMonthlyCapAsync(cap, default);
            if (!c.IsAvailable) throw new InvalidOperationException("cap: " + c.UnavailableReason);
        }
        var on = rig.SettingsPort.ProviderNames.ToDictionary(n => n, n => n == openAi);
        var s = await rig.SettingsPort.SaveAsync(new ShellSettings(on, UserLanguage.Hinglish, false), default);
        if (!s.IsAvailable) throw new InvalidOperationException("switch: " + s.UnavailableReason);
    }

    public static VAANI.Brain.Gateway.GatewayRequest GwRequest(string id, string text, VAANI.Brain.Gateway.GatewayPrivacy privacy, int maxTokens = 50) => new()
    {
        RequestId = id, System = "", Messages = new[] { new VAANI.Brain.Gateway.GatewayMessage(VAANI.Brain.Gateway.GatewayRole.User, text) },
        MaxTokens = maxTokens, Privacy = privacy, Category = VAANI.Brain.Gateway.GatewayTaskCategory.Question, Stream = false
    };

    public static string PlainLanguageWire(LanguageCode c) => c switch { LanguageCode.Hindi => "hindi", LanguageCode.Hinglish => "hinglish", _ => "english" };
}

/// <summary>One sentence per language dimension.</summary>
internal static class ConvLeaks
{
    /// <summary>Leaks(), minus the sqlite -wal/-shm files that vanish while a live rig is being scanned (scan race, not a leak).</summary>
    public static List<string> Real(this ExamSandbox sb, params string[] extra) =>
        sb.Leaks(extra).Where(h => !(h.Contains("UNREADABLE") && (h.Contains("-wal") || h.Contains("-shm")))).ToList();
}

internal static class ConvSay
{
    public static string For(LanguageCode lang, string en, string hi, string hg) => lang switch { LanguageCode.Hindi => hi, LanguageCode.Hinglish => hg, _ => en };
}
