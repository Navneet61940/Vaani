using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using VAANI.Shell.Ports;
using VAANI.Shell.Presence;
using VAANI.Shell.Theme;

namespace VAANI.Shell.ViewModels;

/// <summary>One choice in the hologram-quality box.</summary>
public sealed record AvatarQualityOption(AvatarQuality Value, string Label);

/// <summary>One choice in the avatar-style box (Photo portrait / 3D scan / Built-in).</summary>
public sealed record AvatarStyleOption(AvatarStyle Value, string Label);

/// <summary>One choice in the avatar-look box (Hologram smoke / Natural).</summary>
public sealed record AvatarLookOption(AvatarLook Value, string Label);
public sealed record AvatarFramingOption(AvatarCodeFraming Value, string Label);

/// <summary>
/// The avatar part of Settings and About: model path (browse / clear / apply), the loaded model's name, licence and attribution
/// (only what the model's own meta says), a typed failure when a file cannot be used, lip-sync timing (-125..+45 ms, default 0),
/// hologram quality and reduce motion. Persists through <see cref="ISettingsPort.SaveSettingAsync"/> and applies through
/// <see cref="IAvatarModelControl"/> when the presence hosts a renderer.
/// </summary>
public sealed class AvatarSettingsViewModel : ObservableBase, IDisposable
{
    private readonly ISettingsPort _port;
    private readonly Action<Action> _post;
    private IAvatarModelControl? _control;
    private string _path = "", _stored = "", _status = "", _latencyText = "0", _latencyStatus = "";
    private int _latency;
    private AvatarQuality _quality = AvatarQuality.Medium;
    private AvatarStyle _style = AvatarStyle.Auto;
    private AvatarLook _look = AvatarLook.Natural;
    private AvatarCodeFraming _framing = AvatarCodeFraming.Auto;
    private bool _reduce, _loading;
    private int _disposed;

    public AvatarSettingsViewModel(ISettingsPort port, Action<Action>? post = null)
    {
        _port = port ?? throw new ArgumentNullException(nameof(port));
        _post = Poster(post);
        BrowseCommand = new RelayCommand(Browse);
        ClearCommand = new RelayCommand(() => _ = ClearAsync());
        ApplyCommand = new RelayCommand(() => _ = ApplyModelAsync());
        UiText.LanguageChanged += OnLanguageChanged;
        Chooser = new AvatarChooserViewModel(this, post);
    }

    /// <summary>The avatar chooser (Settings > Look): the catalogue entries as cards with licence, availability and a Select button.</summary>
    public AvatarChooserViewModel Chooser { get; }

    /// <summary>The avatar.model.path value that is stored and applied (the text box <see cref="ModelPath"/> may hold an edit not applied yet).</summary>
    public string StoredModelPath { get => _stored; private set => Set(ref _stored, value ?? ""); }

    public IReadOnlyList<AvatarQualityOption> QualityOptions => new[]
    {
        new AvatarQualityOption(AvatarQuality.Low, UiText.Get("settings.avatar.quality.low")),
        new AvatarQualityOption(AvatarQuality.Medium, UiText.Get("settings.avatar.quality.medium")),
        new AvatarQualityOption(AvatarQuality.High, UiText.Get("settings.avatar.quality.high")),
    };

    public IReadOnlyList<AvatarStyleOption> StyleOptions => new[]
    {
        new AvatarStyleOption(AvatarStyle.Photo, UiText.Get("settings.avatar.style.photo")),
        new AvatarStyleOption(AvatarStyle.Scan3D, UiText.Get("settings.avatar.style.scan")),
        new AvatarStyleOption(AvatarStyle.BuiltIn, UiText.Get("settings.avatar.style.builtin")),
        new AvatarStyleOption(AvatarStyle.CodeHologram, UiText.Get("settings.avatar.style.code")),
    };

    public IReadOnlyList<AvatarLookOption> LookOptions => new[]
    {
        new AvatarLookOption(AvatarLook.Natural, UiText.Get("settings.avatar.look.natural")),
        new AvatarLookOption(AvatarLook.HologramSmoke, UiText.Get("settings.avatar.look.hologram")),
    };

    public IReadOnlyList<AvatarFramingOption> FramingOptions => new[]
    {
        new AvatarFramingOption(AvatarCodeFraming.Auto, UiText.Get("settings.avatar.framing.auto")),
        new AvatarFramingOption(AvatarCodeFraming.FullBody, UiText.Get("settings.avatar.framing.full")),
        new AvatarFramingOption(AvatarCodeFraming.Bust, UiText.Get("settings.avatar.framing.bust")),
    };

    public ICommand BrowseCommand { get; }
    public ICommand ClearCommand { get; }
    public ICommand ApplyCommand { get; }

    /// <summary>The view supplies the file picker (returns the chosen .vrm path, or null when cancelled). Tests supply a fake.</summary>
    public Func<string?>? BrowseFile { get; set; }

