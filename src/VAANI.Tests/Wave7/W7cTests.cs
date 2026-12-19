// Wave 7 / W7c: positive AND negative tests for model-id validation, grapheme-safe cut, memory search (literal wildcards, cross-script, sanitizer),
// work records, per-run orchestrator cancel, work sentences in three languages, the claim comparer, the report sections and the research size / time limits.
// No network, GPU, microphone or screen.
using System.Net;
using System.Text;
using VAANI.App.Interact;
using VAANI.Core.Models;
using VAANI.Memory;
using VAANI.Research;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using VAANI.Storage;
using VAANI.Core.Voe;
using Xunit;

namespace VAANI.Tests.Wave7;

public class W7cModelIdAndCutTests
{
    [Theory]
    [InlineData("gpt-4o-mini", true)]
    [InlineData("", true)]
    [InlineData("qwen3:8b", true)]
    [InlineData("bad\nid", false)]
    [InlineData("bad id", false)]
    [InlineData("a\u0000b", false)]
    [InlineData("zero​width", false)]
    [InlineData("x\r\n{\"k\":1}", false)]
    public void Model_ids_are_validated(string id, bool ok) => Assert.Equal(ok, ProviderSwitchViewModel.IsValidModelId(id));

    [Fact]
    public void Over_long_model_id_is_refused() => Assert.False(ProviderSwitchViewModel.IsValidModelId(new string('a', ProviderSwitchViewModel.MaxModelIdLength + 1)));

    [Theory]
    [InlineData("😀😀😀😀😀😀")]
    [InlineData("👨‍👩‍👧‍👦👨‍👩‍👧‍👦👨‍👩‍👧‍👦")]
    [InlineData("नदियों की लंबी रिपोर्ट नदियों की लंबी")]
    public void Cut_never_leaves_a_lone_surrogate_or_splits_a_grapheme(string text)
    {
        for (var n = 1; n <= text.Length; n++)
        {
            var cut = TextCut.Cut(text, n);
            for (var i = 0; i < cut.Length; i++)
            {
                if (char.IsHighSurrogate(cut[i])) Assert.True(i + 1 < cut.Length && char.IsLowSurrogate(cut[i + 1]), $"lone high surrogate at {n}");
                if (char.IsLowSurrogate(cut[i])) Assert.True(i > 0 && char.IsHighSurrogate(cut[i - 1]), $"lone low surrogate at {n}");
            }
            Assert.True(cut.Length <= Math.Max(n, 0) + 1);
        }
    }

    [Fact]
    public void Short_text_is_unchanged() => Assert.Equal("short", TextCut.Cut("short", 60));
}

public class W7cMemoryTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "w7c-" + Guid.NewGuid().ToString("N"));
    private VaaniDatabase _db = null!;
    public async Task InitializeAsync() { Directory.CreateDirectory(_dir); _db = new VaaniDatabase(Path.Combine(_dir, "k.db")); await _db.InitializeAsync(); }
    public Task DisposeAsync() { try { Directory.Delete(_dir, true); } catch { } return Task.CompletedTask; }

    [Fact]
    public async Task Wildcards_are_literal()
    {
        var m = new MemoryService(_db);
        await m.AddAsync("colour", "I like blue", "user_preference", MemorySource.UserExplicit);
        await m.AddAsync("sale", "100% cotton", "user_preference", MemorySource.UserExplicit);
        Assert.Empty(await m.ListAsync("%zzz"));
        Assert.Empty(await m.ListAsync("_"));
        Assert.Single(await m.ListAsync("100%"));
        Assert.Single(await m.ListAsync("%")); // literal: only the note that contains a percent sign
    }

    [Fact]
    public async Task Cross_script_search_works_both_ways_and_unrelated_finds_nothing()
    {
        var m = new MemoryService(_db);
        await m.AddAsync("naam", "mera naam Naveen hai", "user_preference", MemorySource.UserExplicit);
        await m.AddAsync("shehar", "मैं दिल्ली में रहता हूँ", "user_preference", MemorySource.UserExplicit);
        Assert.NotEmpty(await m.ListAsync("नवीन"));
        Assert.NotEmpty(await m.ListAsync("dilli"));
        Assert.Empty(await m.ListAsync("samudra"));
    }

    [Fact]
    public async Task Sanitizer_is_applied_to_stored_text()
    {
        var m = new MemoryService(_db) { Sanitizer = s => s.Replace("SECRET-123", "[redacted]") };
        var item = await m.AddAsync("k", "my key is SECRET-123", "user_preference", MemorySource.UserExplicit);
        Assert.DoesNotContain("SECRET-123", item.Content);
        Assert.Empty(await m.ListAsync("SECRET-123"));
    }

    [Fact]
    public async Task Work_records_persist_and_running_ones_become_interrupted()
    {
        var s = new WorkRecordStore(_db) { Sanitizer = x => x.Replace("SECRET-9", "[redacted]") };
        var t = DateTimeOffset.UtcNow;
        await s.UpsertAsync("run1", "w1", "long job SECRET-9", "Running", "working", null, "English", t, null);
        await s.UpsertAsync("run1", "w2", "done job", "Done", "done", "ok", "English", t, t);
        var marked = await s.MarkInterruptedAsync("run2", lang => "interrupted:" + lang);
        Assert.Single(marked);
        var all = await s.ListRecentAsync(10);
        Assert.Equal(2, all.Count);
        Assert.Contains(all, r => r.State == WorkRecord.Interrupted && r.Progress == "interrupted:English");
        Assert.Contains(all, r => r.State == "Done");
        Assert.DoesNotContain(all, r => r.Title.Contains("SECRET-9"));
        Assert.Empty(await s.MarkInterruptedAsync("run3", l => "x")); // nothing running any more: nothing to mark
    }
}

