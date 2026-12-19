using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using VAANI.Core.Skills;
using VAANI.Shell.Ports;
using VAANI.Shell.Startup;
using VAANI.Shell.ViewModels;
using VAANI.Tests.Shell.Views;

namespace VAANI.Tests.Shell.SettingsHub;

/// <summary>A fake skills engine for the Skills &amp; Plugins page (the real one is SK's VAANI.Skills). Records every call.</summary>
internal sealed class FakeSkillLibrary : ISkillLibraryPort
{
    private readonly object _gate = new();
    public List<SkillPackInfo> PackList { get; } = new();
    public Dictionary<string, List<SkillInfo>> SkillMap { get; } = new();
    public List<string> Calls { get; } = new();
    public string? SkillPackFolder { get; set; }
    public List<SkillPackInfo>? SkillPackPacks { get; set; }
    public TimeSpan PerItemDelay { get; set; } = TimeSpan.Zero;
    public int PacksReads;
    public int SkillReads;
    public int? ManagedThreadOfLastRead;
    public bool ThrowOnEnable { get; set; }
    public event EventHandler? Changed;

    public static SkillPackInfo Pack(string id, int skills = 3, bool enabled = true, string source = "C:\\Downloads\\" + "pack.zip", int scripts = 0, SkillTrust trust = SkillTrust.Imported,
        string? description = null, long size = 120_000, int commands = 0, int hooks = 0, int mcp = 0) =>
        new(id, id.Replace('-', ' '), "1.0.0", description ?? "Helps with " + id.Replace('-', ' ') + ".", source, skills, commands, 0, hooks, mcp, scripts, size, enabled, trust, DateTimeOffset.UnixEpoch);

    public IReadOnlyList<SkillPackInfo> Packs() { Interlocked.Increment(ref PacksReads); ManagedThreadOfLastRead = Environment.CurrentManagedThreadId; lock (_gate) return PackList.ToList(); }

    public IReadOnlyList<SkillInfo> Skills(string packId)
    {
        Interlocked.Increment(ref SkillReads);
        lock (_gate)
        {
            if (SkillMap.TryGetValue(packId, out var list)) return list.ToList();
            var p = PackList.FirstOrDefault(x => x.Id == packId);
            return Enumerable.Range(1, p?.Skills ?? 0).Select(i => new SkillInfo(packId + "/s" + i, packId, "Skill " + i, "Does thing " + i, true, i == 1 && (p?.Scripts ?? 0) > 0)).ToList();
        }
    }