    /// <summary>Connects (or, with null, disconnects) the presence that shows the model. Safe to call once at start-up.</summary>
    public void Attach(IAvatarModelControl? control)
    {
        if (_control is not null) _control.InfoChanged -= OnInfoChanged;
        _control = control;
        if (control is not null) control.InfoChanged += OnInfoChanged;
        RaiseInfo();
    }

    // ---- editable values ----
    public string ModelPath { get => _path; set => Set(ref _path, value ?? ""); }
    public string ModelStatus { get => _status; private set => Set(ref _status, value); }

    /// <summary>Text box for the timing offset; an invalid entry keeps the last good value and says so in <see cref="LatencyStatus"/>.</summary>
    public string LatencyText
    {
        get => _latencyText;
        set
        {
            if (!Set(ref _latencyText, value ?? "")) return;
            if (!int.TryParse(_latencyText.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var ms)
                || ms < AvatarOptions.MinLatencyMs || ms > AvatarOptions.MaxLatencyMs)
            { LatencyStatus = UiText.Get("settings.avatar.latency.bad"); return; }
            LatencyStatus = "";
            LipSyncLatencyMs = ms;
        }
    }
    public string LatencyStatus { get => _latencyStatus; private set => Set(ref _latencyStatus, value); }

    public int LipSyncLatencyMs
    {
        get => _latency;
        set
        {
            var v = AvatarOptions.ClampLatency(value);
            if (!Set(ref _latency, v)) return;
            var text = v.ToString(CultureInfo.InvariantCulture);
            if (_latencyText != text) { _latencyText = text; Raise(nameof(LatencyText)); }
            OptionChanged(SettingKeys.AvatarLipSyncLatencyMs, text);
        }
    }

    public AvatarQuality Quality
    {
        get => _quality;
        set { if (Set(ref _quality, value)) OptionChanged(SettingKeys.AvatarHologramQuality, AvatarOptions.QualityCode(value)); }
    }

    /// <summary>The look of the head. A style that was never chosen is shown as Photo portrait (the default when a photo is installed).</summary>
    public AvatarStyle Style
    {
        get => _style == AvatarStyle.Auto ? AvatarStyle.Photo : _style;
        set
        {
            if (value == AvatarStyle.Auto) value = AvatarStyle.Photo;
            if (_style == value) return;
            _style = value; Raise(nameof(Style)); Raise(nameof(LookApplies)); Raise(nameof(LookNote)); Raise(nameof(FramingApplies)); Raise(nameof(FramingNote));
            OptionChanged(SettingKeys.AvatarStyle, AvatarOptions.StyleCode(value));
        }
    }

    /// <summary>How the photo portrait is drawn (Natural by default). Applies to the Photo portrait only.</summary>
    public AvatarLook Look
    {
        get => _look;
        set { if (_look == value) return; _look = value; Raise(nameof(Look)); OptionChanged(SettingKeys.AvatarLook, AvatarOptions.LookCode(value)); }
    }

    /// <summary>False when the chosen style is not the Photo portrait: the look only applies to the photo, so the box is disabled and the note is shown.</summary>
    public bool LookApplies => Style == AvatarStyle.Photo;

    /// <summary>Camera of the Code hologram (Auto by default). The box is only enabled for that style.</summary>
    public AvatarCodeFraming Framing
    {
        get => _framing;
        set { if (_framing == value) return; _framing = value; Raise(nameof(Framing)); OptionChanged(SettingKeys.AvatarFraming, AvatarOptions.FramingCode(value)); }
    }
    public bool FramingApplies => Style == AvatarStyle.CodeHologram;
    public string FramingNote => FramingApplies ? "" : UiText.Get("settings.avatar.framing.codeonly");
    public string LookNote => LookApplies ? "" : UiText.Get("settings.avatar.look.photoonly");

    public bool ReduceMotion
    {
        get => _reduce;
        set { if (Set(ref _reduce, value)) OptionChanged(SettingKeys.AvatarReduceMotion, value ? "on" : "off"); }
    }

    public AvatarOptions Options => new(_path.Trim(), _latency, _quality, _reduce, _style, _look, _framing);

    // ---- what is loaded (read only) ----
    public AvatarModelInfo Info => _control?.Current ?? AvatarModelInfo.ClayBust;
    public bool HasControl => _control is not null;
    public bool IsVrmLoaded => Info.IsVrm;
    public string LoadedText => Info.IsVrm ? UiText.Format("settings.avatar.model.loaded", Info.Name) : UiText.Get("settings.avatar.model.none");
    public string LicenceText => Info.IsVrm
        ? UiText.Format("settings.avatar.model.licence", (string.IsNullOrWhiteSpace(Info.Licence) ? UiText.Get("about.avatar.licence.unknown") : Info.Licence)
            + (string.IsNullOrWhiteSpace(Info.LicenceUrl) ? "" : " - " + Info.LicenceUrl))
        : "";
    public string AuthorText => Info.IsVrm && !string.IsNullOrWhiteSpace(Info.Authors) ? UiText.Format("settings.avatar.model.author", Info.Authors) : "";
    public string AttributionText => AvatarDiagnostics.Attribution(Info);
    public string FailureText => string.IsNullOrWhiteSpace(Info.Failure) ? "" : UiText.Format("settings.avatar.model.fail", Info.Failure!);
    public string AboutLine => AvatarDiagnostics.AboutLine(Info);
    public string DiagnosticsLine => AvatarDiagnostics.Line(Info);

