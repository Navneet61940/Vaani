using System;
using System.Linq;
using System.Threading.Tasks;
using VAANI.Shell;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using Xunit;

namespace VAANI.Tests.Shell.ViewModels;

/// <summary>Pure logic of the wave-4 additions (no WPF types, no threads).</summary>
public class ThemePolishViewModelTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 12, 9, 30, 0, TimeSpan.Zero);
    private static MainViewModel Vm() => ShellComposition.Create();

    [Fact]
    public void Presence_collapse_toggles_and_raises_once_per_change()
    {
        var vm = Vm(); var seen = new System.Collections.Generic.List<bool>();
        vm.PresenceCollapsedChanged += seen.Add;
        Assert.False(vm.IsPresenceCollapsed);
        vm.TogglePresenceCommand.Execute(null); vm.TogglePresenceCommand.Execute(null);
        vm.IsPresenceCollapsed = false;               // no change -> no event
        Assert.Equal(new[] { true, false }, seen);
    }

    [Fact]
    public void Memory_lists_only_noted_turns_newest_first_and_empty_flag_follows()
    {
        var vm = Vm();
        Assert.True(vm.Memory.IsEmpty);
        vm.Conversation.Turns.Add(new TurnViewModel(TurnKind.Remember, "first", null, false, At));
        vm.Conversation.Turns.Add(new TurnViewModel(TurnKind.Reply, "not a memory", null, false, At));
        vm.Conversation.Turns.Add(new TurnViewModel(TurnKind.Act, "not a memory either", null, false, At));
        vm.Conversation.Turns.Add(new TurnViewModel(TurnKind.Remember, "second", null, false, At));
        Assert.False(vm.Memory.IsEmpty);
        Assert.Equal(new[] { "second", "first" }, vm.Memory.Items.Select(i => i.Text));
    }

    [Fact]
    public void Research_lists_finished_work_only_and_updates_when_a_job_finishes()
    {
        var vm = Vm();
        var running = new WorkRowViewModel(new WorkJobInfo("a", "A", "reading", TimeSpan.Zero, false, null), _ => { });
        var done = new WorkRowViewModel(new WorkJobInfo("b", "B", "", TimeSpan.FromSeconds(30), true, "result B"), _ => { });
        vm.WorkTray.Rows.Add(running); vm.WorkTray.Rows.Add(done);
        Assert.Equal(new[] { "B" }, vm.Research.Items.Select(i => i.Title));
        Assert.Equal("result B", vm.Research.Items[0].Summary);
        running.Update(new WorkJobInfo("a", "A", "", TimeSpan.FromSeconds(5), true, "result A"));
        Assert.Equal(2, vm.Research.Items.Count);
        Assert.False(vm.Research.IsEmpty);
    }

    [Fact]
    public async Task Ribbon_when_unavailable_says_not_available_never_checking_and_keeps_the_reason()
    {
        var vm = Vm();
        Assert.DoesNotContain("checking", vm.Ribbon.BrainText);          // initial text is words, not a spinner label
        Assert.Contains("not available yet", vm.Ribbon.BrainText);
        await vm.Ribbon.RefreshAsync();
        Assert.Contains("not available yet", vm.Ribbon.BrainText);
        Assert.Contains("not available yet", vm.Ribbon.ProviderText);
        Assert.Contains("not available yet", vm.Ribbon.PrivacyText);
        Assert.Contains(UnavailableStatusPort.Missing, vm.Ribbon.UnavailableDetail);
        Assert.False(vm.Ribbon.PrivacyLeftMachine);
    }

    [Fact]
    public void UiText_every_key_has_english_and_real_devanagari_hindi()
    {
        foreach (var key in UiText.Keys)
        {
            Assert.False(string.IsNullOrWhiteSpace(UiText.Get(key)), key);                           // current language (English in tests)
            var hi = UiText.Hindi(key);
            Assert.True(hi.Any(c => c >= 'ऀ' && c <= 'ॿ'), "no Devanagari for " + key);
        }
        Assert.Equal("[no.such.key]", UiText.Get("no.such.key"));                                    // visible, not silent
        Assert.Equal(UiLanguage.Hindi, UiText.Parse("HI")); Assert.Null(UiText.Parse("fr"));
    }

    [Fact]
    public void SampleData_has_all_four_turn_kinds_a_visible_badge_and_is_only_the_selftest_path()
    {
        var vm = Startup_Create();
        Assert.False(string.IsNullOrWhiteSpace(vm.SampleBadge));
        var kinds = vm.Conversation.Turns.Select(t => t.Kind).Distinct().ToHashSet();
        Assert.Equal(4, kinds.Count);
        Assert.Contains(vm.Conversation.Turns, t => t.Text.Any(c => c >= 'ऀ' && c <= 'ॿ'));
        Assert.Equal("", ShellComposition.Create().SampleBadge);   // a normal composition never carries sample data
        Assert.Empty(ShellComposition.Create().Conversation.Turns);
    }

    private static MainViewModel Startup_Create() =>
        VAANI.Shell.Startup.SelfTestSampleData.Create(null, a => a(), At, "SAMPLE");
}
