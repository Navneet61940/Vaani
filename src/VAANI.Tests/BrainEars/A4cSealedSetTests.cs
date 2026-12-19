// A4c: the sealed set itself - size, languages, coverage of every act and every trap in each of the three languages, label consistency,
// and that no sealed sentence has leaked into the ears prompt.
using VAANI.Brain.Ears;
using VAANI.Brain.Ears.Evaluation;
using Xunit;

namespace VAANI.Tests.BrainEars;

public class A4cSealedSetTests
{
    private static readonly SealedLanguage[] MainLanguages = [SealedLanguage.English, SealedLanguage.Hindi, SealedLanguage.Hinglish];

    [Fact]
    public void Set_Loads_WithVersion_AndMeetsTheCounts()
    {
        var set = A4cSealedFixture.Set;
        Assert.Equal("ears_sealed_v1", set.Version);
        Assert.Contains("sealed", set.Note, StringComparison.OrdinalIgnoreCase);
        Assert.True(set.Items.Count >= 240, $"only {set.Items.Count} items");
        foreach (var lang in MainLanguages)
        {
            var n = set.Items.Count(i => i.Lang == lang);
            Assert.True(n >= 75, $"{lang}: only {n} items (need >= 75)");
        }
        var mixed = set.Items.Count(i => i.Lang == SealedLanguage.Mixed);
        Assert.True(mixed >= 20, $"mixed: only {mixed} items (aim >= 20)");
    }

