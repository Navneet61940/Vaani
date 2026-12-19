using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;

namespace VAANI.Shell.ViewModels;

public sealed class RibbonViewModel : ObservableBase
{
    private readonly IStatusPort _port;
    private readonly Action<Action> _post;
    private string _brain = UiText.Get("ribbon.brain.na"), _provider = UiText.Get("ribbon.provider.na"), _privacy = UiText.Get("ribbon.privacy.na"), _budget = "", _detail = "";
    private string _degraded = "", _stopResult = "";
    private bool _left, _stopProblem, _killAvailable, _killEngaged;

    private readonly Func<UiLanguage> _language;

    public RibbonViewModel(IStatusPort port, System.Windows.Input.ICommand stopAll, Action<Action>? post = null, Func<UiLanguage>? effectiveLanguage = null)
    {
        _port = port; _post = Poster(post); _language = effectiveLanguage ?? (() => UiText.Language);
        StopAllCommand = stopAll;
        ToggleKillSwitchCommand = new RelayCommand(() => _ = ToggleKillSwitchAsync(), () => _killAvailable);
        _port.StatusChanged += () => _post(() => _ = RefreshAsync());
    }

    public string BrainText { get => _brain; private set => Set(ref _brain, value); }
    public string ProviderText { get => _provider; private set => Set(ref _provider, value); }
    public string PrivacyText { get => _privacy; private set => Set(ref _privacy, value); }
    /// <summary>Tooltip words: why the status is unavailable, or the capabilities the runtime reports missing; empty when nothing is missing.</summary>
    public string UnavailableDetail { get => _detail; private set => Set(ref _detail, value); }
    public bool PrivacyLeftMachine { get => _left; private set => Set(ref _left, value); }
    public string BudgetText { get => _budget; private set => Set(ref _budget, value); }
    /// <summary>Degraded states in plain words (typing only, model failed ...); empty when nothing is degraded.</summary>
    public string DegradedText { get => _degraded; private set => Set(ref _degraded, value); }
    public System.Windows.Input.ICommand StopAllCommand { get; }

    // ---- E-STOP result (words: what stopped here, whether the server side was reached) ----
    public string StopResultText { get => _stopResult; private set => Set(ref _stopResult, value); }
    public bool StopResultIsProblem { get => _stopProblem; private set => Set(ref _stopProblem, value); }

    public void ShowStopOutcome(EStopOutcome o)
    {
        _post(() =>
        {
            StopResultText = o.SummaryIn(_language());
            StopResultIsProblem = !o.Done || !o.ServerReached;
            if (o.KillSwitchEngaged) { KillSwitchEngaged = true; }
        });
    }

    // ---- kill switch: red while engaged, one deliberate click to release ----
    public RelayCommand ToggleKillSwitchCommand { get; }
    public bool KillSwitchAvailable { get => _killAvailable; private set { if (Set(ref _killAvailable, value)) { ToggleKillSwitchCommand.RaiseCanExecuteChanged(); Raise(nameof(KillSwitchToolTip)); } } }
    public bool KillSwitchEngaged
    {
        get => _killEngaged;
        private set { if (Set(ref _killEngaged, value)) { Raise(nameof(KillSwitchLabel)); Raise(nameof(KillSwitchToolTip)); } }
    }
    public string KillSwitchLabel => _killEngaged ? RuntimeText.KillSwitchOn : RuntimeText.KillSwitchOff;
    public string KillSwitchToolTip => !_killAvailable ? RuntimeText.KillSwitchMissing : _killEngaged ? RuntimeText.KillSwitchTipOn : RuntimeText.KillSwitchTipOff;

    private async Task ToggleKillSwitchAsync()
    {
        var want = !_killEngaged;
        var r = await _port.SetKillSwitchAsync(want, CancellationToken.None).ConfigureAwait(false);
        _post(() =>
        {
            if (r.IsAvailable) { KillSwitchEngaged = want; StopResultText = ""; StopResultIsProblem = false; }
            else { StopResultText = r.UnavailableReason; StopResultIsProblem = true; }
        });
        await RefreshAsync().ConfigureAwait(false);
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        var r = await _port.GetStatusAsync(ct).ConfigureAwait(false);
        _post(() =>
        {
            if (!r.IsAvailable || r.Value is null)
            {
                // Short, plain words in the ribbon; the long reason is the tooltip. Never a spinner, never blank.
                BrainText = UiText.Get("ribbon.brain.na"); ProviderText = UiText.Get("ribbon.provider.na");
                PrivacyText = UiText.Get("ribbon.privacy.na"); PrivacyLeftMachine = false; BudgetText = ""; DegradedText = "";
                UnavailableDetail = r.UnavailableReason;
                KillSwitchAvailable = _port.KillSwitchAvailable; KillSwitchEngaged = _port.KillSwitchEngaged;
                return;
            }
            var s = r.Value;
            _lastSnapshot = s;
            UnavailableDetail = string.Join("\n", s.CapabilityNotes.Select(n => "not available yet: " + n));
            (BrainText, ProviderText) = BrainWords(s);
            PrivacyLeftMachine = s.LeftMachine;
            PrivacyText = UiText.Get(s.LeftMachine ? "ribbon.privacy.left" : "ribbon.privacy.local");
            BudgetText = s.BudgetText;
            DegradedText = string.Join("; ", s.DegradedLabels);
            KillSwitchAvailable = s.KillSwitchAvailable; KillSwitchEngaged = s.KillSwitchEngaged;
        });
    }

    // ---- why no brain answered: the chip names the reason class while the runtime says "none" ----
    private Func<string>? _brainReason;
    private StatusSnapshot? _lastSnapshot;

    /// <summary>The reason words for the brain chip while no brain has answered (null = the plain "none has answered yet"). Honest: shown only
    /// while the runtime's own status says no brain answered.</summary>
    public void SetBrainReason(Func<string>? text)
    {
        _post(() =>
        {
            _brainReason = text;
            if (_lastSnapshot is { } s) (BrainText, ProviderText) = BrainWords(s);
        });
    }

    /// <summary>True when the last status names a brain that really answered (not "none", rules or reflex).</summary>
    public bool OtherBrainAnswered => _lastSnapshot?.BrainName is { Length: > 0 } n && n is not ("none" or "rules" or "reflex");

    private (string brain, string provider) BrainWords(StatusSnapshot s)
    {
        var providerText = string.IsNullOrWhiteSpace(s.ProviderName) ? UiText.Get("ribbon.provider.off") : UiText.Format("ribbon.provider", s.ProviderName);
        var brain = s.BrainName switch
        {
            null or "" => UiText.Get(s.Brain == BrainKind.Self ? "ribbon.brain.self" : "ribbon.brain.big"),
            "none" => _brainReason?.Invoke() ?? RuntimeText.BrainNone,
            "rules" => RuntimeText.BrainRules,
            "reflex" => RuntimeText.BrainReflex,
            "selfbrain" => UiText.Get("ribbon.brain.self"),
            var n => RuntimeText.BrainBig(RuntimeText.ProviderDisplay(n)),
        };
        return (brain, providerText);
    }
}
