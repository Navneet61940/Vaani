using VAANI.Shell.Ports;

namespace VAANI.Shell.ViewModels;

/// <summary>
/// Hinglish / HI / EN chip = the person's language setting (owner decision 2026-12-13: no "Auto", Hinglish is the default). A click cycles
/// Hinglish -> Hindi -> English -> Hinglish. The language the engine answered in is kept only as information (<see cref="Detected"/>); it never
/// changes the chip, the label or the setting.
/// </summary>
public sealed class LanguageChipViewModel : ObservableBase
{
    private UserLanguage _override = UserLanguage.Hinglish;
    private UserLanguage? _detected;

    public LanguageChipViewModel() => CycleCommand = new RelayCommand(Cycle);
    public RelayCommand CycleCommand { get; }

    /// <summary>The person's language, handed to the engine with every request (always one of the three).</summary>
    public UserLanguage Override => _override;
    /// <summary>True always: the chip is the setting (kept for bindings that showed an override marker).</summary>
    public bool IsOverridden => true;
    /// <summary>The language of the last answer (information only; null = none yet).</summary>
    public UserLanguage? Detected => _detected;
    /// <summary>The chip text: the setting (Hinglish / HI / EN), never the detected language and never "Auto".</summary>
    public string Label => Name(_override);

    public void SetOverride(UserLanguage language)
    {
        if (!System.Enum.IsDefined(language)) language = UserLanguage.Hinglish;
        if (!Set(ref _override, language, nameof(Override))) return;
        Raise(nameof(Label));
        OverrideChanged?.Invoke(language);
    }

    /// <summary>Records the language the engine answered in (information only: the setting and the label stay).</summary>
    public void SetDetected(UserLanguage language) => Set(ref _detected, language, nameof(Detected));

    public event System.Action<UserLanguage>? OverrideChanged;

    public void Cycle() { SetOverride(Next(_override)); UserChose?.Invoke(_override); }

    /// <summary>Raised only when the PERSON clicks the chip (never when a stored setting or the engine moves it): the menus and labels follow the click (QA TC-LANG-01).</summary>
    public event System.Action<UserLanguage>? UserChose;

    /// <summary>Hinglish -> Hindi -> English -> Hinglish (exactly three states).</summary>
    public static UserLanguage Next(UserLanguage l) => l switch
    {
        UserLanguage.Hinglish => UserLanguage.Hindi,
        UserLanguage.Hindi => UserLanguage.English,
        _ => UserLanguage.Hinglish,
    };

    public static string Name(UserLanguage l) => l switch
    {
        UserLanguage.English => "EN",
        UserLanguage.Hindi => "HI",
        _ => "Hinglish",
    };
}