    /// <summary>Applies the stored options (start-up load). Does not write them back.</summary>
    public void Seed(AvatarOptions o)
    {
        var was = _loading; _loading = true;
        try
        {
            ModelPath = o.ModelPath; StoredModelPath = o.ModelPath.Trim(); LipSyncLatencyMs = o.LipSyncLatencyMs; Quality = o.Quality; ReduceMotion = o.ReduceMotion; _style = o.Style; _look = o.Look; _framing = o.CodeFraming; Raise(nameof(Framing)); Raise(nameof(FramingApplies)); Raise(nameof(FramingNote)); Raise(nameof(Style)); Raise(nameof(Look)); Raise(nameof(LookApplies)); Raise(nameof(LookNote));
        }
        finally { _loading = was; }
        if (_control is not null)
        {
            _control.ApplyOptions(Options);
            _control.ApplyModelPath(o.ModelPath);
        }
        RaiseInfo();
    }

    private void Browse()
    {
        var picked = BrowseFile?.Invoke();
        if (string.IsNullOrWhiteSpace(picked)) return;
        ModelPath = picked!;
        _ = ApplyModelAsync();
    }

    /// <summary>Checks the path, stores it as avatar.model.path and loads it. A path that cannot be used is refused with the reason and not stored.</summary>
    public async Task ApplyModelAsync() => await ApplyPathAsync(_path).ConfigureAwait(false);

    /// <summary>
    /// The avatar chooser's Select: stores <paramref name="path"/> as avatar.model.path ("" = Vaani's default look) and applies it live when the
    /// presence hosts a renderer. Returns null on success, else the reason (bad file, store failed). The text box follows the choice.
    /// </summary>
    public Task<string?> SelectModelAsync(string path)
    {
        ModelPath = path ?? "";
        return ApplyPathAsync(ModelPath);
    }

    private async Task<string?> ApplyPathAsync(string raw)
    {
        var path = (raw ?? "").Trim().Trim('"');
        if (path.Length > 0)
        {
            var why = AvatarModelDiscovery.CheckFile(path);
            if (why is not null) { ModelStatus = UiText.Format("settings.avatar.model.bad", why); return why; }
        }
        var r = await _port.SaveSettingAsync(SettingKeys.AvatarModelPath, path, CancellationToken.None).ConfigureAwait(false);
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _post(() =>
        {
            if (Volatile.Read(ref _disposed) != 0) { done.TrySetResult("closed"); return; }
            if (!r.IsAvailable) { ModelStatus = UiText.Format("settings.saved.fail", r.UnavailableReason); done.TrySetResult(string.IsNullOrWhiteSpace(r.UnavailableReason) ? "not saved" : r.UnavailableReason); return; }
            ModelStatus = UiText.Get(path.Length == 0 ? "settings.avatar.model.cleared" : "settings.avatar.model.saved");
            StoredModelPath = path;
            _control?.ApplyModelPath(path);
            RaiseInfo();
            done.TrySetResult(null);
        });
        return await done.Task.ConfigureAwait(false);
    }

    public Task ClearAsync() { ModelPath = ""; return ApplyModelAsync(); }

    private void OptionChanged(string key, string value)
    {
        if (_loading) return;
        _control?.ApplyOptions(Options);
        _ = SaveAsync(key, value);
    }

    private async Task SaveAsync(string key, string value)
    {
        var r = await _port.SaveSettingAsync(key, value, CancellationToken.None).ConfigureAwait(false);
        if (!r.IsAvailable) _post(() => { if (Volatile.Read(ref _disposed) == 0) ModelStatus = UiText.Format("settings.saved.fail", r.UnavailableReason); });
    }

    private void OnInfoChanged() => _post(RaiseInfo);

    private void OnLanguageChanged()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        _post(() => { Raise(nameof(QualityOptions)); Raise(nameof(StyleOptions)); Raise(nameof(LookOptions)); Raise(nameof(LookNote)); Raise(nameof(FramingOptions)); Raise(nameof(FramingNote)); RaiseInfo(); });
    }

    private void RaiseInfo()
    {
        foreach (var n in new[] { nameof(Info), nameof(HasControl), nameof(IsVrmLoaded), nameof(LoadedText), nameof(LicenceText), nameof(AuthorText), nameof(AttributionText),
                     nameof(FailureText), nameof(AboutLine), nameof(DiagnosticsLine) }) Raise(n);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        UiText.LanguageChanged -= OnLanguageChanged;
        Chooser.Dispose();
        if (_control is not null) { _control.InfoChanged -= OnInfoChanged; _control = null; }
    }
}
