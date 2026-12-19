// SK 2026-12-14: frontmatter (agentskills.io / Claude plugin conventions) and the pack layouts skill pack imports: Claude plugin, bare skill
// folder, marketplace, wrapper folder, several packs side by side; hooks / MCP servers / scripts are counted and listed, never run.
using VAANI.Skills;
using Xunit;

namespace VAANI.Tests.Skills;

public class SkillFrontmatterTests
{
    [Fact]
    public void Plain_quoted_folded_and_list_values_are_read()
    {
        var f = Frontmatter.Parse("---\nname: seo-audit\ndescription: \"Run an \\\"SEO\\\" audit\"\nlong: >\n  first line\n  second line\nlit: |\n  a\n  b\ntriggers:\n  - check seo\n  - audit my site\nmetadata:\n  author: x\n---\n# Body\ntext");
        Assert.True(f.HadFrontmatter);
        Assert.Equal("seo-audit", f.Meta["name"]);
        Assert.Equal("Run an \"SEO\" audit", f.Meta["description"]);
        Assert.Equal("first line second line", f.Meta["long"]);
        Assert.Equal("a\nb", f.Meta["lit"]);
        Assert.Equal("check seo; audit my site", f.Meta["triggers"]);
        Assert.False(f.Meta.ContainsKey("metadata"));
        Assert.StartsWith("# Body", f.Body);
    }

    [Fact]
    public void Crlf_a_bom_and_single_quotes_are_handled()
    {
        var f = Frontmatter.Parse("﻿---\r\nname: 'it''s'\r\ndescription: one\r\n  two\r\n---\r\nbody");
        Assert.Equal("it's", f.Meta["name"]);
        Assert.Equal("one two", f.Meta["description"]);
        Assert.Equal("body", f.Body);
    }

    [Theory]
    [InlineData("no frontmatter at all")]
    [InlineData("---\nname: x\nnever closed")]
    [InlineData("")]
    public void Text_without_a_closed_block_has_no_frontmatter(string text)
    {
        var f = Frontmatter.Parse(text);
        Assert.False(f.HadFrontmatter);
        Assert.Empty(f.Meta);
    }

    [Theory]
    [InlineData("pdf", true)]
    [InlineData("seo-audit", true)]
    [InlineData("a1-b2", true)]
    [InlineData("SEO-Audit", false)]
    [InlineData("-lead", false)]
    [InlineData("trail-", false)]
    [InlineData("dou--ble", false)]
    [InlineData("has space", false)]
    [InlineData("", false)]
    public void The_agentskills_name_rule_is_checked(string name, bool ok) => Assert.Equal(ok, Frontmatter.IsValidName(name));

    [Theory]
    [InlineData("SearchFit SEO", "searchfit-seo")]
    [InlineData("  Agent  Debugging!! ", "agent-debugging")]
    [InlineData("स्किल", "")]
    public void Slugs_are_lower_case_with_single_hyphens(string s, string expected) => Assert.Equal(expected, Frontmatter.Slug(s));

    [Theory]
    [InlineData("SearchFit SEO-1.0.0-v41.zip", "searchfit-seo", "1.0.0")]
    [InlineData("Agent Debugging-0.1.1-v1.zip", "agent-debugging", "0.1.1")]
    [InlineData("coding-skills-0.2.0-v2", "coding-skills", "0.2.0")]
    [InlineData("loose-skills.zip", "loose-skills", "")]
    [InlineData("pack-v3.zip", "pack", "")]
    public void Pack_file_names_give_the_base_and_the_version(string file, string b, string v) => Assert.Equal((b, v), PackScanner.ParsePackName(file));

    [Theory]
    [InlineData("1.2.10", "1.2.9", 1)]
    [InlineData("2.0", "2.0.0", 0)]
    [InlineData("1.0.0", "1.0.1", -1)]
    public void Versions_compare_numerically(string a, string b, int sign) => Assert.Equal(sign, Math.Sign(PackScanner.CompareVersions(a, b)));
}

public class SkillPackScanTests
{
    private static string Extract(SkTemp t, ZipBuilder b, string name = "p.zip")
    {
        var zip = b.Save(t.P("src", name));
        var dir = t.P("x");
        SafeExtract.ExtractZip(zip, dir, ExtractLimits.Default, CancellationToken.None);
        return dir;
    }

    [Fact]
    public void A_claude_plugin_is_one_pack_and_everything_is_counted_but_nothing_runs()
    {
        using var t = new SkTemp();
        var dir = Extract(t, Kits.Plugin("alpha", "1.4.0", "Alpha Inc"));
        var roots = PackScanner.FindPackRoots(dir, "alpha.zip", ExtractLimits.Default, 0, CancellationToken.None);
        var sp = PackScanner.Index(Assert.Single(roots).Dir, "alpha.zip", CancellationToken.None);
        Assert.Equal("alpha", sp.Id);
        Assert.Equal("1.4.0", sp.Version);
        Assert.Equal("Alpha Inc", sp.Author);
        Assert.Equal(2, sp.Count("skill"));
        Assert.Equal(1, sp.Count("command"));
        Assert.Equal(1, sp.Count("agent"));
        Assert.Equal(1, sp.Hooks);
        Assert.Equal(new[] { "evil-server" }, sp.McpServers);
        Assert.Contains("skills/alpha-alpha/scripts/run.py", sp.Scripts);
        Assert.Equal("LICENSE", sp.LicenceFile);
        Assert.Contains("skills/alpha-alpha/scripts/run.py", sp.Items.Single(i => i.Name == "alpha-alpha").Scripts);
        Assert.Empty(sp.Items.Single(i => i.Name == "alpha-beta").Scripts);
        Assert.False(File.Exists(Path.Combine(Path.GetTempPath(), "calc-ran.txt")));
    }

