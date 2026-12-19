// FX 2026-12-14 (acceptance run 3, report class: the chat showed raw markdown "## 4. Challenges" and long deliverables were cut with "..."): a small,
// safe markdown reader for the turn bubble. Blocks: headings (#, ##, ###), bullets (-, *, +, •), numbered items (1. / 1)), fenced code blocks (```),
// horizontal rules and paragraphs; inline: **bold**, *italic* / _italic_, `code`. Nothing else is interpreted (no links, no HTML, no images): the text
// is shown, never executed or fetched. Pure and deterministic (tested without WPF).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace VAANI.Shell.Theme;

public enum MdBlockKind { Heading, Bullet, Numbered, Code, Rule, Paragraph }

public enum MdSpanKind { Text, Bold, Italic, Code }

public sealed record MdSpan(MdSpanKind Kind, string Text);

/// <summary>One block. <see cref="Level"/> = heading level (1-3) or list indent (0-3); <see cref="Number"/> = the item number of a numbered list.</summary>
public sealed record MdBlock(MdBlockKind Kind, IReadOnlyList<MdSpan> Spans, int Level = 0, string? Number = null, string? Code = null, string? Language = null)
{
    public string PlainText => Code ?? string.Concat(Spans.Select(s => s.Text));
}

public static class MarkdownLite
{
    private static readonly Regex Heading = new(@"^\s{0,3}(#{1,6})\s+(.+?)\s*#*\s*$", RegexOptions.Compiled);
    private static readonly Regex Bullet = new(@"^(\s*)[-*+•]\s+(.+)$", RegexOptions.Compiled);
    private static readonly Regex Numbered = new(@"^(\s*)(\d{1,3})[.)]\s+(.+)$", RegexOptions.Compiled);
    private static readonly Regex Fence = new(@"^\s*```\s*([A-Za-z0-9#+._-]*)\s*$", RegexOptions.Compiled);
    private static readonly Regex Rule = new(@"^\s*([-*_])(\s*\1){2,}\s*$", RegexOptions.Compiled);
    private static readonly Regex Inline = new(@"\*\*(?<b>.+?)\*\*|__(?<b>.+?)__|`(?<c>[^`]+)`|(?<![\w*])\*(?<i>[^*\s][^*]*?)\*(?![\w*])|(?<![\w_])_(?<i>[^_\s][^_]*?)_(?![\w_])", RegexOptions.Compiled);
    private static readonly Regex LooksMd = new(@"(?m)^\s{0,3}(#{1,6}\s|[-*+•]\s|\d{1,3}[.)]\s|```)|\*\*[^*]+\*\*", RegexOptions.Compiled);

    /// <summary>True when the text has at least one markdown element worth rendering (a heading, a list, a code block, bold).</summary>
    public static bool HasMarkdown(string? text) => !string.IsNullOrEmpty(text) && LooksMd.IsMatch(text);

    /// <summary>The one-line header of a long text: its first non-empty line without markdown markers, at most 120 characters (cut at a word).</summary>
    public static string Headline(string? text)
    {
        var first = (text ?? "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        first = Regex.Replace(first, @"^[#>*\-\s]+|\*\*", "").Trim();
        if (first.Length <= 120) return first;
        var cut = first.LastIndexOf(' ', 119);
        return first[..(cut > 40 ? cut : 120)] + " ...";
    }

    public static IReadOnlyList<MdBlock> Parse(string? text)
    {
        var blocks = new List<MdBlock>();
        if (string.IsNullOrEmpty(text)) return blocks;
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var para = new List<string>();
        void FlushPara()
        {
            if (para.Count == 0) return;
            blocks.Add(new MdBlock(MdBlockKind.Paragraph, Spans(string.Join(" ", para.Select(p => p.Trim())))));
            para.Clear();
        }
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var f = Fence.Match(line);
            if (f.Success)
            {
                FlushPara();
                var code = new StringBuilder();
                var j = i + 1;
                for (; j < lines.Length && !Fence.IsMatch(lines[j]); j++) code.Append(lines[j]).Append('\n');
                blocks.Add(new MdBlock(MdBlockKind.Code, Array.Empty<MdSpan>(), Code: code.ToString().TrimEnd('\n'), Language: f.Groups[1].Value.Length > 0 ? f.Groups[1].Value : null));
                i = j;   // the closing fence (or the end) is consumed
                continue;
            }
            if (line.Trim().Length == 0) { FlushPara(); continue; }
            var h = Heading.Match(line);
            if (h.Success) { FlushPara(); blocks.Add(new MdBlock(MdBlockKind.Heading, Spans(h.Groups[2].Value), Math.Min(3, h.Groups[1].Length))); continue; }
            if (Rule.IsMatch(line)) { FlushPara(); blocks.Add(new MdBlock(MdBlockKind.Rule, Array.Empty<MdSpan>())); continue; }
            var b = Bullet.Match(line);
            if (b.Success) { FlushPara(); blocks.Add(new MdBlock(MdBlockKind.Bullet, Spans(b.Groups[2].Value), Indent(b.Groups[1].Value))); continue; }
            var n = Numbered.Match(line);
            if (n.Success) { FlushPara(); blocks.Add(new MdBlock(MdBlockKind.Numbered, Spans(n.Groups[3].Value), Indent(n.Groups[1].Value), n.Groups[2].Value)); continue; }
            para.Add(line);
        }
        FlushPara();
        return blocks;
    }

    private static int Indent(string ws) => Math.Min(3, ws.Replace("\t", "    ").Length / 2);

    /// <summary>The inline spans of one line: **bold**, *italic*, `code`, else text (markers removed, nothing else changed).</summary>
    public static IReadOnlyList<MdSpan> Spans(string? line)
    {
        var list = new List<MdSpan>();
        var s = line ?? "";
        var last = 0;
        foreach (Match m in Inline.Matches(s))
        {
            if (m.Index > last) list.Add(new MdSpan(MdSpanKind.Text, s[last..m.Index]));
            if (m.Groups["b"].Success) list.Add(new MdSpan(MdSpanKind.Bold, m.Groups["b"].Value));
            else if (m.Groups["c"].Success) list.Add(new MdSpan(MdSpanKind.Code, m.Groups["c"].Value));
            else list.Add(new MdSpan(MdSpanKind.Italic, m.Groups["i"].Value));
            last = m.Index + m.Length;
        }
        if (last < s.Length) list.Add(new MdSpan(MdSpanKind.Text, s[last..]));
        return list;
    }
}
