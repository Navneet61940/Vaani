// Owner 2026-12-15 (CCTV, Hikvision): the chat / voice actions. All are CONTEXTUAL catalogue actions (offered by the turn's note only when the
// sentence is about CCTV / cameras, CctvWiring.Hint):
//   cctv_add      Level 3 (stores a credential): asks first, then logs in ONCE (deviceInfo) and stores the camera only when the login works; the password
//                 is DPAPI-protected. Without a password nothing is stored: Vaani keeps the other details for 15 minutes and asks for it.
//   cctv_remove   Level 3: removes the camera and its stored password.
//   cctv_list     Level 1: the cameras (never a password).
//   cctv_test     Level 2: one login + one picture + motion-detection state, said as measured.
//   cctv_snapshot Level 2: one picture saved on this PC (<data>\cctv\snapshots); a person check only when the watch holds an empty-scene picture.
//   cctv_watch    start = Level 3 (continuous monitoring, asks; runs as a work item: stop, E-STOP), stop = Level 1 (never asks).
//   cctv_status   Level 1: the watch, each camera's state, who came (visits with time, how it was seen, how long, photo).
using System.Runtime.CompilerServices;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Native.Camera;
using VAANI.Wiring.Actions;
using static VAANI.Wiring.Cctv.CctvText;

namespace VAANI.Wiring.Cctv;

/// <summary>A camera the person started to add but whose password is still missing (one at a time, 15 minutes).</summary>
public sealed class CctvDrafts(TimeProvider? time = null)
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(15);
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly object _sync = new();
    private (CameraDraft Draft, DateTimeOffset At)? _d;

    public void Put(CameraDraft d) { lock (_sync) _d = (d, _time.GetUtcNow()); }
    public void Clear() { lock (_sync) _d = null; }

    public CameraDraft? Current
    {
        get
        {
            lock (_sync) return _d is { } x && _time.GetUtcNow() - x.At <= MaxAge ? x.Draft : null;
        }
    }
}

public sealed record CameraDraft(string Name, string? Host, int? Port, string? User, int? Channel);

public sealed class CctvServices
{
    public required CameraRegistry Registry { get; init; }
    public required CctvMonitor Monitor { get; init; }
    public required string Dir { get; init; }
    public TimeProvider Time { get; init; } = TimeProvider.System;
    public CctvDrafts Drafts { get; init; } = new();
    /// <summary>A client for a camera being added / tested (tests pass a handler-backed one). Default: a plain client.</summary>
    public Func<string, int, string, string, int, IsapiClient> NewClient { get; init; } = (h, p, u, pw, ch) => new IsapiClient(h, p, u, pw, ch);
    /// <summary>Null when the host is on this network; else why it is refused.</summary>
    public Func<string, CancellationToken, Task<string?>> NotLocal { get; init; } = IsapiClient.NotLocalReasonAsync;
    /// <summary>Person detector + known faces (null = not connected).</summary>
    public CctvVision? Vision { get; init; }
    /// <summary>The last photo Vaani showed (a CCTV snapshot the person asked for, a webcam photo): what "is photo mein ..." refers to.</summary>
    public string? LastPhoto { get; set; }
    /// <summary>Whether the watch was on (it starts by itself with the app).</summary>
    public required CctvWatchState WatchState { get; init; }
    /// <summary>The secret of THIS run's own start at app open (cctv_watch arg resume); never shown to the planner.</summary>
    public string AutoStartToken { get; } = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(12));
    /// <summary>True while the app closes (set by the factory from the executor).</summary>
    public Func<bool>? ShuttingDown { get; set; }
}

