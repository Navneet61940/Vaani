// The SHIPPED atlas (data/osatlas, embedded in VAANI.OsAtlas) passes the strict validator and keeps its promises: 8 OS variants per action (or an
// explicit not_available with a reason), three intent languages in the right script, a risk tier on every usable variant, confirmation text for
// every L3, undo / verify for every L2 / L3, VERIFIED_LOCAL only with evidence and only for this Windows machine, read-only diagnose steps.
using System.Text.Json;
using VAANI.OsAtlas;
using Xunit;

namespace VAANI.Tests.Atlas;

public class AtlasSchemaTests
{
    private static AtlasCatalog Shipped => AtlasCatalog.Shipped;

    public static IEnumerable<object[]> ActionIds => AtlasCatalog.Shipped.Actions.Select(a => new object[] { a.Id });
    public static IEnumerable<object[]> PlaybookIds => AtlasCatalog.Shipped.Playbooks.Select(p => new object[] { p.Id });

    [Fact]
    public void The_shipped_atlas_has_no_validator_issue()
    {
        var load = AtlasLoader.Load(AtlasLoader.EmbeddedSources());
        var issues = AtlasValidator.Validate(load);
        Assert.True(issues.Count == 0, string.Join("\n", issues));
        Assert.Empty(Shipped.Issues);
    }

    [Fact]
    public void The_seed_has_about_sixty_actions_in_eight_or_more_domains_and_six_playbooks()
    {
        Assert.InRange(Shipped.Actions.Count, 55, 400);
        Assert.True(Shipped.Actions.Select(a => a.Domain).Distinct().Count() >= 8);
        Assert.Equal(new[] { "pb.app_wont_start", "pb.disk_full", "pb.high_cpu", "pb.no_internet", "pb.no_sound", "pb.slow_pc" },
            Shipped.Playbooks.Select(p => p.Id).OrderBy(x => x, StringComparer.Ordinal));
    }

    [Fact]
    public void The_embedded_copy_is_exactly_the_repository_data()
    {
        var repo = AtlasLoader.DirectorySources(AtlasFx.DataDir());
        var embedded = AtlasLoader.EmbeddedSources();
        Assert.Equal(repo.Count, embedded.Count);
        Assert.Equal(AtlasLoader.HashOf(repo.Select(s => s with { Name = Path.GetFileName(s.Name) })), AtlasLoader.HashOf(embedded.Select(s => s with { Name = Path.GetFileName(s.Name) })));
    }

