// The "why no brain answered" note in the conversation, its button, the rate limit and the ribbon chip. Fakes only (no network, no real provider).
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using VAANI.Tests.BrainGateway;
using VAANI.Tests.Shell.DiagnosticsUi;
using VAANI.Tests.Shell.ViewModels;
using VAANI.Wiring.Models;
using Xunit;

namespace VAANI.Tests.Shell.BrainReason;

public sealed class BrainReasonNoteTests : IDisposable
{
    private readonly IDisposable _lang = UiText.OverrideForCurrentThread(UiLanguage.English);
    public void Dispose() => _lang.Dispose();

    private static readonly BrainUnavailable Http503 = new(BrainReasonClass.BrainFailed, BrainFailureKind.ServerError, 503, "openrouter");
    private static readonly BrainUnavailable KeyRejected = new(BrainReasonClass.BrainFailed, BrainFailureKind.KeyRejected, 401, "gemini");
    private static readonly BrainUnavailable None = new(BrainReasonClass.NoProvider);
    private static readonly BrainUnavailable Unknown = new(BrainReasonClass.Unknown);

    private sealed class Rig
    {
        public readonly FakeConversation Conversation = new();
        public readonly FakeStatus Status = new();
        public readonly MutableTime Clock = new(new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero));
        public readonly MainViewModel Vm;
        public Rig() => Vm = new MainViewModel(Conversation, new FakeWork(), Status, new FakeVoice(), new FakeSettings(), time: Clock);
        public void Degraded(BrainUnavailable? why, UserLanguage lang = UserLanguage.English) =>
            Conversation.Push(new ConversationTurn(PortTurnKind.Reply, "Sorry, I can't think right now: my language model is not answering. I did not act on what you said.")
                { Language = lang, BrainUnavailable = why });
        /// <summary>Every note: those attached under a degraded line and stand-alone system notes, in order.</summary>
        public List<TurnViewModel> Notes => Vm.Conversation.Turns.SelectMany(t => t.IsSystemNote ? new[] { t } : t.AttachedNote is { } n ? new[] { n } : Array.Empty<TurnViewModel>()).ToList();
        public NoteActionViewModel Button(TurnViewModel note, string id) => note.NoteActions.Single(a => a.Id == id);
    }

    private static async Task Until(Func<bool> cond)
    {
        for (var i = 0; i < 200 && !cond(); i++) await Task.Delay(10);
        Assert.True(cond());
    }

    [Fact]
    public void The_note_comes_directly_under_the_degraded_line_with_the_real_reason()
    {
        var rig = new Rig();
        rig.Degraded(Http503);
        var line = Assert.Single(rig.Vm.Conversation.Turns);
        Assert.False(line.IsSystemNote);
        Assert.StartsWith("Sorry, I can't think right now", line.Text);
        var note = line.AttachedNote!;
        Assert.True(note.IsSystemNote);
        Assert.Equal("brain_failed:http_5xx", note.NoteReasonCode);
        Assert.StartsWith("The brain (OpenRouter) did not answer: the provider answered HTTP 503", note.Text);
        Assert.Equal("settings", note.NoteActions.Single().Id);
        Assert.Equal(line.Text, rig.Vm.LatestReply);   // the stage subtitle stays the degraded line, never the note
    }

    [Fact]
    public void A_normal_successful_turn_gets_no_note()
    {
        var rig = new Rig();
        rig.Conversation.Push(new ConversationTurn(PortTurnKind.Reply, "I am fine, thank you.") { Language = UserLanguage.English });
        Assert.Empty(rig.Notes);
        rig.Degraded(null);   // degraded without a known reason (not a brain turn): no note either
        Assert.Empty(rig.Notes);
    }

    [Fact]
    public void The_settings_button_opens_Settings_and_never_changes_a_setting()
    {
        var rig = new Rig();
        rig.Degraded(KeyRejected);
        var note = rig.Notes.Single();
        Assert.Contains("did not accept the key", note.Text);
        rig.Button(note, "settings").Command.Execute(null);
        Assert.Equal("Brains", rig.Vm.CurrentSection);   // the button opens the Brains page
        Assert.False(string.IsNullOrWhiteSpace(note.NoteStatus));
    }

    [Fact]
    public void No_provider_and_unknown_notes_point_to_the_right_place()
    {
        var rig = new Rig();
        rig.Degraded(None);
        var none = rig.Notes.Last();
        Assert.Contains("OpenRouter, Gemini, Claude, OpenAI", none.Text);
        Assert.DoesNotContain("hosting", none.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("settings", none.NoteActions.Single().Id);
        rig.Degraded(Unknown);
        var unknown = rig.Notes.Last();
        Assert.Contains("Export diagnostics", unknown.Text);
        rig.Button(unknown, "diagnostics").Command.Execute(null);
        Assert.Equal("Brains", rig.Vm.CurrentSection);   // the button opens the Brains page
    }

    [Fact]
    public void The_same_reason_is_shown_at_most_once_per_60_seconds()
    {
        var rig = new Rig();
        rig.Degraded(Http503);
        rig.Degraded(Http503);
        Assert.Single(rig.Notes);
        rig.Degraded(None);                // another cause is shown at once
        Assert.Equal(2, rig.Notes.Count);
        rig.Clock.Now += TimeSpan.FromSeconds(59);
        rig.Degraded(Http503);
        Assert.Equal(2, rig.Notes.Count);
        rig.Clock.Now += TimeSpan.FromSeconds(2);
        rig.Degraded(Http503);
        Assert.Equal(3, rig.Notes.Count);
        Assert.Equal(5, rig.Vm.Conversation.Turns.Count);   // every degraded line itself is still shown (notes hang under them)
        Assert.Equal(3, rig.Vm.Conversation.Turns.Count(t => t.HasAttachedNote));
    }

    [Theory]
    [InlineData(UserLanguage.English, "The brain (OpenRouter) did not answer", "Open Brains")]
    [InlineData(UserLanguage.Hindi, "दिमाग़ (OpenRouter) ने जवाब नहीं दिया", "Brains खोलें")]
    [InlineData(UserLanguage.Hinglish, "Dimaag (OpenRouter) ne jawab nahi diya", "Brains kholein")]
    public void The_note_speaks_the_turn_language(UserLanguage lang, string reason, string button)
    {
        var rig = new Rig();
        rig.Degraded(Http503, lang);
        var note = rig.Notes.Single();
        Assert.StartsWith(reason, note.Text);
        Assert.Equal(button, note.NoteActions[0].Label);
    }

    [Theory]
    [InlineData(UiLanguage.English)]
    [InlineData(UiLanguage.Hindi)]
    [InlineData(UiLanguage.Hinglish)]
    public void Every_reason_has_its_own_text_in_three_languages(UiLanguage lang)
    {
        var reasons = new[]
        {
            Http503, new BrainUnavailable(BrainReasonClass.BrainFailed, BrainFailureKind.ClientError, 429, "openrouter"),
            new BrainUnavailable(BrainReasonClass.BrainFailed, BrainFailureKind.Unreachable, null, "claude"),
            new BrainUnavailable(BrainReasonClass.BrainFailed, BrainFailureKind.Timeout, null, "openai"),
            KeyRejected,
            new BrainUnavailable(BrainReasonClass.BrainFailed, BrainFailureKind.BadResponse),
            None, Unknown,
        };
        var texts = reasons.Select(r => BrainNoteText.Note(r, lang)).ToList();
        Assert.All(texts, t => { Assert.False(string.IsNullOrWhiteSpace(t)); Assert.DoesNotContain("[brain.", t); Assert.DoesNotContain("{0}", t); });
        Assert.Equal(texts.Count, texts.Distinct().Count());
        if (lang == UiLanguage.Hindi) Assert.All(texts, t => Assert.Matches("[ऀ-ॿ]", t));
        if (lang == UiLanguage.Hinglish) Assert.Contains("dimaag", texts[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("503", texts[0]);
        Assert.Contains("429", texts[1]);
    }

    [Fact]
    public void The_note_and_chip_never_carry_a_secret()
    {
        var rig = new Rig();
        foreach (var r in new[] { Http503, KeyRejected, None, Unknown })
        {
            rig.Degraded(r);
            Assert.DoesNotContain(Sentinel.Jwt, BrainNoteText.Chip(r));
        }
        Assert.All(rig.Notes, n => { Assert.DoesNotContain(Sentinel.Jwt, n.Text); Assert.DoesNotContain("eyJ", n.Text); Assert.DoesNotContain("@", n.Text); });
    }

    [Fact]
    public async Task The_ribbon_chip_names_the_reason_class_while_no_brain_answered()
    {
        var rig = new Rig();
        rig.Status.Snapshot = new StatusSnapshot(BrainKind.Self, null, false, "", false) { BrainName = "none" };
        await rig.Vm.Ribbon.RefreshAsync();
        Assert.Equal(RuntimeText.BrainNone, rig.Vm.Ribbon.BrainText);
        rig.Degraded(Http503);
        Assert.Equal("brain: not answering (service not answering)", rig.Vm.Ribbon.BrainText);
        rig.Degraded(None);
        Assert.Equal("brain: none set up", rig.Vm.Ribbon.BrainText);
        // a brain answers: the chip names it, not the old reason
        rig.Status.Snapshot = new StatusSnapshot(BrainKind.Big, null, false, "", false) { BrainName = "openrouter" };
        await rig.Vm.Ribbon.RefreshAsync();
        Assert.DoesNotContain("not answering", rig.Vm.Ribbon.BrainText);
    }
}
