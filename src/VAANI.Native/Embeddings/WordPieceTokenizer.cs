// Native BERT-style WordPiece tokenizer reading a vocab.txt (one token per line, line number = id).
// Supported: BasicTokenizer (whitespace split, optional lower-casing + accent stripping, punctuation split, CJK char split,
// control-char removal) + greedy longest-match WordPiece with "##" continuation, [CLS]/[SEP]/[UNK]/[PAD], truncation.
// NOT supported: SentencePiece / BPE models (XLM-R, e5, Qwen) and tokenizer.json - those need a different tokenizer.
using System.Globalization;
using System.Text;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace VAANI.Native.Embeddings;

public sealed class WordPieceTokenizer
{
    private readonly Dictionary<string, int> _vocab;
    private readonly bool _lower;
    private readonly int _maxCharsPerWord;

    public int ClsId { get; }
    public int SepId { get; }
    public int UnkId { get; }
    public int PadId { get; }
    public int VocabSize => _vocab.Count;

    public WordPieceTokenizer(IEnumerable<string> vocabLines, bool lowerCase = true, int maxCharsPerWord = 100)
    {
        _vocab = new Dictionary<string, int>(StringComparer.Ordinal);
        int i = 0;
        foreach (var l in vocabLines) { var t = l.TrimEnd('\r', '\n'); if (!_vocab.ContainsKey(t)) _vocab[t] = i; i++; }
        _lower = lowerCase; _maxCharsPerWord = maxCharsPerWord;
        ClsId = Require("[CLS]"); SepId = Require("[SEP]"); UnkId = Require("[UNK]");
        PadId = _vocab.TryGetValue("[PAD]", out var p) ? p : 0;
    }

    public static WordPieceTokenizer FromFile(string vocabPath, bool lowerCase = true)
        => new(File.ReadLines(vocabPath, Encoding.UTF8), lowerCase);

    private int Require(string tok)
        => _vocab.TryGetValue(tok, out var id) ? id : throw new InvalidDataException($"vocab file lacks required token {tok}");

    /// <summary>Token strings (no special tokens) for diagnostics/tests.</summary>
    public List<string> Tokenize(string text)
    {
        var res = new List<string>();
        foreach (var word in BasicTokens(text))
        {
            if (word.Length > _maxCharsPerWord) { res.Add("[UNK]"); continue; }
            var pieces = new List<string>(); int start = 0; bool bad = false;
            while (start < word.Length)
            {
                int end = word.Length; string? cur = null;
                while (start < end)
                {
                    var sub = word.Substring(start, end - start);
                    if (start > 0) sub = "##" + sub;
                    if (_vocab.ContainsKey(sub)) { cur = sub; break; }
                    end--;
                }
                if (cur is null) { bad = true; break; }
                pieces.Add(cur); start = end;
            }
            if (bad) res.Add("[UNK]"); else res.AddRange(pieces);
        }
        return res;
    }

    /// <summary>[CLS] tokens [SEP], truncated to maxLength (SEP kept).</summary>
    public int[] Encode(string text, int maxLength = 128)
    {
        if (maxLength < 3) throw new ArgumentOutOfRangeException(nameof(maxLength));
        var toks = Tokenize(text);
        var ids = new List<int>(Math.Min(toks.Count, maxLength - 2) + 2) { ClsId };
        foreach (var t in toks) { if (ids.Count >= maxLength - 1) break; ids.Add(_vocab[t]); }
        ids.Add(SepId);
        return ids.ToArray();
    }

    private IEnumerable<string> BasicTokens(string text)
    {
        var sb = new StringBuilder();
        foreach (var raw in text.Normalize(NormalizationForm.FormC))
        {
            var ch = raw;
            if (ch == '\0' || ch == '�' || (char.IsControl(ch) && !char.IsWhiteSpace(ch))) continue;
            sb.Append(char.IsWhiteSpace(ch) ? ' ' : ch);
        }
        var cleaned = sb.ToString();
        if (_lower)
        {
            // lower-case + strip accents (NFD, drop nonspacing marks). Devanagari vowel signs are kept: they are not accents in a cased BERT vocab.
            var d = cleaned.ToLowerInvariant().Normalize(NormalizationForm.FormD);
            var o = new StringBuilder(d.Length);
            foreach (var c in d)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark && c < 'ऀ') continue;
                o.Append(c);
            }
            cleaned = o.ToString().Normalize(NormalizationForm.FormC);
        }
        var cur = new StringBuilder();
        foreach (var rune in cleaned.EnumerateRunes())
        {
            if (rune.Value == ' ') { if (cur.Length > 0) { yield return cur.ToString(); cur.Clear(); } }
            else if (IsPunct(rune) || IsCjk(rune.Value))
            {
                if (cur.Length > 0) { yield return cur.ToString(); cur.Clear(); }
                yield return rune.ToString();
            }
            else cur.Append(rune.ToString());
        }
        if (cur.Length > 0) yield return cur.ToString();
    }

    private static bool IsPunct(Rune r)
    {
        int c = r.Value;
        if ((c >= 33 && c <= 47) || (c >= 58 && c <= 64) || (c >= 91 && c <= 96) || (c >= 123 && c <= 126)) return true;
        var cat = Rune.GetUnicodeCategory(r);
        return cat is UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation or UnicodeCategory.OpenPunctuation
            or UnicodeCategory.ClosePunctuation or UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation
            or UnicodeCategory.OtherPunctuation;
    }

    private static bool IsCjk(int c)
        => (c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3400 && c <= 0x4DBF) || (c >= 0x20000 && c <= 0x2A6DF)
        || (c >= 0x2A700 && c <= 0x2B73F) || (c >= 0x2B740 && c <= 0x2B81F) || (c >= 0x2B820 && c <= 0x2CEAF)
        || (c >= 0xF900 && c <= 0xFAFF) || (c >= 0x2F800 && c <= 0x2FA1F);
}
