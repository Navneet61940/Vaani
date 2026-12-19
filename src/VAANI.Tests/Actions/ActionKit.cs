// Fakes for the action catalogue / device handler / fast path tests (2026-12-14). NOTHING here touches the real PC: no volume change,
// no app / folder / page is opened, no model is called (every model is a scripted delegate that counts its calls).
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;

namespace VAANI.Tests.Actions;

/// <summary>A clock fixed at a local time (its own time zone, so GetLocalNow is exact on every machine).</summary>
internal sealed class FixedClock(DateTimeOffset local) : TimeProvider
{
    private DateTimeOffset _now = local;
    private readonly TimeZoneInfo _zone = TimeZoneInfo.CreateCustomTimeZone("vaani-test", local.Offset, "vaani-test", "vaani-test");
    public override DateTimeOffset GetUtcNow() => _now.ToUniversalTime();
    public override TimeZoneInfo LocalTimeZone => _zone;
    public void Advance(TimeSpan t) => _now += t;
}

internal sealed class FakePower(PowerReading? reading) : IPowerStatusReader
{
    public int Reads;
    public PowerReading? Read() { Reads++; return reading; }
}

internal sealed class FakeVolume : ISystemVolume
{
    public int Level;
    public bool Muted;
    public bool Present = true;
    public bool Refuse;
    public readonly List<string> Calls = new();
    public FakeVolume(int level = 40, bool muted = false) { Level = level; Muted = muted; }
    public VolumeReading? Read() { Calls.Add("read"); return Present ? new VolumeReading(Level, Muted) : null; }
    public bool SetLevel(int level) { Calls.Add("set:" + level); if (Refuse || !Present) return false; Level = Math.Clamp(level, 0, 100); return true; }
    public bool SetMuted(bool muted) { Calls.Add("mute:" + muted); if (Refuse || !Present) return false; Muted = muted; return true; }
}

/// <summary>A pretend file system: C:\Users\asha is the profile; folders exist only when listed.</summary>
internal sealed class FakeFolders : IFolderSystem
{
    public const string Profile = @"C:\Users\asha";
    public readonly HashSet<string> Dirs = new(StringComparer.OrdinalIgnoreCase)
    {
        Profile, Profile + @"\Downloads", Profile + @"\Documents", Profile + @"\Desktop", Profile + @"\Pictures", Profile + @"\Music",
        Profile + @"\Documents\Projects", @"D:\Work", @"D:\Work\Vaani", @"C:\Program Files", Profile + @"\LinkOut",
    };
    /// <summary>Junctions: a link inside the profile that really points outside it.</summary>
    public readonly Dictionary<string, string> Links = new(StringComparer.OrdinalIgnoreCase) { [Profile + @"\LinkOut"] = @"D:\Elsewhere" };

    public string? KnownFolderPath(KnownFolderId f) => f switch
    {
        KnownFolderId.Downloads => Profile + @"\Downloads",
        KnownFolderId.Documents => Profile + @"\Documents",
        KnownFolderId.Desktop => Profile + @"\Desktop",
        KnownFolderId.Pictures => Profile + @"\Pictures",
        KnownFolderId.Music => Profile + @"\Music",
        _ => null,   // no Videos folder on this pretend PC
    };
    public string? UserProfile => Profile;
    public bool DirectoryExists(string fullPath) => Dirs.Contains(fullPath.TrimEnd('\\')) || (fullPath.Length == 3 && fullPath[1] == ':');
    public string? RealPath(string fullPath) => Links.TryGetValue(fullPath.TrimEnd('\\'), out var t) ? t : fullPath;
}

internal sealed class FakeApps(params AppEntry[] apps) : IAppIndex
{
    public int Lists;
    public IReadOnlyList<AppEntry> List() { Lists++; return apps; }

    public static FakeApps Typical() => new(
        new AppEntry("Google Chrome", @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Google Chrome.lnk", AppSource.StartMenu),
        new AppEntry("Notepad", @"C:\Windows\System32\notepad.exe", AppSource.PathExe),
        new AppEntry("Calculator", @"C:\Windows\System32\calc.exe", AppSource.PathExe),
        new AppEntry("Visual Studio Code", @"C:\Users\asha\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Visual Studio Code.lnk", AppSource.StartMenu),
        new AppEntry("Microsoft Edge", @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Microsoft Edge.lnk", AppSource.StartMenu),
        new AppEntry("Microsoft Teams", @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Microsoft Teams.lnk", AppSource.StartMenu),
        new AppEntry("Tally ERP 9", @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Tally ERP 9.lnk", AppSource.StartMenu),
        new AppEntry("Settings", "ms-settings:", AppSource.Builtin));
}

internal sealed class FakeShell : IShellLauncher
{
    public readonly List<string> Calls = new();
    public LaunchOutcome Outcome = LaunchOutcome.Started;
    public LaunchOutcome StartApp(AppEntry app) { Calls.Add("app:" + app.DisplayName); return Outcome; }
    public LaunchOutcome OpenFolder(string fullPath) { Calls.Add("folder:" + fullPath); return Outcome; }
    public LaunchOutcome OpenUrl(Uri httpsUri) { Calls.Add("url:" + httpsUri.AbsoluteUri); return Outcome; }
}

internal sealed class DeviceRig
{
    public readonly FakePower Power = new(new PowerReading(true, 80, true, true));
    public readonly FakeVolume Volume = new();
    public readonly FakeFolders Folders = new();
    public readonly FakeApps Apps = FakeApps.Typical();
    public readonly FakeShell Shell = new();
    public DevicePorts Ports => new(Power, Volume, Folders, Apps, Shell);
}

/// <summary>A planner that records every sentence it is asked about and answers a fixed plan.</summary>
internal sealed class RecordingPlanner(ConversationPlanPacket? answer = null, string? error = null) : IConversationPlanner
{
    public readonly List<string> Sentences = new();
    public readonly List<ConversationContext> Contexts = new();
    public Task<PlannerResult> PlanAsync(string userText, ConversationContext context, CancellationToken ct)
    {
        lock (Sentences) { Sentences.Add(userText); Contexts.Add(context); }
        return Task.FromResult(answer is null ? new PlannerResult(null, error ?? PlannerErrors.NoModel) : new PlannerResult(answer, null));
    }

    public static ConversationPlanPacket ReplyPacket(string text = "Theek hai.") =>
        new(TurnKind.Reply, LanguageCode.Hinglish, text, null, null, null, 0.9, false, "", PrivacyClass.Private, false, "model");

    public static ConversationPlanPacket ActPacket(string action, string target = "", Dictionary<string, string>? args = null) =>
        new(TurnKind.Act, LanguageCode.Hinglish, null, new ActionRequest(action, target, args ?? new()), null, null, 0.9, false, "", PrivacyClass.Private, false, "model")
        { Why = "the person asked" };
}
