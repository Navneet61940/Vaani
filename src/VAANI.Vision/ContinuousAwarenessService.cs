using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using VAANI.Core.Models;
using VAANI.Security;

namespace VAANI.Vision;

public sealed record AwarenessTickResult(
    bool Captured,
    bool MeaningfulChangeDetected,
    bool ShouldInvokeVisionLlm,
    bool ExcludedAppBlocked,
    string AppName,
    string WindowTitle,
    string? DetectedWorkspace,
    IReadOnlyList<string> DetectedErrors,
    string Reason,
    DateTimeOffset CapturedAtUtc);

public sealed record ContinuousAwarenessStatus(
    bool IsOptedIn,
    bool IsPaused,
    bool IsActivelyCapturing,
    string? LastAppName,
    string? LastWindowTitle,
    string? LastWorkspace,
    string? LastTaskSummary,
    IReadOnlyList<string> ExcludedApps,
    int VisionCallsTriggered,
    int FramesSkippedByDiffGate);

/// <summary>
/// Stage 2 (Module B): Optional Continuous Desktop Awareness Service.
/// Uses lightweight Win32/UIA inspection + content/frame-diff gating so Vision LLM calls
/// trigger ONLY on meaningful screen changes. Enforces explicit opt-in, Pause/Resume,
/// Kill-Switch, and per-application privacy exclusions (banking/password managers).
/// </summary>
public sealed partial class ContinuousAwarenessService
{
    private static readonly string[] DefaultExcludedApps =
    [
        "1password", "bitwarden", "keepass", "lastpass", "dashlane",
        "credential", "bank", "netbanking", "hdfc", "icici", "sbi", "paytm"
    ];