public abstract class CctvHandlerBase(CctvServices? services, string name) : ILocalizedActionHandler
{
    protected readonly CctvServices? S = services;
    public string Name { get; } = name;
    public virtual PermissionTier Tier => ActionCatalog.Find(Name)?.Tier ?? PermissionTier.Level3Execute;   // unknown = ask
    public string Actor => "cctv";
    public abstract string Describe(ActionRequest request);
    protected static string Arg(ActionRequest r, string key) => r.Args is not null && r.Args.TryGetValue(key, out var v) ? (v ?? "").Trim() : "";
    protected static int? IntArg(ActionRequest r, string key) => int.TryParse(Arg(r, key), out var n) ? n : null;

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, VaaniLanguage.Default, ct);

    public async Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var l = VaaniLanguage.OrDefault(language);
        if (S is null) return new ActionHandlerResult(false, "cctv is not connected", NotConnected(l));
        return await RunCoreAsync(request, l, ct).ConfigureAwait(false);
    }

    protected abstract Task<ActionHandlerResult> RunCoreAsync(ActionRequest r, LanguageCode l, CancellationToken ct);

    protected ActionHandlerResult Which(ActionRequest r, LanguageCode l) =>
        new(false, "no camera matches '" + r.Target + "'", WhichCamera(l, r.Target, S!.Registry.All));

    protected static string Problem(LanguageCode l, IsapiException ex) => ex.Kind switch
    {
        IsapiErrorKind.Auth => L(l, $"the camera refused the login (wrong user name or password). I tried only once: Hikvision locks the account after 5 wrong logins.",
            "कैमरे ने लॉगिन मना किया (user या password गलत)। मैंने सिर्फ़ एक बार कोशिश की: Hikvision 5 गलत लॉगिन के बाद अकाउंट लॉक कर देता है।",
            "camera ne login mana kiya (user ya password galat). Maine sirf ek baar koshish ki: Hikvision 5 galat login ke baad account lock kar deta hai."),
        _ => ex.Message,
    };
}

// ------------------------------------------------------------------ add

public sealed class CctvAddHandler(CctvServices? services) : CctvHandlerBase(services, "cctv_add"), IRequestRiskHandler
{
    private sealed record Plan(string Name, string? Host, int Port, string User, int Channel, string? Password);
    private readonly ConditionalWeakTable<ActionRequest, Plan> _plans = new();

