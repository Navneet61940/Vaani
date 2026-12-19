// Device ports of the action catalogue (2026-12-14): the small interfaces through which the action handlers read REAL system facts
// (clock, battery, speaker volume) and act on this PC (volume, open a folder / an installed app / a website). Real Windows implementations
// live in VAANI.Native.Device; tests use fakes, so no test ever changes this PC's volume or opens a real app, folder or page.
// A port that cannot answer returns null / a typed outcome: the reply then says exactly that, it never invents a value.
// NOTHING here is a closed list of what the person may ask for: apps are whatever is installed (IAppIndex), folders are any folder on
// this PC (IFolderSystem), websites any https site. Risk is decided per request by the handler (permission tiers), never by a phrase list.
namespace VAANI.Brain.Actions;

/// <summary>Power state from Windows (GetSystemPowerStatus). <see cref="HasBattery"/> false = a desktop / no system battery.
/// <see cref="Percent"/> null = Windows does not know the level; <see cref="PluggedIn"/> / <see cref="Charging"/> null = unknown.</summary>
public sealed record PowerReading(bool HasBattery, int? Percent, bool? PluggedIn, bool? Charging);

/// <summary>Reads the power state. Returns null when Windows gave no answer at all. Never throws.</summary>
public interface IPowerStatusReader
{
    PowerReading? Read();
}

/// <summary>The default speaker's master volume, 0..100, and whether it is muted.</summary>
public sealed record VolumeReading(int Level, bool Muted);

/// <summary>The default playback device's volume (Windows Core Audio endpoint volume). Null / false = there is no playback device or Windows refused.
/// Never throws. Levels are clamped to 0..100 by the caller AND the implementation.</summary>
public interface ISystemVolume
{
    VolumeReading? Read();
    bool SetLevel(int level);
    bool SetMuted(bool muted);
}

/// <summary>The person's Windows known folders: names the person can SAY ("downloads kholo") that resolve to a real path. Any other folder is
/// opened by its path.</summary>
public enum KnownFolderId { Downloads, Documents, Desktop, Pictures, Music, Videos }

/// <summary>The file system as the folder opener sees it. Never throws; null / false = not there.</summary>
public interface IFolderSystem
{
    /// <summary>The path of a known folder (SHGetKnownFolderPath), or null.</summary>
    string? KnownFolderPath(KnownFolderId folder);
    /// <summary>The signed-in person's profile folder (C:\Users\name), or null.</summary>
    string? UserProfile { get; }
    bool DirectoryExists(string fullPath);
    /// <summary>The real path with every junction / symbolic link resolved, or null when it cannot be resolved.</summary>
    string? RealPath(string fullPath);
}

/// <summary>One installed app as Windows lists it: a Start Menu shortcut, an App Paths entry, an executable on PATH, or a Windows built-in
/// (Settings). <see cref="Launch"/> is the shortcut / executable / shell URI that is started; it never comes from the person's words.</summary>
public sealed record AppEntry(string DisplayName, string Launch, AppSource Source);

public enum AppSource { StartMenu, AppPaths, PathExe, Builtin, Store }

/// <summary>Lists the apps installed on this PC (read only). Never throws; an empty list when nothing can be read.</summary>
public interface IAppIndex
{
    IReadOnlyList<AppEntry> List();
}

public enum LaunchOutcome { Started, NotFound, Failed }

/// <summary>Starts things. No shell strings and no user-supplied arguments: an app is started from its indexed launch path, a folder is
/// ONE argument of explorer.exe, a website is an already validated https URI. Never throws.</summary>
public interface IShellLauncher
{
    LaunchOutcome StartApp(AppEntry app);
    LaunchOutcome OpenFolder(string fullPath);
    LaunchOutcome OpenUrl(Uri httpsUri);
}

/// <summary>One fixed disk: its letter / name and sizes in bytes.</summary>
public sealed record DiskUsage(string Name, long TotalBytes, long FreeBytes);

/// <summary>One program (all its processes together): the exe name only (never a path, a command line or a window title), memory in bytes and the
/// share of ONE-PC CPU it used during the sample (0..100, null = Windows did not allow reading it).</summary>
public sealed record ProcessUsage(string Name, int Count, long WorkingSetBytes, double? CpuPercent);

/// <summary>What the PC is doing right now (QA 2026-12-18 HARD-06). Every member is null / empty when Windows did not answer: nothing is invented.</summary>
public sealed record SystemMetrics(double? CpuPercent, long? RamTotalBytes, long? RamUsedBytes, IReadOnlyList<DiskUsage> Disks,
    IReadOnlyList<ProcessUsage> TopByMemory, IReadOnlyList<ProcessUsage> TopByCpu, TimeSpan? Uptime);

/// <summary>Reads CPU / RAM / disks / the busiest programs. Read only. Returns null when nothing at all could be read. Never throws. May take about half a
/// second (CPU is a measured sample, not a guess).</summary>
public interface ISystemMetrics
{
    SystemMetrics? Read();
}

/// <summary>Everything the device handlers and the fast path can use. Null members fail honestly ("this control is not connected").</summary>
public sealed record DevicePorts(IPowerStatusReader? Power, ISystemVolume? Volume, IFolderSystem? Folders, IAppIndex? Apps, IShellLauncher? Shell, ISystemMetrics? Metrics = null)
{
    public static DevicePorts None { get; } = new(null, null, null, null, null);
}
