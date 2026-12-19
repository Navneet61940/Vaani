using System;
using System.Globalization;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;

namespace VAANI.Shell.ViewModels;

/// <summary>
/// One outside provider in Settings: the switch (default off), its model and prices, and whether a key is saved.
/// It never holds a key: the key box lives in the view, is handed to the port as a SecureString and is cleared at once.
/// </summary>
public sealed class ProviderSwitchViewModel : ObservableBase
{
    private bool _on;
    private readonly Action? _changed; private readonly string _note;
    private string _model = "", _priceIn = "", _priceOut = "", _keyStatus = "", _termsStatus = "";
    private bool _keySaved, _detailsKnown;
    private decimal? _pIn, _pOut;

    public ProviderSwitchViewModel(string name, bool isOn = false, string note = "", Action? changed = null)
    { Name = name; _on = isOn; _note = note; _changed = changed; }

    public string Name { get; }
    public string Note => _note.Length > 0 ? _note : UiText.Get("settings.provider.note");
    public bool IsOn { get => _on; set { if (Set(ref _on, value)) _changed?.Invoke(); } }

    /// <summary>Editable model id (text). Saved with <see cref="ProviderTerms"/>.</summary>
    public string Model { get => _model; set => Set(ref _model, value ?? ""); }
    public string PriceInText { get => _priceIn; set => Set(ref _priceIn, value ?? ""); }
    public string PriceOutText { get => _priceOut; set => Set(ref _priceOut, value ?? ""); }

    public bool KeySaved { get => _keySaved; private set { if (Set(ref _keySaved, value)) Raise(nameof(KeyStateText)); } }
    /// <summary>True once the stored terms have been read (before that no price claim is made).</summary>
    public bool DetailsKnown { get => _detailsKnown; private set { if (Set(ref _detailsKnown, value)) { Raise(nameof(PriceSummary)); Raise(nameof(KeyStateText)); } } }

    public string KeyStateText => !_detailsKnown ? "" : UiText.Get(_keySaved ? "settings.provider.key.set" : "settings.provider.key.unset");

    /// <summary>"Price per 1M tokens: in X / out Y", or the honest "price not set" sentence.</summary>
    public string PriceSummary => !_detailsKnown ? "" : _pIn is null || _pOut is null
        ? UiText.Get("settings.provider.price.unset")
        : UiText.Format("settings.provider.price", _pIn.Value.ToString("0.####", CultureInfo.InvariantCulture), _pOut.Value.ToString("0.####", CultureInfo.InvariantCulture));

    /// <summary>Result of the last key save: a status sentence, never the key.</summary>
    public string KeyStatus { get => _keyStatus; internal set => Set(ref _keyStatus, value ?? ""); }
    public string TermsStatus { get => _termsStatus; internal set => Set(ref _termsStatus, value ?? ""); }

    internal void ApplyDetail(ProviderDetail d)
    {
        _pIn = d.PriceInPerMillion; _pOut = d.PriceOutPerMillion;
        Model = d.Model ?? "";
        PriceInText = d.PriceInPerMillion?.ToString("0.####", CultureInfo.InvariantCulture) ?? "";
        PriceOutText = d.PriceOutPerMillion?.ToString("0.####", CultureInfo.InvariantCulture) ?? "";
        KeySaved = d.KeySaved; DetailsKnown = true;
        Raise(nameof(PriceSummary)); Raise(nameof(KeyStateText));
    }

    internal void MarkKeySaved() { KeySaved = true; Raise(nameof(KeyStateText)); }

    /// <summary>Re-reads language-dependent sentences after the UI language changed.</summary>
    internal void RefreshLanguage()
    {
        foreach (var n in new[] { nameof(PriceSummary), nameof(KeyStateText), nameof(Note), nameof(UseLabel), nameof(KeyLabel), nameof(ModelLabel), nameof(PriceInLabel), nameof(PriceOutLabel) }) Raise(n);
    }

    // accessible names (also the visible hints), localised and per provider
    public string UseLabel => UiText.Format("settings.provider.use", Name);
    public string KeyLabel => UiText.Format("settings.automation.key", Name);
    public string ModelLabel => UiText.Format("settings.automation.model", Name);
    public string PriceInLabel => UiText.Format("settings.automation.pricein", Name);
    public string PriceOutLabel => UiText.Format("settings.automation.priceout", Name);

    /// <summary>Longest model id the window accepts (real ids such as "meta-llama/Llama-3.3-70B-Instruct-Turbo-Free" are well below it).</summary>
    public const int MaxModelIdLength = 128;

    /// <summary>
    /// EXD-18: a model id is one printable token. Empty (no model chosen) is allowed; a line break, a control or zero-width character, a space or a
    /// lone surrogate is not, so the id can never smuggle a second line into a request body or an audit line. Surrounding blanks are trimmed first.
    /// </summary>
    public static bool IsValidModelId(string? model)
    {
        var m = model?.Trim() ?? "";
        if (m.Length == 0) return true;
        if (m.Length > MaxModelIdLength) return false;
        for (var i = 0; i < m.Length; i++)
        {
            var c = m[i];
            if (char.IsHighSurrogate(c)) { if (i + 1 >= m.Length || !char.IsLowSurrogate(m[i + 1])) return false; i++; continue; }
            switch (char.GetUnicodeCategory(c))
            {
                case UnicodeCategory.Control: case UnicodeCategory.Format: case UnicodeCategory.Surrogate: case UnicodeCategory.PrivateUse:
                case UnicodeCategory.OtherNotAssigned: case UnicodeCategory.LineSeparator: case UnicodeCategory.ParagraphSeparator: case UnicodeCategory.SpaceSeparator:
                    return false;
            }
        }
        return true;
    }

    internal bool TryReadTerms(out ProviderTerms terms)
    {
        terms = new ProviderTerms(Name, string.IsNullOrWhiteSpace(_model) ? null : _model.Trim(), null, null);
        if (!TryDec(_priceIn, out var pi) || !TryDec(_priceOut, out var po)) return false;
        terms = terms with { PriceInPerMillion = pi, PriceOutPerMillion = po };
        return true;
    }

    internal static bool TryDec(string text, out decimal? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (decimal.TryParse(text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) && d >= 0) { value = d; return true; }
        return false;
    }

    public override string ToString() => "ProviderSwitch " + Name + (_on ? " (on)" : " (off)");
}
