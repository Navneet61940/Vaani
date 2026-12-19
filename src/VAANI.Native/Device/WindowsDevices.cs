// Real Windows implementations of the device ports of the action catalogue (VAANI.Brain.Actions.DevicePorts). Kept from the stopped reflex-lane
// work (power status, Core Audio volume, known folders); the closed app allow-list was replaced by an index of what is really INSTALLED.
// Reading is harmless; the acting ports (volume change, starting an app, opening a folder / a website) are only ever called by the device
// action handlers, i.e. through TurnExecutor with its permission tier, confirmation flow, voice-confidence floor and audit log.
// No shell strings from the person's words: an app is started from its indexed Start Menu shortcut / App Paths / PATH executable (no
// arguments added); a folder is ONE ArgumentList item of explorer.exe; a website is an already validated https URI; Settings is the
// constant "ms-settings:". Brightness: no safe API exists in this code base, so there is none here.
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using VAANI.Brain.Actions;
using Microsoft.Win32;

namespace VAANI.Native.Device;

/// <summary>GetSystemPowerStatus (kernel32). A desktop reports BatteryFlag 128 ("no system battery").</summary>
public sealed class WindowsPowerStatusReader : IPowerStatusReader
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    public PowerReading? Read()
    {
        try
        {
            if (!GetSystemPowerStatus(out var s)) return null;
            return Interpret(s.ACLineStatus, s.BatteryFlag, s.BatteryLifePercent);
        }
        catch (Exception) { return null; }
    }

    /// <summary>Pure mapping of the three raw bytes (tested without the OS).</summary>
    public static PowerReading Interpret(byte acLine, byte batteryFlag, byte percent)
    {
        bool? plugged = acLine switch { 0 => false, 1 => true, _ => null };
        if (batteryFlag == 128) return new PowerReading(false, null, plugged, null);   // no system battery
        int? pct = percent <= 100 ? percent : null;                                      // 255 = unknown
        bool? charging = batteryFlag == 255 ? null : (batteryFlag & 8) != 0;
        return new PowerReading(true, pct, plugged, charging);
    }
}

/// <summary>The default playback endpoint's master volume through Core Audio (NAudio IAudioEndpointVolume).</summary>
public sealed class CoreAudioSystemVolume : ISystemVolume
{
    private static NAudio.CoreAudioApi.MMDevice? Default(NAudio.CoreAudioApi.MMDeviceEnumerator en)
    {
        try
        {
            return en.HasDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia)
                ? en.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia)
                : null;
        }
        catch (Exception) { return null; }
    }

    public VolumeReading? Read()
    {
        try
        {
            using var en = new NAudio.CoreAudioApi.MMDeviceEnumerator();
            using var dev = Default(en);
            if (dev is null) return null;
            var v = dev.AudioEndpointVolume;
            return new VolumeReading((int)Math.Round(Math.Clamp(v.MasterVolumeLevelScalar, 0f, 1f) * 100), v.Mute);
        }
        catch (Exception) { return null; }
    }

    public bool SetLevel(int level)
    {
        try
        {
            using var en = new NAudio.CoreAudioApi.MMDeviceEnumerator();
            using var dev = Default(en);
            if (dev is null) return false;
            dev.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(level, 0, 100) / 100f;
            return true;
        }
        catch (Exception) { return false; }
    }

    public bool SetMuted(bool muted)
    {
        try
        {
            using var en = new NAudio.CoreAudioApi.MMDeviceEnumerator();
            using var dev = Default(en);
            if (dev is null) return false;
            dev.AudioEndpointVolume.Mute = muted;
            return true;
        }
        catch (Exception) { return false; }
    }
}

/// <summary>Known folders (SHGetKnownFolderPath), the profile folder, existence and link resolution of any local folder.</summary>
public sealed class WindowsFolderSystem : IFolderSystem
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint flags, IntPtr token, out IntPtr path);

    public static Guid IdOf(KnownFolderId f) => f switch
    {
        KnownFolderId.Downloads => new Guid("374DE290-123F-4565-9164-39C4925E467B"),
        KnownFolderId.Documents => new Guid("FDD39AD0-238F-46AF-ADB4-6C85480369C7"),
        KnownFolderId.Desktop => new Guid("B4BFCC3A-DB2C-424C-B029-7FE99A87C641"),
        KnownFolderId.Pictures => new Guid("33E28130-4E1E-4676-835A-98395C3BC3BB"),
        KnownFolderId.Music => new Guid("4BD8D571-6D19-48D3-BE97-422220080E43"),
        _ => new Guid("18989B1D-99B5-455B-841C-AB7C74E4DDFC"),   // Videos
    };

    public string? KnownFolderPath(KnownFolderId folder)
    {
        var p = IntPtr.Zero;
        try
        {
            if (SHGetKnownFolderPath(IdOf(folder), 0, IntPtr.Zero, out p) != 0 || p == IntPtr.Zero) return null;
            var path = Marshal.PtrToStringUni(p);
            return !string.IsNullOrWhiteSpace(path) && Directory.Exists(path) ? path : null;
        }
        catch (Exception) { return null; }
        finally { if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p); }
    }

    public string? UserProfile
    {
        get
        {
            try { var p = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); return string.IsNullOrWhiteSpace(p) ? null : p; }
            catch (Exception) { return null; }
        }
    }

    public bool DirectoryExists(string fullPath)
    {
        try { return !string.IsNullOrWhiteSpace(fullPath) && Directory.Exists(fullPath); }
        catch (Exception) { return false; }
    }

    /// <summary>Every existing junction / symbolic link on the way resolved to its final target.</summary>
    public string? RealPath(string fullPath)
    {
        try
        {
            var root = Path.GetPathRoot(fullPath) ?? "";
            var current = root;
            foreach (var part in fullPath[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                var next = Path.Combine(current, part);
                var info = new DirectoryInfo(next);
                if (!info.Exists) return Path.GetFullPath(fullPath);
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) && info.ResolveLinkTarget(returnFinalTarget: true) is { } final)
                    next = Path.GetFullPath(final.FullName);
                current = next;
            }
            return current;
        }
        catch (Exception) { return null; }
    }
}

