using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Shell.Ports;

namespace VAANI.Tests.Avatar.Shell;

/// <summary>A scripted presence for the Settings tests: records what Settings applied and lets a test change what is "loaded".</summary>
internal sealed class FakeAvatarControl : IAvatarModelControl
{
    public AvatarModelInfo Current { get; set; } = AvatarModelInfo.ClayBust;
    public event Action? InfoChanged;
    public List<string> Paths { get; } = new();
    public List<AvatarOptions> Options { get; } = new();
    public Func<string, AvatarModelInfo>? OnPath { get; set; }
    public void ApplyModelPath(string path)
    {
        Paths.Add(path);
        if (OnPath is not null) Current = OnPath(path);
        InfoChanged?.Invoke();
    }
    public void ApplyOptions(AvatarOptions options) => Options.Add(options);
    public void Raise() => InfoChanged?.Invoke();

    public static AvatarModelInfo Seed(string? attribution = "Seed-san by VirtualCast, Inc., VRM Public License 1.0", string licence = "VRM Public License 1.0",
        bool visemes = true, string[]? gaps = null) =>
        new(AvatarShownKind.Vrm, "Seed-san", licence, attribution, "C:\\x\\Seed-san.vrm", null, gaps ?? Array.Empty<string>(), visemes, "Warp (test)");
}

/// <summary>Plain-settings port that keeps what was written (the avatar keys) and can refuse a write.</summary>
internal sealed class AvatarMemoryPort : ISettingsPort
{
    public IReadOnlyList<string> ProviderNames { get; } = Array.Empty<string>();
    public Dictionary<string, string> Plain { get; } = new();
    public string? Refuse { get; set; }
    public Task<PortResult<ShellSettings>> LoadAsync(CancellationToken ct) => Task.FromResult(PortResult<ShellSettings>.Ok(ShellSettings.Defaults(ProviderNames)));
    public Task<PortResult> SaveAsync(ShellSettings s, CancellationToken ct) => Task.FromResult(PortResult.Ok());
    public Task<PortResult<SettingsDetails>> LoadDetailsAsync(CancellationToken ct)
    {
        string G(string k) => Plain.TryGetValue(k, out var v) ? v : "";
        return Task.FromResult(PortResult<SettingsDetails>.Ok(new SettingsDetails(Array.Empty<ProviderDetail>(), null, 0, "", "", "")
        {
            Avatar = new AvatarOptions(G(SettingKeys.AvatarModelPath), AvatarOptions.ParseLatency(G(SettingKeys.AvatarLipSyncLatencyMs)),
                AvatarOptions.ParseQuality(G(SettingKeys.AvatarHologramQuality)), SettingKeys.ParseOn(G(SettingKeys.AvatarReduceMotion))),
        }));
    }
    public Task<PortResult> SaveSettingAsync(string key, string value, CancellationToken ct)
    {
        if (Refuse is not null) return Task.FromResult(new PortResult(false, Refuse));
        Plain[key] = value; return Task.FromResult(PortResult.Ok());
    }
}