    private Plan PlanOf(ActionRequest r)
    {
        if (_plans.TryGetValue(r, out var p)) return p;
        var name = (r.Target ?? "").Trim();
        var d = S?.Drafts.Current;
        // the waiting camera is completed only by a request for the SAME camera (or one that names none)
        if (d is not null && name.Length > 0 && !string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)) d = null;
        var host = Arg(r, "host") is { Length: > 0 } h ? h : d?.Host;
        var pw = Arg(r, "password");
        p = new Plan(name.Length > 0 ? name : d?.Name ?? "", host, IntArg(r, "port") ?? d?.Port ?? 80, Arg(r, "user") is { Length: > 0 } u ? u : d?.User ?? "admin",
            IntArg(r, "channel") ?? d?.Channel ?? 1, pw.Length > 0 ? pw : null);
        _plans.AddOrUpdate(r, p);
        return p;
    }

    public override string Describe(ActionRequest r)
    {
        var p = PlanOf(r);
        return $"add the CCTV camera '{p.Name}' at {p.Host}:{p.Port} (user {p.User}, channel {p.Channel}): one login to check it, then its password is stored encrypted on this PC";
    }

    public ActionRisk RiskOf(ActionRequest r, LanguageCode language)
    {
        var p = PlanOf(r);
        var l = VaaniLanguage.OrDefault(language);
        // nothing is stored without a password and an address: that run only asks for what is missing (no card)
        if (p.Password is null || string.IsNullOrWhiteSpace(p.Host) || p.Name.Length == 0) return new ActionRisk(PermissionTier.Level1Read, false, null, "ask for the missing camera details");
        return new ActionRisk(PermissionTier.Level3Execute, false, L(l,
            $"Shall I add the CCTV camera \"{p.Name}\" ({p.Host}:{p.Port}, user {p.User})? I log in once to check it and keep the password encrypted on this PC.",
            $"क्या मैं CCTV कैमरा \"{p.Name}\" ({p.Host}:{p.Port}, user {p.User}) जोड़ दूँ? जाँच के लिए एक बार लॉगिन करूँगी और पासवर्ड इसी PC पर encrypted रखूँगी।",
            $"CCTV camera \"{p.Name}\" ({p.Host}:{p.Port}, user {p.User}) add kar doon? Check karne ke liye ek baar login karungi aur password isi PC par encrypted rakhungi."), Describe(r));
    }

    protected override async Task<ActionHandlerResult> RunCoreAsync(ActionRequest r, LanguageCode l, CancellationToken ct)
    {
        var p = PlanOf(r);
        if (p.Name.Length == 0) return new(false, "no camera name", L(l, "What shall I call this camera (for example Gate or Parking)?", "इस कैमरे का नाम क्या रखूँ (जैसे Gate या Parking)?", "Is camera ka naam kya rakhun (jaise Gate ya Parking)?"));
        if (string.IsNullOrWhiteSpace(p.Host))
        {
            S!.Drafts.Put(new CameraDraft(p.Name, null, p.Port, p.User, p.Channel));
            return new(false, "no camera address", L(l, $"What is the IP address of the camera \"{p.Name}\" (for example 192.168.1.64)?",
                $"कैमरा \"{p.Name}\" का IP address क्या है (जैसे 192.168.1.64)?", $"Camera \"{p.Name}\" ka IP address kya hai (jaise 192.168.1.64)?"));
        }
        if (p.Password is null)
        {
            S!.Drafts.Put(new CameraDraft(p.Name, p.Host, p.Port, p.User, p.Channel));
            return new(true, "waiting for the camera password", L(l,
                $"I have the camera \"{p.Name}\" ({p.Host}:{p.Port}, user {p.User}). What is its password? Say \"password is ...\"; I keep it encrypted on this PC and never say it aloud.",
                $"कैमरा \"{p.Name}\" ({p.Host}:{p.Port}, user {p.User}) मिल गया। इसका password क्या है? \"password है ...\" बोलिए; मैं इसे इसी PC पर encrypted रखूँगी और कभी बोलूँगी नहीं।",
                $"Camera \"{p.Name}\" ({p.Host}:{p.Port}, user {p.User}) note kar liya. Iska password kya hai? \"password hai ...\" boliye; main ise isi PC par encrypted rakhungi aur kabhi bolungi nahi."));
        }
        if (p.Port is < 1 or > 65535) return new(false, "bad port", L(l, $"Port {p.Port} is not a valid port.", $"पोर्ट {p.Port} सही नहीं है।", $"Port {p.Port} sahi nahi hai."));
        if (await S!.NotLocal(p.Host!, ct).ConfigureAwait(false) is { } why)
            return new(false, "refused: " + why, L(l, $"I did not add it: {why}. Use the camera's address on your home / office network.",
                $"मैंने नहीं जोड़ा: {why}। कैमरे का अपने घर / ऑफिस नेटवर्क वाला address दीजिए।", $"Maine add nahi kiya: {why}. Camera ka apne ghar / office network wala address dijiye."));
        using var client = S.NewClient(p.Host!, p.Port, p.User, p.Password, p.Channel);
        IsapiDeviceInfo info;
        try { info = await client.DeviceInfoAsync(ct).ConfigureAwait(false); }
        catch (IsapiException ex)
        {
            // the details stay for a corrected password / address (each new try is the person's own, one login each)
            S.Drafts.Put(new CameraDraft(p.Name, p.Host, p.Port, p.User, p.Channel));
            return new(false, "login failed: " + ex.Kind, L(l, $"I did not add \"{p.Name}\": {Problem(l, ex)}", $"मैंने \"{p.Name}\" नहीं जोड़ा: {Problem(l, ex)}", $"Maine \"{p.Name}\" add nahi kiya: {Problem(l, ex)}"));
        }
        string picture;
        try
        {
            var jpg = await client.SnapshotAsync(ct).ConfigureAwait(false);
            picture = L(l, $"its picture works ({jpg.Length / 1024} KB)", $"इसकी तस्वीर आ रही है ({jpg.Length / 1024} KB)", $"iski picture aa rahi hai ({jpg.Length / 1024} KB)");
        }
        catch (IsapiException ex) { picture = L(l, "its picture did not come: " + ex.Message, "इसकी तस्वीर नहीं आई: " + ex.Message, "iski picture nahi aayi: " + ex.Message); }
        var entry = S.Registry.Upsert(new CameraEntry
        {
            Id = S.Registry.Find(p.Name) is { } old && string.Equals(old.Name, p.Name, StringComparison.OrdinalIgnoreCase) ? old.Id : S.Registry.NewId(),
            Name = p.Name, Host = p.Host!, Port = p.Port, User = p.User, Channel = p.Channel, Model = info.Model, Serial = info.SerialNumber, Firmware = info.FirmwareVersion,
            AddedAt = S.Time.GetUtcNow(),
        }, p.Password);
        S.Drafts.Clear();
        var model = string.Join(" ", new[] { info.Model, info.FirmwareVersion }.Where(x => !string.IsNullOrWhiteSpace(x)));
        var watch = S.Monitor.Running ? L(l, " I am watching it now too.", " मैं इसे भी अभी से देख रही हूँ।", " Main ise bhi abhi se dekh rahi hoon.") : "";
        return new(true, "camera added " + entry.Id, L(l,
            $"Added the camera \"{entry.Name}\" ({entry.Host}:{entry.Port}{(model.Length > 0 ? ", " + model : "")}): login worked, {picture}. The password is stored encrypted on this PC.{watch}",
            $"कैमरा \"{entry.Name}\" ({entry.Host}:{entry.Port}{(model.Length > 0 ? ", " + model : "")}) जोड़ दिया: लॉगिन हो गया, {picture}। पासवर्ड इसी PC पर encrypted रखा है।{watch}",
            $"Camera \"{entry.Name}\" ({entry.Host}:{entry.Port}{(model.Length > 0 ? ", " + model : "")}) add kar diya: login ho gaya, {picture}. Password isi PC par encrypted rakha hai.{watch}"));
    }
}

