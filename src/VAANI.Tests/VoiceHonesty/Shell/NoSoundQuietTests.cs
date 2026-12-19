// Tester PC 2026-12-13: with always-on listening the 15-second NoSound fault ("Awaaz: Mujhe kuch sunai nahi de raha") appeared as a chat bubble while
// the person simply was not talking. It is now the quiet mic status in the ribbon (the caption), and a conversation note only when the person pressed
// the mic and then said nothing. The fault itself is still logged by the voice loop (voice.fault).
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using VAANI.Tests.Shell.ViewModels;
using Xunit;

namespace VAANI.Tests.VoiceHonesty.Shell;

public sealed class NoSoundQuietTests
{
    private static (MainViewModel vm, HonestVoice voice) MakeVm()
    {
        var voice = new HonestVoice();
        var vm = new MainViewModel(new FakeConversation(), new FakeWork(), new FakeStatus(), voice, new FakeSettings(), time: new ManualTime());
        return (vm, voice);
    }

    private const string Why = "No sound reached the microphone for 15 seconds (device: Realtek Mic).";

    [Fact]
    public void Always_on_listening_with_nobody_talking_shows_the_quiet_mic_status_and_no_chat_bubble()
    {
        var (vm, voice) = MakeVm();
        voice.Phase(VoicePhase.Listening);                 // started by the runtime (hands-free), not by a press
        voice.Phase(VoicePhase.NoSound, "Realtek Mic");
        voice.Fault("NoSound", Why, false);
        Assert.Empty(vm.Conversation.Turns);
        Assert.Equal(UiText.Format("mic.nosound", "Realtek Mic"), vm.Mic.MicStatusText);
    }

    [Fact]
    public async Task Pressing_the_mic_and_then_saying_nothing_still_gets_the_note()
    {
        var (vm, voice) = MakeVm();
        vm.Conversation.MicCommand.Execute(null);
        await Task.Delay(50);
        voice.Phase(VoicePhase.NoSound, "Realtek Mic");
        voice.Fault("NoSound", Why, false);
        var note = Assert.Single(vm.Conversation.Turns);
        Assert.True(note.IsSystemNote);
        Assert.Contains(Why, note.Text);
    }

    [Fact]
    public async Task Speech_after_the_press_makes_a_later_silence_quiet_again()
    {
        var (vm, voice) = MakeVm();
        vm.Conversation.MicCommand.Execute(null);
        await Task.Delay(50);
        voice.Phase(VoicePhase.HearingSpeech);
        voice.Phase(VoicePhase.Listening);
        voice.Fault("NoSound", Why, false);
        Assert.Empty(vm.Conversation.Turns);
    }

    [Fact]
    public void Other_faults_are_still_notes()
    {
        var (vm, voice) = MakeVm();
        voice.Phase(VoicePhase.Listening);
        voice.Fault("SttFailed", "I could not turn what you said into text: model file not found", false);
        Assert.Single(vm.Conversation.Turns);
    }
}
