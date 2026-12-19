using VAANI.Core.Models;

namespace VAANI.Automation;

public enum ProactiveOperatingMode
{
    Silent,
    Assistive,
    Proactive
}

public sealed record ProactiveSuggestion(
    string SuggestionId,
    string Category, // DevError | UnfinishedTask | SystemHealth | ResearchUpdate
    string Title,
    string RecommendedAction,
    bool ShouldSpeakAlert,
    DateTimeOffset CreatedAtUtc);

/// <summary>
/// Stage 6 (Module G): Proactive Intelligence Engine.
/// Supports Silent (zero unsolicited prompts), Assistive (subtle HUD badge/suggestions),
/// and Proactive (spoken/HUD alerts with cooldown throttling to prevent repetitive interruptions).
/// </summary>
public sealed class ProactiveIntelligenceService
{
    private readonly object _sync = new();
    private readonly Dictionary<string, DateTimeOffset> _lastAlertBySignature = new(StringComparer.OrdinalIgnoreCase);
    private ProactiveOperatingMode _mode = ProactiveOperatingMode.Assistive;
    private int _cooldownSeconds = 120;

    public ProactiveOperatingMode Mode
    {
        get { lock (_sync) return _mode; }
        set { lock (_sync) _mode = value; }
    }

    public int CooldownSeconds
    {
        get { lock (_sync) return _cooldownSeconds; }
        set { lock (_sync) _cooldownSeconds = Math.Clamp(value, 5, 3600); }
    }

    public IReadOnlyList<ProactiveSuggestion> EvaluateSignals(
        IReadOnlyList<string>? detectedErrors = null,
        IReadOnlyList<FocusTask>? openFocusTasks = null,
        SystemTelemetrySnapshot? telemetry = null,
        string? newResearchTopic = null,
        DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        ProactiveOperatingMode mode;
        int cooldown;
        lock (_sync)
        {
            mode = _mode;
            cooldown = _cooldownSeconds;
        }

        if (mode == ProactiveOperatingMode.Silent)
        {
            return Array.Empty<ProactiveSuggestion>();
        }

        var suggestions = new List<ProactiveSuggestion>();
        bool speak = mode == ProactiveOperatingMode.Proactive;

        if (detectedErrors is { Count: > 0 })
        {
            var err = detectedErrors[0];
            if (TryClaimCooldown($"err:{err}", now, cooldown))
            {
                suggestions.Add(new ProactiveSuggestion(
                    Guid.NewGuid().ToString("D"),
                    "DevError",
                    $"Detected error: {err[..Math.Min(80, err.Length)]}",
                    "Open Coding Agent or run deterministic error classification & build check.",
                    speak,
                    now));
            }
        }

        if (telemetry is not null)
        {
            if (telemetry.CpuUsagePercent >= 90 || telemetry.RamUsagePercent >= 90 || telemetry.VramUsagePercent >= 92)
            {
                if (TryClaimCooldown("sys:high_pressure", now, cooldown))
                {
                    suggestions.Add(new ProactiveSuggestion(
                        Guid.NewGuid().ToString("D"),
                        "SystemHealth",
                        $"High resource pressure (CPU {telemetry.CpuUsagePercent:F0}%, RAM {telemetry.RamUsagePercent:F0}%, VRAM {telemetry.VramUsagePercent:F0}%).",
                        "Open System Watch to inspect top processes or switch to low-VRAM profile.",
                        speak,
                        now));
                }
            }
        }

        var unfinished = openFocusTasks?.Where(t => !t.IsDone).ToList();
        if (unfinished is { Count: > 0 } && TryClaimCooldown($"task:{unfinished[0].Id}", now, cooldown))
        {
            suggestions.Add(new ProactiveSuggestion(
                Guid.NewGuid().ToString("D"),
                "UnfinishedTask",
                $"Unfinished focus task: {unfinished[0].Title}",
                "Resume this task or enqueue a background workflow to make progress.",
                ShouldSpeakAlert: false, // Keep focus reminders non-intrusive
                now));
        }

        if (!string.IsNullOrWhiteSpace(newResearchTopic) && TryClaimCooldown($"res:{newResearchTopic}", now, cooldown))
        {
            suggestions.Add(new ProactiveSuggestion(
                Guid.NewGuid().ToString("D"),
                "ResearchUpdate",
                $"Relevant research update available for '{newResearchTopic}'.",
                "Open Project Research Workspace to run the 10-step research loop.",
                speak,
                now));
        }

        return suggestions;
    }

    private bool TryClaimCooldown(string signature, DateTimeOffset now, int cooldownSeconds)
    {
        lock (_sync)
        {
            if (_lastAlertBySignature.TryGetValue(signature, out var last) &&
                (now - last).TotalSeconds < cooldownSeconds)
            {
                return false;
            }
            _lastAlertBySignature[signature] = now;
            return true;
        }
    }
}
