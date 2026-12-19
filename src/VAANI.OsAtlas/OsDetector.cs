// Which atlas OS key this host is. Windows 11 and Windows 10 share the major version 10: build 22000 and later is Windows 11 (Microsoft's own
// cut-over build). Linux reads /etc/os-release (ID / ID_LIKE): ubuntu, centos (also rhel / rocky / almalinux with ID_LIKE centos), else
// linux_generic. macOS, Android and iOS by the runtime's platform checks. Only a Windows host EXECUTES atlas commands in Vaani (the app is
// Windows-only); on any other host the atlas is reference-only (OsHost.CanExecute = false).
namespace VAANI.OsAtlas;

public sealed record OsHost(string Os, string Version, int Build, bool CanExecute, string Reason)
{
    /// <summary>The sibling variant to try when this OS's variant is degraded (windows11 &lt;-&gt; windows10, ubuntu / centos -&gt; linux_generic).</summary>
    public static string? SiblingOf(string os) => os switch
    {
        "windows11" => "windows10",
        "windows10" => "windows11",
        "ubuntu" or "centos" => "linux_generic",
        _ => null,
    };
}

public static class OsDetector
{
    public const int Windows11FirstBuild = 22000;

    /// <summary>The host this process runs on.</summary>
    public static OsHost Current()
    {
        if (OperatingSystem.IsWindows())
        {
            var v = Environment.OSVersion.Version;
            return FromWindowsVersion(v.Major, v.Build);
        }
        if (OperatingSystem.IsAndroid()) return new OsHost("android", Environment.OSVersion.VersionString, 0, false, "Android host: reference only");
        if (OperatingSystem.IsIOS()) return new OsHost("ios", Environment.OSVersion.VersionString, 0, false, "iOS host: reference only (no terminal)");
        if (OperatingSystem.IsMacOS()) return new OsHost("macos", Environment.OSVersion.VersionString, 0, false, "macOS host: reference only in this build");
        if (OperatingSystem.IsLinux())
        {
            string? text = null;
            try { if (File.Exists("/etc/os-release")) text = File.ReadAllText("/etc/os-release"); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            return FromOsRelease(text);
        }
        return new OsHost("linux_generic", Environment.OSVersion.VersionString, 0, false, "unknown host: reference only");
    }

    /// <summary>Windows: major 10 + build &gt;= 22000 = windows11, other major 10 = windows10. Older Windows is not supported (reference only).</summary>
    public static OsHost FromWindowsVersion(int major, int build)
    {
        if (major == 10 && build >= Windows11FirstBuild) return new OsHost("windows11", $"10.0.{build}", build, true, "Windows 11 (build " + build + ")");
        if (major == 10) return new OsHost("windows10", $"10.0.{build}", build, true, "Windows 10 (build " + build + ")");
        return new OsHost("windows10", $"{major}.0.{build}", build, false, "Windows older than 10: reference only");
    }

    /// <summary>Linux from the text of /etc/os-release (null = file missing).</summary>
    public static OsHost FromOsRelease(string? osRelease)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in (osRelease ?? "").Split('\n'))
        {
            var i = line.IndexOf('=');
            if (i <= 0) continue;
            map[line[..i].Trim()] = line[(i + 1)..].Trim().Trim('"', '\'');
        }
        var id = map.GetValueOrDefault("ID", "").ToLowerInvariant();
        var like = map.GetValueOrDefault("ID_LIKE", "").ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var ver = map.GetValueOrDefault("VERSION_ID", "");
        var os = id == "ubuntu" ? "ubuntu"
            : id is "centos" or "rhel" or "rocky" or "almalinux" || like.Contains("centos") ? "centos"
            : "linux_generic";
        return new OsHost(os, ver, 0, false, $"Linux ({(id.Length == 0 ? "unknown" : id)}): reference only in this build");
    }
}