// ------------------------------------------------------------------ remove

public sealed class CctvRemoveHandler(CctvServices? services) : CctvHandlerBase(services, "cctv_remove"), IRequestRiskHandler
{
    public override string Describe(ActionRequest r) => S?.Registry.Find(r.Target) is { } c ? $"take the CCTV camera '{c.Name}' off my camera list and forget its stored login" : "find which camera to remove";

    public ActionRisk RiskOf(ActionRequest r, LanguageCode language)
    {
        var l = VaaniLanguage.OrDefault(language);
        if (S?.Registry.Find(r.Target) is not { } c) return new ActionRisk(PermissionTier.Level1Read, false, null, Describe(r));
        return new ActionRisk(PermissionTier.Level3Execute, false, L(l, $"Shall I remove the camera \"{c.Name}\" ({c.Host}) and its stored password?",
            $"क्या मैं कैमरा \"{c.Name}\" ({c.Host}) और उसका रखा हुआ पासवर्ड हटा दूँ?", $"Camera \"{c.Name}\" ({c.Host}) aur uska rakha hua password hata doon?"), Describe(r));
    }

    protected override Task<ActionHandlerResult> RunCoreAsync(ActionRequest r, LanguageCode l, CancellationToken ct)
    {
        if (S!.Registry.Find(r.Target) is not { } c) return Task.FromResult(Which(r, l));
        var ok = S.Registry.Remove(c.Id);
        return Task.FromResult(ok
            ? new ActionHandlerResult(true, "removed " + c.Id, L(l, $"Removed the camera \"{c.Name}\" and its stored password.{(S.Monitor.Running ? " I no longer watch it." : "")}",
                $"कैमरा \"{c.Name}\" और उसका पासवर्ड हटा दिया।{(S.Monitor.Running ? " अब मैं इसे नहीं देख रही।" : "")}",
                $"Camera \"{c.Name}\" aur uska password hata diya.{(S.Monitor.Running ? " Ab main ise nahi dekh rahi." : "")}"))
            : Which(r, l));
    }
}

// ------------------------------------------------------------------ list

public sealed class CctvListHandler(CctvServices? services) : CctvHandlerBase(services, "cctv_list")
{
    public override string Describe(ActionRequest r) => "list the CCTV cameras (no passwords)";

    protected override Task<ActionHandlerResult> RunCoreAsync(ActionRequest r, LanguageCode l, CancellationToken ct)
    {
        var all = S!.Registry.All;
        if (all.Count == 0) return Task.FromResult(new ActionHandlerResult(true, "no cameras", NoCameras(l)));
        var lines = all.Select((c, i) => $"{i + 1}. {c.Public}");
        return Task.FromResult(new ActionHandlerResult(true, all.Count + " cameras", L(l, $"You have {all.Count} CCTV camera(s):", $"आपके {all.Count} CCTV कैमरे हैं:", $"Aapke {all.Count} CCTV camera hain:")
            + "\n" + string.Join("\n", lines) + "\n" + (S.Monitor.Running ? L(l, "The watch is on.", "निगरानी चालू है।", "Nigrani abhi chalu hai.")
                : L(l, "The watch is off; say \"watch the cameras\" to start it.", "निगरानी अभी बंद है; शुरू करने के लिए \"कैमरों पर नज़र रखो\" बोलिए।", "Nigrani abhi band hai; shuru karne ke liye \"cameras par nazar rakho\" boliye."))));
    }
}

