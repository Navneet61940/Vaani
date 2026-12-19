using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Security;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using VAANI.Wiring;

namespace VAANI.Shell.Composition;

/// <summary>
/// IStatusPort over IVaaniRuntime: the ribbon (which brain answered, external or local, budget, degraded labels, capability gaps),
/// the E-STOP (kill switch first, then runtime.StopAllAsync, then the result in words) and the kill switch toggle (SEC-01).
/// </summary>
public sealed class RuntimeStatusPort : RuntimePortBase, IStatusPort
{
    public RuntimeStatusPort(RuntimeHost host, IUiDispatcher ui) : base(host, ui) => Start();

    public event Action? StatusChanged;
    public bool StopCoversWorkAndSpeech => true;

    protected override void Subscribe(IVaaniRuntime rt) => rt.Status += OnStatus;
    protected override void Unsubscribe(IVaaniRuntime rt) => rt.Status -= OnStatus;
    protected override void HostStateChanged() => StatusChanged?.Invoke();
    private void OnStatus(BrainStatus _) => Ui.Post(() => StatusChanged?.Invoke());

    public bool KillSwitchAvailable => Host.KillSwitch is not null;
    public bool KillSwitchEngaged => Host.KillSwitch?.IsEngaged ?? false;

    public Task<PortResult<StatusSnapshot>> GetStatusAsync(CancellationToken ct)
    {
        if (NotReady<StatusSnapshot>() is { } nr) return Task.FromResult(nr);
        try { return Task.FromResult(PortResult<StatusSnapshot>.Ok(Snapshot(Host.Runtime!, Host.KillSwitch))); }
        catch (Exception ex)
        {
            return Task.FromResult(new PortResult<StatusSnapshot>(false, "the status could not be read - " + RuntimeText.Describe(ex), default));
        }
    }

    /// <summary>Maps the runtime's BrainStatus + Unavailable list + kill switch to the ribbon snapshot (public for tests).</summary>
    public static StatusSnapshot Snapshot(IVaaniRuntime rt, IKillSwitchControl? kill)
    {
        var s = rt.CurrentStatus;
        var local = s.BrainName is "selfbrain" or "none" or "rules" or "reflex";
        var big = !local && !string.IsNullOrWhiteSpace(s.BrainName);
        string? provider = s.BrainName is "none" or "rules" or "reflex" or null or "" ? null : RuntimeText.ProviderDisplay(s.BrainName);
        var engaged = kill?.IsEngaged ?? false;
        return new StatusSnapshot(big ? BrainKind.Big : BrainKind.Self, provider, s.LeftMachine, RuntimeText.Budget(s.BudgetUsed, s.MonthlyCap), engaged)
        {
            BrainName = s.BrainName,
            DegradedLabels = s.DegradedFlags.Select(RuntimeText.DegradedLabel).ToList(),
            CapabilityNotes = rt.Unavailable.Select(u => u.PlainReason).Where(t => !string.IsNullOrWhiteSpace(t)).ToList(),
            KillSwitchAvailable = kill is not null,
            KillSwitchEngaged = engaged,
        };
    }

    public async Task<PortResult> EngageEStopAsync(CancellationToken ct)
    {
        var o = await EmergencyStopAsync(ct).ConfigureAwait(false);
        return o.Done ? PortResult.Ok() : new PortResult(false, o.Summary);
    }

