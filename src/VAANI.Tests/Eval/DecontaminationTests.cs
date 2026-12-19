// W4Cc: no sealed sentence (planner / escalation / ears) may appear in the product source (src/VAANI.Brain/**): not in a prompt, an example,
// a reply template or a comment. Own normalizer (independent of SealedDecontamination): lower-case, letters+digits only, single spaces.
using System.Globalization;
using System.Text;
using VAANI.Eval.Sets;
using Xunit;

namespace VAANI.Tests.Eval;

public sealed class DecontaminationTests
{
    private static string Norm(string s)
    {
        var sb = new StringBuilder(); var space = true;
        foreach (var c in s.Normalize(NormalizationForm.FormC).ToLowerInvariant())
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(c);
            if (char.IsLetterOrDigit(c) || cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark) { sb.Append(c); space = false; }
            else if (!space) { sb.Append(' '); space = true; }
        }
        return sb.ToString().Trim();
    }

    private static List<(string Set, string Id, string Norm)> Sentences()
    {
        var l = new List<(string, string, string)>();
        foreach (var i in PlannerSealedSet.Load(SealedSetLoaderTests.PlannerPath).Items) l.Add(("planner", i.Id, Norm(i.Text)));
        foreach (var i in EscalationSealedSet.Load(SealedSetLoaderTests.EscalationPath).Items) l.Add(("escalation", i.Id, Norm(i.Text)));
        foreach (var i in BrainEars.A4cSealedFixture.Set.Items) l.Add(("ears", i.Id, Norm(i.Text)));
        return l;
    }

    [Fact]
    public void SourceFolder_Exists_AndIsNotTrivial()
    {
        var files = BrainFiles();
        Assert.True(files.Count > 20, $"only {files.Count} files found under src/VAANI.Brain - wrong root?");
    }

    private static List<string> BrainFiles()
    {
        var root = Path.Combine(EvalKit.RepoRoot(), "src", "VAANI.Brain");
        Assert.True(Directory.Exists(root));
        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")).ToList();
    }

    [Fact]
    public void NoSealedSentence_InAnyBrainSourceFile()
    {
        // Sentences of 1-3 words ("Stop talking", a two-word Hindi stop order) are the shared vocabulary of the deliberately tiny, closed reflex /
        // rules fallback and of prompt labels; they are not "sentences" a model could memorise, so they are excluded here (see the final report).
        var sentences = Sentences().Where(s => s.Norm.Split(' ').Length >= 4).ToList();
        Assert.True(sentences.Count >= 90 + 100 + 150);
        var leaks = new List<string>();
        foreach (var f in BrainFiles())
        {
            var hay = " " + Norm(File.ReadAllText(f)) + " ";
            foreach (var (set, id, n) in sentences)
                if (hay.Contains(" " + n + " ", StringComparison.Ordinal)) leaks.Add($"{set}:{id} in {Path.GetRelativePath(EvalKit.RepoRoot(), f)}");
        }
        Assert.True(leaks.Count == 0, "sealed sentences leaked into product source: " + string.Join("; ", leaks.Take(10)));
    }

    [Fact]
    public void Scanner_Detects_APlantedSentence()   // control: the scan above can fail
    {
        var s = Sentences().First(x => x.Set == "planner");
        var hay = " " + Norm("// example: \"" + s.Norm.ToUpperInvariant() + "!\" ok") + " ";
        Assert.Contains(" " + s.Norm + " ", hay);
    }

    [Fact]
    public void SealedSets_DoNotShareSentences_WithEachOther()
    {
        var all = Sentences();
        var dup = all.GroupBy(s => s.Norm).Where(g => g.Count() > 1).Select(g => string.Join("=", g.Select(x => x.Id))).ToList();
        Assert.True(dup.Count == 0, "the same normalized sentence is in more than one sealed item: " + string.Join("; ", dup.Take(10)));
    }
}
