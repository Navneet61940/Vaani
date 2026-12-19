// Action handlers for the device entries of the ACTION CATALOGUE (VAANI.Brain.Actions.ActionCatalog, 2026-12-14). Kept from the stopped
// reflex-lane work: the REAL device layer (clock, GetSystemPowerStatus battery, Core Audio volume, known folders, starting apps) behind
// interfaces; removed: the closed app allow-list and the phrase gating. These handlers run ONLY through TurnExecutor, so every call passes
// the same gates as every other act: kill switch, PermissionManager (+ NonDestructiveGuard on the description), the spoken-act confidence
// floor, the confirmation flow for Level 3 / ask-each-time requests, and the hash-chained audit log ("authorized" row first, then the result).
//
// TIERS (the catalogue's; the per-request rise is IRequestRiskHandler):
//   get_time / get_date / get_battery / get_volume   Level1Read    read only
//   volume_set / volume_up / volume_down / mute / unmute  Level2Assist  reversible, runs at once and says what it did
//   open_folder   Level2Assist inside the person's profile; Level3 + asks every time for any other folder (another drive, Program Files)
//   open_app      Level2Assist for an installed app the name IS (exact / strong match); a name that only LOOKS like one: Level3 + asks
//                 "did you mean X? khol doon?" and only a yes starts X; nothing similar: "not found, did you mean ..." (nothing started)
//   open_website  Level2Assist for https on a common site; any other https site: Level3 + asks naming the site; other schemes refused
// Every handler answers in the person's language with a feminine first-person line from ActionReplies and says exactly what is missing
// when it cannot act. Nothing here deletes, sends, installs or types into another app.
using System.Diagnostics;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Brain.Reflex;
using VAANI.Core.Language;
using VAANI.Core.Models;

namespace VAANI.Wiring.Actions;

/// <summary>Base of the device handlers: language-aware run, handler + handler_ms on the turn summary, never throws.</summary>
public abstract class DeviceHandler : ILocalizedActionHandler
{
    public abstract string Name { get; }
    public PermissionTier Tier => ActionCatalog.Find(Name)?.Tier ?? PermissionTier.Level3Execute;
    public abstract string Actor { get; }
    public abstract string Describe(ActionRequest request);

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) =>
        RunAsync(request, userApproved, VaaniLanguage.Default, ct);

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        var start = Stopwatch.GetTimestamp();
        ActionHandlerResult r;
        try { r = Run(request, userApproved, lang); }
        catch (Exception ex) { r = new(false, ex.GetType().Name, null); }
        finally
        {
            var turn = VAANI.Diagnostics.VaaniLog.CurrentTurn;
            turn?.Set("handler", Name);
            turn?.Set("handler_ms", (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        return Task.FromResult(r);
    }

    protected abstract ActionHandlerResult Run(ActionRequest r, bool userApproved, LanguageCode lang);

    protected static T? Safe<T>(Func<T?> f) where T : class
    {
        try { return f(); } catch (Exception) { return null; }
    }

    protected static bool Safe(Func<bool> f)
    {
        try { return f(); } catch (Exception) { return false; }
    }

    protected static LaunchOutcome SafeLaunch(Func<LaunchOutcome> f)
    {
        try { return f(); } catch (Exception) { return LaunchOutcome.Failed; }
    }
}

// ---------------------------------------------------------------------------------------------------------- facts (Level 1)

public sealed class GetTimeHandler(TimeProvider? time) : DeviceHandler
{
    public override string Name => "get_time";
    public override string Actor => "clock";
    public override string Describe(ActionRequest r) => "say the current time";
    protected override ActionHandlerResult Run(ActionRequest r, bool userApproved, LanguageCode lang)
    {
        var now = (time ?? TimeProvider.System).GetLocalNow();
        // the voice reads words well and "2:05" badly: the answer is the spoken form (it is just as clear on screen)
        return new(true, now.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture), SpokenTime.Say(lang, now.Hour, now.Minute));
    }
}

public sealed class GetDateHandler(TimeProvider? time) : DeviceHandler
{
    public override string Name => "get_date";
    public override string Actor => "clock";
    public override string Describe(ActionRequest r) => "say today's date";
    protected override ActionHandlerResult Run(ActionRequest r, bool userApproved, LanguageCode lang)
    {
        var now = (time ?? TimeProvider.System).GetLocalNow();
        return new(true, now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), ClockReflex.Answer(ReflexKind.Date, lang, now).Reply);
    }
}

