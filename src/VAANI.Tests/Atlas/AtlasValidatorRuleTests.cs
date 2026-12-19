// Every validator rule has at least one FAILING sample (the base sample passes; each case breaks exactly one thing and must give that code).
using System.Text.Json.Nodes;
using VAANI.OsAtlas;
using Xunit;

namespace VAANI.Tests.Atlas;

public class AtlasValidatorRuleTests
{
    [Fact]
    public void The_base_sample_is_valid()
    {
        Assert.Empty(AtlasFx.Validate(AtlasFx.File(AtlasFx.Action())));
    }

    private static void Expect(string code, string json, bool learned = false)
    {
        var issues = AtlasFx.Validate(json, learned);
        Assert.True(issues.Any(i => i.Code == code), $"expected {code}, got: {string.Join(" | ", issues)}");
    }

    private static string With(Action<JsonObject> change)
    {
        var a = AtlasFx.Action();
        change(a);
        return AtlasFx.File(a);
    }

    private static JsonObject Arg(string name, string type, bool required = true, string? pattern = null) =>
        new() { ["name"] = name, ["type"] = type, ["required"] = required, ["hint"] = "h", ["pattern"] = pattern };

    [Fact] public void AT00_unreadable_json() => Expect("AT00", "{ not json");
    [Fact] public void AT00_unknown_field_is_an_error_not_silently_dropped() => Expect("AT00", With(a => a["colour"] = "red"));
    [Fact] public void AT01_wrong_schema_version() => Expect("AT01", AtlasFx.File(new[] { AtlasFx.Action() }, Array.Empty<JsonObject>(), version: 2));
    [Fact] public void AT02_missing_domain() => Expect("AT02", With(a => a.Remove("domain")));
    [Fact] public void AT02_missing_summary() => Expect("AT02", With(a => a.Remove("summary")));
    [Fact] public void AT02_missing_title() => Expect("AT02", With(a => a.Remove("title")));
    [Fact] public void AT03_bad_id() => Expect("AT03", With(a => a["id"] = "Bad Id"));
    [Fact] public void AT04_unknown_domain() => Expect("AT04", With(a => a["domain"] = "weather"));
    [Fact] public void AT05_unknown_os() => Expect("AT05", With(a => a["variants"]!["windows12"] = new JsonObject { ["method"] = "not_available", ["reason"] = "x", ["verified"] = "REFERENCE_ONLY" }));
    [Fact] public void AT06_a_missing_os_variant() => Expect("AT06", With(a => ((JsonObject)a["variants"]!).Remove("ios")));
    [Fact] public void AT07_duplicate_id() => Expect("AT07", AtlasFx.File(AtlasFx.Action(), AtlasFx.Action(en: "other words", hi: "दूसरे शब्द", hg: "doosre shabd")));
    [Fact] public void AT08_same_intent_in_two_actions() => Expect("AT08", AtlasFx.File(AtlasFx.Action("test.a.show"), AtlasFx.Action("test.b.show")));
    [Fact] public void AT08_collision_is_found_after_normalising_spelling() =>
        Expect("AT08", AtlasFx.File(AtlasFx.Action("test.a.show", hg: "cheez dikhaao"), AtlasFx.Action("test.b.show", en: "x y", hi: "क ख", hg: "cheez dikhao")));
    [Fact] public void AT09_hindi_intent_in_roman_script() => Expect("AT09", With(a => a["intents"]!["hi"] = new JsonArray("cheez dikhao")));
    [Fact] public void AT09_hinglish_intent_in_devanagari() => Expect("AT09", With(a => a["intents"]!["hinglish"] = new JsonArray("चीज़ दिखाओ")));
    [Fact] public void AT09_missing_english_intents() => Expect("AT09", With(a => ((JsonObject)a["intents"]!).Remove("en")));
    [Fact] public void AT10_unknown_method() => Expect("AT10", With(a => AtlasFx.W11(a)["method"] = "magic"));
    [Fact] public void AT10_unknown_shell() => Expect("AT10", With(a => AtlasFx.W11(a)["shell"] = "fish"));
    [Fact] public void AT10_unknown_privilege() => Expect("AT10", With(a => AtlasFx.W11(a)["privilege"] = "god"));
    [Fact] public void AT10_inherit_cycle() => Expect("AT10", With(a => AtlasFx.W11(a)["inherit"] = "windows10"));
    [Fact] public void AT11_variant_without_verified_is_not_inherited() => Expect("AT11", With(a => ((JsonObject)a["variants"]!["windows10"]!).Remove("verified")));
    [Fact] public void AT12_command_without_risk() => Expect("AT12", With(a => AtlasFx.W11(a).Remove("risk")));

