// system.json: OS build / edition, CPU, RAM, GPU (display adapter registry keys), .NET, DPI, session type (RDP flag), power plan, uptime, culture,
// disk space of the data drive. BCL + P/Invoke + registry only (no WMI package). Nothing personal: no user name, no machine name.
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace VAANI.Diagnostics.Probes;

public sealed class SystemProbe : ProbeBase
{
    public override string Name => "system";

    private readonly Func<string> _dataRoot;
    public SystemProbe(Func<string>? dataRoot = null) => _dataRoot = dataRoot ?? (() => DiagnosticsPaths.Root);

    protected override Task<ProbeOutcome> CollectAsync(ProbeContext context, CancellationToken ct)
    {
        var health = new List<HealthItem>();
        var root = new JsonObject
        {
            ["os"] = Os(),
            ["cpu"] = Cpu(),
            ["ram"] = Ram(health),
            ["gpu"] = Gpu(),
            ["dotnet"] = new JsonObject
            {
                ["framework"] = RuntimeInformation.FrameworkDescription,
                ["runtime_identifier"] = RuntimeInformation.RuntimeIdentifier,
                ["process_architecture"] = RuntimeInformation.ProcessArchitecture.ToString(),
                ["os_architecture"] = RuntimeInformation.OSArchitecture.ToString(),
            },
            ["display"] = Display(),
            ["session"] = Session(),
            ["power_plan"] = PowerPlan(health),
            ["uptime_hours"] = Math.Round(Environment.TickCount64 / 3_600_000.0, 2),
            ["culture"] = new JsonObject
            {
                ["current"] = CultureInfo.CurrentCulture.Name,
                ["ui"] = CultureInfo.CurrentUICulture.Name,
                ["installed_ui"] = CultureInfo.InstalledUICulture.Name,
                ["time_zone"] = TimeZoneInfo.Local.Id,
                ["utc_offset"] = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now).ToString(),
            },
            ["disk"] = Disk(health),
        };
        return Task.FromResult(new ProbeOutcome(root, health));
    }

    // ------------------------------------------------------------------ os / cpu / ram / gpu

    private static JsonObject Os()
    {
        var o = new JsonObject
        {
            ["description"] = RuntimeInformation.OSDescription,
            ["version"] = Environment.OSVersion.Version.ToString(),
            ["is_64bit_os"] = Environment.Is64BitOperatingSystem,
        };
        if (!OperatingSystem.IsWindows()) return o;
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (k is not null)
            {
                o["product_name"] = k.GetValue("ProductName")?.ToString();
                o["edition"] = k.GetValue("EditionID")?.ToString();
                o["display_version"] = k.GetValue("DisplayVersion")?.ToString();
                o["build"] = k.GetValue("CurrentBuildNumber")?.ToString();
                o["ubr"] = k.GetValue("UBR")?.ToString();
            }
        }
        catch (Exception e) { o["registry_error"] = e.GetType().Name; }
        return o;
    }

    private static JsonObject Cpu()
    {
        var o = new JsonObject { ["logical_cores"] = Environment.ProcessorCount };
        if (!OperatingSystem.IsWindows()) return o;
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            if (k is not null)
            {
                o["name"] = k.GetValue("ProcessorNameString")?.ToString()?.Trim();
                o["identifier"] = k.GetValue("Identifier")?.ToString();
                if (k.GetValue("~MHz") is int mhz) o["mhz"] = mhz;
            }
        }
        catch (Exception e) { o["registry_error"] = e.GetType().Name; }
        return o;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MemoryStatusEx
    {
        public uint Length; public uint MemoryLoad; public ulong TotalPhys; public ulong AvailPhys; public ulong TotalPageFile; public ulong AvailPageFile; public ulong TotalVirtual; public ulong AvailVirtual; public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    private static JsonObject Ram(List<HealthItem> health)
    {
        var o = new JsonObject();
        try
        {
            var m = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (OperatingSystem.IsWindows() && GlobalMemoryStatusEx(ref m))
            {
                var totalMb = m.TotalPhys / 1048576.0; var freeMb = m.AvailPhys / 1048576.0;
                o["total_mb"] = Math.Round(totalMb); o["free_mb"] = Math.Round(freeMb); o["load_percent"] = m.MemoryLoad;
                var status = freeMb < 400 ? HealthStatus.Red : freeMb < 1200 ? HealthStatus.Amber : HealthStatus.Green;
                health.Add(new HealthItem("memory", status, "health.memory.title", $"{freeMb:F0} MB free of {totalMb:F0} MB ({m.MemoryLoad} % in use)", status == HealthStatus.Green ? null : "health.memory.fix"));
                return o;
            }
        }
        catch (Exception e) { o["error"] = e.GetType().Name; }
        var gc = GC.GetGCMemoryInfo();
        o["total_mb"] = Math.Round(gc.TotalAvailableMemoryBytes / 1048576.0);
        health.Add(new HealthItem("memory", HealthStatus.Amber, "health.memory.title", "free memory could not be measured", "health.memory.fix"));
        return o;
    }

    private static JsonArray Gpu()
    {
        var list = new JsonArray();
        if (!OperatingSystem.IsWindows()) return list;
        try
        {
            using var cls = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (cls is null) return list;
            foreach (var sub in cls.GetSubKeyNames().Where(n => n.Length == 4 && n.All(char.IsAsciiDigit)).OrderBy(n => n, StringComparer.Ordinal))
            {
                try
                {
                    using var k = cls.OpenSubKey(sub);
                    var desc = k?.GetValue("DriverDesc")?.ToString();
                    if (string.IsNullOrWhiteSpace(desc)) continue;
                    var g = new JsonObject { ["name"] = desc, ["driver_version"] = k!.GetValue("DriverVersion")?.ToString(), ["driver_date"] = k.GetValue("DriverDate")?.ToString() };
                    var mem = k.GetValue("HardwareInformation.qwMemorySize");
                    if (mem is long l) g["vram_mb"] = l / 1048576;
                    else if (mem is byte[] b && b.Length >= 8) g["vram_mb"] = BitConverter.ToInt64(b, 0) / 1048576;
                    list.Add(g);
                }
                catch (Exception) { /* one adapter key unreadable: skip it */ }
            }
        }
        catch (Exception e) { list.Add(new JsonObject { ["error"] = e.GetType().Name }); }
        return list;
    }

    // ------------------------------------------------------------------ display / session / power

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
    private const int SM_REMOTESESSION = 0x1000, SM_CXSCREEN = 0, SM_CYSCREEN = 1, SM_CMONITORS = 80;

    private static JsonObject Display()
    {
        var o = new JsonObject();
        if (!OperatingSystem.IsWindows()) return o;
        try
        {
            o["primary_width_px"] = GetSystemMetrics(SM_CXSCREEN);
            o["primary_height_px"] = GetSystemMetrics(SM_CYSCREEN);
            o["monitors"] = GetSystemMetrics(SM_CMONITORS);
            var dpi = GetDpiForSystem();
            o["system_dpi"] = dpi; o["scale_percent"] = dpi * 100 / 96;
        }
        catch (Exception e) { o["error"] = e.GetType().Name; }
        return o;
    }

    private static JsonObject Session()
    {
        var o = new JsonObject();
        try
        {
            var remote = OperatingSystem.IsWindows() && GetSystemMetrics(SM_REMOTESESSION) != 0;
            o["remote_session_rdp"] = remote;
            o["session_name"] = Environment.GetEnvironmentVariable("SESSIONNAME");
            o["interactive"] = Environment.UserInteractive;
            o["note"] = remote ? "RDP session: audio devices are redirected (Remote Audio); use 'Record from this computer' in the RDP client" : "local console session";
        }
        catch (Exception e) { o["error"] = e.GetType().Name; }
        return o;
    }

    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr userRoot, out IntPtr activePolicyGuid);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr mem);

    private static JsonObject PowerPlan(List<HealthItem> health)
    {
        var o = new JsonObject();
        try
        {
            if (OperatingSystem.IsWindows() && PowerGetActiveScheme(IntPtr.Zero, out var p) == 0 && p != IntPtr.Zero)
            {
                try
                {
                    var g = Marshal.PtrToStructure<Guid>(p);
                    var name = PlanName(g);
                    o["guid"] = g.ToString(); o["name"] = name;
                    var saver = name == "Power saver";
                    health.Add(new HealthItem("power_plan", saver ? HealthStatus.Amber : HealthStatus.Green, "health.power_plan.title", "active plan: " + name, saver ? "health.power_plan.fix" : null));
                    return o;
                }
                finally { LocalFree(p); }
            }
        }
        catch (Exception e) { o["error"] = e.GetType().Name; }
        health.Add(new HealthItem("power_plan", HealthStatus.Amber, "health.power_plan.title", "the power plan could not be read", "health.power_plan.fix"));
        return o;
    }

    public static string PlanName(Guid g)
    {
        if (g == Guid.Parse("381b4222-f694-41f0-9685-ff5bb260df2e")) return "Balanced";
        if (g == Guid.Parse("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c")) return "High performance";
        if (g == Guid.Parse("a1841308-3541-4fab-bc81-f71556f20b4a")) return "Power saver";
        if (g == Guid.Parse("e9a42b02-d5df-448d-aa00-03f14749eb61")) return "Ultimate performance";
        return "custom";
    }

    private JsonObject Disk(List<HealthItem> health)
    {
        var o = new JsonObject();
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(_dataRoot()));
            if (string.IsNullOrEmpty(root)) throw new IOException("no drive for the data folder");
            var d = new DriveInfo(root);
            var freeGb = d.AvailableFreeSpace / 1073741824.0; var totalGb = d.TotalSize / 1073741824.0;
            o["drive"] = d.Name; o["format"] = d.DriveFormat; o["free_gb"] = Math.Round(freeGb, 1); o["total_gb"] = Math.Round(totalGb, 1);
            var status = freeGb < 0.5 ? HealthStatus.Red : freeGb < 2 ? HealthStatus.Amber : HealthStatus.Green;
            health.Add(new HealthItem("disk", status, "health.disk.title", $"{freeGb:F1} GB free on {d.Name}", status == HealthStatus.Green ? null : "health.disk.fix"));
        }
        catch (Exception e)
        {
            o["error"] = e.GetType().Name;
            health.Add(new HealthItem("disk", HealthStatus.Amber, "health.disk.title", "free disk space could not be measured (" + e.GetType().Name + ")", "health.disk.fix"));
        }
        return o;
    }
}
