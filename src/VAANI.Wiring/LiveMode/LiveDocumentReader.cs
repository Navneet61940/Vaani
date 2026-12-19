// Owner QA 2026-12-18 ("live mode: she did not read the PDF, only the window title, and did not explain it"): in Live Mode the person can ask Vaani to READ and EXPLAIN the document in
// front of her (a PDF in Chrome / Edge / a reader, a Word file ...). The live model's one-sentence screen view cannot hold a book, so the step explain_document finds the FILE behind the
// window (its address bar says file:///..., else its title matches a document in Downloads / Documents / Desktop) and reads the WHOLE file with DocumentReader (every part, then the answer).
// Nothing is guessed: no file found / refused path / no model = an honest line.
using System.Text.RegularExpressions;
using VAANI.Brain.Conversation;
using VAANI.Brain.Screen;
using VAANI.Core.Models;
using VAANI.Wiring.Documents;

namespace VAANI.Wiring.LiveMode;

public interface ILiveDocReader
{
    /// <summary>The explanation of the document behind the window in front, or null + why when it cannot be done.</summary>
    Task<(string? Answer, string? Why)> ExplainAsync(ScreenContext? ctx, string question, LanguageCode lang, Action<string>? progress, CancellationToken ct);

    /// <summary>ONE part of the document explained (a few pages, inside one chapter); request names the part ("chapter 3", "page 10 se 20", "next").</summary>
    Task<DocStep> ReadStepAsync(ScreenContext? ctx, string request, LanguageCode lang, CancellationToken ct) => Task.FromResult(new DocStep(null, "guided reading is not connected"));
    /// <summary>A question about the document, answered from its real pages.</summary>
    Task<(string? Answer, string? Why)> AskAsync(ScreenContext? ctx, string question, LanguageCode lang, CancellationToken ct) => Task.FromResult<(string?, string?)>((null, "document questions are not connected"));
    /// <summary>One line on where the reading stands (for the live model), or null.</summary>
    string? Status() => null;
    /// <summary>True when the sentence is only "go on" (next / aage / agla...) and a reading is open: the controller then continues at once, without a model call (owner 2026-12-18: voice felt dead, 12 s of model time for one word).</summary>
    bool IsContinue(string text) => false;
    /// <summary>"back" (go back / previous page) or "again" (explain again / repeat) when the sentence is only that and a part was taught: answered from the memory, no model call. Otherwise null.</summary>
    string? ReplayKind(string text) => null;
    /// <summary>The Live session ended: the temporary memory of the taught document is erased (unless the keep setting is on).</summary>
    void EndSession() { }
}

public sealed partial class LiveDocumentReader : ILiveDocReader
{
    private static readonly string[] DocExt = { ".pdf", ".docx", ".doc", ".pptx", ".ppt", ".xlsx", ".xls", ".txt", ".md", ".rtf", ".epub", ".odt", ".csv", ".html", ".htm" };
    private static readonly string[] TitleSuffixes = { "Google Chrome", "Microsoft Edge", "Mozilla Firefox", "Brave", "Opera", "Adobe Acrobat", "Adobe Acrobat Reader", "Foxit PDF Reader", "SumatraPDF", "Word", "PowerPoint", "Excel", "Notepad" };

    private readonly Func<ModelRequest, CancellationToken, Task<string>> _model;
    private readonly string _workRoot, _dataRoot;
    private readonly IReadOnlyList<string> _searchRoots;
    private readonly DocumentReadOptions _options;
    private readonly TimeProvider _time;

