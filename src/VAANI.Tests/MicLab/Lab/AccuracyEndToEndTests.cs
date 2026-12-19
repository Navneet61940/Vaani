using VAANI.MicLab.Content;
using VAANI.MicLab.Core;
using Xunit;

namespace VAANI.Tests.MicLab.Lab;

/// <summary>The real reference set scored with fake transcripts through the real scorer.</summary>
public class AccuracyEndToEndTests
{
    private static IReadOnlyList<ReferenceSentence> All => ReferenceSet.Load().All;

    [Fact]
    public void Perfect_hypothesis_gives_zero_WER_and_CER_for_every_reference_in_every_language()
    {
        foreach (var r in All)
        {
            var item = AccuracyScorer.Score(r, r.Text, "t", false, null);
            Assert.True(item.Wer.Rate == 0, $"{r.Id} WER {item.Wer.Rate}");
            Assert.True(item.Cer.Rate == 0, $"{r.Id} CER {item.Cer.Rate}");
            Assert.True(item.Wer.RefCount > 0, r.Id);
        }
    }

    [Fact]
    public void Summary_has_the_three_languages_and_zero_overall_error_for_perfect_hypotheses()
    {
        var items = All.Select(r => AccuracyScorer.Score(r, r.Text, null, false, null)).ToList();
        var sum = AccuracyScorer.Summarize(items);
        Assert.Equal(0, sum.OverallWer); Assert.Equal(0, sum.OverallCer);
        Assert.Equal(3, sum.PerLanguage.Count);
        Assert.Equal(All.Count(r => r.Language == LabLanguage.Hindi), sum.PerLanguage.Single(l => l.Language == LabLanguage.Hindi).Count);
        Assert.Equal(All.Count(r => r.Language == LabLanguage.English), sum.PerLanguage.Single(l => l.Language == LabLanguage.English).Count);
    }

    [Fact]
    public void A_wrong_word_is_counted_and_ranks_as_worst()
    {
        var en = All.First(r => r.Language == LabLanguage.English);
        var words = en.Text.Split(' ');
        words[1] = "zzz";
        var bad = AccuracyScorer.Score(en, string.Join(' ', words), null, false, null);
        Assert.Equal(1, bad.Wer.Substitutions);
        Assert.True(bad.Wer.Rate > 0 && bad.Wer.Rate < 1);
        var hi = All.First(r => r.Language == LabLanguage.Hindi);
        var good = AccuracyScorer.Score(hi, hi.Text, null, false, null);
        var sum = AccuracyScorer.Summarize(new[] { good, bad }, worst: 1);
        Assert.Same(bad, sum.Worst.Single());
        Assert.True(sum.OverallWer > 0);
    }

    [Fact]
    public void Empty_hypothesis_is_full_error()
    {
        var r = All.First(x => x.Language == LabLanguage.Hindi);
        var item = AccuracyScorer.Score(r, "", null, false, null);
        Assert.Equal(1.0, item.Wer.Rate);
        Assert.Equal(item.Wer.RefCount, item.Wer.Deletions);
    }

    [Fact]
    public void Hinglish_reference_scored_against_its_devanagari_form_is_exact_when_spelling_matches()
    {
        // "kal subah saat baje" <-> कल सुबह सात बजे transliterates to exactly kal subah saat baje
        var r = new ReferenceSentence("t", LabLanguage.Hinglish, "kal subah saat baje", "x", false);
        var item = AccuracyScorer.Score(r, "कल सुबह सात बजे", null, false, null);
        Assert.Equal(0, item.Wer.Rate);
        Assert.Contains("transliterated", item.Comparison);
    }

    [Fact]
    public void Hinglish_devanagari_hypothesis_is_only_approximate_and_the_lab_says_so()
    {
        // Documented limit: the transliterator doubles long vowels (utha -> uthaa), so a correct Devanagari transcript of hng-01 is not WER 0.
        var r = All.Single(x => x.Id == "hng-01");
        var item = AccuracyScorer.Score(r, "कल सुबह सात बजे मुझे उठा देना", null, false, null);
        Assert.True(item.Wer.Rate > 0, "expected an approximate (non-zero) WER because of spelling variants");
        Assert.True(item.Wer.Rate < 0.5, $"but most words must still match, got {item.Wer.Rate:F2}");
        Assert.True(item.Cer.Rate < item.Wer.Rate, "CER must be the gentler measure for Hinglish");
        Assert.Contains("Hinglish", item.Comparison);
    }

    [Fact]
    public void Hindi_reference_with_a_roman_hypothesis_is_compared_in_Roman_and_flagged()
    {
        var r = new ReferenceSentence("t", LabLanguage.Hindi, "कल सुबह सात बजे", "x", false);
        var item = AccuracyScorer.Score(r, "kal subah saat baje", null, false, null);
        Assert.Equal(0, item.Wer.Rate);
        Assert.Contains("script differs", item.Comparison);
    }

    [Fact]
    public void Normaliser_ignores_case_and_punctuation_and_keeps_digits()
    {
        Assert.Equal("amit ko 2 450 rupaye", TextNormalizer.Normalize("Amit ko 2,450 rupaye!"));
        Assert.Equal("dont stop", TextNormalizer.Normalize("Don't STOP."));
        Assert.Equal("", TextNormalizer.Normalize("  ...  "));
    }

    [Fact]
    public async Task Fake_transcript_through_the_controller_is_scored_against_the_chosen_reference()
    {
        var r = All.First(x => x.Language == LabLanguage.English);
        var a = new FakeLabAudio(); var t = new FakeLabTranscriber { Reply = r.Text };
        var session = new FakeLabSession();
        var c = new LabController(a, t, session) { Settings = LabTestData.Settings(), CurrentReference = r, CurrentIsSynthetic = true };
        AccuracyItem? scored = null;
        c.Scored += i => scored = i;
        c.StartRecording(0); c.StopRecording();
        Assert.True(await LabTestData.WaitFor(c, LabState.Idle));
        await c.PipelineTask;
        Assert.NotNull(scored);
        Assert.Equal(0, scored!.Wer.Rate);
        Assert.True(scored.Synthetic);
        Assert.Single(c.ScoredItems);
        Assert.Single(session.Results);
    }
}