// ------------------------------------------------------------------ test

public sealed class CctvTestHandler(CctvServices? services) : CctvHandlerBase(services, "cctv_test")
{
    public override string Describe(ActionRequest r) => $"log in once to the camera '{r.Target}' and fetch one picture to check it";

    protected override async Task<ActionHandlerResult> RunCoreAsync(ActionRequest r, LanguageCode l, CancellationToken ct)
    {
        var cams = string.IsNullOrWhiteSpace(r.Target) || r.Target.Trim() is "all" or "sab" or "sabhi" ? S!.Registry.All : S!.Registry.Find(r.Target) is { } one ? new[] { one } : Array.Empty<CameraEntry>();
        if (cams.Count == 0) return Which(r, l);
        var lines = new List<string>();
        int ok = 0;
        foreach (var c in cams)
        {
            using var client = S.Registry.ClientFor(c);
            try
            {
                var info = await client.DeviceInfoAsync(ct).ConfigureAwait(false);
                var jpg = await client.SnapshotAsync(ct).ConfigureAwait(false);
                var motion = await client.MotionDetectionAsync(ct).ConfigureAwait(false);
                ok++;
                lines.Add(L(l, $"{c.Name}: login OK, {info.Model} (firmware {info.FirmwareVersion}), picture {jpg.Length / 1024} KB, motion detection {(motion is null ? "not offered" : motion.Value ? "on" : "OFF")}",
                    $"{c.Name}: लॉगिन ठीक, {info.Model} (firmware {info.FirmwareVersion}), तस्वीर {jpg.Length / 1024} KB, motion detection {(motion is null ? "नहीं है" : motion.Value ? "चालू" : "बंद")}",
                    $"{c.Name}: login theek, {info.Model} (firmware {info.FirmwareVersion}), picture {jpg.Length / 1024} KB, motion detection {(motion is null ? "nahi hai" : motion.Value ? "chalu" : "band")}"));
            }
            catch (IsapiException ex) { lines.Add($"{c.Name}: {Problem(l, ex)}"); }
        }
        return new(ok == cams.Count, $"{ok}/{cams.Count} cameras ok", L(l, "Checked just now:", "अभी जाँचा:", "Abhi check kiya:") + "\n" + string.Join("\n", lines));
    }
}

// ------------------------------------------------------------------ snapshot

public sealed class CctvSnapshotHandler(CctvServices? services) : CctvHandlerBase(services, "cctv_snapshot")
{
    public string? LastFile { get; private set; }

    public override string Describe(ActionRequest r) => $"take one picture from the camera '{r.Target}' and keep it on this PC";

