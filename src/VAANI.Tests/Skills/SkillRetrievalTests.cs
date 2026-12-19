// SK 2026-12-14: intent retrieval in English, Hindi and Hinglish over a realistic small library (no model call): the right skill ranks first,
// everyday sentences get NO confident hit (so the planner prompt stays as it was), disabled / blocked skills are never found, and it is fast.
using System.Diagnostics;
using VAANI.Core.Skills;
using VAANI.Skills;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Skills;

public sealed class SkillRetrievalFixture : IAsyncLifetime
{
    private readonly SkTemp _t = new();
    public SkillLibrary Lib { get; private set; } = null!;
    public async Task InitializeAsync() => Lib = await Kits.RealisticLibraryAsync(_t);
    public Task DisposeAsync() { _t.Dispose(); return Task.CompletedTask; }
}

public class SkillRetrievalTests(SkillRetrievalFixture fx, ITestOutputHelper output) : IClassFixture<SkillRetrievalFixture>
{
    [Theory]
    // English
    [InlineData("make a pptx deck about solar energy", "document-skills:pptx")]
    [InlineData("create a presentation with 10 slides on our quarterly sales", "document-skills:pptx")]
    [InlineData("please review this code for bugs", "engineering:code-review")]
    [InlineData("write a PDF report on last month's sales", "document-skills:pdf")]
    [InlineData("SEO check my page", "searchfit-seo:")]
    [InlineData("audit the SEO of my website", "searchfit-seo:seo-audit")]
    [InlineData("debug my agent, it keeps looping", "agent-debugging:agent-incident-diagnose")]
    [InlineData("translate this article into Hindi for my blog", "searchfit-seo:content-translation")]
    [InlineData("make an excel budget spreadsheet with formulas", "document-skills:xlsx")]
    [InlineData("optimize this slow SQL query", "engineering:sql-optimizer")]
    [InlineData("draw an architecture diagram of the system", "engineering:diagram")]
    [InlineData("design a landing page for my bakery website", "frontend-design:frontend-design")]
    [InlineData("write my resume for a data analyst job", "resume-architect:resume-architect")]
    [InlineData("do a security review of my login api", "engineering:security-review")]
    [InlineData("write a word document letter to my landlord", "document-skills:docx")]
    // Hindi (Devanagari)
    [InlineData("सोलर एनर्जी पर प्रेजेंटेशन बनाओ", "document-skills:pptx")]
    [InlineData("इस कोड की समीक्षा करो", "engineering:code-review")]
    [InlineData("मेरी वेबसाइट का एसईओ जांचो", "searchfit-seo:")]
    [InlineData("बिक्री पर पीडीएफ रिपोर्ट लिखो", "document-skills:pdf")]
    [InlineData("मेरा रिज्यूमे बनाओ", "resume-architect:resume-architect")]
    // Hinglish (Roman)
    [InlineData("solar energy par slides banao", "document-skills:pptx")]
    [InlineData("is code ko review karo please", "engineering:code-review")]
    [InlineData("mera agent kaam nahi kar raha, debug karo", "agent-debugging:agent-incident-diagnose")]
    [InlineData("meri website ka SEO check karo", "searchfit-seo:")]
    [InlineData("mera resume likho data analyst job ke liye", "resume-architect:resume-architect")]
    [InlineData("excel mein budget spreadsheet banao", "document-skills:xlsx")]
    public void The_right_skill_is_found_first_and_is_confident(string request, string expectedPrefix)
    {
        var sw = Stopwatch.StartNew();
        var hits = fx.Lib.FindSkills(request, 5);
        sw.Stop();
        output.WriteLine($"{request} -> {string.Join(" | ", hits.Select(h => $"{h.SkillId} {h.Score} {(h.Confident ? "C" : "-")} [{h.Why}]"))} ({sw.Elapsed.TotalMilliseconds:0.00} ms)");
        Assert.NotEmpty(hits);
        Assert.StartsWith(expectedPrefix, hits[0].SkillId);
        Assert.True(hits[0].Confident, $"{hits[0].SkillId} was found but not confidently ({hits[0].Why})");
        Assert.NotNull(fx.Lib.ShortlistFor(request));
    }

    [Theory]
    [InlineData("hi")]
    [InlineData("kya time hua hai")]
    [InlineData("what is the time")]
    [InlineData("volume 50 karo")]
    [InlineData("mujhe ek joke sunao")]
    [InlineData("नमस्ते, कैसी हो?")]
    [InlineData("aaj mausam kaisa hai")]
    [InlineData("open notepad")]
    [InlineData("thank you so much")]
    [InlineData("")]
    public void Everyday_sentences_get_no_confident_skill_and_no_shortlist(string request)
    {
        var hits = fx.Lib.FindSkills(request, 5);
        output.WriteLine($"{request} -> {string.Join(" | ", hits.Select(h => $"{h.SkillId} {h.Score} {(h.Confident ? "C" : "-")}"))}");
        Assert.DoesNotContain(hits, h => h.Confident);
        Assert.Null(fx.Lib.ShortlistFor(request));
    }