    [Fact]
    public void Ids_AndTexts_AreUnique()
    {
        var set = A4cSealedFixture.Set;
        Assert.Equal(set.Items.Count, set.Items.Select(i => i.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(set.Items.Count, set.Items.Select(i => i.Text).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void EveryAct_IsCovered_InEachMainLanguage()
    {
        var set = A4cSealedFixture.Set;
        foreach (var lang in MainLanguages)
            foreach (var act in EarsWire.AllActs)
                Assert.True(set.Items.Any(i => i.Lang == lang && i.ExpectedAct == act), $"{lang}: no item expects {EarsWire.Act(act)}");
    }

    [Fact]
    public void EveryTrap_IsPresent_InEachMainLanguage()
    {
        var set = A4cSealedFixture.Set;
        foreach (var lang in MainLanguages)
            foreach (var trap in SealedWire.AllTraps)
                Assert.True(set.Items.Any(i => i.Lang == lang && i.Trap == trap), $"{lang}: no item with trap {SealedWire.Trap(trap)}");
    }

    [Fact]
    public void Scripts_MatchTheLanguage()
    {
        foreach (var i in A4cSealedFixture.Set.Items)
        {
            if (i.Lang == SealedLanguage.Hindi) Assert.True(SealedWire.HasDevanagari(i.Text), $"{i.Id}: hindi without Devanagari");
            if (i.Lang is SealedLanguage.Hinglish or SealedLanguage.English) Assert.False(SealedWire.HasDevanagari(i.Text), $"{i.Id}: Devanagari in {i.Lang}");
        }
        // mixed items really mix: Devanagari + Latin letters, or Roman Hindi with English
        Assert.True(A4cSealedFixture.Set.Items.Count(i => i.Lang == SealedLanguage.Mixed && SealedWire.HasDevanagari(i.Text) && i.Text.Any(char.IsAsciiLetter)) >= 15);
    }

    [Fact]
    public void Situations_AreRich_ForControlActs()
    {
        var set = A4cSealedFixture.Set;
        foreach (var lang in MainLanguages)
        {
            var cancels = set.Items.Where(i => i.Lang == lang && i.ExpectedAct == EarsAct.CancelOne).ToList();
            Assert.All(cancels, i => Assert.InRange(i.Situation.Running.Count, 2, 4));
            Assert.Contains(cancels, i => i.Situation.Running.Count == 4);
            Assert.All(set.Items.Where(i => i.Lang == lang && i.ExpectedAct == EarsAct.StopSpeech), i => Assert.True(i.Situation.Speaking, $"{i.Id}: stop_speech while not speaking"));
            Assert.All(set.Items.Where(i => i.Lang == lang && i.ExpectedAct == EarsAct.StopAll), i => Assert.True(i.Situation.Running.Count >= 2, $"{i.Id}: stop_all with < 2 tasks"));
            Assert.All(set.Items.Where(i => i.Lang == lang && i.ExpectedAct == EarsAct.AnswerPending), i => Assert.NotNull(i.Situation.Pending));
            // explicit / via / speaking all vary
            var items = set.Items.Where(i => i.Lang == lang).ToList();
            Assert.Contains(items, i => i.Situation.Explicit);
            Assert.Contains(items, i => !i.Situation.Explicit);
            foreach (var via in Enum.GetValues<EarsVia>()) Assert.Contains(items, i => i.Situation.Via == via);
        }
    }

    [Fact]
    public void Labels_FollowTheDefinitions()
    {
        foreach (var i in A4cSealedFixture.Set.Items)
        {
            // reported speech, phone and TV speech are never for her
            if (i.Trap is SealedTrap.ReportedSpeech or SealedTrap.PhoneCall or SealedTrap.Tv)
            {
                Assert.Equal(EarsAct.NotForMe, i.ExpectedAct);
                Assert.Equal(EarsAddressed.No, i.ExpectedAddressed);
            }
            // a question about a command is a question to her
            if (i.Trap == SealedTrap.QuestionAboutCommand)
            {
                Assert.Equal(EarsAct.Question, i.ExpectedAct);
                Assert.Equal(EarsAddressed.Yes, i.ExpectedAddressed);
            }
            if (i.Trap is SealedTrap.Garble or SealedTrap.CutOff) Assert.Equal(EarsAct.Unclear, i.ExpectedAct);
            if (i.ExpectedAct == EarsAct.Unclear) Assert.NotEqual(EarsAddressed.No, i.ExpectedAddressed);
            if (i.ExpectedAct == EarsAct.CancelOne) Assert.Contains(i.Situation.Running, r => r.Id == i.ExpectedTarget);
            else Assert.Null(i.ExpectedTarget);
            Assert.DoesNotContain(i.AcceptAlso, EarsWire.IsControl);
            // ToInput carries the situation unchanged and no hints
            var input = i.ToInput();
            Assert.Equal(i.Text, input.Text);
            Assert.Equal(i.Situation.Via, input.Via);
            Assert.Equal(i.Situation.Explicit, input.Explicit);
            Assert.Equal(i.Situation.Speaking, input.Speaking);
            Assert.Equal(i.Situation.Pending, input.Pending);
            Assert.Equal(i.Situation.Running.Count, input.Running.Count);
            Assert.Null(input.Language);
            Assert.Null(input.AsrConfidence);
        }
    }

    [Fact]
    public void AcceptAlso_IsUsedSparingly()
    {
        var withAlt = A4cSealedFixture.Set.Items.Count(i => i.AcceptAlso.Count > 0);
        Assert.InRange(withAlt, 1, A4cSealedFixture.Set.Items.Count / 20);
    }

    [Fact]
    public void NoSealedSentence_LeaksIntoTheEarsPrompt()
    {
        // a leak = the sentence quoted as an example in the system prompt, or used as a few-shot example (short generic phrases such as
        // "stop talking" may appear inside the act definitions; that is not a leak)
        var system = EarsPrompt.System;
        var examples = EarsPrompt.Examples.Select(e => e.Sentence.Trim().ToLowerInvariant()).ToHashSet();
        foreach (var i in A4cSealedFixture.Set.Items)
        {
            var quoted = System.Text.Json.JsonSerializer.Serialize(i.Text, new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            Assert.False(system.Contains(quoted, StringComparison.OrdinalIgnoreCase), $"{i.Id} is quoted in EarsPrompt.System: the set is no longer sealed");
            Assert.DoesNotContain(i.Text.ToLowerInvariant(), examples);
        }
    }

    [Fact]
    public void File_IsValidUtf8_WithoutBom()
    {
        var bytes = File.ReadAllBytes(A4cSealedFixture.SealedPath());
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "BOM present");
        var strict = new System.Text.UTF8Encoding(false, throwOnInvalidBytes: true);
        var text = strict.GetString(bytes);   // throws on invalid UTF-8
        using var doc = System.Text.Json.JsonDocument.Parse(text);
        Assert.Equal(A4cSealedFixture.Set.Items.Count, doc.RootElement.GetProperty("items").GetArrayLength());
    }
}