/// <summary>The apps installed on this PC: Start Menu shortcuts (all users + this user, every subfolder), App Paths (HKCU + HKLM), the
/// executables on PATH, and Windows Settings. Cached for <see cref="CacheFor"/>; read only.</summary>
public sealed class WindowsAppIndex : IAppIndex
{
    public static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(60);
    public const int MaxEntries = 5000;

    private readonly object _sync = new();
    private IReadOnlyList<AppEntry>? _cached;
    private DateTime _at;

    // shortcuts that are not apps a person opens by name
    private static readonly string[] SkipWords = { "uninstall", "readme", "read me", "license", "help", "documentation", "release notes", "website", "visit " };

    public IReadOnlyList<AppEntry> List()
    {
        lock (_sync)
        {
            if (_cached is not null && DateTime.UtcNow - _at < CacheFor) return _cached;
            try { _cached = Scan(); } catch (Exception) { _cached ??= Array.Empty<AppEntry>(); }
            _at = DateTime.UtcNow;
            return _cached;
        }
    }

    /// <summary>Store (packaged) apps as Windows lists them: "Name|AppUserModelId" per line. Never throws; nothing is added when PowerShell is missing or too slow.</summary>
    private static void AddStoreApps(List<AppEntry> list)
    {
        try
        {
            var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -Command \"[Console]::OutputEncoding=[Text.Encoding]::UTF8; Get-StartApps | ForEach-Object { $_.Name + '|' + $_.AppID }\"")
            { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
            using var p = Process.Start(psi); if (p is null) return;
            var read = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(8000)) { try { p.Kill(true); } catch (Exception) { } return; }
            foreach (var line in read.GetAwaiter().GetResult().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (ParseStoreApp(line) is { } app && !list.Any(x => x.DisplayName.Equals(app.DisplayName, StringComparison.OrdinalIgnoreCase))) list.Add(app);
        }
        catch (Exception) { /* the other scans still stand */ }
    }

    /// <summary>One "Name|AppID" line: only packaged apps (AppID has '!') become entries; classic apps already come from the Start menu scan (pure, tested).</summary>
    public static AppEntry? ParseStoreApp(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        var i = line.LastIndexOf('|'); if (i <= 0 || i == line.Length - 1) return null;
        var name = line[..i].Trim(); var id = line[(i + 1)..].Trim();
        if (name.Length == 0 || !id.Contains('!') || id.Contains(' ') || SkipWords.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase))) return null;
        return new AppEntry(name, @"shell:AppsFolder\" + id, AppSource.Store);
    }

    private static IReadOnlyList<AppEntry> Scan()
    {
        var list = new List<AppEntry>();
        foreach (var folder in new[] { Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolder.Programs })
        {
            string root;
            try { root = Environment.GetFolderPath(folder); } catch (Exception) { continue; }
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(root, "*.lnk", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 }); }
            catch (Exception) { continue; }
            foreach (var f in files)
            {
                var name = Path.GetFileNameWithoutExtension(f);
                if (string.IsNullOrWhiteSpace(name) || SkipWords.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase))) continue;
                list.Add(new AppEntry(name, f, AppSource.StartMenu));
                if (list.Count >= MaxEntries) return list;
            }
        }
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var k = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths");
                if (k is null) continue;
                foreach (var sub in k.GetSubKeyNames())
                {
                    using var e = k.OpenSubKey(sub);
                    if (e?.GetValue(null) is string p && !string.IsNullOrWhiteSpace(p))
                    {
                        var exe = Environment.ExpandEnvironmentVariables(p.Trim().Trim('"'));
                        if (File.Exists(exe)) list.Add(new AppEntry(Path.GetFileNameWithoutExtension(sub), exe, AppSource.AppPaths));
                    }
                }
            }
            catch (Exception) { }
        }
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).Take(64))
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var exe in Directory.EnumerateFiles(dir, "*.exe").Take(400))
                    list.Add(new AppEntry(Path.GetFileNameWithoutExtension(exe), exe, AppSource.PathExe));
            }
            catch (Exception) { }
            if (list.Count >= MaxEntries) break;
        }
        // Windows' own common apps (Notepad, Calculator, Paint, Command Prompt ...): always listed when the file exists, so a plain "notepad" finds
        // Windows' Notepad even when the PATH scan above stopped early (System32 holds thousands of executables) - owner acceptance run2 2026-12-14
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (var (display, rel) in VAANI.Brain.Actions.WindowsCommonApps.WindowsFolderApps)
        {
            try { var p = Path.Combine(win, rel); if (File.Exists(p)) list.Add(new AppEntry(display, p, AppSource.Builtin)); }
            catch (Exception) { }
        }
        // 2026-12-19 (owner: "open paint" -> "no paint app"): Paint, Photos, Clock ... are Store apps with no .lnk and no .exe on disk, so none of the scans above sees them. Windows' own list of them (Get-StartApps) is read once.
        AddStoreApps(list);
        list.Add(new AppEntry("Settings", "ms-settings:", AppSource.Builtin));
        list.Add(new AppEntry("Windows Settings", "ms-settings:", AppSource.Builtin));
        list.Add(new AppEntry("File Explorer", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), AppSource.Builtin));
        return list;
    }
}

