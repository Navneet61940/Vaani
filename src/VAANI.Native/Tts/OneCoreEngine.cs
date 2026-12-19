using System.IO;
using System.Globalization;
using Windows.Media.Core;
using Windows.Media.SpeechSynthesis;

namespace VAANI.Native.Tts;

/// <summary>Windows.Media.SpeechSynthesis (OneCore). Word/sentence boundaries come from the engine.</summary>
public sealed class OneCoreEngine : ISpeechSynthEngine
{
    public TtsEngineKind Kind => TtsEngineKind.OneCore;

    public static IEnumerable<VoiceInfo> ListVoices() =>
        SpeechSynthesizer.AllVoices.Select(v => new VoiceInfo(TtsEngineKind.OneCore, v.Id, v.DisplayName, v.Language,
            v.Gender.ToString()));

    public async Task<SynthOutput> SynthesizeAsync(VoiceInfo voice, string text, double rate, CancellationToken ct)
    {
        var native = SpeechSynthesizer.AllVoices.FirstOrDefault(v => v.Id == voice.Id)
            ?? throw new InvalidOperationException($"OneCore voice not found: {voice.DisplayName}");
        using var synth = new SpeechSynthesizer { Voice = native };
        synth.Options.SpeakingRate = Math.Clamp(rate, 0.5, 6.0);
        synth.Options.IncludeWordBoundaryMetadata = true;
        synth.Options.IncludeSentenceBoundaryMetadata = true;
        using var stream = await synth.SynthesizeTextToStreamAsync(text).AsTask(ct).ConfigureAwait(false);
        var bounds = new List<TtsTimingEvent>();
        foreach (var track in stream.TimedMetadataTracks)
        {
            foreach (var cue in track.Cues)
            {
                if (cue is SpeechCue sc)
                {
                    bool sentence = string.Equals(track.Label, "SpeechSentence", StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(track.Id, "SpeechSentence", StringComparison.OrdinalIgnoreCase);
                    bounds.Add(new TtsTimingEvent(sentence ? TtsTimingKind.SentenceBoundary : TtsTimingKind.WordBoundary,
                        sc.Text ?? "", 1f, sc.StartTime.TotalSeconds, sc.Duration.TotalSeconds));
                }
            }
        }
        var ms = new MemoryStream();
        await stream.AsStreamForRead().CopyToAsync(ms, ct).ConfigureAwait(false);
        return new SynthOutput(ms.ToArray(), bounds.OrderBy(b => b.TimeSeconds).ToList());
    }
}