    [Fact]
    public void AT13_L3_without_confirmation_text() => Expect("AT13", With(a =>
    {
        var v = AtlasFx.W11(a);
        v["risk"] = "L3"; v["irreversible"] = true; v["verify"] = new JsonObject { ["note"] = "n" };
    }));

    [Fact]
    public void AT13_L3_with_confirmation_in_only_english() => Expect("AT13", With(a =>
    {
        var v = AtlasFx.W11(a);
        v["risk"] = "L3"; v["irreversible"] = true; v["verify"] = new JsonObject { ["note"] = "n" };
        a["confirm"] = new JsonObject { ["en"] = "Sure?", ["hi"] = "sure?", ["hinglish"] = "Sure?" };
    }));

    [Fact]
    public void AT14_string_placeholder_concatenated_into_one_argument() => Expect("AT14", With(a =>
    {
        a["args"] = new JsonArray(Arg("host", "string", pattern: "^[a-z.]+$"));
        AtlasFx.W11(a)["argv"] = new JsonArray("ping", "--host={{host}}");
    }));

    [Fact]
    public void AT14_unknown_placeholder() => Expect("AT14", With(a => AtlasFx.W11(a)["argv"] = new JsonArray("ping", "{{nope}}")));

    [Fact]
    public void AT14_required_arg_never_used() => Expect("AT14", With(a => a["args"] = new JsonArray(Arg("host", "string", pattern: "^[a-z.]+$"))));

    [Fact]
    public void AT14_an_int_placeholder_may_be_embedded() => Assert.DoesNotContain(AtlasFx.Validate(With(a =>
    {
        a["args"] = new JsonArray(new JsonObject { ["name"] = "n", ["type"] = "int", ["required"] = true, ["min"] = 1, ["max"] = 9, ["hint"] = "h" });
        AtlasFx.W11(a)["argv"] = new JsonArray("tool", "--count={{n}}");
    })), i => i.Code == "AT14");

    [Theory]
    [InlineData("rm", "-rf", "/tmp/x")]
    [InlineData("format", "D:", "/q")]
    [InlineData("diskpart", "/s", "x.txt")]
    [InlineData("reg", "delete", "HKCU\\Software\\X")]
    [InlineData("del", "/s", "C:\\x")]
    [InlineData("dd", "if=/dev/zero", "of=/dev/sda")]
    [InlineData("mkfs", "-t", "ext4")]
    [InlineData("Remove-Item", "-Recurse", "C:\\x")]
    [InlineData("shutdown", "/s", "/t")]
    [InlineData("taskkill", "/f", "/im")]
    [InlineData("apt", "remove", "firefox")]
    [InlineData("Format-Volume", "-DriveLetter", "D")]
    public void AT15_destructive_command_not_marked_L3(string a0, string a1, string a2) => Expect("AT15", With(a =>
    {
        var v = AtlasFx.W11(a);
        v["argv"] = new JsonArray(a0, a1, a2); v["risk"] = "L2"; v["irreversible"] = true; v["verify"] = new JsonObject { ["note"] = "n" };
    }));

