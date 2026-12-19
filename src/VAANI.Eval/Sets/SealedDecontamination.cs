// W4Cb (wave 4, 2026-12-12): decontamination check for the sealed sets. A sealed sentence must never appear in a prompt, a few-shot
// example, a reply template or any other string of the product brain (src/VAANI.Brain/**), otherwise the set no longer measures
// understanding of UNSEEN sentences.
// Normalization (exact definition): Unicode NFC -> lower case (invariant) -> every character that is not a letter, a digit or a
// combining mark (Devanagari vowel signs / virama / nukta are marks and are KEPT) becomes a space -> runs of spaces collapse to one ->
// trimmed. A leak = the normalized sentence occurs as a whole-word run inside the normalized text of a file. Because punctuation and
// quotes become spaces, a sentence split over string concatenations ("..." + "...") or wrapped in JSON / C# quoting is still found.
using System.Globalization;
using System.Text;

namespace VAANI.Eval.Sets;

/// <summary>One sealed sentence found in a source file.</summary>
public sealed record SealedLeak(string ItemId, string FilePath, string NormalizedText);

/// <summary>Two sealed items (possibly from different sets) whose texts are equal after normalization.</summary>
public sealed record SealedOverlap(string FirstId, string SecondId, string NormalizedText);

public static class SealedDecontamination
{
    /// <summary>File extensions that are scanned (text files that can carry prompts / examples).</summary>
    public static IReadOnlyList<string> ScannedExtensions { get; } = [".cs", ".json", ".txt", ".md", ".xml", ".resx", ".xaml", ".yaml", ".yml", ".prompt"];

    /// <summary>The normalization used by every sealed-set comparison (see the file header for the exact steps).</summary>
    public static string Normalize(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var t = s.Normalize(NormalizationForm.FormC).ToLowerInvariant();
        var sb = new StringBuilder(t.Length);
        var space = true;
        foreach (var c in t)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(c);
            var keep = char.IsLetterOrDigit(c) || cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
            if (keep) { sb.Append(c); space = false; }
            else if (!space) { sb.Append(' '); space = true; }
        }
        return sb.ToString().Trim();
    }

    /// <summary>
    /// Scans every file with a <see cref="ScannedExtensions"/> extension under <paramref name="root"/> (recursively, skipping bin/ and obj/)
    /// and returns every (item, file) where the item's normalized text occurs as a whole-word run in the file's normalized text.
    /// An empty list = clean. Throws DirectoryNotFoundException when <paramref name="root"/> does not exist (a missing folder is not "clean").
    /// </summary>
    public static IReadOnlyList<SealedLeak> FindLeaks(IEnumerable<(string Id, string Text)> sealedTexts, string root)
    {
        ArgumentNullException.ThrowIfNull(sealedTexts);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"decontamination root not found: {root}");
        var needles = sealedTexts.Select(t => (t.Id, Norm: Normalize(t.Text))).Where(t => t.Norm.Length > 0).ToList();
        var leaks = new List<SealedLeak>();
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            if (IsBuildOutput(root, file)) continue;
            if (!ScannedExtensions.Contains(Path.GetExtension(file).ToLowerInvariant())) continue;
            var hay = " " + Normalize(File.ReadAllText(file)) + " ";
            foreach (var (id, norm) in needles)
                if (hay.Contains(" " + norm + " ", StringComparison.Ordinal)) leaks.Add(new SealedLeak(id, file, norm));
        }
        return leaks;
    }

    /// <summary>Pairs of items (first from <paramref name="a"/>, second from <paramref name="b"/>) with equal normalized texts.
    /// Use it to check that a new set is not a copy of another sealed set (e.g. the ears set).</summary>
    public static IReadOnlyList<SealedOverlap> FindOverlaps(IEnumerable<(string Id, string Text)> a, IEnumerable<(string Id, string Text)> b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var index = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (id, text) in a)
        {
            var n = Normalize(text);
            if (n.Length == 0) continue;
            if (!index.TryGetValue(n, out var l)) index[n] = l = [];
            l.Add(id);
        }
        var result = new List<SealedOverlap>();
        foreach (var (id, text) in b)
        {
            var n = Normalize(text);
            if (index.TryGetValue(n, out var l))
                foreach (var first in l) result.Add(new SealedOverlap(first, id, n));
        }
        return result;
    }

    private static bool IsBuildOutput(string root, string file)
    {
        var rel = Path.GetRelativePath(root, file);
        foreach (var part in rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            if (part.Equals("bin", StringComparison.OrdinalIgnoreCase) || part.Equals("obj", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}
