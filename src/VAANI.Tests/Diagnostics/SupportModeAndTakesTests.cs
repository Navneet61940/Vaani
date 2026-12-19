// Support mode: OFF by default, 24 h cap, expiry; voice takes only while ON, last 20, 16 kHz mono 16-bit WAV.
using VAANI.Diagnostics;
using Xunit;

namespace VAANI.Tests.Diagnostics;

[Collection(DiagnosticsGlobalCollection.Name)]
public class SupportModeAndTakesTests : IDisposable
{
    private readonly SettableClock _clock = new(new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero));
    public SupportModeAndTakesTests() { SupportMode.Set(null); SupportMode.Time = _clock; }
    public void Dispose() { SupportMode.Set(null); SupportMode.Time = TimeProvider.System; }

    [Fact]
    public void It_is_off_by_default()
    {
        Assert.False(SupportMode.IsOn);
        Assert.Null(SupportMode.ExpiresUtc);
    }

    [Fact]
    public void It_turns_on_until_the_given_time_and_expires_by_itself()
    {
        var until = _clock.GetUtcNow().AddHours(2);
        Assert.Equal(until, SupportMode.Set(until));
        Assert.True(SupportMode.IsOn);
        _clock.Advance(TimeSpan.FromHours(1.9)); Assert.True(SupportMode.IsOn);
        _clock.Advance(TimeSpan.FromHours(0.2)); Assert.False(SupportMode.IsOn);   // expired: reads as OFF
        Assert.Null(SupportMode.ExpiresUtc);
    }

    [Fact]
    public void It_never_lasts_longer_than_24_hours()
    {
        var eff = SupportMode.Set(_clock.GetUtcNow().AddDays(30));
        Assert.Equal(_clock.GetUtcNow().AddHours(24), eff);
        _clock.Advance(TimeSpan.FromHours(24).Add(TimeSpan.FromMinutes(1)));
        Assert.False(SupportMode.IsOn);
    }

    [Fact]
    public void A_past_time_or_null_switches_it_off()
    {
        SupportMode.Set(_clock.GetUtcNow().AddHours(1));
        Assert.Null(SupportMode.Set(_clock.GetUtcNow().AddMinutes(-1)));
        Assert.False(SupportMode.IsOn);
        SupportMode.Set(_clock.GetUtcNow().AddHours(1)); SupportMode.Set(null);
        Assert.False(SupportMode.IsOn);
    }

    [Fact]
    public void No_take_is_saved_while_support_mode_is_off()
    {
        using var t = new TempDir(); var store = new VoiceTakeStore(t.File("takes"));
        Assert.Null(store.Save(new short[16000], "t-1"));
        Assert.Empty(store.List());
        Assert.False(Directory.Exists(t.File("takes")));
    }

    [Fact]
    public void A_take_is_a_16k_mono_16_bit_wav_while_support_mode_is_on()
    {
        SupportMode.Set(_clock.GetUtcNow().AddHours(1));
        using var t = new TempDir(); var store = new VoiceTakeStore(t.File("takes"));
        var pcm = Enumerable.Range(0, 8000).Select(i => (short)(i % 300)).ToArray();
        var name = store.Save(pcm, "t-5f3a9c21");
        Assert.NotNull(name); Assert.EndsWith("-t-5f3a9c21.wav", name);
        var b = File.ReadAllBytes(Path.Combine(t.File("takes"), name!));
        Assert.Equal(44 + 16000, b.Length);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(b, 0, 4)); Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(b, 8, 4));
        Assert.Equal(1, BitConverter.ToInt16(b, 22));          // mono
        Assert.Equal(16000, BitConverter.ToInt32(b, 24));      // 16 kHz
        Assert.Equal(16, BitConverter.ToInt16(b, 34));         // 16 bit
        Assert.Equal(pcm[1234], BitConverter.ToInt16(b, 44 + 1234 * 2));
    }

    [Fact]
    public void Only_the_last_20_takes_are_kept()
    {
        SupportMode.Set(_clock.GetUtcNow().AddHours(1));
        using var t = new TempDir(); var store = new VoiceTakeStore(t.File("takes"));
        var names = new List<string>();
        for (var i = 0; i < 27; i++) names.Add(store.Save(new short[1600], "t-" + i)!);
        var kept = store.List();
        Assert.Equal(20, kept.Count);
        Assert.Equal(20, store.MaxTakes);
        Assert.DoesNotContain(names[0], kept); Assert.Contains(names[26], kept);
    }

    [Fact]
    public void Purge_removes_takes_when_support_mode_is_off_and_keeps_them_while_on()
    {
        SupportMode.Set(_clock.GetUtcNow().AddHours(1));
        using var t = new TempDir(); var store = new VoiceTakeStore(t.File("takes"));
        store.Save(new short[1600], "t-1");
        store.PurgeWhenOff(); Assert.Single(store.List());
        _clock.Advance(TimeSpan.FromHours(2));
        store.PurgeWhenOff(); Assert.Empty(store.List());
    }

    [Fact]
    public void An_empty_utterance_and_an_unsafe_turn_id_are_handled()
    {
        SupportMode.Set(_clock.GetUtcNow().AddHours(1));
        using var t = new TempDir(); var store = new VoiceTakeStore(t.File("takes"));
        Assert.Null(store.Save(ReadOnlySpan<short>.Empty, "t-1"));
        var name = store.Save(new short[800], @"..\..\evil name");
        Assert.DoesNotContain("..", name); Assert.DoesNotContain("\\", name); Assert.DoesNotContain(" ", name);
        Assert.Single(store.List());
    }
}