    [Fact]
    public void AT16_L2_without_undo_or_irreversible() => Expect("AT16", With(a => { var v = AtlasFx.W11(a); v["risk"] = "L2"; v["verify"] = new JsonObject { ["note"] = "n" }; }));

    [Fact]
    public void AT16_L2_without_verify() => Expect("AT16", With(a => { var v = AtlasFx.W11(a); v["risk"] = "L2"; v["undo"] = new JsonObject { ["note"] = "n" }; }));

    [Fact] public void AT17_cli_without_argv() => Expect("AT17", With(a => AtlasFx.W11(a).Remove("argv")));
    [Fact] public void AT17_not_available_without_reason() => Expect("AT17", With(a => ((JsonObject)a["variants"]!["ios"]!).Remove("reason")));
    [Fact] public void AT17_uri_without_uri() => Expect("AT17", With(a => { var v = AtlasFx.W11(a); v["method"] = "uri"; v.Remove("argv"); }));
    [Fact] public void AT17_gui_steps_without_steps() => Expect("AT17", With(a => { var v = AtlasFx.W11(a); v["method"] = "gui_steps"; v.Remove("argv"); }));
    [Fact] public void AT18_enum_without_values() => Expect("AT18", With(a => a["args"] = new JsonArray(new JsonObject { ["name"] = "e", ["type"] = "enum", ["hint"] = "h" })));
    [Fact] public void AT18_int_without_range() => Expect("AT18", With(a => a["args"] = new JsonArray(new JsonObject { ["name"] = "n", ["type"] = "int", ["hint"] = "h" })));
    [Fact] public void AT18_string_without_pattern() => Expect("AT18", With(a => a["args"] = new JsonArray(Arg("s", "string", required: false))));
    [Fact] public void AT18_unanchored_pattern() => Expect("AT18", With(a => a["args"] = new JsonArray(Arg("s", "string", false, "[a-z]+"))));
    [Fact] public void AT18_bad_arg_name() => Expect("AT18", With(a => a["args"] = new JsonArray(Arg("Bad-Name", "path", required: false))));

    [Fact]
    public void AT18_example_args_must_pass_their_own_check() => Expect("AT18", With(a =>
    {
        a["args"] = new JsonArray(Arg("host", "string", required: false, pattern: "^[a-z.]+$"));
        a["example_args"] = new JsonObject { ["host"] = "; rm -rf /" };
    }));

    [Fact] public void AT19_verified_local_on_linux() => Expect("AT19", With(a => a["variants"]!["linux_generic"] = new JsonObject { ["method"] = "cli", ["shell"] = "bash", ["argv"] = new JsonArray("uptime"), ["privilege"] = "user", ["risk"] = "L1", ["source"] = "uptime(1)", ["verified"] = "VERIFIED_LOCAL", ["verified_evidence"] = "x" }));
    [Fact] public void AT19_verified_local_without_evidence() => Expect("AT19", With(a => AtlasFx.W11(a)["verified"] = "VERIFIED_LOCAL"));

    [Fact]
    public void AT20_cmd_with_free_text_placeholder() => Expect("AT20", With(a =>
    {
        a["args"] = new JsonArray(Arg("p", "path"));
        var v = AtlasFx.W11(a); v["shell"] = "cmd"; v["argv"] = new JsonArray("dir", "{{p}}");
    }));

    [Theory]
    [InlineData("Invoke-Expression")]
    [InlineData("iex")]
    [InlineData("eval")]
    public void AT21_evaluation_sink_in_argv(string sink) => Expect("AT21", With(a => AtlasFx.W11(a)["argv"] = new JsonArray(sink, "x")));

    [Fact] public void AT21_sh_dash_c_in_argv() => Expect("AT21", With(a => AtlasFx.W11(a)["argv"] = new JsonArray("bash", "-c", "ls")));