public sealed class GetBatteryHandler(IPowerStatusReader? power) : DeviceHandler
{
    public override string Name => "get_battery";
    public override string Actor => "device-agent";
    public override string Describe(ActionRequest r) => "read the battery level";
    protected override ActionHandlerResult Run(ActionRequest r, bool userApproved, LanguageCode lang)
    {
        if (power is null) return new(false, "no battery reader is connected", ActionReplies.NotConnected(lang));
        var p = Safe(power.Read);
        return new(p is not null, p is null ? "Windows gave no power status" : "battery read", ActionReplies.Battery(lang, p));
    }
}

public sealed class GetVolumeHandler(ISystemVolume? volume) : DeviceHandler
{
    public override string Name => "get_volume";
    public override string Actor => "audio-agent";
    public override string Describe(ActionRequest r) => "read the speaker volume";
    protected override ActionHandlerResult Run(ActionRequest r, bool userApproved, LanguageCode lang)
    {
        if (volume is null) return new(false, "no volume control is connected", ActionReplies.NotConnected(lang));
        var v = Safe(volume.Read);
        return v is null ? new(false, "no playback device", ActionReplies.NoSpeaker(lang)) : new(true, $"volume {v.Level}", ActionReplies.VolumeIs(lang, v));
    }
}

// ---------------------------------------------------------------------------------------------------------- volume (Level 2)

/// <summary>volume_set: args level (0..100, clamped). A level above zero also unmutes (the person asked to hear it at that level).</summary>
public sealed class VolumeSetHandler(ISystemVolume? volume) : DeviceHandler
{
    public override string Name => "volume_set";
    public override string Actor => "audio-agent";
    private static int Level(ActionRequest r) => Args.TryInt(r, "level", out var v) ? Math.Clamp(v, 0, 100) : -1;
    public override string Describe(ActionRequest r) => $"set the speaker volume to {Level(r)} percent";
    protected override ActionHandlerResult Run(ActionRequest r, bool userApproved, LanguageCode lang)
    {
        var level = Level(r);
        if (level < 0) return new(false, "the volume level is missing", ActionReplies.VolumeFailed(lang));
        if (volume is null) return new(false, "no volume control is connected", ActionReplies.NotConnected(lang));
        if (Safe(volume.Read) is null) return new(false, "no playback device", ActionReplies.NoSpeaker(lang));
        if (!Safe(() => volume.SetLevel(level))) return new(false, "Windows refused the volume change", ActionReplies.VolumeFailed(lang));
        if (level > 0) Safe(() => volume.SetMuted(false));
        return new(true, $"volume {level}", ActionReplies.VolumeSet(lang, level));
    }
}

/// <summary>volume_up / volume_down: args step (default 10, 1..50). Clamped 0..100; already at the end = says so, changes nothing.</summary>
public sealed class VolumeStepHandler(ISystemVolume? volume, bool up) : DeviceHandler
{
    public override string Name => up ? "volume_up" : "volume_down";
    public override string Actor => "audio-agent";
    private static int Step(ActionRequest r) => Args.TryInt(r, "step", out var s) ? Math.Clamp(s, 1, 50) : DeviceFastPath.VolumeStep;
    public override string Describe(ActionRequest r) => $"turn the speaker volume {(up ? "up" : "down")} by {Step(r)} points";
    protected override ActionHandlerResult Run(ActionRequest r, bool userApproved, LanguageCode lang)
    {
        if (volume is null) return new(false, "no volume control is connected", ActionReplies.NotConnected(lang));
        var now = Safe(volume.Read);
        if (now is null) return new(false, "no playback device", ActionReplies.NoSpeaker(lang));
        if (up && now.Level >= 100 && !now.Muted) return new(true, "already 100", ActionReplies.VolumeAtMax(lang));
        if (!up && now.Level <= 0) return new(true, "already 0", ActionReplies.VolumeAtZero(lang));
        var target = Math.Clamp(now.Level + (up ? Step(r) : -Step(r)), 0, 100);
        if (!Safe(() => volume.SetLevel(target))) return new(false, "Windows refused the volume change", ActionReplies.VolumeFailed(lang));
        if (up && now.Muted) Safe(() => volume.SetMuted(false));   // "louder" while muted means: let me hear it
        return new(true, $"volume {target}", up ? ActionReplies.VolumeUp(lang, target) : ActionReplies.VolumeDown(lang, target));
    }
}