    protected override async Task<ActionHandlerResult> RunCoreAsync(ActionRequest r, LanguageCode l, CancellationToken ct)
    {
        var all = S!.Registry.All;
        var c = S.Registry.Find(r.Target) ?? (all.Count == 1 && string.IsNullOrWhiteSpace(r.Target) ? all[0] : null);
        if (c is null) return Which(r, l);
        using var client = S.Registry.ClientFor(c);
        byte[] jpg;
        try { jpg = await client.SnapshotAsync(ct).ConfigureAwait(false); }
        catch (IsapiException ex) { return new(false, "snapshot failed", L(l, $"No picture from {c.Name}: {Problem(l, ex)}", $"{c.Name} से तस्वीर नहीं आई: {Problem(l, ex)}", $"{c.Name} se picture nahi aayi: {Problem(l, ex)}")); }
        var dir = Path.Combine(S.Dir, "snapshots");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"snap-{CctvMonitor.Safe(c.Name)}-{S.Time.GetUtcNow().ToLocalTime():yyyyMMdd-HHmmss}.jpg");
        await File.WriteAllBytesAsync(file, jpg, ct).ConfigureAwait(false);
        LastFile = file;
        S.LastPhoto = file;
        string seen;
        if (S.Monitor.BaselineOf(c.Id) is { } baseline)
        {
            var v = SceneCheck.Analyze(baseline, await ImageCodec.LumaGridAsync(jpg, 8, ct).ConfigureAwait(false));
            seen = v.Person ? L(l, "My picture check sees a person in it.", "मेरी तस्वीर जाँच में एक इंसान दिख रहा है।", "Meri picture check mein ek insaan dikh raha hai.")
                : L(l, $"My picture check sees nobody ({v.Reason}).", $"मेरी तस्वीर जाँच में कोई इंसान नहीं दिखा ({v.Reason})।", $"Meri picture check mein koi insaan nahi dikha ({v.Reason}).");
        }
        else seen = L(l, "I cannot say whether someone is in it: I have no empty-scene picture of this camera yet (I get one while the watch is on).",
            "इसमें कोई है या नहीं, अभी नहीं बता सकती: इस कैमरे की खाली दृश्य वाली तस्वीर मेरे पास नहीं है (निगरानी चालू होने पर मिलती है)।",
            "Ismein koi hai ya nahi, abhi nahi bata sakti: is camera ki khaali scene wali picture mere paas nahi hai (nigrani chalu hone par milti hai).");
        return new(true, "snapshot " + file, L(l, $"Took a picture from {c.Name} ({jpg.Length / 1024} KB): {file}. {seen}", $"{c.Name} से तस्वीर ली ({jpg.Length / 1024} KB): {file}। {seen}",
            $"{c.Name} se picture li ({jpg.Length / 1024} KB): {file}. {seen}"));
    }
}

// ------------------------------------------------------------------ watch

public sealed class CctvWatchHandler(CctvServices? services) : CctvHandlerBase(services, "cctv_watch"), IRequestRiskHandler
{
    public static bool IsStop(string? target) => (target ?? "").Trim().ToLowerInvariant() is "stop" or "off" or "band" or "band karo" or "rok" or "roko" or "end" or "बंद" or "रोको";

    /// <summary>Owner 2026-12-15 ("when app open automatically"): the start Vaani makes by herself at app start because the watch was on when she
    /// last closed. It carries this run's secret token (the planner never knows it), so it needs no card; any other start asks.</summary>
    private bool IsAutoStart(ActionRequest r) => S is not null && S.WatchState.On && Arg(r, "resume") is { Length: > 0 } t && t == S.AutoStartToken;

    public override string Describe(ActionRequest r) => IsStop(r.Target) ? "stop watching the CCTV cameras"
        : $"watch all {S?.Registry.All.Count ?? 0} CCTV camera(s) continuously and tell when a person comes (until stopped)";

    public ActionRisk RiskOf(ActionRequest r, LanguageCode language)
    {
        var l = VaaniLanguage.OrDefault(language);
        if (IsStop(r.Target) || S is null || S.Registry.All.Count == 0 || S.Monitor.Running || IsAutoStart(r)) return new ActionRisk(PermissionTier.Level1Read, false, null, Describe(r));
        var n = S.Registry.All.Count;
        return new ActionRisk(PermissionTier.Level3Execute, false, L(l,
            $"Shall I watch your {n} camera(s) continuously and tell you when someone comes? It runs until you say stop.",
            $"क्या मैं आपके {n} कैमरों पर लगातार नज़र रखूँ और कोई आए तो बताऊँ? यह तब तक चलेगा जब तक आप रोकने को न कहें।",
            $"Kya main aapke {n} camera par lagatar nazar rakhun aur koi aaye to bataun? Yeh tab tak chalega jab tak aap rokne ko na kahein."), Describe(r));
    }

