using System.Linq;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace VAANI.Shell.Ports;

public enum BrainKind { Self, Big }

/// <summary>
/// What the ribbon shows. The positional members are the original contract; the init-only members carry what the real runtime reports
/// (which brain answered, plain degraded labels, capability gaps, kill switch) and default to "nothing extra".
/// </summary>
public sealed record StatusSnapshot(BrainKind Brain, string? ProviderName, bool LeftMachine, string BudgetText, bool EStopEngaged)
{
    /// <summary>The runtime's brain id: selfbrain, openrouter, openai, claude, gemini, rules, reflex or none (null = not reported).</summary>
    public string? BrainName { get; init; }
    /// <summary>Degraded states in plain words (typing only, model failed, ...). Empty = nothing degraded.</summary>
    public IReadOnlyList<string> DegradedLabels { get; init; } = Array.Empty<string>();
    /// <summary>Capabilities the runtime itself reports as missing, each in plain words (tooltip text).</summary>
    public IReadOnlyList<string> CapabilityNotes { get; init; } = Array.Empty<string>();
    public bool KillSwitchAvailable { get; init; }
    public bool KillSwitchEngaged { get; init; }
}

/// <summary>Result of one E-STOP click / hotkey / stop order, in words: what stopped on this computer, whether the server side was reached.</summary>
public sealed record EStopTexts(string Client, string Server, string Kill);

public sealed record EStopOutcome(bool Done, string ClientText, string ServerText, string KillSwitchText = "", bool ServerReached = false, bool KillSwitchEngaged = false)
{
    /// <summary>Builds the three texts in another language (EXC-02: the result is shown in the user's language). Null = only the texts above exist.</summary>
    public Func<Theme.UiLanguage, EStopTexts>? Localizer { get; init; }

    public string Summary => string.Join(" ", new[] { ClientText, ServerText, KillSwitchText }.Where(s => !string.IsNullOrWhiteSpace(s)));

    public string SummaryIn(Theme.UiLanguage language)
    {
        if (Localizer is null) return Summary;
        var t = Localizer(language);
        return string.Join(" ", new[] { t.Client, t.Server, t.Kill }.Where(x => !string.IsNullOrWhiteSpace(x)));
    }
}

public interface IStatusPort
{
    Task<PortResult<StatusSnapshot>> GetStatusAsync(CancellationToken ct);
    Task<PortResult> EngageEStopAsync(CancellationToken ct);
    event Action? StatusChanged;

    /// <summary>True when <see cref="EmergencyStopAsync"/> already stops work, speech and listening itself (the shell then does not repeat those calls).</summary>
    bool StopCoversWorkAndSpeech => false;

    /// <summary>The full E-STOP with a result in words. The default wraps <see cref="EngageEStopAsync"/>.</summary>
    async Task<EStopOutcome> EmergencyStopAsync(CancellationToken ct)
    {
        var r = await EngageEStopAsync(ct).ConfigureAwait(false);
        return r.IsAvailable
            ? new EStopOutcome(true, "Stop order sent.", "")
            : new EStopOutcome(false, r.UnavailableReason, "");
    }

    bool KillSwitchAvailable => false;
    bool KillSwitchEngaged => false;
    /// <summary>Engage or release the kill switch (blocks every action until released).</summary>
    Task<PortResult> SetKillSwitchAsync(bool engaged, CancellationToken ct) =>
        Task.FromResult(PortResult.Unavailable("the kill switch is not connected yet"));
}