    [GeneratedRegex(@"(?:error\s+(?:CS|TS|MSB|LNK)\d{3,5}[^\r\n]*|Traceback\s+\(most recent call last\)[^\r\n]*|(?:SyntaxError|ModuleNotFoundError|NullReferenceException|InvalidOperationException):[^\r\n]*|Command exited with code [1-9]\d*)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex ErrorPatternRegex();

    [GeneratedRegex(@"(?:[A-Za-z]:\\(?:[^\s\\/:*?""<>|]+\\)*[^\s\\/:*?""<>|]+)", RegexOptions.Compiled)]
    private static partial Regex WorkspacePathRegex();

    private readonly IScreenAwarenessEngine _screenEngine;
    private readonly PermissionManager _permissions;
    private readonly object _sync = new();
    private readonly HashSet<string> _excludedApps = new(DefaultExcludedApps, StringComparer.OrdinalIgnoreCase);

    private bool _isOptedIn;
    private bool _isPaused;
    private string? _lastContentHash;
    private double _lastFrameSignature;
    private string? _lastAppName;
    private string? _lastWindowTitle;
    private string? _lastWorkspace;
    private string? _lastTaskSummary;
    private int _visionCallsTriggered;
    private int _framesSkippedByDiffGate;

    public ContinuousAwarenessService(IScreenAwarenessEngine screenEngine, PermissionManager permissions)
    {
        _screenEngine = screenEngine;
        _permissions = permissions;
    }

    public void SetOptIn(bool enabled)
    {
        lock (_sync)
        {
            _isOptedIn = enabled;
            if (!enabled) _isPaused = false;
        }
    }

    public void Pause() { lock (_sync) _isPaused = true; }
    public void Resume() { lock (_sync) _isPaused = false; }

    public void SetExcludedApps(IEnumerable<string> apps)
    {
        lock (_sync)
        {
            _excludedApps.Clear();
            foreach (var a in DefaultExcludedApps) _excludedApps.Add(a);
            foreach (var a in apps)
            {
                if (!string.IsNullOrWhiteSpace(a)) _excludedApps.Add(a.Trim());
            }
        }
    }

    public bool IsExcluded(string appName, string windowTitle)
    {
        var combined = $"{appName} {windowTitle}";
        lock (_sync)
        {
            return _excludedApps.Any(ex => combined.Contains(ex, StringComparison.OrdinalIgnoreCase));
        }
    }

    public ContinuousAwarenessStatus GetStatus()
    {
        lock (_sync)
        {
            return new ContinuousAwarenessStatus(
                _isOptedIn,
                _isPaused,
                _isOptedIn && !_isPaused && !_permissions.IsKillSwitchEngaged,
                _lastAppName,
                _lastWindowTitle,
                _lastWorkspace,
                _lastTaskSummary,
                _excludedApps.OrderBy(x => x).ToList(),
                _visionCallsTriggered,
                _framesSkippedByDiffGate);
        }
    }

    public void RestoreLastTaskSummary(string? summary)
    {
        lock (_sync) _lastTaskSummary = summary;
    }

    public async Task<AwarenessTickResult> PollActiveWindowAsync(double? optionalFrameDiffScore = null, CancellationToken ct = default)
    {
        bool optedIn, paused;
        lock (_sync) { optedIn = _isOptedIn; paused = _isPaused; }

        if (!optedIn || paused || _permissions.IsKillSwitchEngaged)
        {
            return new AwarenessTickResult(
                false, false, false, false, "", "", null, Array.Empty<string>(),
                !optedIn ? "Continuous awareness is opted out." : paused ? "Continuous awareness is paused." : "Blocked by Kill-Switch.",
                DateTimeOffset.UtcNow);
        }

        var cap = await _screenEngine.CapturePermittedAsync(ScreenCaptureScope.ActiveWindow, ct).ConfigureAwait(false);
        var windowTitle = cap.ActiveWindowTitle ?? string.Empty;
        var extracted = cap.ExtractedText ?? string.Empty;
        var appName = ExtractProcessName(extracted, windowTitle);
        if (!cap.Permitted)
        {
            return new AwarenessTickResult(false, false, false, false, appName, windowTitle, null, Array.Empty<string>(), string.IsNullOrWhiteSpace(extracted) ? "Screen capture denied." : extracted, DateTimeOffset.UtcNow);
        }

        return EvaluateSnapshot(appName, windowTitle, extracted, optionalFrameDiffScore);
    }

    private static string ExtractProcessName(string extractedText, string fallbackTitle)
    {
        if (!string.IsNullOrWhiteSpace(extractedText))
        {
            foreach (var line in extractedText.Split('\n'))
            {
                var trimmed = line.Trim();
                if (trimmed.StartsWith("Process:", StringComparison.OrdinalIgnoreCase))
                {
                    var rest = trimmed["Process:".Length..].Trim();
                    var pipeIdx = rest.IndexOf('|');
                    var proc = (pipeIdx >= 0 ? rest[..pipeIdx] : rest).Trim();
                    if (!string.IsNullOrWhiteSpace(proc)) return proc;
                }
            }
        }
        return string.IsNullOrWhiteSpace(fallbackTitle) ? "unknown" : fallbackTitle;
    }

    /// <summary>
    /// Deterministic evaluation of a captured UIA/screen snapshot with exclusion filtering,
    /// content-hash + frame-diff gating, workspace detection, and IDE/terminal error extraction.
    /// </summary>
    public AwarenessTickResult EvaluateSnapshot(string appName, string windowTitle, string extractedText, double? frameDiffScore = null)
    {
        bool optedIn, paused;
        lock (_sync) { optedIn = _isOptedIn; paused = _isPaused; }

        if (!optedIn || paused || _permissions.IsKillSwitchEngaged)
        {
            return new AwarenessTickResult(false, false, false, false, appName, windowTitle, null, Array.Empty<string>(), "Inactive or paused.", DateTimeOffset.UtcNow);
        }

        if (IsExcluded(appName, windowTitle))
        {
            return new AwarenessTickResult(
                false, false, false, ExcludedAppBlocked: true, appName, windowTitle, null, Array.Empty<string>(),
                $"Skipped excluded privacy-sensitive app/window ('{appName}').", DateTimeOffset.UtcNow);
        }

        var normalized = $"{appName}|{windowTitle}|{extractedText}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
        var errors = ExtractErrors(extractedText);
        var workspace = DetectWorkspace(windowTitle, extractedText);

        bool meaningfulChange;
        lock (_sync)
        {
            bool hashChanged = !string.Equals(_lastContentHash, hash, StringComparison.Ordinal);
            bool visualDiffHigh = frameDiffScore.HasValue && Math.Abs(frameDiffScore.Value - _lastFrameSignature) >= 0.12;
            meaningfulChange = hashChanged || visualDiffHigh || errors.Count > 0;

            _lastAppName = appName;
            _lastWindowTitle = windowTitle;
            if (!string.IsNullOrWhiteSpace(workspace)) _lastWorkspace = workspace;

            if (meaningfulChange)
            {
                _lastContentHash = hash;
                if (frameDiffScore.HasValue) _lastFrameSignature = frameDiffScore.Value;
                _visionCallsTriggered++;
                _lastTaskSummary = errors.Count > 0
                    ? $"Debugging in {appName} ({windowTitle}): {errors[0]}"
                    : $"Working in {appName}: {windowTitle}";
            }
            else
            {
                _framesSkippedByDiffGate++;
            }
        }

        return new AwarenessTickResult(
            Captured: true,
            MeaningfulChangeDetected: meaningfulChange,
            ShouldInvokeVisionLlm: meaningfulChange,
            ExcludedAppBlocked: false,
            AppName: appName,
            WindowTitle: windowTitle,
            DetectedWorkspace: workspace,
            DetectedErrors: errors,
            Reason: meaningfulChange ? "Meaningful screen/context change detected." : "No meaningful change; Vision LLM call skipped by diff gate.",
            CapturedAtUtc: DateTimeOffset.UtcNow);
    }

    public static IReadOnlyList<string> ExtractErrors(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<string>();
        return ErrorPatternRegex().Matches(text)
            .Select(m => m.Value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();
    }

    public static string? DetectWorkspace(string windowTitle, string text)
    {
        var m = WorkspacePathRegex().Match($"{windowTitle} {text}");
        return m.Success ? m.Value : null;
    }
}