    protected override Task<ActionHandlerResult> RunCoreAsync(ActionRequest r, LanguageCode l, CancellationToken ct)
    {
        var m = S!.Monitor;
        if (IsStop(r.Target))
        {
            var was = m.Stop();
            S.WatchState.Set(false);   // also when only the remembered state was on: the next start stays off
            return Task.FromResult(was
                ? new ActionHandlerResult(true, "watch stopped", L(l, "I stopped watching the cameras; it will not start by itself next time.", "मैंने कैमरों की निगरानी रोक दी; अगली बार यह अपने आप शुरू नहीं होगी।",
                    "Maine cameras ki nigrani rok di; agli baar yeh apne aap shuru nahi hogi."))
                : new ActionHandlerResult(true, "no watch", L(l, "The cameras were not being watched.", "कैमरों की निगरानी चल ही नहीं रही थी।", "Cameras ki nigrani chal hi nahi rahi thi.")));
        }
        var all = S.Registry.All;
        if (all.Count == 0) return Task.FromResult(new ActionHandlerResult(false, "no cameras", NoCameras(l)));
        if (m.Running) return Task.FromResult(new ActionHandlerResult(true, "already watching", L(l, "I am already watching the cameras.", "मैं पहले से कैमरों पर नज़र रख रही हूँ।", "Main pehle se cameras par nazar rakh rahi hoon.")));
        var auto = IsAutoStart(r);
        var started = S.Time.GetUtcNow();
        S.WatchState.Set(true);
        var work = new HandlerWork(L(l, "CCTV watch", "CCTV निगरानी", "CCTV nigrani"), async (wl, report, wct) =>
        {
            try { await m.RunAsync(wct).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            // ended by the person (stop, cancel, stop everything, E-STOP): off for the next start too; ended because the app closes: stays on
            if (S.ShuttingDown?.Invoke() != true) S.WatchState.Set(false);
            var visits = m.Log.Read(started).Count(e => e.Kind == CctvEventKind.Person);
            var mins = Seconds(S.Time.GetUtcNow() - started);
            return new WorkRunResult(true, L(wl, $"The CCTV watch ended after {mins}; {visits} person alert(s) in that time.",
                $"CCTV निगरानी {mins} बाद बंद हुई; इस बीच {visits} बार कोई आया।", $"CCTV nigrani {mins} baad band hui; is beech {visits} baar koi aaya."), null);
        });
        var names = string.Join(", ", all.Select(c => c.Name));
        var said = auto
            ? L(l, $"CCTV watch is running: {names} (started by itself because it was on when I closed). Say \"stop CCTV watch\" to end it.",
                $"CCTV निगरानी चल रही है: {names} (पिछली बार बंद होते समय चालू थी, इसलिए अपने आप शुरू हुई)। रोकने के लिए \"CCTV निगरानी बंद करो\" बोलिए।",
                $"CCTV nigrani chal rahi hai: {names} (pichhli baar band hote waqt chalu thi, isliye apne aap shuru hui). Rokne ke liye \"CCTV nigrani band karo\" boliye.")
            : L(l, $"I am watching {all.Count} camera(s) now ({names}). When someone comes I will tell you who and when. It starts by itself when I open, until you say \"stop CCTV watch\".",
                $"मैं अब {all.Count} कैमरों पर नज़र रख रही हूँ ({names})। कोई आएगा तो कौन और कब, बताऊँगी। जब तक आप \"CCTV निगरानी बंद करो\" न कहें, मेरे खुलने पर यह अपने आप शुरू होगी।",
                $"Main ab {all.Count} camera par nazar rakh rahi hoon ({names}). Koi aayega to kaun aur kab, bataungi. Jab tak aap \"CCTV nigrani band karo\" na kahein, mere khulne par yeh apne aap shuru hogi.");
        return Task.FromResult(new ActionHandlerResult(true, auto ? "watch started by itself" : "watch started", said) { Work = work });
    }
}

/// <summary>Owner 2026-12-15: whether the watch was on (&lt;data&gt;\cctv\watch.json), so it starts by itself with the app.</summary>
public sealed class CctvWatchState(string dir)
{
    private readonly object _sync = new();
    public string FilePath { get; } = Path.Combine(dir, "watch.json");

    public bool On
    {
        get
        {
            lock (_sync)
            {
                try { return File.Exists(FilePath) && System.Text.Json.JsonDocument.Parse(File.ReadAllText(FilePath)).RootElement.GetProperty("on").GetBoolean(); }
                catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException) { return false; }
            }
        }
    }

    public void Set(bool on)
    {
        lock (_sync)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, "{\"on\":" + (on ? "true" : "false") + ",\"at\":\"" + DateTimeOffset.UtcNow.ToString("o") + "\"}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { VAANI.Diagnostics.VaaniLog.Warn("cctv.watch_state_not_saved", new { error = ex.GetType().Name }); }
        }
    }
}

// ------------------------------------------------------------------ status / who came

public sealed class CctvStatusHandler(CctvServices? services) : CctvHandlerBase(services, "cctv_status")
{
    public override string Describe(ActionRequest r) => "say the CCTV watch state, each camera's state and who came";

