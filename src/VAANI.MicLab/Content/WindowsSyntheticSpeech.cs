// Vaani Mic Lab - synthetic reference audio from an installed Windows voice (OneCore, then SAPI).
// SYNTHETIC: it proves the pipeline, not accuracy on a human voice.
using VAANI.MicLab.Core;
using VAANI.Native.Stt;
using VAANI.Native.Tts;

namespace VAANI.MicLab.Content;

public sealed class WindowsSyntheticSpeech : ISyntheticSpeech
{
    public const string InstallHint = "Install a voice: Windows Settings > Time & language > Speech > Manage voices > Add voices.";

    private readonly IVoiceCatalog _catalog;
    private readonly IReadOnlyList<ISpeechSynthEngine> _engines;

    public WindowsSyntheticSpeech() : this(new WindowsVoiceCatalog(), new ISpeechSynthEngine[] { new OneCoreEngine(), new SapiEngine() }) { }

    /// <summary>Test constructor: a voice catalog and the engines that can speak its voices (matched by <see cref="ISpeechSynthEngine.Kind"/>).</summary>
    public WindowsSyntheticSpeech(IVoiceCatalog catalog, IEnumerable<ISpeechSynthEngine> engines)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _engines = (engines ?? throw new ArgumentNullException(nameof(engines))).ToList();
    }

    /// <summary>Human-readable list of every installed voice (diagnostics). Probe failures are listed, never hidden.</summary>
    public static IReadOnlyList<string> InstalledVoices() => Describe(new WindowsVoiceCatalog().Probe());

    internal static IReadOnlyList<string> Describe(VoiceInventory inv)
    {
        var list = inv.Voices.Select(v => $"{v.Engine}: {v.DisplayName} [{v.LanguageTag}, {v.Gender}]").ToList();
        list.AddRange(inv.ProbeNotes);
        return list;
    }

    public async Task<SyntheticAudio> SynthesizeAsync(string text, LabLanguage language, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text)) return Fail("No text to speak.", "");
        VoiceInventory inv;
        try { inv = _catalog.Probe(); }
        catch (Exception ex) { return Fail("Could not list the installed Windows voices: " + ex.Message + " " + InstallHint, ""); }

        var (voice, why) = Pick(inv, language);
        if (voice is null) return Fail(why, "");

        var engine = _engines.FirstOrDefault(e => e.Kind == voice.Engine);
        if (engine is null) return Fail($"Voice '{voice.DisplayName}' needs the {voice.Engine} engine, which is not available.", voice.DisplayName);

        string label = $"{voice.DisplayName} ({voice.LanguageTag}, {voice.Engine})";
        try
        {
            var output = await engine.SynthesizeAsync(voice, text, 1.0, ct).ConfigureAwait(false);
            var floats = WavAudio.ToWhisperInput(output.Wav, out _);
            if (floats.Length == 0) return Fail($"Voice {label} produced no audio.", label);
            var pcm = new short[floats.Length];
            for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)Math.Clamp((int)Math.Round(floats[i] * 32767.0), -32768, 32767);
            return new SyntheticAudio(true, pcm, label + why, null);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return Fail($"Voice {label} failed to synthesise: {ex.Message}", label); }
    }

    /// <summary>Voice choice + an honest note (appended to the voice name) about what was substituted.</summary>
    private static (VoiceInfo? voice, string note) Pick(VoiceInventory inv, LabLanguage language)
    {
        static IEnumerable<VoiceInfo> OneCoreFirst(IEnumerable<VoiceInfo> v) => v.OrderBy(x => x.Engine == TtsEngineKind.OneCore ? 0 : 1);
        VoiceInfo? Hi() => OneCoreFirst(inv.Voices.Where(v => v.PrimaryLanguage == "hi")).FirstOrDefault();
        VoiceInfo? EnIn() => OneCoreFirst(inv.Voices.Where(v => v.LanguageTag.Equals("en-IN", StringComparison.OrdinalIgnoreCase))).FirstOrDefault();
        VoiceInfo? En()
        {
            foreach (var tag in new[] { "en-IN", "en-US", "en-GB" })
            {
                var hit = OneCoreFirst(inv.Voices.Where(v => v.LanguageTag.Equals(tag, StringComparison.OrdinalIgnoreCase))).FirstOrDefault();
                if (hit is not null) return hit;
            }
            return OneCoreFirst(inv.Voices.Where(v => v.PrimaryLanguage == "en")).FirstOrDefault();
        }

        switch (language)
        {
            case LabLanguage.Hindi:
            {
                var v = Hi();
                return v is not null ? (v, "") : (null, "No Hindi (hi-IN) Windows voice is installed, so Hindi reference speech cannot be synthesised. " + InstallHint + " Add 'Hindi' (Kalpana / Hemant / Swara).");
            }
            case LabLanguage.Hinglish:
            {
                var v = Hi();
                if (v is not null) return (v, " - Hinglish read by the Hindi voice");
                v = EnIn();
                if (v is not null) return (v, " - Hinglish read by the English (India) voice, no Hindi voice installed");
                return (null, "No Hindi (hi-IN) or English (India, en-IN) Windows voice is installed, so Hinglish reference speech cannot be synthesised. " + InstallHint);
            }
            case LabLanguage.English:
            {
                var v = En();
                return v is not null ? (v, "") : (null, "No English (en-*) Windows voice is installed, so English reference speech cannot be synthesised. " + InstallHint);
            }
            default:
                return (null, "Synthetic speech needs a concrete language (Hindi, Hinglish or English), not Auto.");
        }
    }

    private static SyntheticAudio Fail(string error, string voiceName) => new(false, Array.Empty<short>(), voiceName, error);
}
