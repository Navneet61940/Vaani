using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;
using VAANI.Wiring.Models;

namespace VAANI.Shell.ViewModels;

/// <summary>One button of a system note ([Turn on], [Not now], [Run Connection check] ...). Primary = the filled button.</summary>
public sealed class NoteActionViewModel
{
    public NoteActionViewModel(string id, string label, Action run, bool primary = false)
    {
        Id = id; Label = label; IsPrimary = primary;
        Command = new RelayCommand(run ?? throw new ArgumentNullException(nameof(run)));
    }

    /// <summary>Stable id for tests and automation ("turn_on", "not_now", "check", "signin", "hosting", "settings", "diagnostics", "yes").</summary>
    public string Id { get; }
    public string Label { get; }
    public bool IsPrimary { get; }
    public RelayCommand Command { get; }
}

/// <summary>What the button of a "no brain answered" note does. Implemented by <see cref="MainViewModel"/>: the note never changes a setting by itself.</summary>
public interface IBrainNoteActions
{
    /// <summary>Opens Settings (the Brain section with the provider keys and models, and the Diagnostics card with Export diagnostics, are there).</summary>
    void OpenSettings();
}

/// <summary>The words of the note and of the ribbon chip for a <see cref="BrainUnavailable"/> (UiTextBrain.cs keys, EN / HI / Hinglish).</summary>
public static class BrainNoteText
{
    public static UiLanguage LanguageOf(UserLanguage? l) => l switch
    {
        UserLanguage.English => UiLanguage.English,
        UserLanguage.Hindi => UiLanguage.Hindi,
        UserLanguage.Hinglish => UiLanguage.Hinglish,
        _ => UiText.Language,
    };

    /// <summary>The whole note: the real reason, then the exact fix.</summary>
    public static string Note(BrainUnavailable r, UiLanguage lang)
    {
        ArgumentNullException.ThrowIfNull(r);
        string G(string key) => UiText.Get(key, lang);
        switch (r.Class)
        {
            case BrainReasonClass.BrainFailed when r.Failure == BrainFailureKind.BadResponse:
                // 2026-12-15 (examiner): the brain WAS reached and answered; its answer could not be used even after one more try. Not a connection problem,
                // so the note never sends the person to the Connection check
                return UiText.Format("brain.reason.unusable", lang, Failure(r, lang)) + " " + G(r.Shape is "empty" ? "brain.fix.reasoning" : "brain.fix.rephrase");
            case BrainReasonClass.BrainFailed:
            {
                var failure = Failure(r, lang);
                var provider = ProviderName(r.ProviderId);
                var text = provider is null ? UiText.Format("brain.reason.failed", lang, failure) : UiText.Format("brain.reason.failed.named", lang, provider, failure);
                return text + " " + G("brain.fix.settings");
            }
            case BrainReasonClass.NoProvider:
                return G("brain.reason.none");
            default:
                return G("brain.reason.unknown");
        }
    }

    /// <summary>The typed failure in words (HTTP status class with the number when it is known).</summary>
    public static string Failure(BrainUnavailable r, UiLanguage lang) => r.Failure switch
    {
        BrainFailureKind.ServerError => r.HttpStatus is { } s ? UiText.Format("brain.fail.http_5xx", lang, s) : UiText.Get("brain.fail.http_5xx.nostatus", lang),
        BrainFailureKind.ClientError => r.HttpStatus is { } c ? UiText.Format("brain.fail.http_4xx", lang, c) : UiText.Get("brain.fail.http_4xx.nostatus", lang),
        BrainFailureKind.None => UiText.Get("brain.fail.other", lang),
        BrainFailureKind.BadResponse when !string.IsNullOrWhiteSpace(r.Shape) => UiText.Format("brain.fail.bad_format", lang, r.Shape!),
        _ => UiText.Has("brain.fail." + r.FailureCode) ? UiText.Get("brain.fail." + r.FailureCode, lang) : UiText.Get("brain.fail.other", lang),
    };

    /// <summary>The ribbon chip  in the display language.</summary>
    public static string Chip(BrainUnavailable r)
    {
        ArgumentNullException.ThrowIfNull(r);
        return r.Class switch
        {
            BrainReasonClass.BrainFailed => UiText.Format("brain.chip.failed", UiText.Get(UiText.Has("brain.short." + r.FailureCode) ? "brain.short." + r.FailureCode : "brain.short.other")),
            BrainReasonClass.NoProvider => UiText.Get("brain.chip.none"),
            _ => UiText.Get("brain.chip.unknown"),
        };
    }

    /// <summary>Display name of a provider id; null when unknown (the note then does not name one).</summary>
    public static string? ProviderName(string? id) => id switch
    {
        null or "" or "none" => null,
        VAANI.Brain.SelfBrain.SelfBrainNames.ProviderId => "Vaani (on this PC)",
        _ => RuntimeText.ProviderDisplay(id),
    };

}

/// <summary>Rate limit: the same reason code is shown at most once per <see cref="Window"/> (default 60 s) on an injectable clock.</summary>
public sealed class BrainNoteGate
{
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromSeconds(60);
    private readonly TimeProvider _time;
    private readonly Dictionary<string, DateTimeOffset> _shown = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public BrainNoteGate(TimeProvider? time = null, TimeSpan? window = null) { _time = time ?? TimeProvider.System; Window = window ?? DefaultWindow; }

    public TimeSpan Window { get; }

    /// <summary>True (and remembered) when <paramref name="code"/> was not shown within the window.</summary>
    public bool Allow(string code)
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            if (_shown.TryGetValue(code, out var at) && now - at < Window) return false;
            _shown[code] = now;
            return true;
        }
    }
}