    protected override Task<ActionHandlerResult> RunCoreAsync(ActionRequest r, LanguageCode l, CancellationToken ct)
    {
        var all = S!.Registry.All;
        if (all.Count == 0) return Task.FromResult(new ActionHandlerResult(true, "no cameras", NoCameras(l)));
        var now = S.Time.GetUtcNow();
        var since = now.AddHours(-24);
        var events = S.Monitor.Log.Read(since);
        var lines = new List<string>();
        var m = S.Monitor;
        lines.Add(m.Running
            ? L(l, $"The watch is ON (since {Clock(m.StartedAt ?? now)}).", $"निगरानी चालू है ({Clock(m.StartedAt ?? now)} से)।", $"Nigrani chalu hai ({Clock(m.StartedAt ?? now)} se).")
            : L(l, "The watch is OFF.", "निगरानी बंद है।", "Nigrani band hai."));
        var live = m.Status().ToDictionary(s => s.CameraId);
        foreach (var c in all)
        {
            if (live.TryGetValue(c.Id, out var s))
                lines.Add($"- {c.Name}: {StatusWord(l, s.Status)}{(s.Problem is { Length: > 0 } p ? " (" + p + ")" : "")}{(s.VisitOpen ? L(l, ", someone is there now", ", अभी कोई वहाँ है", ", abhi koi wahan hai") : "")}");
            else lines.Add($"- {c.Name}: {c.Host}:{c.Port}{(m.Running ? "" : L(l, ", not watched", ", निगरानी नहीं", ", nigrani nahi"))}");
        }
        var people = events.Where(e => e.Kind == CctvEventKind.Person).ToList();
        var ends = events.Where(e => e.Kind == CctvEventKind.VisitEnded && e.VisitId is not null).GroupBy(e => e.VisitId!).ToDictionary(g => g.Key, g => g.First());
        lines.Add(people.Count == 0
            ? L(l, "Nobody came in the last 24 hours (while I was watching).", "पिछले 24 घंटों में (मेरी निगरानी में) कोई नहीं आया।", "Pichhle 24 ghante mein (meri nigrani mein) koi nahi aaya.")
            : L(l, $"Who came in the last 24 hours: {people.Count} time(s).", $"पिछले 24 घंटों में {people.Count} बार कोई आया:", $"Pichhle 24 ghante mein {people.Count} baar koi aaya:"));
        foreach (var p in people.TakeLast(10))
        {
            var stay = ends.TryGetValue(p.Id, out var end) ? L(l, $", stayed {Seconds(end.At - p.At)}", $", {Seconds(end.At - p.At)} रुके", $", {Seconds(end.At - p.At)} ruke")
                : m.Running ? L(l, ", still there or not ended yet", ", अभी भी वहाँ / खत्म नहीं हुआ", ", abhi bhi wahan / khatam nahi hua") : "";
            var later = events.Where(e => e.Kind == CctvEventKind.Identified && e.VisitId == p.Id).SelectMany(e => e.Known);
            var who = Who(l, p with { Known = p.Known.Concat(later).Distinct().ToList() });
            lines.Add($"- {Day(p.At)} {Clock(p.At)} {p.CameraName}: {who} ({By(l, p)}{stay})");
        }
        var ignored = events.Count(e => e.Kind == CctvEventKind.Ignored);
        if (ignored > 0) lines.Add(L(l, $"{ignored} motion event(s) were checked and were not a person.", $"{ignored} हलचल जाँची, इंसान नहीं थे।", $"{ignored} motion check kiye, insaan nahi the."));
        return Task.FromResult(new ActionHandlerResult(true, people.Count + " visits", string.Join("\n", lines)));
    }

    private static string StatusWord(LanguageCode l, string s) => s switch
    {
        "online" => L(l, "connected", "जुड़ा है", "connected"),
        "offline" => L(l, "NOT reachable", "संपर्क नहीं", "connect NAHI"),
        "login_refused" => L(l, "LOGIN REFUSED (add it again with the right password)", "लॉगिन मना (सही पासवर्ड से फिर जोड़िए)", "LOGIN MANA (sahi password se dobara add kijiye)"),
        "connecting" => L(l, "connecting", "जुड़ रहा है", "connect ho raha hai"),
        _ => s,
    };
}