/// <summary>volume_mute / volume_unmute.</summary>
public sealed class VolumeMuteHandler(ISystemVolume? volume, bool mute) : DeviceHandler
{
    public override string Name => mute ? "volume_mute" : "volume_unmute";
    public override string Actor => "audio-agent";
    public override string Describe(ActionRequest r) => mute ? "mute the speaker" : "unmute the speaker";
    protected override ActionHandlerResult Run(ActionRequest r, bool userApproved, LanguageCode lang)
    {
        if (volume is null) return new(false, "no volume control is connected", ActionReplies.NotConnected(lang));
        var now = Safe(volume.Read);
        if (now is null) return new(false, "no playback device", ActionReplies.NoSpeaker(lang));
        if (!Safe(() => volume.SetMuted(mute))) return new(false, "Windows refused the mute change", ActionReplies.VolumeFailed(lang));
        return new(true, mute ? "muted" : "unmuted", mute ? ActionReplies.Muted(lang) : ActionReplies.Unmuted(lang, now.Level));
    }
}

// ---------------------------------------------------------------------------------------------------------- open (Level 2, rises per request)

/// <summary>open_folder: target = any folder path, a bare folder name, or a known-folder name. Outside the person's profile: asks first.</summary>
public sealed class OpenFolderHandler(IFolderSystem? folders, IShellLauncher? shell) : DeviceHandler, IRequestRiskHandler
{
    public override string Name => "open_folder";
    public override string Actor => "shell-agent";

    public override string Describe(ActionRequest r)
    {
        var f = FolderTargets.Resolve(r.Target, folders);
        return f.Ok ? $"open the folder {f.FullPath} in File Explorer" : $"open the folder '{ConversationText.Clip(r.Target, 80)}' in File Explorer";
    }

    public ActionRisk RiskOf(ActionRequest r, LanguageCode lang)
    {
        var f = FolderTargets.Resolve(r.Target, folders);
        return f.Ok && !f.InsideProfile
            ? new ActionRisk(PermissionTier.Level3Execute, true, ActionCatalog.ConfirmLine(r with { Target = f.FullPath! }, lang), Describe(r))
            : new ActionRisk(Tier, false);
    }

    protected override ActionHandlerResult Run(ActionRequest r, bool userApproved, LanguageCode lang)
    {
        if (folders is null || shell is null) return new(false, "no folder opener is connected", ActionReplies.NotConnected(lang));
        var f = FolderTargets.Resolve(r.Target, folders);
        var name = f.Known is { } k ? ActionReplies.FolderName(k, lang) : f.Display;
        if (f.Status == FolderStatus.Invalid) return new(false, f.Reason, ActionReplies.FolderRefused(lang, f.Reason));
        if (f.Status == FolderStatus.NotFound) return new(false, f.Reason, ActionReplies.FolderMissing(lang, name));
        // defence in depth: a folder outside the profile is only opened after the person's yes (the executor asks; never without it)
        if (!f.InsideProfile && !userApproved) return new(false, "a folder outside your own folders needs your yes", ActionReplies.FolderRefused(lang, "it is outside your own folders and you did not say yes"));
        return SafeLaunch(() => shell.OpenFolder(f.FullPath!)) switch
        {
            LaunchOutcome.Started => new(true, "opened " + f.FullPath, ActionReplies.OpeningFolder(lang, name)),
            LaunchOutcome.NotFound => new(false, f.Reason, ActionReplies.FolderMissing(lang, name)),
            _ => new(false, "Windows did not open the folder", ActionReplies.OpenFailed(lang, name)),
        };
    }
}

/// <summary>list_folder (read only): the NAMES of the entries of a folder inside the person's own profile, newest first. Nothing is opened, read or changed. Outside the profile: refused.</summary>
public sealed class ListFolderHandler(IFolderSystem? folders) : DeviceHandler
{
    public const int Max = 40;
    public override string Name => "list_folder";
    public override string Actor => "shell-agent";
    public override string Describe(ActionRequest r) => $"list the file names in '{ConversationText.Clip(r.Target, 80)}' (read only)";

    private static string L(LanguageCode l, string en, string hi, string hg) => l switch { LanguageCode.Hindi => hi, LanguageCode.Hinglish => hg, _ => en };