    public LiveDocumentReader(Func<ModelRequest, CancellationToken, Task<string>> model, string dataRoot, IReadOnlyList<string>? searchRoots = null, DocumentReadOptions? options = null, TimeProvider? time = null)
    {
        _model = model; _dataRoot = dataRoot; _workRoot = Path.Combine(dataRoot, "work"); _options = options ?? new DocumentReadOptions(); _time = time ?? TimeProvider.System;
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _searchRoots = searchRoots ?? new[] { Path.Combine(profile, "Downloads"), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory) };
    }

    [GeneratedRegex(@"file:///[^\s""'<>|]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FileUrl();
    [GeneratedRegex(@"[A-Za-z]:\\[^""<>|*?\r\n]+\.[A-Za-z0-9]{2,5}", RegexOptions.CultureInvariant)]
    private static partial Regex WinPath();

    /// <summary>The file behind the window (null = not found). Public for tests.</summary>
    public string? FindFile(ScreenContext? ctx)
    {
        if (ctx is not { Ok: true }) return null;
        foreach (var text in ctx.Items.Select(i => i.Text).Append(ctx.Window.Title ?? ""))
        {
            if (string.IsNullOrWhiteSpace(text)) continue;
            var m = FileUrl().Match(text);
            if (m.Success)
            {
                try
                {
                    var p = Uri.UnescapeDataString(m.Value["file:///".Length..]).Replace('/', '\\');
                    p = p.Split('#', '?')[0];
                    if (File.Exists(p)) return Path.GetFullPath(p);
                }
                catch (Exception) { }
            }
            var w = WinPath().Match(text);
            if (w.Success && File.Exists(w.Value.Trim())) return Path.GetFullPath(w.Value.Trim());
        }
        return ByTitle(ctx.Window.Title);
    }

    private static string[] Tokens(string s) => Regex.Split(s.ToLowerInvariant(), @"[^\p{L}\p{N}]+").Where(t => t.Length > 1).ToArray();

    private string? ByTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        var t = title!;
        // owner QA 2026-12-19 (measured): Edge shows "Guide.pdf - Personal - Microsoft\u200B Edge" (profile name + a hidden zero-width space), which no suffix list can match; the file name ends at its own extension.
        t = Regex.Replace(t, "[\u200B-\u200F\u2060\uFEFF]", "");
        var ext = Regex.Match(t, @"^(.*?\.(?:pdf|docx?|pptx?|xlsx?|txt|md|rtf|epub|odt|csv|html?))(?:\s+[-–—]\s+.*)?$", RegexOptions.IgnoreCase);
        if (ext.Success) t = ext.Groups[1].Value.Trim();
        // "Hands-On Large Language Models - Google Chrome" -> the document name; "x.pdf - Adobe Acrobat" -> x.pdf
        foreach (var suf in TitleSuffixes)
            foreach (var dash in new[] { " - ", " – ", " — " })
                if (t.EndsWith(dash + suf, StringComparison.OrdinalIgnoreCase)) t = t[..^(dash + suf).Length];
        t = Regex.Replace(t, @"\s*-\s*(Profile|Person)\s*\d+.*$", "", RegexOptions.IgnoreCase).Trim();
        var want = Tokens(Path.GetFileNameWithoutExtension(t).Length > 0 && DocExt.Contains(Path.GetExtension(t).ToLowerInvariant()) ? Path.GetFileNameWithoutExtension(t) : t);
        if (want.Length < 2) return null;
        (string Path, double Score)? best = null; var ambiguous = false;
        foreach (var root in _searchRoots.Where(Directory.Exists))
        {
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true }); } catch (Exception) { continue; }
            foreach (var f in files)
            {
                if (!DocExt.Contains(Path.GetExtension(f).ToLowerInvariant())) continue;
                var have = Tokens(Path.GetFileNameWithoutExtension(f));
                if (have.Length == 0) continue;
                var common = want.Intersect(have).Count();
                var score = (double)common / Math.Max(want.Length, have.Length);
                if (common < Math.Min(2, want.Length) || score < 0.6) continue;
                if (best is null || score > best.Value.Score + 1e-9) { best = (f, score); ambiguous = false; }
                else if (Math.Abs(score - best.Value.Score) < 1e-9 && !string.Equals(f, best.Value.Path, StringComparison.OrdinalIgnoreCase)) ambiguous = true;
            }
        }
        return best is null || ambiguous ? null : best.Value.Path;
    }

    public async Task<(string? Answer, string? Why)> ExplainAsync(ScreenContext? ctx, string question, LanguageCode lang, Action<string>? progress, CancellationToken ct)
    {
        var file = FindFile(ctx);
        if (file is null) return (null, "I could not find which file this window shows (no file address on screen and no matching document in Downloads, Documents or Desktop)");
        if (DocumentReadHandler.Refusal(file, _dataRoot) is { } why) return (null, why);
        var q = string.IsNullOrWhiteSpace(question) ? DocumentReadText.DefaultQuestion(lang) : question;
        // QA 2026-12-18 (first live run: English, a repeated line, fragments): the person's words alone are not enough for the merge step
        q += "\n(How to answer: explain the document in the order it comes, chapter by chapter, simply, in the language the person asked (Hinglish if they said hindi), "
           + "only from what was read; say each point once, never repeat a sentence, and say plainly which parts you could not read.)";
        var taskDir = Path.Combine(_workRoot, "documents", "live-" + _time.GetUtcNow().ToLocalTime().ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture));
        var reader = new DocumentReader(_model, _options) { Notify = progress is null ? null : progress };
        var rep = await reader.RunAsync(file, q, lang, taskDir, null, ct).ConfigureAwait(false);
        if (rep.FilesRead.Count == 0) return (null, string.IsNullOrWhiteSpace(rep.Answer) ? "the file had no readable text" : rep.Answer);
        return (rep.Answer, null);
    }
}