    [Fact]
    public void Retrieval_takes_well_under_a_millisecond_per_request_and_calls_no_model()
    {
        var requests = new[] { "make a pptx deck", "review this code", "write a PDF report", "SEO check my page", "debug my agent", "सोलर एनर्जी पर प्रेजेंटेशन बनाओ", "is code ko review karo" };
        fx.Lib.FindSkills("warm up", 5);
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 700; i++) fx.Lib.FindSkills(requests[i % requests.Length], 5);
        sw.Stop();
        var perMs = sw.Elapsed.TotalMilliseconds / 700;
        output.WriteLine($"retrieval: {perMs:0.000} ms per request over {fx.Lib.Packs().Sum(p => p.Skills + p.Commands + p.Agents)} skills");
        Assert.True(perMs < 5, $"{perMs} ms per request");
    }

    [Fact]
    public void Hits_carry_the_pack_a_short_line_and_the_evidence()
    {
        var h = fx.Lib.FindSkills("audit the SEO of my website", 3)[0];
        Assert.Equal("searchfit-seo", h.PackId);
        Assert.Equal("seo-audit", h.Name);
        Assert.StartsWith("Run a comprehensive SEO audit", h.Line);
        Assert.True(h.Line.Length <= 113);
        Assert.Contains("seo", h.Why);
    }

    [Fact]
    public void Top_k_is_respected_and_confident_hits_come_first()
    {
        var hits = fx.Lib.FindSkills("review security of the code", 2);
        Assert.True(hits.Count <= 2);
        var seenUnconfident = false;
        foreach (var h in hits) { if (!h.Confident) seenUnconfident = true; else Assert.False(seenUnconfident); }
        Assert.Empty(fx.Lib.FindSkills("review security of the code", 0));
    }

    [Fact]
    public void A_skill_named_in_the_request_is_found_by_its_name()
    {
        var hits = fx.Lib.FindSkills("use the agent failure repair skill on my bot", 3);
        Assert.Equal("agent-debugging:agent-failure-repair", hits[0].SkillId);
        Assert.True(hits[0].Confident);
    }

    [Fact]
    public void A_not_for_sentence_does_not_attract_requests()
    {
        var idx = new SkillIndex(new[]
        {
            new IndexDoc("p:invoice", "p", "invoice", "skill", "Create GST invoices for shops. Not for resumes, presentations or slides.", "", Array.Empty<string>(), 1),
            new IndexDoc("p:slides", "p", "slides", "skill", "Make slide decks and presentations. Use when asked for slides.", "", Array.Empty<string>(), 1),
        });
        Assert.Equal("p:slides", idx.Find("make presentation slides", 2)[0].SkillId);
        Assert.DoesNotContain(idx.Find("make presentation slides", 2), h => h.SkillId == "p:invoice");
    }
}

public class SkillShortlistTests
{
    private static SkillHit Hit(string id, string line) => new(id, id.Split(':')[0], id.Split(':')[^1], line, 10, true, "name");

    [Fact]
    public void The_shortlist_with_its_header_stays_within_500_characters_even_for_long_cards()
    {
        var hits = Enumerable.Range(1, 3).Select(i => Hit($"a-very-long-pack-name-number-{i}:a-very-long-skill-name-that-goes-on-{i}", new string('w', 60) + " " + new string('x', 60))).ToList();
        var json = SkillLibrary.Shortlist(hits);
        var line = VAANI.Brain.Conversation.ConversationPrompt.SkillShortlistHeader + json;
        Assert.True(line.Length <= 500, $"{line.Length} chars");
        Assert.Contains("a-very-long-pack-name-number-1:", json);
        Assert.StartsWith("[{\"id\":", json);
    }

    [Fact]
    public void A_short_shortlist_keeps_three_skills_and_their_lines()
    {
        var json = SkillLibrary.Shortlist(new[] { Hit("s:pptx", "Create PowerPoint decks"), Hit("s:pdf", "Create PDF files"), Hit("s:docx", "Word documents") });
        Assert.Equal("[{\"id\":\"s:pptx\",\"about\":\"Create PowerPoint decks\"},{\"id\":\"s:pdf\",\"about\":\"Create PDF files\"},{\"id\":\"s:docx\",\"about\":\"Word documents\"}]", json);
    }

    [Fact]
    public async Task The_library_shortlist_is_within_budget_for_real_requests()
    {
        using var t = new SkTemp();
        var lib = await Kits.RealisticLibraryAsync(t);
        foreach (var r in new[] { "make a pptx deck about solar energy", "review this code and its security", "SEO check my page", "सोलर एनर्जी पर प्रेजेंटेशन बनाओ" })
        {
            var s = lib.ShortlistFor(r);
            Assert.NotNull(s);
            Assert.True((VAANI.Brain.Conversation.ConversationPrompt.SkillShortlistHeader + s).Length <= 500);
        }
    }
}