    protected override ActionHandlerResult Run(ActionRequest r, bool userApproved, LanguageCode lang)
    {
        if (folders is null) return new(false, "no folder reader is connected", ActionReplies.NotConnected(lang));
        var f = FolderTargets.Resolve(r.Target, folders);
        var name = f.Known is { } k ? ActionReplies.FolderName(k, lang) : f.Display;
        if (f.Status == FolderStatus.Invalid) return new(false, f.Reason, ActionReplies.FolderRefused(lang, f.Reason));
        if (f.Status == FolderStatus.NotFound) return new(false, f.Reason, ActionReplies.FolderMissing(lang, name));
        if (!f.InsideProfile) return new(false, "a folder outside your own folders is not listed", ActionReplies.FolderRefused(lang, "it is outside your own folders"));
        List<(string Name, bool Dir, DateTime When)> entries;
        try
        {
            entries = new System.IO.DirectoryInfo(f.FullPath!).EnumerateFileSystemInfos()
                .Where(e => (e.Attributes & (System.IO.FileAttributes.Hidden | System.IO.FileAttributes.System)) == 0)
                .Select(e => (e.Name, (e.Attributes & System.IO.FileAttributes.Directory) != 0, e.LastWriteTimeUtc)).ToList();
        }
        catch (Exception) { return new(false, "the folder could not be read", ActionReplies.FolderRefused(lang, "Windows did not let me read it")); }
        if (entries.Count == 0)
            return new(true, "empty folder " + f.FullPath, L(lang, $"{name} is empty.", $"{name} खाली है।", $"{name} khaali hai."));
        var shown = entries.OrderByDescending(e => e.When).Take(Max).Select(e => e.Dir ? e.Name + "/" : e.Name).ToList();
        var list = string.Join(", ", shown);
        var more = entries.Count > shown.Count ? entries.Count - shown.Count : 0;
        return new(true, $"listed {shown.Count} of {entries.Count} in {f.FullPath}", L(lang,
            $"{name} has {entries.Count} items. Newest: {list}" + (more > 0 ? $" and {more} more." : "."),
            $"{name} में {entries.Count} चीज़ें हैं। सबसे नई: {list}" + (more > 0 ? $" और {more} और।" : "।"),
            $"{name} mein {entries.Count} cheezein hain. Sabse nayi: {list}" + (more > 0 ? $" aur {more} aur." : ".")));
    }
}

/// <summary>open_app: target = the app name as said. Resolved against the apps INSTALLED on this PC (Start Menu, App Paths, PATH, Settings).</summary>
public sealed class OpenAppHandler(IAppIndex? apps, IShellLauncher? shell) : DeviceHandler, IRequestRiskHandler
{
    public override string Name => "open_app";
    public override string Actor => "shell-agent";

    /// <summary>Owner 2026-12-15 (Work Trail): told the app's name after a SUCCESSFUL start, so the trail can keep "opened X" as a marker (never undone: Vaani
    /// does not close apps). A failing callback never changes the result.</summary>
    public Action<string>? OnStarted { get; set; }

    private AppMatch Match(ActionRequest r)
    {
        if (apps is null) return AppMatch.Nothing;
        IReadOnlyList<AppEntry> list;
        try { list = apps.List(); } catch (Exception) { list = Array.Empty<AppEntry>(); }
        return AppNameMatcher.Find(r.Target, list);
    }

    public override string Describe(ActionRequest r)
    {
        var m = Match(r);
        return m.Best is { } b ? $"start the app {b.DisplayName}" : $"start the app '{ConversationText.Clip(r.Target, 60)}'";
    }

    public ActionRisk RiskOf(ActionRequest r, LanguageCode lang)
    {
        var m = Match(r);
        return m.Kind == AppMatchKind.Weak && m.Best is { } b
            ? new ActionRisk(PermissionTier.Level3Execute, true, ActionReplies.DidYouMeanApp(lang, ConversationText.Clip(r.Target, 60), b.DisplayName), $"start the app {b.DisplayName}")
            : new ActionRisk(Tier, false);
    }

    private ActionHandlerResult Started(string name, LanguageCode lang)
    {
        try { OnStarted?.Invoke(name); } catch (Exception) { /* the trail must never break opening an app */ }
        return new(true, "started " + name, ActionReplies.OpeningApp(lang, name));
    }