/// <summary>Starts an indexed app, opens a folder in File Explorer, opens an https page in the default browser.</summary>
public sealed class WindowsShellLauncher : IShellLauncher
{
    /// <summary>Starts a process; replaceable so tests can prove which file / argument would run without starting anything.</summary>
    private readonly Func<ProcessStartInfo, bool> _start;

    public WindowsShellLauncher(Func<ProcessStartInfo, bool>? start = null)
    {
        _start = start ?? (psi =>
        {
            using var p = Process.Start(psi);
            return p is not null || psi.UseShellExecute;   // a shell-executed shortcut / URI may hand off without a process object
        });
    }

    private static string Win => Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    /// <summary>The start info for an app entry, or null when it must not / cannot be started (pure, tested).</summary>
    public static ProcessStartInfo? StartInfoFor(AppEntry app)
    {
        if (app is null || string.IsNullOrWhiteSpace(app.Launch)) return null;
        if (app.Source == AppSource.Builtin && app.Launch == "ms-settings:") return new ProcessStartInfo("ms-settings:") { UseShellExecute = true };
        if (app.Source == AppSource.Store && app.Launch.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase)) return new ProcessStartInfo(app.Launch) { UseShellExecute = true };
        if (app.Launch.Contains("://", StringComparison.Ordinal) || app.Launch.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        var ext = Path.GetExtension(app.Launch);
        if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase)) return new ProcessStartInfo(app.Launch) { UseShellExecute = true };
        if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase))
            return new ProcessStartInfo(app.Launch) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(app.Launch) ?? "" };
        return null;
    }

    public LaunchOutcome StartApp(AppEntry app)
    {
        try
        {
            var psi = StartInfoFor(app);
            if (psi is null) return LaunchOutcome.Failed;
            if (!psi.UseShellExecute || Path.GetExtension(app.Launch).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
                if (!File.Exists(app.Launch)) return LaunchOutcome.NotFound;
            return _start(psi) ? LaunchOutcome.Started : LaunchOutcome.Failed;
        }
        catch (Exception) { return LaunchOutcome.Failed; }
    }

    public LaunchOutcome OpenFolder(string fullPath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(fullPath) || !Directory.Exists(fullPath)) return LaunchOutcome.NotFound;
            var psi = new ProcessStartInfo(Path.Combine(Win, "explorer.exe")) { UseShellExecute = false };
            psi.ArgumentList.Add(fullPath);
            return _start(psi) ? LaunchOutcome.Started : LaunchOutcome.Failed;
        }
        catch (Exception) { return LaunchOutcome.Failed; }
    }

    public LaunchOutcome OpenUrl(Uri httpsUri)
    {
        try
        {
            if (httpsUri is null || !httpsUri.IsAbsoluteUri || httpsUri.Scheme != Uri.UriSchemeHttps) return LaunchOutcome.Failed;
            return _start(new ProcessStartInfo(httpsUri.AbsoluteUri) { UseShellExecute = true }) ? LaunchOutcome.Started : LaunchOutcome.Failed;
        }
        catch (Exception) { return LaunchOutcome.Failed; }
    }
}

/// <summary>The real ports for the runtime (the app's RuntimeLauncher; tests pass fakes).</summary>
public static class WindowsDevices
{
    public static DevicePorts Create() => new(new WindowsPowerStatusReader(), new CoreAudioSystemVolume(), new WindowsFolderSystem(), new WindowsAppIndex(), new WindowsShellLauncher(), new WindowsSystemMetrics());
}
