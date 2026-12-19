// WT 2026-12-14: which browser window a web task works in. The driver binds to ONE top-level window (a Chromium browser: Chrome or Edge) and
// never acts anywhere else. Launchers:
//   SystemBrowserLauncher   the person's browser: the default browser (shell open), Chrome or Edge by name (a new tab in the person's own,
//                           signed-in profile), or the browser window most recently in front ("current": the person opened the page himself).
//   IsolatedChromeLauncher  a SEPARATE Chrome process with a throw-away profile (--user-data-dir=<temp> --new-window): used by the end-to-end
//                           proof and the read-only dry run so the person's own Chrome windows / tabs / sign-ins are never touched. It is closed
//                           by its own PID (process tree) and its temp profile is deleted on Dispose.
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using VAANI.Brain.WebTasks;
using VAANI.Native.Screen;

namespace VAANI.Native.Web;

/// <summary>A bound browser window.</summary>
public sealed record BrowserWindow(nint Hwnd, int Pid, string Browser);

public interface IBrowserLauncher
{
    /// <summary>Opens <paramref name="url"/> (null + Current = no navigation) and returns the window that shows it, or null with a reason.</summary>
    Task<(BrowserWindow? Window, string? Error)> OpenAsync(Uri? url, BrowserChoice choice, CancellationToken ct);
}

internal static class BrowserWin32
{
    [DllImport("user32.dll")] public static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(nint h);
    [DllImport("user32.dll")] public static extern bool IsWindow(nint h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(nint h, out Win.RECT r);
    [DllImport("user32.dll")] public static extern bool PostMessageW(nint h, uint msg, nint w, nint l);

    public static readonly string[] BrowserProcesses = { "chrome", "msedge" };

    public static bool IsBrowser(string process) => BrowserProcesses.Contains(process, StringComparer.OrdinalIgnoreCase);

    public static string BrowserName(string process) => process.Equals("msedge", StringComparison.OrdinalIgnoreCase) ? "Edge" : "Chrome";

    /// <summary>Visible top-level browser windows, top of the z-order first.</summary>
    public static List<WindowCandidate> BrowserWindowsTopFirst() =>
        Win.ZOrder().Where(w => IsBrowser(w.Process) && w.Visible && !w.Iconic && !w.Cloaked && w.W > 200 && w.H > 150).ToList();

    /// <summary>The address shown by the window's active tab (the web document's UIA value), or null.</summary>
    public static string? ActiveUrl(nint hwnd)
    {
        try
        {
            var root = AutomationElement.FromHandle(hwnd);
            var doc = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
            if (doc is null) return null;
            return doc.TryGetCurrentPattern(ValuePattern.Pattern, out var vp) ? ((ValuePattern)vp).Current.Value : null;
        }
        catch (Exception) { return null; }
    }

    public static bool SameSite(string? shown, Uri wanted)
    {
        if (!Uri.TryCreate(shown, UriKind.Absolute, out var u)) return false;
        return string.Equals(u.IdnHost, wanted.IdnHost, StringComparison.OrdinalIgnoreCase) && (wanted.Port == u.Port || u.IsDefaultPort == wanted.IsDefaultPort);
    }

    public static string? ExePath(string exe)
    {
        foreach (var hive in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
        {
            try
            {
                using var k = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exe);
                if (k?.GetValue(null) is string p && File.Exists(p.Trim('"'))) return p.Trim('"');
            }
            catch (Exception) { }
        }
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = exe.Equals("chrome.exe", StringComparison.OrdinalIgnoreCase)
            ? new[] { Path.Combine(pf, @"Google\Chrome\Application\chrome.exe"), Path.Combine(pf86, @"Google\Chrome\Application\chrome.exe"), Path.Combine(local, @"Google\Chrome\Application\chrome.exe") }
            : new[] { Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe"), Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe") };
        return candidates.FirstOrDefault(File.Exists);
    }
}

/// <summary>The person's own browser (see the file header).</summary>
public sealed class SystemBrowserLauncher : IBrowserLauncher
{
    public TimeSpan FindTimeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>True when the last open bound to a window that ALREADY showed the site (nothing was opened or navigated).</summary>
    public bool LastReused { get; private set; }

