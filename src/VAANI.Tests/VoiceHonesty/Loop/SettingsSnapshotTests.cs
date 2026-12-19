// VX-a: the non-blocking settings copy behind the speech-to-text probe and the wake-word setting.
using VAANI.Wiring.Voice;
using Xunit;

namespace VAANI.Tests.VoiceHonesty.Loop;

public class SettingsSnapshotTests
{
    private static Task<IReadOnlyDictionary<string, string>?> Dict(params (string, string)[] kv) =>
        Task.FromResult<IReadOnlyDictionary<string, string>?>(kv.ToDictionary(x => x.Item1, x => x.Item2));

    [Fact]
    public async Task Loaded_values_are_read_without_waiting_and_unknown_keys_are_null()
    {
        var s = new SettingsSnapshot(_ => Dict(("stt.model.path", "C:\\m\\ggml-small.bin")));
        await s.RefreshAsync();
        Assert.Equal("C:\\m\\ggml-small.bin", s.Get("stt.model.path"));
        Assert.Null(s.Get("nothing"));
    }

    [Fact]
    public async Task A_changed_setting_is_picked_up_by_a_background_refresh()
    {
        var value = "A";
        var s = new SettingsSnapshot(_ => Dict(("stt.model.path", value)));
        await s.RefreshAsync();
        value = "B";
        Assert.Equal("A", s.Get("stt.model.path"));              // the read never blocks: the old copy answers
        s.RefreshInBackground();
        Assert.True(await VAANI.Tests.Wave5Voice.W5Kit.Until(() => s.Get("stt.model.path") == "B"));
    }

    [Fact]
    public async Task A_failing_store_keeps_the_last_good_values()
    {
        var fail = false;
        var s = new SettingsSnapshot(_ => fail ? throw new IOException("db locked") : Dict(("k", "v")));
        await s.RefreshAsync();
        fail = true;
        await s.RefreshAsync();
        Assert.Equal("v", s.Get("k"));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("True", true)]
    [InlineData("1", true)]
    [InlineData("false", false)]
    [InlineData("0", false)]
    [InlineData(" 1 ", true)]
    [InlineData("yes", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Wake_word_values_parse_as_bool_or_unset(string? raw, bool? expected) => Assert.Equal(expected, SettingsSnapshot.ParseBool(raw));

    [Fact]
    public void The_channel_asks_for_a_refresh_at_start_and_recheck()
    {
        var r = new LoopRig();
        var n = 0;
        var ch = new VAANI.Wiring.Assembly.VoiceLoopChannel(r.Loop, FakeStt.Ok(), null, null, r.Clock, () => n++);
        ch.StartListening();
        ch.RecheckSpeechToText();
        Assert.Equal(2, n);
    }
}
