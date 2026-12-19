using System.IO;
using VAANI.MicLab.Content;
using VAANI.MicLab.Core;
using Xunit;

namespace VAANI.Tests.MicLab.Lab;

public class ReferenceContentTests
{
    private static bool HasDevanagari(string s) => s.Any(c => c >= 'ऀ' && c <= 'ॿ');

    [Fact]
    public void Real_set_loads_with_enough_items_and_the_language_split()
    {
        var all = ReferenceSet.Load().All;
        Assert.True(all.Count >= 40, $"only {all.Count} items");
        Assert.True(all.Count(r => r.Language == LabLanguage.Hindi) >= 15);
        Assert.True(all.Count(r => r.Language == LabLanguage.Hinglish) >= 15);
        Assert.True(all.Count(r => r.Language == LabLanguage.English) >= 10);
        Assert.DoesNotContain(all, r => r.Language == LabLanguage.Auto);
    }

    [Fact]
    public void Real_set_ids_are_unique_and_every_item_has_text_and_category()
    {
        var all = ReferenceSet.Load().All;
        Assert.Equal(all.Count, all.Select(r => r.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(all, r => { Assert.False(string.IsNullOrWhiteSpace(r.Text)); Assert.False(string.IsNullOrWhiteSpace(r.Category)); });
    }

    [Fact]
    public void Hindi_is_devanagari_and_hinglish_and_english_are_not()
    {
        var all = ReferenceSet.Load().All;
        Assert.All(all.Where(r => r.Language == LabLanguage.Hindi), r => Assert.True(HasDevanagari(r.Text), r.Id));
        Assert.All(all.Where(r => r.Language == LabLanguage.Hinglish), r => Assert.False(HasDevanagari(r.Text), r.Id));
        Assert.All(all.Where(r => r.Language == LabLanguage.English), r => Assert.False(HasDevanagari(r.Text), r.Id));
    }

    [Fact]
    public void Every_language_has_hard_items()
    {
        var all = ReferenceSet.Load().All;
        foreach (var l in new[] { LabLanguage.Hindi, LabLanguage.Hinglish, LabLanguage.English })
            Assert.True(all.Count(r => r.Language == l && r.Hard) >= 1, l.ToString());
    }

    [Fact]
    public void Json_file_matches_the_embedded_resource_copy_next_to_the_exe()
    {
        string path = Path.Combine(AppContext.BaseDirectory, ReferenceSet.FileName);
        if (!File.Exists(path)) return; // test host output folder may not carry the content file; the embedded copy is what Load() uses
        Assert.Equal(ReferenceSet.Load().All.Count, ReferenceSet.Parse(File.ReadAllText(path)).All.Count);
    }

    [Fact]
    public void Parse_accepts_a_minimal_valid_set()
    {
        var s = ReferenceSet.Parse("""{"items":[{"id":"a","language":"english","text":"hello","category":"c","hard":true}]}""");
        var r = Assert.Single(s.All);
        Assert.Equal(LabLanguage.English, r.Language);
        Assert.True(r.Hard);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{not json")]
    [InlineData("42")]
    [InlineData("""{"items":[]}""")]
    [InlineData("""{"other":1}""")]
    public void Parse_rejects_bad_json(string json) => Assert.Throws<InvalidDataException>(() => ReferenceSet.Parse(json));

    [Fact]
    public void Parse_rejects_duplicate_ids()
    {
        var ex = Assert.Throws<InvalidDataException>(() => ReferenceSet.Parse(
            """{"items":[{"id":"x","language":"English","text":"a"},{"id":"X","language":"Hindi","text":"b"}]}"""));
        Assert.Contains("duplicate", ex.Message);
    }

    [Theory]
    [InlineData("Klingon")]
    [InlineData("Auto")]
    [InlineData("7")]
    [InlineData("")]
    public void Parse_rejects_unknown_language(string lang)
    {
        var ex = Assert.Throws<InvalidDataException>(() => ReferenceSet.Parse(
            "{\"items\":[{\"id\":\"x\",\"language\":\"" + lang + "\",\"text\":\"a\"}]}"));
        Assert.Contains("language", ex.Message);
    }

    [Fact]
    public void Parse_rejects_empty_text_and_missing_id()
    {
        Assert.Throws<InvalidDataException>(() => ReferenceSet.Parse("""{"items":[{"id":"x","language":"English","text":"  "}]}"""));
        Assert.Throws<InvalidDataException>(() => ReferenceSet.Parse("""{"items":[{"language":"English","text":"a"}]}"""));
    }
}
