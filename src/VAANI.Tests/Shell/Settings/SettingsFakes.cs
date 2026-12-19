using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Shell.Ports;

namespace VAANI.Tests.Shell.Settings;

/// <summary>An in-memory ISettingsPort that keeps what was saved so a second view-model can load it back. Records every call.</summary>
internal sealed class MemorySettingsPort : ISettingsPort
{
    public IReadOnlyList<string> ProviderNames { get; } = new[] { "OpenAI", "Claude" };
    public Dictionary<string, string> Plain { get; } = new();
    public Dictionary<string, bool> On { get; } = new() { ["OpenAI"] = false, ["Claude"] = false };
    public Dictionary<string, ProviderTerms> Terms { get; } = new();
    public decimal? Cap { get; set; }
    public decimal Spent { get; set; } = 1.25m;
    public bool Level3 { get; private set; }
    public List<bool> Level3Calls { get; } = new();
    public List<string> KeyCalls { get; } = new();
    public List<string> Log { get; } = new();
    public HashSet<string> KeysSaved { get; } = new();
    /// <summary>The last key text seen by the port (the port is the only place allowed to read it, as the real adapter does).</summary>
    public string? LastKeyPlain { get; private set; }
    public SpeechStatus? Speech { get; set; }
    public string? FailKeyWith { get; set; }

    public Task<PortResult<ShellSettings>> LoadAsync(CancellationToken ct) =>
        Task.FromResult(PortResult<ShellSettings>.Ok(new ShellSettings(new Dictionary<string, bool>(On), UserLanguage.Hinglish, Level3)));

    public Task<PortResult> SaveAsync(ShellSettings s, CancellationToken ct)
    {
        Log.Add("save");
        foreach (var kv in s.ProvidersOn) On[kv.Key] = kv.Value;
        return Task.FromResult(PortResult.Ok());
    }

    public Task<PortResult<SettingsDetails>> LoadDetailsAsync(CancellationToken ct)
    {
        var list = new List<ProviderDetail>();
        foreach (var n in ProviderNames)
        {
            Terms.TryGetValue(n, out var t);
            list.Add(new ProviderDetail(n, On[n], t?.Model, t?.PriceInPerMillion, t?.PriceOutPerMillion, KeysSaved.Contains(n)));
        }
        Plain.TryGetValue(SettingKeys.UiLanguage, out var ui); Plain.TryGetValue(SettingKeys.SttModelPath, out var stt); Plain.TryGetValue(SettingKeys.EmbeddingsModelPath, out var emb);
        return Task.FromResult(PortResult<SettingsDetails>.Ok(new SettingsDetails(list, Cap, Spent, ui ?? "", stt ?? "", emb ?? "")));
    }

    public Task<PortResult> SaveProviderKeyAsync(string providerName, SecureString key, CancellationToken ct)
    {
        KeyCalls.Add(providerName);
        var p = Marshal.SecureStringToGlobalAllocUnicode(key);
        try { LastKeyPlain = Marshal.PtrToStringUni(p); } finally { Marshal.ZeroFreeGlobalAllocUnicode(p); }
        if (FailKeyWith is not null) return Task.FromResult(new PortResult(false, FailKeyWith));
        KeysSaved.Add(providerName);
        return Task.FromResult(PortResult.Ok());
    }

    public Task<PortResult> SaveProviderTermsAsync(ProviderTerms terms, CancellationToken ct) { Terms[terms.ProviderName] = terms; return Task.FromResult(PortResult.Ok()); }
    public Task<PortResult> SaveMonthlyCapAsync(decimal? cap, CancellationToken ct) { Cap = cap; return Task.FromResult(PortResult.Ok()); }
    public Task<PortResult> SaveSettingAsync(string key, string value, CancellationToken ct) { Plain[key] = value; Log.Add("set:" + key); return Task.FromResult(PortResult.Ok()); }
    public Task<PortResult> SetLevel3Async(bool enabled, CancellationToken ct) { Level3 = enabled; Level3Calls.Add(enabled); return Task.FromResult(PortResult.Ok()); }
    public Task<PortResult<SpeechStatus>> GetSpeechStatusAsync(CancellationToken ct) =>
        Task.FromResult(Speech is null ? PortResult<SpeechStatus>.Unavailable("no engine status in this test") : PortResult<SpeechStatus>.Ok(Speech));
}