    [Fact]
    public void The_json_schema_file_exists_and_names_every_os_and_risk()
    {
        var path = Path.Combine(AtlasFx.DataDir(), "schema", "osatlas.v1.schema.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var text = doc.RootElement.GetRawText();
        foreach (var os in AtlasVocabulary.OsKeys) Assert.Contains("\"" + os + "\"", text);
        foreach (var r in new[] { "L1", "L2", "L3", "VERIFIED_LOCAL", "HELP_CHECKED", "REFERENCE_ONLY" }) Assert.Contains("\"" + r + "\"", text);
    }

    [Theory]
    [MemberData(nameof(ActionIds))]
    public void Every_action_has_all_eight_os_and_never_a_silent_gap(string id)
    {
        var a = Shipped.Get(id)!;
        Assert.Equal(AtlasVocabulary.OsKeys.OrderBy(x => x), a.Variants.Keys.OrderBy(x => x));
        foreach (var v in a.Variants.Values.Where(v => !v.Available)) Assert.False(string.IsNullOrWhiteSpace(v.Reason), id + " " + v.Os);
    }

    [Theory]
    [MemberData(nameof(ActionIds))]
    public void Every_action_is_findable_in_english_hindi_and_hinglish_by_its_own_intents(string id)
    {
        var a = Shipped.Get(id)!;
        foreach (var phrase in new[] { a.Intents.En[0], a.Intents.Hi[0], a.Intents.Hinglish[0] })
        {
            var hits = Shipped.Find(phrase, "windows11", 3, includeUnavailable: true);
            Assert.Contains(hits, h => h.Id == id);
        }
        Assert.Contains(a.Intents.Hi[0], c => c >= 'ऀ' && c <= 'ॿ');
        Assert.DoesNotContain(a.Intents.Hinglish[0], c => c >= 'ऀ' && c <= 'ॿ');
    }

    [Theory]
    [MemberData(nameof(ActionIds))]
    public void Every_changing_variant_has_undo_or_is_irreversible_and_has_a_check_and_L3_has_a_three_language_confirmation(string id)
    {
        var a = Shipped.Get(id)!;
        foreach (var v in a.Variants.Values.Where(v => v.Available && v.Risk >= AtlasRisk.L2))
        {
            Assert.True(v.Undo is not null || v.Irreversible, id + " " + v.Os);
            Assert.NotNull(v.Verify);
        }
        if (a.MaxRisk == AtlasRisk.L3)
        {
            Assert.NotNull(a.Confirm);
            Assert.Contains(a.Confirm!.Hi, c => c >= 'ऀ' && c <= 'ॿ');
            Assert.EndsWith("?", a.Confirm.En);
        }
    }

    [Theory]
    [MemberData(nameof(ActionIds))]
    public void Verified_local_only_on_windows_with_evidence_and_destructive_commands_are_L3(string id)
    {
        var a = Shipped.Get(id)!;
        foreach (var v in a.Variants.Values)
        {
            if (v.Verified == "VERIFIED_LOCAL") { Assert.True(AtlasVocabulary.IsWindows(v.Os)); Assert.False(string.IsNullOrWhiteSpace(v.VerifiedEvidence)); }
            if (v.IsCommand && AtlasValidator.IsDestructive(v.Argv)) Assert.Equal(AtlasRisk.L3, v.Risk);
            if (v.IsCommand) Assert.False(string.IsNullOrWhiteSpace(v.Source));
        }
    }

    [Theory]
    [MemberData(nameof(PlaybookIds))]
    public void Every_playbook_diagnoses_read_only_and_confirms_each_fix(string id)
    {
        var p = Shipped.GetPlaybook(id)!;
        foreach (var s in p.Diagnose)
            foreach (var v in Shipped.Get(s.ActionId)!.Variants.Values.Where(v => v.Available)) Assert.Equal(AtlasRisk.L1, v.Risk);
        Assert.All(p.Fixes, f => { Assert.NotNull(f.Confirm); Assert.True(f.Risk >= Shipped.Get(f.ActionId)!.MaxRisk); });
        Assert.NotEmpty(p.Verify);
        Assert.NotEmpty(p.Hints);
    }

    [Fact]
    public void Windows_11_read_only_commands_are_mostly_verified_on_this_machine()
    {
        var l1 = Shipped.Actions.Select(a => a.For("windows11")!).Where(v => v.IsCommand && v.Risk == AtlasRisk.L1 && !v.NeedsElevation).ToList();
        Assert.True(l1.Count(v => v.Verified == "VERIFIED_LOCAL") >= 35, "VERIFIED_LOCAL = " + l1.Count(v => v.Verified == "VERIFIED_LOCAL"));
        Assert.All(Shipped.Actions.Select(a => a.For("windows10")!), v => Assert.NotEqual("VERIFIED_LOCAL", v.Verified));   // never run on a Windows 10 PC
    }

    [Fact]
    public void Ios_has_no_terminal_commands()
    {
        Assert.DoesNotContain(Shipped.Actions, a => a.For("ios")!.IsCommand);
    }

    [Fact]
    public void Lookup_by_id_os_and_domain_is_direct()
    {
        Assert.Equal("netsh", Shipped.Get("windows11", "net.wifi.list")!.Argv[0]);
        Assert.Equal("nmcli", Shipped.Get("ubuntu", "net.wifi.list")!.Argv[0]);          // inherited from linux_generic
        Assert.Null(Shipped.Get("windows11", "no.such.action"));
        Assert.Contains(Shipped.ByDomain("network"), a => a.Id == "net.ping");
        Assert.Empty(Shipped.ByDomain("weather"));
    }

    [Fact]
    public void Inherit_copies_fields_but_never_the_verification_level()
    {
        var w10 = Shipped.Get("windows10", "net.ip.show")!;
        var w11 = Shipped.Get("windows11", "net.ip.show")!;
        Assert.Equal(w11.Argv, w10.Argv);
        Assert.Equal("VERIFIED_LOCAL", w11.Verified);
        Assert.Equal("REFERENCE_ONLY", w10.Verified);
    }
}