    protected override ActionHandlerResult Run(ActionRequest r, bool userApproved, LanguageCode lang)
    {
        if (apps is null || shell is null) return new(false, "no app launcher is connected", ActionReplies.NotConnected(lang));
        var asked = ConversationText.Clip(r.Target, 60);
        var m = Match(r);
        // a name that only LOOKS like an installed app is started only after the person's yes (the executor asked "did you mean ...?")
        if (m.Best is not { } app || !(m.Sure || (m.Kind == AppMatchKind.Weak && userApproved)))
            return new(false, $"'{asked}' is not an installed app", ActionReplies.AppNotFound(lang, asked, m.Suggestions.Select(s => s.DisplayName).Distinct().ToList()));
        return SafeLaunch(() => shell.StartApp(app)) switch
        {
            LaunchOutcome.Started => Started(app.DisplayName, lang),
            LaunchOutcome.NotFound => new(false, app.DisplayName + " could not be found any more", ActionReplies.AppNotFound(lang, app.DisplayName, Array.Empty<string>())),
            _ => new(false, "Windows did not start " + app.DisplayName, ActionReplies.OpenFailed(lang, app.DisplayName)),
        };
    }
}

/// <summary>open_website: target = an https address or a bare site name. Common sites open at once; any other https site asks first.</summary>
public sealed class OpenWebsiteHandler(IShellLauncher? shell) : DeviceHandler, IRequestRiskHandler
{
    public override string Name => "open_website";
    public override string Actor => "browser-agent";

    public override string Describe(ActionRequest r)
    {
        var w = WebTargets.Resolve(r.Target);
        return w.Ok ? $"open the website {w.Host} in the browser" : "open a web address in the browser";
    }

    public ActionRisk RiskOf(ActionRequest r, LanguageCode lang)
    {
        var w = WebTargets.Resolve(r.Target);
        return w.Ok && !w.CommonSite ? new ActionRisk(PermissionTier.Level3Execute, true, null, Describe(r)) : new ActionRisk(Tier, false);
    }

    protected override ActionHandlerResult Run(ActionRequest r, bool userApproved, LanguageCode lang)
    {
        if (shell is null) return new(false, "no browser opener is connected", ActionReplies.NotConnected(lang));
        var w = WebTargets.Resolve(r.Target);
        if (!w.Ok) return new(false, w.Reason, ActionReplies.SiteRefused(lang, w.Reason));
        if (!w.CommonSite && !userApproved) return new(false, "an uncommon site needs your yes", ActionReplies.SiteRefused(lang, "it needs your yes first"));
        return SafeLaunch(() => shell.OpenUrl(w.Uri!)) switch
        {
            LaunchOutcome.Started => new(true, "opened " + w.Host, ActionReplies.OpeningSite(lang, w.Host)),
            _ => new(false, "Windows did not open the browser", ActionReplies.OpenFailed(lang, w.Host)),
        };
    }
}

/// <summary>Every device handler of the catalogue over one set of ports (null ports = honest "not connected" answers).</summary>
public static class DeviceActionHandlers
{
    /// <param name="dataRoot">Vaani's data folder: sort journals live in &lt;dataRoot&gt;\organize and a sort of Vaani's own data is refused. Null = the default local data folder.</param>
    public static IReadOnlyList<IActionHandler> Create(DevicePorts? devices, TimeProvider? time = null, Action<string>? appOpened = null, string? dataRoot = null)
    {
        var d = devices ?? DevicePorts.None;
        var root = string.IsNullOrWhiteSpace(dataRoot) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vaani") : dataRoot;
        return new IActionHandler[]
        {
            new SystemStatusHandler(d.Metrics), new OrganizeFolderHandler(d.Folders, Path.Combine(root, "organize"), root, () => (time ?? TimeProvider.System).GetUtcNow()),
            new GetTimeHandler(time), new GetDateHandler(time), new GetBatteryHandler(d.Power), new GetVolumeHandler(d.Volume),
            new VolumeSetHandler(d.Volume), new VolumeStepHandler(d.Volume, up: true), new VolumeStepHandler(d.Volume, up: false),
            new VolumeMuteHandler(d.Volume, mute: true), new VolumeMuteHandler(d.Volume, mute: false),
            new OpenFolderHandler(d.Folders, d.Shell), new ListFolderHandler(d.Folders), new OpenAppHandler(d.Apps, d.Shell) { OnStarted = appOpened }, new OpenWebsiteHandler(d.Shell),
        };
    }
}