    public async Task<ImportReport> ImportZipsAsync(IReadOnlyList<string> zipPaths, IProgress<ImportProgress>? progress, CancellationToken ct)
    {
        lock (_gate) Calls.Add("zips:" + string.Join(";", zipPaths.Select(Path.GetFileName)));
        var items = new List<ImportItemResult>();
        for (var i = 0; i < zipPaths.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new ImportProgress(i, zipPaths.Count, zipPaths[i]));
            if (PerItemDelay > TimeSpan.Zero) await Task.Delay(PerItemDelay, ct).ConfigureAwait(false);
            var name = Path.GetFileNameWithoutExtension(zipPaths[i]);
            if (name.Contains("bad", StringComparison.OrdinalIgnoreCase)) { items.Add(new ImportItemResult(zipPaths[i], null, false, "the zip has no SKILL.md", 0)); continue; }
            lock (_gate) PackList.Add(Pack(name, 4));
            items.Add(new ImportItemResult(zipPaths[i], name, true, "", 4));
        }
        progress?.Report(new ImportProgress(zipPaths.Count, zipPaths.Count, ""));
        Changed?.Invoke(this, EventArgs.Empty);
        return new ImportReport(items);
    }

    public async Task<ImportReport> ImportFromSkillPackAsync(string skillpackSkillsFolder, IReadOnlyList<string>? packIds, IProgress<ImportProgress>? progress, CancellationToken ct)
    {
        lock (_gate) Calls.Add("skillpack:" + skillpackSkillsFolder + ":" + string.Join(";", packIds ?? Array.Empty<string>()));
        var ids = packIds ?? SkillPackPacks?.Select(p => p.Id).ToList() ?? new List<string>();
        var items = new List<ImportItemResult>();
        for (var i = 0; i < ids.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new ImportProgress(i, ids.Count, ids[i]));
            if (PerItemDelay > TimeSpan.Zero) await Task.Delay(PerItemDelay, ct).ConfigureAwait(false);
            lock (_gate) if (PackList.All(p => p.Id != ids[i])) PackList.Add(Pack(ids[i], 2, source: "skill pack"));
            items.Add(new ImportItemResult(ids[i], ids[i], true, "", 2));
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return new ImportReport(items);
    }

    public Task<IReadOnlyList<SkillPackInfo>?> ListSkillPackPacksAsync(string skillpackSkillsFolder, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<SkillPackInfo>?>(SkillPackPacks);

    public string? FindSkillPackSkillsFolder() => SkillPackFolder;

    public void SetPackEnabled(string packId, bool enabled)
    {
        if (ThrowOnEnable) throw new IOException("the library is read-only");
        lock (_gate) { Calls.Add("pack:" + packId + "=" + enabled); var i = PackList.FindIndex(p => p.Id == packId); if (i >= 0) PackList[i] = PackList[i] with { Enabled = enabled }; }
    }

    public void SetSkillEnabled(string skillId, bool enabled) { lock (_gate) Calls.Add("skill:" + skillId + "=" + enabled); }

    public void RemovePack(string packId) { lock (_gate) { Calls.Add("remove:" + packId); PackList.RemoveAll(p => p.Id == packId); } Changed?.Invoke(this, EventArgs.Empty); }

    /// <summary>A library like skill pack has: 80 packs, about 1,500 skills, some with scripts, some off, some from SkillPack.</summary>
    public static FakeSkillLibrary Big(int packs = 80, int skillsEach = 19)
    {
        var f = new FakeSkillLibrary();
        var names = new[] { "adobe", "agent-army", "brand-review", "canva", "data-viz", "design-skills", "docx", "excel-tools", "figma", "flutter", "git-helper", "hindi-writer" };
        for (var i = 0; i < packs; i++)
        {
            var id = names[i % names.Length] + (i >= names.Length ? "-" + (i / names.Length + 1) : "");
            f.PackList.Add(Pack(id, skillsEach, enabled: i % 7 != 3, source: i % 3 == 0 ? "skill pack" : "C:\\Users\\me\\Downloads\\" + id + ".zip", scripts: i % 4 == 0 ? 2 : 0,
                trust: i % 9 == 0 ? SkillTrust.Reviewed : SkillTrust.Imported, size: 40_000 + i * 15_000L, commands: i % 5 == 0 ? 3 : 0, hooks: i % 11 == 0 ? 1 : 0, mcp: i % 13 == 0 ? 1 : 0));
        }
        return f;
    }
}