    public async Task<(BrowserWindow? Window, string? Error)> OpenAsync(Uri? url, BrowserChoice choice, CancellationToken ct)
    {
        LastReused = false;
        if (url is not null && choice != BrowserChoice.Current)
        {
            // the person's own window that already shows this site (signed in, the page he chose) is used as it is: nothing new is opened
            var showing = await Task.Run(() => BrowserWin32.BrowserWindowsTopFirst().FirstOrDefault(w => BrowserWin32.SameSite(BrowserWin32.ActiveUrl(w.Hwnd), url)
                && (choice == BrowserChoice.Default || BrowserWin32.BrowserName(w.Process) == (choice == BrowserChoice.Edge ? "Edge" : "Chrome"))), ct).ConfigureAwait(false);
            if (showing is not null) { LastReused = true; return (new BrowserWindow(showing.Hwnd, showing.Pid, BrowserWin32.BrowserName(showing.Process)), null); }
        }
        if (choice == BrowserChoice.Current || url is null)
        {
            LastReused = true;
            var windows = BrowserWin32.BrowserWindowsTopFirst();
            if (windows.Count == 0) return (null, "no Chrome or Edge window is open");
            // with an address: the window (top of the z-order first) whose active tab ALREADY shows that site; nothing is opened or navigated
            var top = url is null ? windows[0] : await Task.Run(() => windows.FirstOrDefault(w => BrowserWin32.SameSite(BrowserWin32.ActiveUrl(w.Hwnd), url)), ct).ConfigureAwait(false);
            if (top is null) return (null, $"no Chrome or Edge window shows {url!.Host} right now (please open that page in front first)");
            return (new BrowserWindow(top.Hwnd, top.Pid, BrowserWin32.BrowserName(top.Process)), null);
        }
        try
        {
            ProcessStartInfo psi = choice switch
            {
                BrowserChoice.Chrome => BrowserWin32.ExePath("chrome.exe") is { } c ? new ProcessStartInfo(c, "\"" + url.AbsoluteUri + "\"") { UseShellExecute = false } : throw new FileNotFoundException("Google Chrome is not installed"),
                BrowserChoice.Edge => BrowserWin32.ExePath("msedge.exe") is { } e ? new ProcessStartInfo(e, "\"" + url.AbsoluteUri + "\"") { UseShellExecute = false } : throw new FileNotFoundException("Microsoft Edge is not installed"),
                _ => new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true },
            };
            using var _ = Process.Start(psi);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException or InvalidOperationException)
        {
            return (null, ex.Message);
        }
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < FindTimeout)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(500, ct).ConfigureAwait(false);
            foreach (var w in BrowserWin32.BrowserWindowsTopFirst())
                if (BrowserWin32.SameSite(BrowserWin32.ActiveUrl(w.Hwnd), url))
                    return (new BrowserWindow(w.Hwnd, w.Pid, BrowserWin32.BrowserName(w.Process)), null);
        }
        return (null, "the page opened, but I could not find a Chrome or Edge window showing it (another default browser?)");
    }
}

/// <summary>A separate Chrome with a throw-away profile (tests / dry runs only; see the file header). Dispose closes it by PID.</summary>
public sealed class IsolatedChromeLauncher : IBrowserLauncher, IDisposable
{
    private Process? _proc;
    public string ProfileDir { get; } = Path.Combine(Path.GetTempPath(), "vaani-webtask-chrome-" + Guid.NewGuid().ToString("N")[..10]);
    public int? Pid => _proc?.Id;
    public string? ChromePath { get; init; }
    /// <summary>Extra switches (e.g. "--force-renderer-accessibility", a window size).</summary>
    public string ExtraArgs { get; init; } = "--window-size=1100,900";
    /// <summary>The ms from process start to the bound window (the end-to-end proof records it).</summary>
    public long? WindowMs { get; private set; }