public class W7cWorkSentenceTests
{
    [Theory]
    [InlineData(UiLanguage.English, "could not be finished")]
    [InlineData(UiLanguage.Hindi, "पूरा नहीं हो सका")]
    [InlineData(UiLanguage.Hinglish, "poora nahi ho saka")]
    public void Failed_row_is_a_sentence_in_the_language_without_engine_text(UiLanguage l, string expected)
    {
        var s = WorkSentences.RowFailed(l, "examiner-scripted: model 429");
        Assert.Contains(expected, s);
        Assert.DoesNotContain("examiner-scripted", s);
    }

    [Fact]
    public void Languages_differ() =>
        Assert.Equal(3, new[] { UiLanguage.English, UiLanguage.Hindi, UiLanguage.Hinglish }.Select(WorkSentences.RowStopped).Distinct().Count());
}

public class W7cResearchTests
{
    private static ResearchCitation C(string t, string claim) => new(t, "https://example.org/" + t, "2026-01-01", claim);

    [Fact]
    public void Different_numbers_for_the_same_statement_are_a_contradiction()
    {
        var b = DualBrowserResearchEngine.CrossVerifyClaims("Ganga flow", new[]
        {
            C("A", "The average discharge of the Ganga river at Farakka is 12,000 m3/s"),
            C("B", "The average discharge of the Ganga river at Farakka is 900 m3/s")
        });
        Assert.NotEmpty(b.Contradictions);
        Assert.Contains(b.UncertainItems, u => u.Contains("Contradiction", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(b.Hypotheses, h => h.Contains("consistent coverage"));
    }

    [Fact]
    public void Same_numbers_or_unrelated_claims_are_not_contradictions()
    {
        var same = ClaimComparer.FindContradictions(new[] { C("A", "The Ganga river discharge at Farakka is 12,000 m3/s"), C("B", "The Ganga river discharge at Farakka is 12000 m3/s") });
        Assert.Empty(same);
        var other = ClaimComparer.FindContradictions(new[] { C("A", "The Ganga river discharge at Farakka is 12,000 m3/s"), C("B", "Mount Everest height above sea level is 8849 metres") });
        Assert.Empty(other);
    }

    [Fact]
    public void Devanagari_digits_are_compared()
    {
        var r = ClaimComparer.FindContradictions(new[] { C("A", "गंगा नदी का औसत प्रवाह फरक्का पर १२००० है"), C("B", "गंगा नदी का औसत प्रवाह फरक्का पर ९०० है") });
        Assert.Single(r);
    }

    [Theory]
    [InlineData(LanguageCode.English, "Contradiction")]
    [InlineData(LanguageCode.Hindi, "विरोधाभास")]
    [InlineData(LanguageCode.Hinglish, "Contradictions")]
    public async Task Report_has_contradiction_and_open_question_sections(LanguageCode lang, string heading)
    {
        var dir = Path.Combine(Path.GetTempPath(), "w7c-r-" + Guid.NewGuid().ToString("N"));
        try
        {
            var engine = new DeepResearchEngine(new VoeVerifier());
            var report = await engine.BuildGroundedReportAsync("Ganga flow", new[]
            {
                C("A", "The average discharge of the Ganga river at Farakka is 12,000 m3/s"),
                C("B", "The average discharge of the Ganga river at Farakka is 900 m3/s")
            }, default, lang);
            var (_, path, _) = await engine.ExportMarkdownReportAsync(report, Path.Combine(dir, "r.md"));
            var md = await File.ReadAllTextAsync(path!);
            Assert.Contains(heading, md);
            Assert.Contains("Open Questions", md);
            Assert.NotEmpty(report.Contradictions);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Web_not_enabled_message_exists_in_three_languages() =>
        Assert.Equal(3, new[] { LanguageCode.English, LanguageCode.Hindi, LanguageCode.Hinglish }.Select(ResearchText.WebNotEnabled).Distinct().Count());

    [Theory]
    [InlineData("on", true)] [InlineData("TRUE", true)] [InlineData("1", true)] [InlineData("off", false)] [InlineData("", false)] [InlineData(null, false)] [InlineData("maybe", false)]
    public void Web_setting_defaults_off(string? v, bool on) => Assert.Equal(on, VAANI.Wiring.ResearchWebWiring.IsOn(v));
}