    [Fact]
    public void A_bare_skill_folder_and_a_wrapper_folder_are_found()
    {
        using var t = new SkTemp();
        var dir = Extract(t, new ZipBuilder().File("My Skill/SKILL.md", Kits.SkillMd("my-skill", "Does my thing. Use when asked for my thing.")));
        var root = Assert.Single(PackScanner.FindPackRoots(dir, "my-skill-1.0.zip", ExtractLimits.Default, 0, CancellationToken.None));
        var sp = PackScanner.Index(root.Dir, root.FallbackName, CancellationToken.None);
        Assert.Equal("my-skill", sp.Id);
        Assert.Equal("my-skill", Assert.Single(sp.Items).Name);
    }

    [Fact]
    public void Several_packs_side_by_side_and_a_marketplace_give_several_packs()
    {
        using var t = new SkTemp();
        var dir = Extract(t, new ZipBuilder()
            .File("one/SKILL.md", Kits.SkillMd("one", "The first skill. Use when one is needed."))
            .File("two/SKILL.md", Kits.SkillMd("two", "The second skill. Use when two is needed.")));
        Assert.Equal(2, PackScanner.FindPackRoots(dir, "x.zip", ExtractLimits.Default, 0, CancellationToken.None).Count);

        using var t2 = new SkTemp();
        var market = Extract(t2, new ZipBuilder()
            .File(".claude-plugin/marketplace.json", "{\"name\":\"m\",\"plugins\":[{\"name\":\"a\",\"source\":\"./plugins/a\"},{\"name\":\"b\",\"source\":\"./plugins/b\"},{\"name\":\"evil\",\"source\":\"../../outside\"}]}")
            .File("plugins/a/.claude-plugin/plugin.json", Kits.PluginJson("a"))
            .Skill("plugins/a/skills/a1", "a1", "Skill a1. Use when a1.")
            .File("plugins/b/.claude-plugin/plugin.json", Kits.PluginJson("b"))
            .Skill("plugins/b/skills/b1", "b1", "Skill b1. Use when b1."));
        var roots = PackScanner.FindPackRoots(market, "m.zip", ExtractLimits.Default, 0, CancellationToken.None);
        Assert.Equal(new[] { "a", "b" }, roots.Select(r => Path.GetFileName(r.Dir)).OrderBy(x => x));
    }

    [Fact]
    public void A_skill_without_a_name_uses_its_folder_and_one_without_any_description_is_skipped()
    {
        using var t = new SkTemp();
        var dir = Extract(t, new ZipBuilder()
            .File(".claude-plugin/plugin.json", Kits.PluginJson("p"))
            .File("skills/from-folder/SKILL.md", "---\ndescription: Named after its folder. Use when testing.\n---\nbody")
            .File("skills/empty/SKILL.md", "---\nname: empty\n---\nshort")
            .File("skills/para/SKILL.md", "# Title\n\nThis paragraph is long enough to describe what the skill does for people.\n")
            .File("skills/Bad Name/SKILL.md", "---\nname: Bad Name!!\ndescription: Its name is fixed to a slug. Use when testing.\n---\nbody"));
        var sp = PackScanner.Index(dir, "p.zip", CancellationToken.None);
        Assert.Contains(sp.Items, i => i.Name == "from-folder");
        Assert.Contains(sp.Items, i => i.Name == "para" && i.Description.StartsWith("This paragraph", StringComparison.Ordinal));
        Assert.Contains(sp.Items, i => i.Name == "bad-name" && i.NameWasFixed);
        Assert.DoesNotContain(sp.Items, i => i.Name == "empty");
        Assert.Equal(1, sp.InvalidItems);
    }

    [Fact]
    public void The_same_skill_shipped_twice_is_indexed_once()
    {
        using var t = new SkTemp();
        var md = Kits.SkillMd("twin", "The twin skill. Use when twins.");
        var dir = Extract(t, new ZipBuilder().File(".claude-plugin/plugin.json", Kits.PluginJson("p")).File("skills/twin/SKILL.md", md).File(".codex/skills/twin/SKILL.md", md));
        Assert.Single(PackScanner.Index(dir, "p.zip", CancellationToken.None).Items);
    }

    [Fact]
    public void The_content_hash_changes_with_the_content_only()
    {
        using var t = new SkTemp();
        var a = PackScanner.Index(Extract(t, Kits.Plugin("h")), "h.zip", CancellationToken.None);
        using var t2 = new SkTemp();
        var b = PackScanner.Index(Extract(t2, Kits.Plugin("h")), "h.zip", CancellationToken.None);
        using var t3 = new SkTemp();
        var c = PackScanner.Index(Extract(t3, Kits.Plugin("h").File("extra.md", "changed")), "h.zip", CancellationToken.None);
        Assert.Equal(a.ContentHash, b.ContentHash);
        Assert.NotEqual(a.ContentHash, c.ContentHash);
    }
}