    /// <summary>
    /// E-STOP, in this order: (1) the kill switch is engaged, so nothing new can start; (2) runtime.StopAllAsync (turns, work, speech, lip-sync,
    /// listening on this computer, then the server side if one is connected); (3) the result in words. A failing step is reported, never hidden.
    /// </summary>
    public async Task<EStopOutcome> EmergencyStopAsync(CancellationToken ct)
    {
        var rt = Host.Runtime;
        var kill = Host.KillSwitch;
        string? killError = null; var killMissing = kill is null; var killOn = false;
        if (kill is not null)
        {
            try { kill.Set(true); killOn = kill.IsEngaged; }
            catch (Exception ex) { killError = ex.GetType().Name; }
        }
        string KillText(UiLanguage l) =>
            killMissing ? T(l, "The kill switch is not connected, so new actions are not blocked.", "किल स्विच जुड़ा नहीं है, इसलिए नए कार्य रोके नहीं गए।", "Kill switch juda nahi hai, isliye naye action roke nahi gaye.")
            : killError is not null ? T(l, "The kill switch could not be engaged (" + killError + ").", "किल स्विच चालू नहीं हो सका (" + killError + ")।", "Kill switch chalu nahi ho saka (" + killError + ").")
            : killOn ? T(l, "Kill switch is ON: every action stays blocked until you release it.", "किल स्विच चालू है: आप छोड़ें तब तक हर कार्य रुका रहेगा।", "Kill switch ON hai: aap chhodein tab tak har action ruka rahega.")
            : T(l, "The kill switch could not be engaged.", "किल स्विच चालू नहीं हो सका।", "Kill switch chalu nahi ho saka.");

        if (rt is null || Host.State != RuntimeHostState.Ready)
        {
            Ui.Post(() => StatusChanged?.Invoke());
            var notReady = Host.NotReadyText;
            return new EStopOutcome(false, "The stop order was not delivered: " + notReady, "", KillText(UiLanguage.English), false, killOn)
            {
                Localizer = l => new EStopTexts(T(l, "The stop order was not delivered: ", "रोकने का आदेश पहुँचा नहीं: ", "Rokne ka aadesh pahuncha nahi: ") + notReady, "", KillText(l)),
            };
        }

        var active = rt.WorkItems.Count(w => w.State is WorkItemState.Queued or WorkItemState.Running);
        var presence = rt.Presence;
        EmergencyStopResult result;
        try { result = await rt.StopAllAsync().ConfigureAwait(false); }
        catch (Exception ex)
        {
            Ui.Post(() => StatusChanged?.Invoke());
            var exName = ex.GetType().Name;
            return new EStopOutcome(false, "The stop order failed on this computer (" + exName + "): nothing is confirmed stopped.",
                "The model server was not reached.", KillText(UiLanguage.English), false, killOn)
            {
                Localizer = l => new EStopTexts(
                    T(l, "The stop order failed on this computer (" + exName + "): nothing is confirmed stopped.", "इस कंप्यूटर पर रोकने का आदेश विफल रहा (" + exName + "): कुछ भी रुका है, यह पक्का नहीं।", "Is computer par rokne ka aadesh fail ho gaya (" + exName + "): kuch ruka hai, ye pakka nahi."),
                    T(l, "The model server was not reached.", "मॉडल सर्वर तक आदेश नहीं पहुँचा।", "Model server tak aadesh nahi pahuncha."),
                    KillText(l)),
            };
        }
        killOn = killOn || result.KillSwitchEngaged;

        var flags = rt.CurrentStatus.DegradedFlags.Where(f => f.StartsWith("stop_", StringComparison.Ordinal)).ToList();
        var done = flags.Count == 0 && result.ClientOperationFailures == 0;
        var reached = result.Server.State == ServerStopState.Reached;
        var serverState = result.Server.State;
        var reasonRaw = string.IsNullOrWhiteSpace(result.Server.Reason) ? "" : result.Server.Reason.Trim().TrimEnd('.');
        var cancelled = result.ClientOperationsCancelled; var failures = result.ClientOperationFailures;

        string ClientText(UiLanguage l)
        {
            var parts = new List<string>
            {
                active == 0 ? T(l, "no task was running", "कोई काम नहीं चल रहा था", "koi kaam nahi chal raha tha")
                : T(l, active == 1 ? "1 running task was cancelled" : active + " running tasks were cancelled", active + " चल रहे काम रद्द किए गए", active + " chalte hue kaam cancel kiye gaye"),
                presence == PresenceState.Speaking ? T(l, "speech was stopped", "बोलना रोक दिया गया", "bolna rok diya gaya")
                : T(l, "nothing was being spoken", "कुछ बोला नहीं जा रहा था", "kuch bola nahi ja raha tha"),
                presence == PresenceState.Listening ? T(l, "listening was stopped", "सुनना रोक दिया गया", "sunna rok diya gaya")
                : T(l, "the microphone was not listening", "माइक्रोफ़ोन सुन नहीं रहा था", "microphone sun nahi raha tha"),
            };
            if (presence == PresenceState.Thinking) parts.Add(T(l, "the request being worked on was cancelled", "जिस अनुरोध पर काम हो रहा था वह रद्द किया गया", "jis request par kaam ho raha tha wo cancel kiya gaya"));
            if (cancelled > 0) parts.Add(T(l, cancelled + (cancelled == 1 ? " operation was cancelled" : " operations were cancelled"), cancelled + " क्रियाएँ रद्द की गईं", cancelled + " operations cancel kiye gaye"));
            var client = T(l, "Stopped on this computer: ", "इस कंप्यूटर पर रोका गया: ", "Is computer par roka gaya: ") + string.Join("; ", parts) + ".";
            if (failures > 0) client += " " + T(l, failures + (failures == 1 ? " operation" : " operations") + " could not be cancelled.", failures + " क्रियाएँ रद्द नहीं हो सकीं।", failures + " operations cancel nahi ho sake.");
            if (flags.Count > 0) client += " " + T(l, "Some steps failed: ", "कुछ चरण विफल रहे: ", "Kuch steps fail ho gaye: ") + string.Join("; ", flags.Select(RuntimeText.DegradedLabel)) + ".";
            return client;
        }
        string ServerText(UiLanguage l)
        {
            var reason = reasonRaw.Length > 0 ? ": " + reasonRaw : "";
            return serverState switch
            {
                ServerStopState.Reached => T(l, "The model server was told to stop.", "मॉडल सर्वर को रुकने के लिए कह दिया गया।", "Model server ko rukne ke liye keh diya gaya."),
                ServerStopState.NotConfigured => T(l, "The model server was NOT reached" + (reason.Length > 0 ? reason : ": no server stop is connected") + ".",
                    "मॉडल सर्वर तक आदेश नहीं पहुँचा" + (reason.Length > 0 ? reason : ": कोई सर्वर-स्टॉप जुड़ा नहीं है") + "।",
                    "Model server tak aadesh nahi pahuncha" + (reason.Length > 0 ? reason : ": koi server stop juda nahi hai") + "."),
                _ => T(l, "The model server stop FAILED" + reason + ".", "मॉडल सर्वर को रोकना विफल रहा" + reason + "।", "Model server ko rokna fail ho gaya" + reason + "."),
            };
        }

        Ui.Post(() => StatusChanged?.Invoke());
        return new EStopOutcome(done, ClientText(UiLanguage.English), ServerText(UiLanguage.English), KillText(UiLanguage.English), reached, killOn)
        {
            Localizer = l => new EStopTexts(ClientText(l), ServerText(l), KillText(l)),
        };
    }

    private static string T(UiLanguage l, string en, string hi, string hing) => RuntimeText.T(l, en, hi, hing);

    public Task<PortResult> SetKillSwitchAsync(bool engaged, CancellationToken ct)
    {
        var kill = Host.KillSwitch;
        if (kill is null) return Task.FromResult(new PortResult(false, RuntimeText.KillSwitchMissing));
        try
        {
            kill.Set(engaged);
            Ui.Post(() => StatusChanged?.Invoke());
            return Task.FromResult(PortResult.Ok());
        }
        catch (Exception ex) { return Task.FromResult(new PortResult(false, "the kill switch could not be changed - " + RuntimeText.Describe(ex))); }
    }
}
