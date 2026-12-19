using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading.Tasks;
using VAANI.App.Composition;
using VAANI.Security;
using VAANI.Shell.Ports;
using VAANI.Shell.ViewModels;
using VAANI.Tests.Wiring.Persistence;
using VAANI.Wiring;
using Xunit;

namespace VAANI.Tests.Shell.Settings;

/// <summary>The real adapter over a real (temp) SQLite settings store, a fake DPAPI protector, and the real Level3PermissionSettings. No network, no GPU.</summary>
public class SettingsPortAdapterTests
{
    private const string Sentinel = "SENTINEL-KEY-w5ab-adapter-3e9d";

    private sealed class Rig
    {
        public required W4aGateway G { get; init; }
        public required SettingsPortAdapter Port { get; init; }
        public required Level3PermissionSettings Level3 { get; init; }
        public required PermissionManager Perms { get; init; }
    }

    private static async Task<Rig> OpenAsync(W4aTemp t, IVaaniRuntime? rt = null, Func<IReadOnlyList<string>>? voices = null)
    {
        var g = await W4aGateway.OpenAsync(t);
        var perms = new PermissionManager(new NonDestructiveGuard());
        var l3 = new Level3PermissionSettings(g.Settings, perms);
        return new Rig { G = g, Level3 = l3, Perms = perms, Port = new SettingsPortAdapter(g.Store, g.Hub, g.Secrets, g.Settings, l3, rt, voices) };
    }

    private static SecureString Secret(string s) { var x = new SecureString(); foreach (var c in s) x.AppendChar(c); return x; }

    [Fact]
    public async Task Only_outside_providers_are_switches_and_all_start_off()
    {
        using var t = new W4aTemp(); var r = await OpenAsync(t);
        Assert.Equal(new[] { "OpenAI", "Remote" }, r.Port.ProviderNames);
        var s = (await r.Port.LoadAsync(default)).Value!;
        Assert.All(s.ProvidersOn.Values, on => Assert.False(on));
        Assert.False(s.Level3Enabled);
    }

    [Fact]
    public async Task Switch_terms_cap_and_ui_paths_persist_across_a_restart()
    {
        using var t = new W4aTemp(); var r = await OpenAsync(t);
        Assert.True((await r.Port.SaveProviderTermsAsync(new ProviderTerms("OpenAI", "gpt-custom", 2.5m, 10m), default)).IsAvailable);
        Assert.True((await r.Port.SaveMonthlyCapAsync(20m, default)).IsAvailable);
        Assert.True((await r.Port.SaveAsync(new ShellSettings(new Dictionary<string, bool> { ["OpenAI"] = true }, UserLanguage.Hinglish, false), default)).IsAvailable);
        Assert.True((await r.Port.SaveSettingAsync(SettingKeys.UiLanguage, "hinglish", default)).IsAvailable);
        Assert.True((await r.Port.SaveSettingAsync(SettingKeys.SttModelPath, @"C:\models\whisper.bin", default)).IsAvailable);
        Assert.True((await r.Port.SaveSettingAsync(SettingKeys.EmbeddingsModelPath, @"C:\models\emb.onnx", default)).IsAvailable);

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var r2 = await OpenAsync(t);
        Assert.True((await r2.Port.LoadAsync(default)).Value!.ProvidersOn["OpenAI"]);
        var d = (await r2.Port.LoadDetailsAsync(default)).Value!;
        var o = d.Providers.First(p => p.Name == "OpenAI");
        Assert.Equal("gpt-custom", o.Model); Assert.Equal(2.5m, o.PriceInPerMillion); Assert.Equal(10m, o.PriceOutPerMillion);
        Assert.Equal(20m, d.MonthlyCap); Assert.Equal(0m, d.SpentThisMonth);
        Assert.Equal("hinglish", d.UiLanguageCode); Assert.Equal(@"C:\models\whisper.bin", d.SttModelPath); Assert.Equal(@"C:\models\emb.onnx", d.EmbeddingsModelPath);
    }

    [Fact]
    public async Task Owner_rules_are_surfaced_as_refusals_not_hidden()
    {
        using var t = new W4aTemp(); var r = await OpenAsync(t);
        Assert.True((await r.Port.SaveMonthlyCapAsync(5m, default)).IsAvailable);
        var on = await r.Port.SaveAsync(new ShellSettings(new Dictionary<string, bool> { ["OpenAI"] = true }, UserLanguage.Hinglish, false), default);
        Assert.False(on.IsAvailable); Assert.Contains("price", on.UnavailableReason);      // no price under a cap: refused in words
        var half = await r.Port.SaveProviderTermsAsync(new ProviderTerms("OpenAI", "m", 1m, null), default);
        Assert.False(half.IsAvailable);
        Assert.False((await r.Port.SaveSettingAsync("gateway.cap.monthly", "9", default)).IsAvailable);   // not a key the view may write
    }