    public async Task<(BrowserWindow? Window, string? Error)> OpenAsync(Uri? url, BrowserChoice choice, CancellationToken ct)
    {
        if (url is null) return (null, "the isolated browser needs an address");
        var exe = ChromePath ?? BrowserWin32.ExePath("chrome.exe");
        if (exe is null) return (null, "Google Chrome is not installed");
        if (_proc is { HasExited: false })
        {
            // already running: open the address in its window (same profile, same process)
            using var again = Process.Start(new ProcessStartInfo(exe, $"--user-data-dir=\"{ProfileDir}\" \"{url.AbsoluteUri}\"") { UseShellExecute = false });
            await Task.Delay(800, ct).ConfigureAwait(false);
            _proc.Refresh();
            return _proc.MainWindowHandle != 0 ? (new BrowserWindow(_proc.MainWindowHandle, _proc.Id, "Chrome (isolated)"), null) : (null, "the isolated Chrome has no window");
        }
        Directory.CreateDirectory(ProfileDir);
        var sw = Stopwatch.StartNew();
        _proc = Process.Start(new ProcessStartInfo(exe, $"--user-data-dir=\"{ProfileDir}\" --new-window --no-first-run --no-default-browser-check --disable-sync --disable-extensions {ExtraArgs} \"{url.AbsoluteUri}\"")
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        });
        if (_proc is null) return (null, "Chrome did not start");
        _proc.ErrorDataReceived += (_, _) => { };
        _proc.OutputDataReceived += (_, _) => { };
        _proc.BeginErrorReadLine(); _proc.BeginOutputReadLine();
        while (sw.Elapsed < TimeSpan.FromSeconds(20))
        {
            await Task.Delay(200, ct).ConfigureAwait(false);
            _proc.Refresh();
            if (_proc.HasExited) return (null, "the isolated Chrome exited at once (exit " + _proc.ExitCode + ")");
            if (_proc.MainWindowHandle != 0) { WindowMs = sw.ElapsedMilliseconds; return (new BrowserWindow(_proc.MainWindowHandle, _proc.Id, "Chrome (isolated)"), null); }
        }
        return (null, "the isolated Chrome showed no window in 20 s");
    }

    public void Dispose()
    {
        try { if (_proc is { HasExited: false }) _proc.Kill(entireProcessTree: true); } catch (Exception) { }
        try { _proc?.WaitForExit(5000); } catch (Exception) { }
        _proc?.Dispose();
        for (var i = 0; i < 10; i++)
        {
            try { if (Directory.Exists(ProfileDir)) Directory.Delete(ProfileDir, true); break; }
            catch (Exception) { Thread.Sleep(300); }
        }
    }
}

/// <summary>A tiny PNG writer (8-bit RGBA, no filter, zlib) so a screenshot needs no imaging library or UI thread.</summary>
internal static class PngWriter
{
    private static readonly uint[] Crc = BuildCrc();

    private static uint[] BuildCrc()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }

    public static void WriteBgra(string path, byte[] bgra, int w, int h)
    {
        using var raw = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(raw, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
        {
            var line = new byte[1 + w * 4];
            for (var y = 0; y < h; y++)
            {
                line[0] = 0;
                for (var x = 0; x < w; x++)
                {
                    var s = (y * w + x) * 4;
                    var d = 1 + x * 4;
                    line[d] = bgra[s + 2]; line[d + 1] = bgra[s + 1]; line[d + 2] = bgra[s]; line[d + 3] = 255;
                }
                z.Write(line, 0, line.Length);
            }
        }
        using var f = File.Create(path);
        f.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var ihdr = new byte[13];
        BigEndian(ihdr, 0, (uint)w); BigEndian(ihdr, 4, (uint)h);
        ihdr[8] = 8; ihdr[9] = 6; ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0;
        Chunk(f, "IHDR", ihdr);
        Chunk(f, "IDAT", raw.ToArray());
        Chunk(f, "IEND", Array.Empty<byte>());
    }

    private static void BigEndian(byte[] b, int at, uint v) { b[at] = (byte)(v >> 24); b[at + 1] = (byte)(v >> 16); b[at + 2] = (byte)(v >> 8); b[at + 3] = (byte)v; }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4]; BigEndian(len, 0, (uint)data.Length); s.Write(len);
        var t = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(t); s.Write(data);
        var c = 0xFFFFFFFFu;
        foreach (var b in t) c = Crc[(c ^ b) & 0xFF] ^ (c >> 8);
        foreach (var b in data) c = Crc[(c ^ b) & 0xFF] ^ (c >> 8);
        var crc = new byte[4]; BigEndian(crc, 0, c ^ 0xFFFFFFFFu); s.Write(crc);
    }
}
