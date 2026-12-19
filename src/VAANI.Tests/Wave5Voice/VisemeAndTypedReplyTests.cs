using VAANI.App.Interact;
using VAANI.Core.Models;
using VAANI.Native.Tts;
using VAANI.Wiring.Actions;
using VAANI.Wiring.Voice;
using Xunit;

namespace VAANI.Tests.Wave5Voice;

public class VisemeOutputTests
{
    private sealed class Cat : IVoiceCatalog
    {
        public VoiceInventory Probe() => new(new[] { new VoiceInfo(TtsEngineKind.OneCore, "id", "Fake", "en-US", "Female") });
    }

    private sealed class Eng(byte[] wav, IReadOnlyList<TtsTimingEvent> bounds) : ISpeechSynthEngine
    {
        public TtsEngineKind Kind => TtsEngineKind.OneCore;
        public Task<SynthOutput> SynthesizeAsync(VoiceInfo voice, string text, double rate, CancellationToken ct) => Task.FromResult(new SynthOutput(wav, bounds));
    }

    private sealed class Player : IWavPlayer
    {
        public double Seconds;
        public Task<PlayResult> PlayAsync(byte[] wav, double volume, Action<double>? onPosition, CancellationToken ct)
        {
            for (double t = 0; t <= Seconds; t += 0.02) onPosition?.Invoke(t);
            return Task.FromResult(new PlayResult(PlayEnd.Finished, null));
        }
        public void Stop() { }
    }

    private static byte[] Wav(int rate, short[] s)
    {
        using var ms = new MemoryStream(); using var w = new BinaryWriter(ms);
        int data = s.Length * 2;
        w.Write("RIFF"u8.ToArray()); w.Write(36 + data); w.Write("WAVE"u8.ToArray()); w.Write("fmt "u8.ToArray());
        w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8.ToArray()); w.Write(data); foreach (var x in s) w.Write(x);
        w.Flush(); return ms.ToArray();
    }

    private static WindowsVoiceOutputWithVisemes Make(out Player player)
    {
        int rate = 16000; var s = new short[rate];
        for (int i = rate / 2; i < rate; i++) s[i] = (short)(20000 * Math.Sin(2 * Math.PI * 220 * i / rate));
        var bounds = new[] { new TtsTimingEvent(TtsTimingKind.WordBoundary, "hello", 1f, 0.1, 0.2), new TtsTimingEvent(TtsTimingKind.SentenceBoundary, "hello world", 1f, 0.1, 0.9) };
        player = new Player { Seconds = 1.0 };
        return new WindowsVoiceOutputWithVisemes(new WindowsVoiceOutput(new Cat(), new[] { new Eng(Wav(rate, s), bounds) }, player));
    }

    [Fact]
    public async Task Emits_envelope_and_word_boundaries_but_never_a_viseme()
    {
        var o = Make(out _);
        var env = new List<float>(); var words = new List<WordTiming>(); int visemes = 0;
        o.Envelope += env.Add; o.WordBoundary += words.Add; o.Viseme += _ => visemes++;
        Assert.True(await o.SpeakAsync("hello world", new VoiceSpeakOptions(Language: LanguageCode.English)));
        Assert.NotEmpty(env);
        Assert.Contains(env, w => w > 0.9f);
        Assert.Equal(0f, env[2]);
        Assert.Single(words); Assert.Equal("hello", words[0].Word);
        Assert.Equal(0, visemes);
        Assert.Contains("envelope", o.Inner.LastResult!.TimingKinds);
        Assert.DoesNotContain("viseme", o.Inner.LastResult.TimingKinds);
    }

    [Fact]
    public async Task Faulty_subscriber_does_not_stop_speech()
    {
        var o = Make(out _);
        o.Envelope += _ => throw new InvalidOperationException("boom");
        Assert.True(await o.SpeakAsync("hello", new VoiceSpeakOptions(Language: LanguageCode.English)));
    }

    [Fact]
    public async Task Voice_missing_is_an_honest_false_not_a_fake()
    {
        var inner = new WindowsVoiceOutput(new Cat(), new[] { new Eng(Array.Empty<byte>(), Array.Empty<TtsTimingEvent>()) }, new Player());
        var o = new WindowsVoiceOutputWithVisemes(inner);
        Assert.False(await o.SpeakAsync("नमस्ते", new VoiceSpeakOptions(Language: LanguageCode.Hindi)));
        Assert.Equal(SpeakOutcome.VoiceNotInstalled, inner.LastResult!.Outcome);
    }
}

public class TypedReplyTests
{
    private sealed class V : IVoiceOutput
    {
        public List<(string Text, LanguageCode Lang)> Spoken = new(); public bool Result = true; public bool Throw;
        public Task<bool> SpeakAsync(string text, VoiceSpeakOptions o, CancellationToken ct = default)
        { if (Throw) throw new InvalidOperationException("engine down"); Spoken.Add((text, o.Language)); return Task.FromResult(Result); }
        public void Stop() { }
    }

    [Fact]
    public async Task Default_is_off_and_nothing_is_spoken()
    {
        var v = new V(); var s = new TypedReplySpeaker(v);
        Assert.Equal(TypedSpeakStatus.Disabled, (await s.SpeakAsync("hi", LanguageCode.English)).Status);
        Assert.Empty(v.Spoken);
    }

    [Theory]
    [InlineData(LanguageCode.English, "It is done.")]
    [InlineData(LanguageCode.Hindi, "काम हो गया।")]
    [InlineData(LanguageCode.Hinglish, "Kaam ho gaya.")]
    public async Task Enabled_speaks_in_the_reply_language(LanguageCode lang, string text)
    {
        var v = new V(); var s = new TypedReplySpeaker(v, () => true);
        Assert.Equal(TypedSpeakStatus.Spoken, (await s.SpeakAsync(text, lang)).Status);
        Assert.Equal((text, lang), v.Spoken.Single());
    }

    [Fact]
    public async Task Setting_is_read_each_time()
    {
        bool on = false; var v = new V(); var s = new TypedReplySpeaker(v, () => on);
        await s.SpeakAsync("a", LanguageCode.English); on = true; await s.SpeakAsync("b", LanguageCode.English);
        Assert.Equal(new[] { "b" }, v.Spoken.Select(x => x.Text));
    }

    [Fact]
    public async Task Empty_text_no_engine_and_engine_failure_are_typed()
    {
        Assert.Equal(TypedSpeakStatus.NothingToSpeak, (await new TypedReplySpeaker(new V(), () => true).SpeakAsync("  ", LanguageCode.English)).Status);
        Assert.Equal(TypedSpeakStatus.SpeechUnavailable, (await new TypedReplySpeaker(null, () => true).SpeakAsync("x", LanguageCode.English)).Status);
        Assert.Equal(TypedSpeakStatus.Failed, (await new TypedReplySpeaker(new V { Result = false }, () => true).SpeakAsync("x", LanguageCode.English)).Status);
        Assert.Equal(TypedSpeakStatus.Failed, (await new TypedReplySpeaker(new V { Throw = true }, () => true).SpeakAsync("x", LanguageCode.English)).Status);
    }
}