    [Fact]
    public async Task Key_is_stored_encrypted_and_never_appears_in_results_state_or_on_disk()
    {
        using var t = new W4aTemp(); var r = await OpenAsync(t);
        var ok = await r.Port.SaveProviderKeyAsync("OpenAI", Secret(Sentinel), default);
        Assert.True(ok.IsAvailable); Assert.DoesNotContain(Sentinel, ok.ToString());
        Assert.True(r.G.Secrets.Has("openai_key"));
        var d = (await r.Port.LoadDetailsAsync(default)).Value!;
        Assert.True(d.Providers.First(p => p.Name == "OpenAI").KeySaved);
        Assert.False(d.Providers.First(p => p.Name == "Remote").KeySaved);
        Assert.DoesNotContain(Sentinel, d.ToString());
        foreach (var f in Directory.GetFiles(t.Dir, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".db-wal") || true))
        {
            try { Assert.DoesNotContain(Sentinel, File.ReadAllText(f)); } catch (IOException) { }
        }
        var bad = await r.Port.SaveProviderKeyAsync("Nope", Secret(Sentinel), default);
        Assert.False(bad.IsAvailable); Assert.DoesNotContain(Sentinel, bad.UnavailableReason);
        var empty = await r.Port.SaveProviderKeyAsync("OpenAI", new SecureString(), default);
        Assert.False(empty.IsAvailable);
    }

    [Fact]
    public async Task Level3_toggle_persists_and_ApplyAsync_grants_then_revokes_the_permission_manager()
    {
        using var t = new W4aTemp(); var r = await OpenAsync(t);
        Assert.False(r.Level3.AppliedForAll);
        Assert.True((await r.Port.SetLevel3Async(true, default)).IsAvailable);
        Assert.True(r.Level3.AppliedForAll); Assert.True(r.Perms.IsLevel3Configured("coding-agent"));
        Assert.True((await r.Port.LoadAsync(default)).Value!.Level3Enabled);
        Assert.True((await r.Port.SetLevel3Async(false, default)).IsAvailable);
        Assert.False(r.Level3.AppliedForAll); Assert.False(r.Perms.IsLevel3Configured("coding-agent"));
        Assert.False((await r.Port.LoadAsync(default)).Value!.Level3Enabled);
    }

    [Fact]
    public async Task Through_the_view_model_the_toggle_reaches_ApplyAsync_on_the_real_adapter()
    {
        using var t = new W4aTemp(); var r = await OpenAsync(t);
        var vm = new SettingsViewModel(r.Port, applyUiLanguage: _ => { });
        await vm.LoadAsync();
        vm.Level3Enabled = true; await Task.Delay(400);
        Assert.True(r.Level3.AppliedForAll);
        vm.Level3Enabled = false; await Task.Delay(400);
        Assert.False(r.Level3.AppliedForAll);
    }

    private sealed class FakeRuntime : IVaaniRuntime
    {
        public IReadOnlyList<UnavailableCapability> Unavailable { get; init; } = Array.Empty<UnavailableCapability>();
        public event Action<TranscriptEvent>? Transcript { add { } remove { } }
        public event Action<TurnView>? TurnCompleted { add { } remove { } }
        public event Action<WorkItemView>? WorkChanged { add { } remove { } }
        public event Action<AvatarEvent>? Avatar { add { } remove { } }
        public event Action<BrainStatus>? Status { add { } remove { } }
        public event Action<ConfirmRequest>? ConfirmRequested { add { } remove { } }
        public Task<TurnView> SubmitTextAsync(string text, System.Threading.CancellationToken ct = default, VAANI.Core.Models.LanguageCode? languageOverride = null) => throw new NotSupportedException();
        public bool StartListening() => false;
        public void StopListening() { }
        public void StopSpeech() { }
        public Task<VAANI.Security.EmergencyStopResult> StopAllAsync() => throw new NotSupportedException();
        public Task<bool> StopWorkAsync(string workId, System.Threading.CancellationToken ct = default) => Task.FromResult(false);
        public VAANI.Wiring.Models.ModelDelegates? Models => null;
        public void StopAll() { }
        public PresenceState Presence => PresenceState.Idle;
        public BrainStatus CurrentStatus => new("none", false, 0m, null, Array.Empty<string>());
        public IReadOnlyList<WorkItemView> WorkItems => Array.Empty<WorkItemView>();
        public bool TypedOnly => true;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Speech_status_comes_from_the_runtime_unavailable_list_and_the_voice_source()
    {
        using var t = new W4aTemp();
        var rt = new FakeRuntime { Unavailable = new UnavailableCapability[] { new("speech_to_text", "speech-to-text engine is not installed"), new("microphone", "microphone is not available") } };
        var r = await OpenAsync(t, rt, () => new[] { "Zira" });
        var s = (await r.Port.GetSpeechStatusAsync(default)).Value!;
        Assert.False(s.Engines.Single(e => e.Id == "speech_to_text").Available);
        Assert.Equal("speech-to-text engine is not installed", s.Engines.Single(e => e.Id == "speech_to_text").Reason);
        Assert.True(s.Engines.Single(e => e.Id == "text_to_speech").Available);
        Assert.False(s.Engines.Single(e => e.Id == "microphone").Available);
        Assert.Equal(new[] { "Zira" }, s.Voices);

        var none = await OpenAsync(t, rt, null);
        Assert.Contains("not connected", (await none.Port.GetSpeechStatusAsync(default)).Value!.VoicesNote);
        var throwing = await OpenAsync(t, rt, () => throw new InvalidOperationException("boom"));
        Assert.Contains("InvalidOperationException", (await throwing.Port.GetSpeechStatusAsync(default)).Value!.VoicesNote);
        var noRt = await OpenAsync(t, null, null);
        Assert.False((await noRt.Port.GetSpeechStatusAsync(default)).IsAvailable);
    }
}
