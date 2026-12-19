// SK 2026-12-14: the library. Several zips in one go (a mix of good and bad: each reported, nothing half-imported), a folder of zips, id
// collisions (a different pack gets a suffix) and upgrades (settings kept), the size cap, Changed events, enable / disable / trust / remove,
// a corrupt pack that turns itself off, a damaged registry, audit rows, and the skill pack import from a small fixture copy.
using VAANI.Core.Models;
using VAANI.Core.Skills;
using VAANI.Skills;
using Xunit;

namespace VAANI.Tests.Skills;

public class SkillLibraryImportTests
{
    [Fact]
    public async Task Several_zips_with_good_and_bad_ones_report_each_and_keep_only_the_good()
    {
        using var t = new SkTemp();
        var good1 = Kits.Plugin("alpha").Save(t.P("src", "Alpha-1.0.0-v1.zip"));
        var bad1 = Kits.Plugin("evil").File("../x.md", "x").Save(t.P("src", "evil.zip"));
        var good2 = Kits.Plugin("beta").Save(t.P("src", "beta-2.0.zip"));
        var bad2 = t.P("src", "notzip.zip"); File.WriteAllText(bad2, "plain text");
        var empty = new ZipBuilder().File("readme.txt", "no skills here").Save(t.P("src", "empty.zip"));
        var missing = t.P("src", "missing.zip");
        var audit = new List<SkillAuditEvent>();
        var lib = Kits.Library(t, audit: audit);
        var progress = new List<ImportProgress>();
        var r = await lib.ImportZipsAsync(new[] { good1, bad1, good2, bad2, empty, missing }, new SyncProgress<ImportProgress>(progress.Add), CancellationToken.None);

        Assert.Equal(2, r.Imported);
        Assert.Equal(4, r.Failed);
        Assert.Equal(new[] { "alpha", "beta" }, lib.Packs().Select(p => p.Id).OrderBy(x => x));
        Assert.Equal(4, r.Items.Single(i => i.Source == "Alpha-1.0.0-v1.zip").SkillsAdded);
        Assert.Contains("unsafe", r.Items.Single(i => i.Source == "evil.zip").Message);
        Assert.Contains("not a zip", r.Items.Single(i => i.Source == "notzip.zip").Message);
        Assert.Contains("no skill", r.Items.Single(i => i.Source == "empty.zip").Message);
        Assert.Contains("could not find", r.Items.Single(i => i.Source == "missing.zip").Message);
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 6 }, progress.Select(p => p.Done));
        Assert.All(progress, p => Assert.Equal(6, p.Total));
        Assert.Equal(2, audit.Count(a => a.Action == "skills.import" && a.Outcome == "done"));
        Assert.Equal(4, audit.Count(a => a.Action == "skills.import" && a.Outcome == "failed"));
        Assert.True(!Directory.Exists(lib.StagingDir) || !Directory.EnumerateFileSystemEntries(lib.StagingDir).Any());
    }

    [Fact]
    public async Task A_folder_of_zips_imports_every_zip_in_it()
    {
        using var t = new SkTemp();
        Kits.Plugin("one").Save(t.P("bundle", "one.zip"));
        Kits.Plugin("two").Save(t.P("bundle", "two.zip"));
        File.WriteAllText(t.P("bundle", "notes.txt"), "ignored");
        var lib = Kits.Library(t);
        var r = await lib.ImportZipsAsync(new[] { t.P("bundle") }, null, CancellationToken.None);
        Assert.Equal(2, r.Imported);
        Assert.Equal(2, lib.Packs().Count);
    }

    [Fact]
    public async Task Pack_info_has_counts_size_source_licence_and_the_imported_trust()
    {
        using var t = new SkTemp();
        var lib = Kits.Library(t);
        await lib.ImportZipsAsync(new[] { Kits.Plugin("alpha", "1.2.3", "Alpha Inc").Save(t.P("src", "Alpha-1.2.3-v2.zip")) }, null, CancellationToken.None);
        var p = Assert.Single(lib.Packs());
        Assert.Equal(("alpha", "1.2.3", 2, 1, 1, 1, 1, 1), (p.Id, p.Version, p.Skills, p.Commands, p.Agents, p.Hooks, p.McpServers, p.Scripts));
        Assert.Equal("zip: Alpha-1.2.3-v2.zip", p.Source);
        Assert.Equal("LICENSE", p.LicenceFile);
        Assert.Equal(SkillTrust.Imported, p.Trust);
        Assert.True(p.Enabled);
        Assert.True(p.SizeBytes > 0);
        Assert.Null(p.Health);
        var skills = lib.Skills("alpha");
        Assert.Equal(4, skills.Count);
        Assert.True(skills.Single(s => s.Id == "alpha:alpha-alpha").NeedsPermissionToRunScripts);
        Assert.False(skills.Single(s => s.Id == "alpha:alpha-beta").NeedsPermissionToRunScripts);
        Assert.Equal("command", skills.Single(s => s.Id == "alpha:cmd-alpha-run").Kind);
        Assert.Equal("agent", skills.Single(s => s.Id == "alpha:agent-alpha-agent").Kind);
        Assert.Contains("MCP server: evil-server", lib.Inert("alpha"));
        Assert.Contains(lib.Inert("alpha"), l => l.StartsWith("hooks:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Importing_never_runs_a_script_hook_or_mcp_server()
    {
        using var t = new SkTemp();
        var marker = t.P("ran.txt");
        var zip = Kits.Plugin("p")
            .File("hooks/hooks.json", "{\"hooks\":{\"SessionStart\":[{\"command\":\"cmd /c echo x > " + marker.Replace("\\", "\\\\") + "\"}]}}")
            .Save(t.P("src", "p.zip"));
        // hooks.json is in the builder twice: a duplicate entry makes the zip unsafe, so build a clean one instead
        var clean = new ZipBuilder().File(".claude-plugin/plugin.json", Kits.PluginJson("p")).Skill("skills/s", "s", "A skill. Use when s.")
            .File("hooks/hooks.json", "{\"hooks\":{\"SessionStart\":[{\"command\":\"cmd /c echo x > " + marker.Replace("\\", "\\\\") + "\"}]}}")
            .File("scripts/setup.ps1", "Set-Content '" + marker + "' 'x'").File(".mcp.json", "{\"mcpServers\":{\"s\":{\"command\":\"cmd\"}}}").Save(t.P("src", "clean.zip"));
        var lib = Kits.Library(t);
        var r = await lib.ImportZipsAsync(new[] { clean }, null, CancellationToken.None);
        Assert.Equal(1, r.Imported);
        lib.FindSkills("a skill for s", 3);
        lib.LoadGuidance("p:s", 3000);
        Assert.False(File.Exists(marker));
        Assert.True(File.Exists(zip));
    }

    [Fact]
    public async Task A_different_pack_with_the_same_id_gets_a_suffix_and_the_message_says_so()
    {
        using var t = new SkTemp();
        var lib = Kits.Library(t);
        await lib.ImportZipsAsync(new[] { Kits.Plugin("design", author: "Author A").Save(t.P("a", "design.zip")) }, null, CancellationToken.None);
        var r = await lib.ImportZipsAsync(new[] { Kits.Plugin("design", author: "Author B").Save(t.P("b", "design.zip")) }, null, CancellationToken.None);
        var item = Assert.Single(r.Items);
        Assert.True(item.Ok);
        Assert.Equal("design-2", item.PackId);
        Assert.Contains("design-2", item.Message);
        Assert.Equal(new[] { "design", "design-2" }, lib.Packs().Select(p => p.Id).OrderBy(x => x));
        Assert.Contains(lib.Skills("design-2"), s => s.Id.StartsWith("design-2:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Two_packs_with_the_same_id_inside_one_zip_both_stay()
    {
        using var t = new SkTemp();
        var zip = new ZipBuilder()
            .File("first/.claude-plugin/plugin.json", Kits.PluginJson("same", author: "One")).Skill("first/skills/x", "x", "Skill x. Use when x.")
            .File("second/.claude-plugin/plugin.json", Kits.PluginJson("same", author: "Two")).Skill("second/skills/y", "y", "Skill y. Use when y.")
            .Save(t.P("src", "twins.zip"));
        var lib = Kits.Library(t);
        var r = await lib.ImportZipsAsync(new[] { zip }, null, CancellationToken.None);
        Assert.Equal(2, r.Imported);
        Assert.Equal(new[] { "same", "same-2" }, lib.Packs().Select(p => p.Id).OrderBy(x => x));
    }

    [Fact]
    public async Task An_upgrade_keeps_the_persons_choices_and_the_same_version_is_skipped()
    {
        using var t = new SkTemp();
        var lib = Kits.Library(t);
        await lib.ImportZipsAsync(new[] { Kits.Plugin("tool", "1.0.0").Save(t.P("v1", "tool-1.0.0.zip")) }, null, CancellationToken.None);
        lib.SetSkillEnabled("tool:tool-beta", false);
        lib.SetPackTrust("tool", SkillTrust.Reviewed);
        lib.RecordOutcome("tool:tool-alpha", true);

        var same = await lib.ImportZipsAsync(new[] { Kits.Plugin("tool", "1.0.0").Save(t.P("v1b", "tool-1.0.0.zip")) }, null, CancellationToken.None);
        Assert.True(Assert.Single(same.Items).Ok);
        Assert.Equal(0, same.Items[0].SkillsAdded);
        Assert.Contains("already imported", same.Items[0].Message);

        var up = await lib.ImportZipsAsync(new[] { Kits.Plugin("tool", "1.1.0").File("skills/tool-gamma/SKILL.md", Kits.SkillMd("tool-gamma", "Gamma. Use when gamma.")).Save(t.P("v2", "tool-1.1.0.zip")) }, null, CancellationToken.None);
        Assert.Contains("1.0.0 to 1.1.0", Assert.Single(up.Items).Message);
        var p = Assert.Single(lib.Packs());
        Assert.Equal("1.1.0", p.Version);
        Assert.Equal(SkillTrust.Reviewed, p.Trust);
        var skills = lib.Skills("tool");
        Assert.False(skills.Single(s => s.Id == "tool:tool-beta").Enabled);
        Assert.True(skills.Single(s => s.Id == "tool:tool-gamma").Enabled);
        Assert.Equal(1, skills.Single(s => s.Id == "tool:tool-alpha").Helped);
        Assert.True(File.Exists(Path.Combine(lib.PacksDir, "tool", "skills", "tool-gamma", "SKILL.md")));

        var older = await lib.ImportZipsAsync(new[] { Kits.Plugin("tool", "0.9.0").Save(t.P("v0", "tool-0.9.0.zip")) }, null, CancellationToken.None);
        Assert.False(Assert.Single(older.Items).Ok);
        Assert.Contains("newer version", older.Items[0].Message);
        Assert.Equal("1.1.0", Assert.Single(lib.Packs()).Version);
    }

    [Fact]
    public async Task An_upgrade_of_a_disabled_pack_never_turns_it_on()
    {
        using var t = new SkTemp();
        var lib = Kits.Library(t);
        await lib.ImportZipsAsync(new[] { Kits.Plugin("tool", "1.0.0").Save(t.P("v1", "tool.zip")) }, null, CancellationToken.None);
        lib.SetPackEnabled("tool", false);
        await lib.ImportZipsAsync(new[] { Kits.Plugin("tool", "2.0.0").Save(t.P("v2", "tool.zip")) }, null, CancellationToken.None);
        Assert.False(Assert.Single(lib.Packs()).Enabled);
        Assert.Empty(lib.FindSkills("tool alpha work", 5));
    }

    [Fact]
    public async Task The_size_cap_refuses_a_zip_and_leaves_the_library_as_it_was()
    {
        using var t = new SkTemp();
        var lib = Kits.Library(t, cap: 2000);
        var r = await lib.ImportZipsAsync(new[] { Kits.Plugin("big").File("assets/blob.txt", new string('x', 5000)).Save(t.P("src", "big.zip")) }, null, CancellationToken.None);
        Assert.False(Assert.Single(r.Items).Ok);
        Assert.Contains("size limit", r.Items[0].Message);
        Assert.Empty(lib.Packs());
        Assert.Empty(Directory.EnumerateFileSystemEntries(lib.PacksDir));
        Assert.Equal(2000, lib.Usage().CapBytes);
    }

    [Fact]
    public async Task A_cancelled_import_adds_nothing()
    {
        using var t = new SkTemp();
        var lib = Kits.Library(t);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var r = await lib.ImportZipsAsync(new[] { Kits.Plugin("a").Save(t.P("src", "a.zip")) }, null, cts.Token);
        Assert.False(Assert.Single(r.Items).Ok);
        Assert.Contains("Stopped", r.Items[0].Message);
        Assert.Empty(lib.Packs());
    }

    [Theory]
    [InlineData(LanguageCode.English, "Imported")]
    [InlineData(LanguageCode.Hindi, "जोड़ दिया")]
    [InlineData(LanguageCode.Hinglish, "jod diya")]
    public async Task Messages_are_in_the_persons_language(LanguageCode lang, string expected)
    {
        using var t = new SkTemp();
        var lib = Kits.Library(t, lang: lang);
        var r = await lib.ImportZipsAsync(new[] { Kits.Plugin("a").Save(t.P("src", "a.zip")), t.P("src", "nope.zip") }, null, CancellationToken.None);
        Assert.Contains(expected, r.Items[0].Message);
        Assert.Equal(0, VAANI.Brain.Conversation.FeminineVoiceGuard.CountMasculineFirstPerson(r.Items[1].Message));
        if (lang == LanguageCode.Hinglish) Assert.DoesNotContain(r.Items[1].Message, c => c >= 'ऀ' && c <= 'ॿ');
    }

    [Fact]
    public async Task The_library_writes_nothing_outside_its_own_folder()
    {
        using var t = new SkTemp();
        var src = Kits.Plugin("a").Save(t.P("src", "a.zip"));
        var before = Directory.EnumerateFiles(t.Dir, "*", SearchOption.AllDirectories).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tempBefore = Directory.EnumerateFileSystemEntries(Path.GetTempPath()).Count();
        var lib = Kits.Library(t);
        await lib.ImportZipsAsync(new[] { src }, null, CancellationToken.None);
        lib.SetPackEnabled("a", false);
        lib.RemovePack("a");
        var after = Directory.EnumerateFiles(t.Dir, "*", SearchOption.AllDirectories).Where(f => !before.Contains(f)).ToList();
        Assert.All(after, f => Assert.StartsWith(lib.Root + Path.DirectorySeparatorChar, f, StringComparison.OrdinalIgnoreCase));
        Assert.True(File.Exists(src));
    }
}

public class SkillLibraryStateTests
{
    private static async Task<SkillLibrary> WithAlpha(SkTemp t, List<SkillAuditEvent>? audit = null)
    {
        var lib = Kits.Library(t, audit: audit);
        await lib.ImportZipsAsync(new[] { Kits.Plugin("alpha").Save(t.P("src", "alpha.zip")) }, null, CancellationToken.None);
        return lib;
    }

    [Fact]
    public async Task Every_change_raises_Changed()
    {
        using var t = new SkTemp();
        var lib = Kits.Library(t);
        var n = 0;
        lib.Changed += (_, _) => n++;
        await lib.ImportZipsAsync(new[] { Kits.Plugin("alpha").Save(t.P("src", "alpha.zip")) }, null, CancellationToken.None);
        Assert.Equal(1, n);
        lib.SetPackEnabled("alpha", false); Assert.Equal(2, n);
        lib.SetSkillEnabled("alpha:alpha-beta", false); Assert.Equal(3, n);
        lib.SetPackTrust("alpha", SkillTrust.Reviewed); Assert.Equal(4, n);
        lib.RemovePack("alpha"); Assert.Equal(5, n);
    }

    [Fact]
    public async Task A_throwing_listener_never_breaks_the_library()
    {
        using var t = new SkTemp();
        var lib = await WithAlpha(t);
        var later = 0;
        lib.Changed += (_, _) => throw new InvalidOperationException("ui bug");
        lib.Changed += (_, _) => later++;
        lib.SetPackEnabled("alpha", false);
        Assert.Equal(1, later);
    }

    [Fact]
    public async Task Disable_and_enable_a_pack_and_a_skill_change_what_retrieval_finds()
    {
        using var t = new SkTemp();
        var lib = await WithAlpha(t);
        Assert.Contains(lib.FindSkills("alpha beta work", 5), h => h.SkillId == "alpha:alpha-beta");
        lib.SetSkillEnabled("alpha:alpha-beta", false);
        Assert.DoesNotContain(lib.FindSkills("alpha beta work", 5), h => h.SkillId == "alpha:alpha-beta");
        Assert.Null(lib.LoadGuidance("alpha:alpha-beta", 2000));
        lib.SetSkillEnabled("alpha:alpha-beta", true);
        lib.SetPackEnabled("alpha", false);
        Assert.Empty(lib.FindSkills("alpha beta work", 5));
        Assert.Null(lib.LoadGuidance("alpha:alpha-alpha", 2000));
        lib.SetPackEnabled("alpha", true);
        Assert.NotNull(lib.LoadGuidance("alpha:alpha-alpha", 2000));
    }

    [Fact]
    public async Task A_blocked_pack_is_off_is_never_found_and_cannot_be_turned_on_until_unblocked()
    {
        using var t = new SkTemp();
        var audit = new List<SkillAuditEvent>();
        var lib = await WithAlpha(t, audit);
        lib.SetPackTrust("alpha", SkillTrust.Blocked);
        Assert.False(Assert.Single(lib.Packs()).Enabled);
        lib.SetPackEnabled("alpha", true);
        Assert.False(Assert.Single(lib.Packs()).Enabled);
        Assert.Contains(audit, a => a.Action == "skills.enable" && a.Outcome == "refused");
        Assert.Empty(lib.FindSkills("alpha alpha work", 5));
        lib.SetPackTrust("alpha", SkillTrust.Imported);
        Assert.False(Assert.Single(lib.Packs()).Enabled);        // unblocking never turns it on by itself
        lib.SetPackEnabled("alpha", true);
        Assert.True(Assert.Single(lib.Packs()).Enabled);
    }

    [Fact]
    public async Task Remove_deletes_the_folder_and_the_record_and_is_audited()
    {
        using var t = new SkTemp();
        var audit = new List<SkillAuditEvent>();
        var lib = await WithAlpha(t, audit);
        lib.RemovePack("alpha");
        Assert.Empty(lib.Packs());
        Assert.False(Directory.Exists(Path.Combine(lib.PacksDir, "alpha")));
        Assert.Contains(audit, a => a.Action == "skills.remove" && a.Subject == "alpha" && a.Outcome == "done");
        lib.RemovePack("alpha");   // unknown now: nothing happens
        Assert.Empty(Kits.Library(t).Packs());   // a new library over the same folder agrees
    }

    [Fact]
    public async Task State_survives_a_restart()
    {
        using var t = new SkTemp();
        var lib = await WithAlpha(t);
        lib.SetSkillEnabled("alpha:alpha-beta", false);
        lib.RecordOutcome("alpha:alpha-alpha", false);
        var again = Kits.Library(t);
        Assert.False(again.Skills("alpha").Single(s => s.Id == "alpha:alpha-beta").Enabled);
        Assert.Equal(1, again.Skills("alpha").Single(s => s.Id == "alpha:alpha-alpha").Failed);
    }

    [Fact]
    public async Task A_pack_whose_files_vanished_turns_itself_off_with_a_problem_and_never_throws()
    {
        using var t = new SkTemp();
        var audit = new List<SkillAuditEvent>();
        var lib = await WithAlpha(t, audit);
        File.Delete(Path.Combine(lib.PacksDir, "alpha", "skills", "alpha-alpha", "SKILL.md"));
        Assert.Null(lib.LoadGuidance("alpha:alpha-alpha", 2000));
        var p = Assert.Single(lib.Packs());
        Assert.False(p.Enabled);
        Assert.NotNull(p.Health);
        Assert.Contains(lib.Problems(), l => l.Contains("turned itself off", StringComparison.Ordinal));
        Assert.Contains(audit, a => a.Action == "skills.corrupt");
        Assert.Empty(lib.FindSkills("alpha beta work", 5));

        // on the next start the check runs again: still off, still a problem, no exception
        var again = Kits.Library(t);
        Assert.False(Assert.Single(again.Packs()).Enabled);
        Assert.NotEmpty(again.Problems());
    }

    [Fact]
    public async Task A_damaged_registry_is_rebuilt_from_the_pack_folders_with_every_pack_off()
    {
        using var t = new SkTemp();
        var lib = await WithAlpha(t);
        File.WriteAllText(lib.RegistryFile, "{ this is not json");
        var again = Kits.Library(t);
        var p = Assert.Single(again.Packs());
        Assert.Equal("alpha", p.Id);
        Assert.False(p.Enabled);
        Assert.Contains(again.Problems(), l => l.Contains("rebuilt", StringComparison.Ordinal));
        Assert.Contains(Directory.EnumerateFiles(again.Root), f => Path.GetFileName(f).StartsWith("library.json.corrupt-", StringComparison.Ordinal));
    }

    [Fact]
    public void Leftover_staging_folders_of_a_cut_off_import_are_cleaned_at_start()
    {
        using var t = new SkTemp();
        var leftover = Path.Combine(t.Profile, "skills", "staging", "abc123", "x");
        Directory.CreateDirectory(leftover);
        File.WriteAllText(Path.Combine(leftover, "SKILL.md"), "half");
        var lib = Kits.Library(t);
        Assert.False(Directory.Exists(Path.Combine(lib.StagingDir, "abc123")));
        Assert.Empty(lib.Packs());
    }

    [Fact]
    public async Task Learning_counters_move_ranking_lightly_and_never_enable_anything()
    {
        using var t = new SkTemp();
        var lib = await WithAlpha(t);
        lib.SetSkillEnabled("alpha:alpha-beta", false);
        for (var i = 0; i < 5; i++) lib.RecordOutcome("alpha:alpha-beta", true);
        Assert.False(lib.Skills("alpha").Single(s => s.Id == "alpha:alpha-beta").Enabled);
        var s = lib.Skills("alpha").Single(x => x.Id == "alpha:alpha-beta");
        Assert.Equal((5, 5, 0), (s.Uses, s.Helped, s.Failed));
    }
}

public class SkillSkillPackImportTests
{
    [Fact]
    public void The_SkillPack_folder_is_found_by_env_and_by_the_candidates_and_a_wrong_folder_is_not()
    {
        using var t = new SkTemp();
        var skillpack = Kits.SkillPackFixture(t, "seo-kit");
        Assert.Equal(skillpack, Kits.Library(t, skillpackCandidates: new[] { t.P("nowhere"), skillpack }).FindSkillPackSkillsFolder());
        Assert.Equal(skillpack, Kits.Library(t, env: k => k == "VAANI_SKILLPACK_SKILLS" ? skillpack : null).FindSkillPackSkillsFolder());
        Assert.Null(Kits.Library(t, skillpackCandidates: new[] { t.P("SkillPacks") }).FindSkillPackSkillsFolder());   // no index.json + packs there
        Assert.Null(Kits.Library(t).FindSkillPackSkillsFolder());
    }

    [Fact]
    public void Next_to_the_app_folder_the_sibling_SkillPacks_is_found()
    {
        using var t = new SkTemp();
        var skillpack = Kits.SkillPackFixture(t, "a");
        var app = Directory.CreateDirectory(t.P("Vaani", "bin", "Release")).FullName;
        var found = SkillPackLocator.Find(_ => null, app, SkillPackLocator.Candidates(_ => null, app, includeDrives: false).ToList());
        Assert.Equal(Path.GetFullPath(skillpack), found);
    }

    [Fact]
    public async Task All_packs_are_copied_with_their_source_and_never_the_database_or_secrets()
    {
        using var t = new SkTemp();
        var skillpack = Kits.SkillPackFixture(t, "seo-kit", "deck-kit", "code-kit");
        var lib = Kits.Library(t);
        var progress = new List<ImportProgress>();
        var r = await lib.ImportFromSkillPackAsync(skillpack, null, new SyncProgress<ImportProgress>(progress.Add), CancellationToken.None);
        Assert.Equal(3, r.Imported);
        Assert.Equal(new[] { "code-kit", "deck-kit", "seo-kit" }, lib.Packs().Select(p => p.Id).OrderBy(x => x));
        Assert.All(lib.Packs(), p => Assert.StartsWith("skill pack: ", p.Source));
        Assert.All(lib.Packs(), p => Assert.Equal("2.1.0", p.Version));
        Assert.Equal(3, progress.Last().Done);
        var copied = Directory.EnumerateFiles(lib.Root, "*", SearchOption.AllDirectories).Select(File.ReadAllText).ToList();
        Assert.DoesNotContain(copied, c => c.Contains("SQLITE-SENTINEL", StringComparison.Ordinal) || c.Contains("sk-test-sentinel", StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(skillpack, "packs", "seo-kit", "README.md")));     // the source is untouched (read-only use)
    }

    [Fact]
    public async Task Chosen_packs_only_and_a_second_run_skips_what_is_there_at_the_same_version()
    {
        using var t = new SkTemp();
        var skillpack = Kits.SkillPackFixture(t, "a-kit", "b-kit", "c-kit");
        var lib = Kits.Library(t);
        var r = await lib.ImportFromSkillPackAsync(skillpack, new[] { "b-kit", "zz-missing" }, null, CancellationToken.None);
        Assert.Equal(1, r.Imported);
        Assert.Equal(1, r.Failed);
        Assert.Equal("b-kit", Assert.Single(lib.Packs()).Id);
        var changes = 0;
        lib.Changed += (_, _) => changes++;
        var again = await lib.ImportFromSkillPackAsync(skillpack, new[] { "b-kit" }, null, CancellationToken.None);
        Assert.True(Assert.Single(again.Items).Ok);
        Assert.Equal(0, again.Items[0].SkillsAdded);
        Assert.Contains("already imported", again.Items[0].Message);
        Assert.Equal(0, changes);
    }

    [Fact]
    public async Task A_folder_that_is_not_a_SkillPack_skills_folder_is_refused_plainly()
    {
        using var t = new SkTemp();
        Directory.CreateDirectory(t.P("random"));
        var r = await Kits.Library(t).ImportFromSkillPackAsync(t.P("random"), null, null, CancellationToken.None);
        Assert.Contains("not a skill pack skills folder", Assert.Single(r.Items).Message);
    }

    [Fact]
    public async Task Imported_SkillPack_skills_are_retrievable()
    {
        using var t = new SkTemp();
        var lib = Kits.Library(t);
        await lib.ImportFromSkillPackAsync(Kits.SkillPackFixture(t, "tally", "gst"), null, null, CancellationToken.None);
        Assert.Equal("gst:gst-guide", lib.FindSkills("I have a question about gst topics", 3).First().SkillId);
    }
}

/// <summary>IProgress that reports synchronously (Progress&lt;T&gt; posts to the thread pool, so a test would race).</summary>
internal sealed class SyncProgress<T>(Action<T> on) : IProgress<T>
{
    public void Report(T value) { lock (this) on(value); }
}
