// The ACTION CATALOGUE (2026-12-14): every entry is complete (schema, tier, handler with the same tier, confirmation line in three languages,
// female voice), the schema check gives typed reasons, and the prompt block lists exactly the catalogue.
using System.Runtime.CompilerServices;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Wiring.Actions;
using Xunit;

namespace VAANI.Tests.Actions;

public class ActionCatalogTests
{
    public static IEnumerable<object[]> Names => ActionCatalog.All.Select(s => new object[] { s.Name });

    private static readonly LanguageCode[] Langs = { LanguageCode.English, LanguageCode.Hindi, LanguageCode.Hinglish };

    /// <summary>Every handler the runtime can register (device handlers over no ports + the existing handlers, created without their services:
    /// only Name / Tier / AsksEachTime are read).</summary>
    private static IReadOnlyList<IActionHandler> AllHandlers()
    {
        var list = new List<IActionHandler>(DeviceActionHandlers.Create(null));
        // 2026-12-14: + the Jarvis-contract handlers the runtime now registers (settings_get / settings_set / open_settings_page / web_search);
        // the list only grows, every assertion below is unchanged
        foreach (var t in new[] { typeof(WindowActionHandler), typeof(DocumentHandler), typeof(SandboxHandler), typeof(ScreenClickHandler), typeof(ScreenTypeHandler),
                     typeof(ScreenClickNamedHandler), typeof(ScreenHotkeyHandler), typeof(SwitchProviderHandler),
                     typeof(SettingsGetHandler), typeof(SettingsSetHandler), typeof(OpenSettingsPageHandler), typeof(WebSearchHandler),
                     typeof(ScreenExplainHandler) })   // FW 2026-12-14: + the read-only screen explanation (list only grows)
            list.Add((IActionHandler)RuntimeHelpers.GetUninitializedObject(t));
        return list;
    }