/// <summary>A settings store as a dictionary: everything the page reads comes from Store, every save lands there (Vaani's own changes are
/// simulated by writing Store directly). Records the save order.</summary>
internal sealed class DictSettingsPort : ISettingsPort
{
    public Dictionary<string, string> Store { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Saves { get; } = new();
    public bool SttReady { get; set; } = true;
    public SpeechStatus? Speech { get; set; } = new(new[] { new EngineStatus("speech_to_text", true, ""), new EngineStatus("text_to_speech", true, ""), new EngineStatus("microphone", true, "") }, new[] { "Kalpana" }, "");
    public IReadOnlyList<InputDeviceInfo> Devices { get; set; } = new[] { new InputDeviceInfo(0, "USB Headset"), new InputDeviceInfo(1, "Laptop Mic") };
    public HashSet<string> FailKeys { get; } = new();
    public IReadOnlyList<string> ProviderNames { get; } = new[] { "OpenAI", "Claude" };
    public HashSet<string> KeysSaved { get; } = new();

    private string S(string k, string d = "") => Store.TryGetValue(k, out var v) ? v : d;

    public Task<PortResult<ShellSettings>> LoadAsync(CancellationToken ct) => Task.FromResult(PortResult<ShellSettings>.Ok(new ShellSettings(
        ProviderNames.ToDictionary(n => n, n => SettingKeys.ParseOn(S("provider." + n))), UserLanguages.Parse(S(SettingKeys.ReplyLanguage)), SettingKeys.ParseOn(S("permissions.level3")))));

    public Task<PortResult> SaveAsync(ShellSettings s, CancellationToken ct)
    {
        foreach (var kv in s.ProvidersOn) Store["provider." + kv.Key] = kv.Value ? "on" : "off";
        Store[SettingKeys.ReplyLanguage] = UserLanguages.ToStored(s.Language);
        Saves.Add("snapshot");
        return Task.FromResult(PortResult.Ok());
    }

    public Task<PortResult<SettingsDetails>> LoadDetailsAsync(CancellationToken ct) => Task.FromResult(PortResult<SettingsDetails>.Ok(
        new SettingsDetails(ProviderNames.Select(n => new ProviderDetail(n, SettingKeys.ParseOn(S("provider." + n)), null, null, null, KeysSaved.Contains(n))).ToList(), null, 0,
            S(SettingKeys.UiLanguage), S(SettingKeys.SttModelPath), S(SettingKeys.EmbeddingsModelPath))
        {
            MinimizeToTray = SettingKeys.ParseOn(S(SettingKeys.MinimizeToTray)), InputDevice = S(SettingKeys.InputDevice), WakeWordRequired = SettingKeys.ParseOn(S(SettingKeys.WakeWordRequired)),
            VoiceEngine = S(SettingKeys.VoiceEngine, "windows"), SttEngine = S(SettingKeys.SttEngine, "whisper"),
        }));

    public Task<PortResult> SaveSettingAsync(string key, string value, CancellationToken ct)
    {
        if (FailKeys.Contains(key)) return Task.FromResult(new PortResult(false, "the store is read-only"));
        Store[key] = value; Saves.Add(key + "=" + value);
        return Task.FromResult(PortResult.Ok());
    }

    public Task<PortResult<string>> ReadSettingAsync(string key, CancellationToken ct) => Task.FromResult(PortResult<string>.Ok(S(key)));
    public Task<PortResult> SetLevel3Async(bool enabled, CancellationToken ct) { Store["permissions.level3"] = enabled ? "on" : "off"; Saves.Add("level3=" + enabled); return Task.FromResult(PortResult.Ok()); }
    public Task<PortResult<SpeechStatus>> GetSpeechStatusAsync(CancellationToken ct) => Task.FromResult(Speech is null ? PortResult<SpeechStatus>.Unavailable("no status") : PortResult<SpeechStatus>.Ok(Speech));
    public Task<PortResult<SttModelStatus>> GetSttModelStatusAsync(bool recheck, CancellationToken ct) =>
        Task.FromResult(PortResult<SttModelStatus>.Ok(new SttModelStatus(SttReady ? SttModelKind.Installed : SttModelKind.ModelMissing, SttReady ? null : "no model file", SttReady ? @"C:\m\whisper.bin" : null)));
    public Task<PortResult<IReadOnlyList<InputDeviceInfo>>> ListInputDevicesAsync(CancellationToken ct) => Task.FromResult(PortResult<IReadOnlyList<InputDeviceInfo>>.Ok(Devices));
}

/// <summary>A TimeProvider the test moves by hand.</summary>
internal sealed class ManualTime : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now += by;
}

internal static class Hub
{
    /// <summary>A settings view-model over the in-memory port, loaded, with the given skills engine and time.</summary>
    public static SettingsViewModel Vm(ISettingsPort? port = null, ISkillLibraryPort? skills = null, TimeProvider? time = null, Action<Action>? post = null)
    {
        var vm = new SettingsViewModel(port ?? new VAANI.Tests.Shell.Settings.MemorySettingsPort(), post, applyUiLanguage: _ => { }, time: time, skills: skills is null ? null : () => skills);
        vm.LoadAsync().GetAwaiter().GetResult();
        return vm;
    }

    /// <summary>Posts to the STA thread's dispatcher without blocking (a test pumps until the work is done).</summary>
    public static Action<Action> DispatcherPost()
    {
        var d = Dispatcher.CurrentDispatcher;
        return a => { if (d.CheckAccess()) a(); else d.BeginInvoke(a); };
    }

    public static void PumpUntil(Func<bool> done, int ms = 5000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!done() && DateTime.UtcNow < until) { Thread.Sleep(10); StaTestRunner.Pump(); }
        StaTestRunner.Pump();
    }

    public static string OutDir => Path.Combine(Path.GetTempPath(), "vaani-settings-2026-12-14");

    /// <summary>Lays the shown view out at the given size off-screen and writes a PNG; returns the path.</summary>
    public static string Png(Window w, FrameworkElement view, int width, int height, string name, bool light = false)
    {
        var path = Path.Combine(OutDir, name + ".png");
        w.Content = null;
        var host = new Border { Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? "#E9EDF7" : "#070C26")), Padding = new Thickness(12), Child = view };
        host.Resources.MergedDictionaries.Add(VAANI.Tests.Shell.Theme.ThemeLoader.Load());
        host.Measure(new Size(width, height)); host.Arrange(new Rect(0, 0, width, height)); host.UpdateLayout(); StaTestRunner.Pump(); host.UpdateLayout(); StaTestRunner.Pump(); host.UpdateLayout();
        var r = SelfTestRenderer.WritePng(host, width, height, path);
        if (r.ExitCode != 0) throw new InvalidOperationException(r.Message);
        host.Child = null;
        return path;
    }
}