    private static JsonObject Playbook(string diagnoseId = "test.thing.show", string fixId = "test.thing.show", bool fixConfirm = true)
    {
        var fix = new JsonObject { ["action_id"] = fixId, ["risk"] = "L1" };
        if (fixConfirm) fix["confirm"] = new JsonObject { ["en"] = "Ok?", ["hi"] = "ठीक?", ["hinglish"] = "Theek?" };
        return new JsonObject
        {
            ["id"] = "pb.test", ["title"] = "t", ["summary"] = "s",
            ["intents"] = new JsonObject { ["en"] = new JsonArray("test problem"), ["hi"] = new JsonArray("परीक्षा समस्या"), ["hinglish"] = new JsonArray("test dikkat") },
            ["diagnose"] = new JsonArray(new JsonObject { ["action_id"] = diagnoseId }), ["hints"] = new JsonArray("h"),
            ["fixes"] = new JsonArray(fix), ["verify"] = new JsonArray(new JsonObject { ["action_id"] = "test.thing.show" }),
        };
    }

    [Fact] public void The_playbook_sample_is_valid() => Assert.Empty(AtlasFx.Validate(AtlasFx.File(new[] { AtlasFx.Action() }, new[] { Playbook() })));
    [Fact] public void AT22_playbook_refers_to_an_unknown_action() => Expect("AT22", AtlasFx.File(new[] { AtlasFx.Action() }, new[] { Playbook(diagnoseId: "no.such.thing") }));
    [Fact] public void AT22_playbook_fix_without_confirmation() => Expect("AT22", AtlasFx.File(new[] { AtlasFx.Action() }, new[] { Playbook(fixConfirm: false) }));

    [Fact]
    public void AT22_playbook_diagnose_step_that_changes_something()
    {
        var change = AtlasFx.Action("test.thing.set", "set the test thing", "टेस्ट चीज़ बदलो", "test cheez badlo");
        var v = AtlasFx.W11(change); v["risk"] = "L2"; v["undo"] = new JsonObject { ["note"] = "n" }; v["verify"] = new JsonObject { ["note"] = "n" };
        Expect("AT22", AtlasFx.File(new[] { AtlasFx.Action(), change }, new[] { Playbook(diagnoseId: "test.thing.set") }));
    }

    [Fact] public void AT23_command_without_source() => Expect("AT23", With(a => AtlasFx.W11(a).Remove("source")));
    [Fact] public void AT24_reversible_and_irreversible() => Expect("AT24", With(a => { var v = AtlasFx.W11(a); v["reversible"] = true; v["irreversible"] = true; }));
    [Fact] public void AT25_learned_entry_with_unknown_origin() => Expect("AT25", With(a => a["learned"] = new JsonObject { ["origin"] = "guessed", ["status"] = "active", ["evidence"] = "e", ["discovered_at"] = "now", ["os"] = "windows11" }), learned: true);
    [Fact] public void AT25_learned_entry_without_evidence() => Expect("AT25", With(a => a["learned"] = new JsonObject { ["origin"] = "discovered", ["status"] = "active", ["discovered_at"] = "now", ["os"] = "windows11" }), learned: true);
    [Fact] public void AT26_summary_too_long_for_the_shortlist() => Expect("AT26", With(a => a["summary"] = new string('x', 150)));

    [Fact]
    public void A_bad_entry_is_left_out_of_the_catalogue_never_half_used()
    {
        var bad = AtlasFx.Action("test.bad.show", "bad words", "खराब शब्द", "kharab shabd");
        AtlasFx.W11(bad).Remove("risk");
        var cat = AtlasCatalog.FromSources(new[] { new AtlasSource("t.json", AtlasFx.File(AtlasFx.Action(), bad)) });
        Assert.NotNull(cat.Get("test.thing.show"));
        Assert.Null(cat.Get("test.bad.show"));
        Assert.Contains(cat.Issues, i => i.Id == "test.bad.show");
    }
}