    private static ActionRequest Sample(ActionSpec s)
    {
        var args = s.Args.Where(a => a.Required).ToDictionary(a => a.Name, a => a.Kind == ArgKind.Integer ? a.Min.ToString() : "docx");
        var target = s.Target is null ? "" : s.Target.Kind == ArgKind.Url ? "youtube.com" : s.Target.Kind == ArgKind.Path ? "downloads" : "notepad";
        return new ActionRequest(s.Name, target, args);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Every_entry_is_complete_and_its_sample_request_passes_the_schema(string name)
    {
        var s = ActionCatalog.Find(name)!;
        Assert.True(ConversationText.IsIdentifier(s.Name, ConversationPlanValidator.ActionNameMax));
        Assert.True(Enum.IsDefined(s.Tier));
        Assert.False(string.IsNullOrWhiteSpace(s.Summary));
        Assert.All(s.Args, a => Assert.True(ConversationText.IsIdentifier(a.Name, ConversationPlanValidator.ArgKeyMax)));
        Assert.All(s.Args, a => Assert.False(string.IsNullOrWhiteSpace(a.Hint)));
        Assert.True(ActionCatalog.Check(Sample(s)).Ok, ActionCatalog.Check(Sample(s)).Reason);
        Assert.StartsWith(name + "(", s.Signature);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Every_entry_has_a_spoken_confirmation_question_in_three_languages_in_the_female_voice(string name)
    {
        var s = ActionCatalog.Find(name)!;
        var lines = Langs.Select(l => s.Confirm(Sample(s), l)).ToList();
        Assert.All(lines, l => Assert.False(string.IsNullOrWhiteSpace(l)));
        Assert.All(lines, l => Assert.EndsWith("?", l));
        Assert.Equal(3, lines.Distinct().Count());
        Assert.Contains(lines[1], c => c >= 'ऀ' && c <= 'ॿ');                     // Hindi is Devanagari
        Assert.DoesNotContain(lines[2], c => c >= 'ऀ' && c <= 'ॿ');                // Hinglish is Roman
        Assert.All(lines, l => Assert.Equal(0, FeminineVoiceGuard.CountMasculineFirstPerson(l)));
        Assert.All(lines, l => Assert.Equal(1, l.Count(ch => ch == '?')));        // ONE short question
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Every_non_control_entry_has_exactly_one_handler_with_the_same_tier_and_ask_rule(string name)
    {
        var s = ActionCatalog.Find(name)!;
        if (s.Control) { Assert.Contains(name, new[] { "stop_all", "stop_speech", "cancel_one" }); return; }   // run by the executor itself
        var h = Assert.Single(AllHandlers(), x => x.Name == name);
        Assert.Equal(s.Tier, h.Tier);
        Assert.Equal(s.AsksEachTime, h.AsksEachTime);
        Assert.Equal(s.RisesPerRequest, h is IRequestRiskHandler);
    }

    [Fact]
    public void Every_registered_handler_is_in_the_catalogue_so_the_planner_can_name_it()
    {
        foreach (var h in AllHandlers()) Assert.NotNull(ActionCatalog.Find(h.Name));
    }

    [Fact]
    public void Names_are_unique_and_the_serious_actions_ask_first()
    {
        Assert.Equal(ActionCatalog.All.Count, ActionCatalog.All.Select(s => s.Name).Distinct().Count());
        foreach (var n in new[] { "create_document", "run_sandbox", "screen_click", "screen_type", "screen_click_named", "screen_hotkey", "switch_provider" })
            Assert.True(ActionCatalog.Find(n)!.ConfirmsFirst, n);
        foreach (var n in new[] { "get_time", "get_date", "get_battery", "get_volume", "volume_set", "volume_up", "volume_down", "volume_mute", "volume_unmute", "open_folder", "open_app", "open_website" })
            Assert.False(ActionCatalog.Find(n)!.ConfirmsFirst, n);
    }

    [Fact]
    public void Nothing_that_deletes_sends_pays_installs_or_sets_reminders_is_in_the_catalogue()
    {
        // no real implementation exists for these: they are NOT faked (the planner must reply instead)
        foreach (var n in ActionCatalog.All.Select(s => s.Name))
            Assert.DoesNotMatch("delete|remove|send|email|pay|install|uninstall|remind|timer|alarm|format|shutdown|brightness", n);
    }

    [Theory]
    [InlineData("delete_file", "notes.txt", ActionCheckCode.UnknownAction)]
    [InlineData("open_calculator", "", ActionCheckCode.UnknownAction)]
    [InlineData("decline", "", ActionCheckCode.UnknownAction)]
    [InlineData("send_sms", "boss", ActionCheckCode.UnknownAction)]
    [InlineData("set_reminder", "5 pm", ActionCheckCode.UnknownAction)]
    [InlineData("open_folder", "", ActionCheckCode.MissingTarget)]
    [InlineData("open_app", "  ", ActionCheckCode.MissingTarget)]
    [InlineData("open_website", "", ActionCheckCode.MissingTarget)]
    [InlineData("open_website", "http://example.com", ActionCheckCode.BadArg)]
    [InlineData("open_website", "javascript:alert(1)", ActionCheckCode.BadArg)]
    [InlineData("open_website", "file:///C:/Windows", ActionCheckCode.BadArg)]
    [InlineData("open_website", "https://user:pw@bank.example.com", ActionCheckCode.BadArg)]
    [InlineData("open_folder", @"\\server\share", ActionCheckCode.BadArg)]
    [InlineData("open_folder", @"C:\Users\asha\..\..\Windows", ActionCheckCode.BadArg)]
    public void Bad_requests_get_a_typed_reason(string action, string target, ActionCheckCode code)
    {
        var c = ActionCatalog.Check(new ActionRequest(action, target, new Dictionary<string, string>()));
        Assert.Equal(code, c.Code);
        Assert.False(c.Ok);
        Assert.StartsWith(c.Wire + ":", c.Reason);
    }

    [Theory]
    [InlineData("volume_set", "level", "150", ActionCheckCode.BadArg)]
    [InlineData("volume_set", "level", "-1", ActionCheckCode.BadArg)]
    [InlineData("volume_set", "level", "loud", ActionCheckCode.BadArg)]
    [InlineData("volume_set", "level", "", ActionCheckCode.MissingArg)]
    [InlineData("volume_set", "percent", "50", ActionCheckCode.UnknownArg)]
    [InlineData("volume_up", "step", "99", ActionCheckCode.BadArg)]
    [InlineData("open_app", "mode", "new", ActionCheckCode.UnknownArg)]
    [InlineData("screen_click", "x", "ten", ActionCheckCode.BadArg)]
    [InlineData("create_document", "body", "hello", ActionCheckCode.MissingArg)]   // format is required
    public void Bad_arguments_get_a_typed_reason(string action, string key, string value, ActionCheckCode code)
    {
        var c = ActionCatalog.Check(new ActionRequest(action, "t", new Dictionary<string, string> { [key] = value }));
        Assert.Equal(code, c.Code);
    }

    [Theory]
    [InlineData("volume_set", "", "level", "0")]
    [InlineData("volume_set", "system", "level", "100")]          // a filler target on a no-target action is ignored, never a rejection
    [InlineData("volume_up", "", "step", "5")]
    [InlineData("open_folder", @"D:\Work", null, null)]
    [InlineData("open_folder", "%USERPROFILE%\\Downloads", null, null)]
    [InlineData("open_website", "https://www.youtube.com/results?search_query=bhajan", null, null)]
    [InlineData("open_website", "irctc.co.in", null, null)]
    [InlineData("open_app", "Visual Studio Code", null, null)]
    [InlineData("screen_click", "", "x", "10")]
    public void Good_requests_pass(string action, string target, string? key, string? value)
    {
        var args = new Dictionary<string, string>();
        if (key is not null) args[key] = value!;
        if (action == "screen_click") args["y"] = "20";
        Assert.True(ActionCatalog.Check(new ActionRequest(action, target, args)).Ok);
    }

    [Fact]
    public void The_prompt_block_lists_every_entry_once_in_short_lines()
    {
        var block = ActionCatalog.PromptBlock();
        var lines = block.Split('\n');
        Assert.Equal(ActionCatalog.All.Count, lines.Length);
        foreach (var s in ActionCatalog.All) Assert.Single(lines, l => l.StartsWith(s.Name + "(", StringComparison.Ordinal));
        Assert.All(lines, l => Assert.True(l.Length <= 200, l));
        Assert.Contains("[ask]", block);
        Assert.True(block.Length <= 3000, $"catalogue block is {block.Length} chars");
    }

    [Fact]
    public void An_unknown_name_gets_a_generic_question_never_an_empty_one()
    {
        foreach (var l in Langs) Assert.EndsWith("?", ActionCatalog.ConfirmLine(new ActionRequest("nope", "", new Dictionary<string, string>()), l));
    }
}
