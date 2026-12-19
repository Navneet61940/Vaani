// Owner 2026-12-15 ("she adds new functionality herself"): the catalogue action add_file_reader = Vaani WRITES, TESTS and then USES a reader for a file
// type she cannot read yet. Level 3, asked EVERY time (it writes and later runs a program). Flow after the person's yes (a work item):
//   1. a workspace <data>\extensions\readers\<type>-work-<id>: a COPY of the person's file in sample\, Vaani's own test (test_reader.py) and a task note
//      with what Vaani can see of the format (size, first bytes, text strings);
//   2. the repo-fix tool loop (the same brain route, read / edit with backups / run tests) writes reader.py until "python -m unittest test_reader" passes;
//   3. Vaani re-runs her OWN test herself (the model's word is not enough; a changed test fails), then pins reader.py by its SHA-256 and uses it for that
//      type from now on (DocumentText.ExtensionReader); the result shows the first lines it read from the person's file.
using VAANI.Agents;
using VAANI.Agents.RepoFix;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Storage;
using VAANI.Wiring.Actions;
using VAANI.Wiring.Persistence;
using VAANI.Wiring.RepoFix;

namespace VAANI.Wiring.Documents;

public sealed class AddReaderServices
{
    public required PermissionManager Permissions { get; init; }
    public required CodingAssistantService Coding { get; init; }
    public Func<ModelRequest, CancellationToken, Task<string>>? Model { get; init; }
    public required ReaderExtensions Extensions { get; init; }
    public string? DataRoot { get; init; }
    public IRepoProcessRunner Processes { get; init; } = new SystemRepoProcessRunner();
    public Func<string, string?, string?>? ToolLocator { get; init; }
    public Func<IActionAudit?> Audit { get; init; } = () => null;
    public RepoFixOptions Options { get; init; } = new();
    public TimeProvider Time { get; init; } = TimeProvider.System;
    public Action<string, LanguageCode>? Notify { get; init; }
}

public sealed class AddReaderHandler : ILocalizedActionHandler, IRequestRiskHandler
{
    public const string ActionName = "add_file_reader";
    private readonly AddReaderServices? _s;

    public AddReaderHandler(AddReaderServices? services) => _s = services;

    public string Name => ActionName;
    public PermissionTier Tier => ActionCatalog.Find(Name)?.Tier ?? PermissionTier.Level3Execute;
    public string Actor => "reader-builder";
    public bool AsksEachTime => true;
    public string? LastResult { get; private set; }

    private static string L(LanguageCode l, string en, string hi, string hing) => l switch { LanguageCode.English => en, LanguageCode.Hindi => hi, _ => hing };

    public string Describe(ActionRequest r) =>
        $"write, test and then use a small Python reader for the file type of '{ConversationText.Clip(r.Target, 200)}' (works on a copy of the file; only the Python standard library; Vaani's own test must pass)";

    private static string? Problem(ActionRequest r, string? dataRoot, out string file)
    {
        file = "";
        if (DocumentReadHandler.Refusal(r.Target, dataRoot) is { } why) return why;
        file = Path.GetFullPath(r.Target!.Trim().Trim('"', '\''));
        if (!File.Exists(file)) return "name one FILE of the new type (a sample to test the reader on)";
        if (Path.GetExtension(file).Length < 2) return "the file has no extension, so its type cannot be named";
        return null;
    }

    public ActionRisk RiskOf(ActionRequest r, LanguageCode language)
    {
        var lang = VaaniLanguage.OrDefault(language);
        if (Problem(r, _s?.DataRoot, out var file) is not null || _s?.Model is null) return new ActionRisk(Tier, true, null, Describe(r));
        var ext = Path.GetExtension(file).ToLowerInvariant();
        var card = L(lang,
            $"Shall I write a new reader for {ext} files? I write a small Python program, test it on a copy of {Path.GetFileName(file)} with my own test, and use it for {ext} files from then on. It runs only on this PC, uses only Python's standard library, and never changes your file.",
            $"क्या मैं {ext} फ़ाइलों के लिए नया रीडर बनाऊँ? मैं एक छोटा Python प्रोग्राम लिखूँगी, {Path.GetFileName(file)} की कॉपी पर अपने टेस्ट से जाँचूँगी, फिर आगे से {ext} फ़ाइलें उसी से पढ़ूँगी। यह सिर्फ़ इसी PC पर चलेगा और आपकी फ़ाइल नहीं बदलेगा।",
            $"Kya main {ext} files ke liye naya reader banaun? Main ek chhota Python program likhungi, {Path.GetFileName(file)} ki copy par apne test se check karungi, aur aage se {ext} files usi se padhungi. Yeh sirf isi PC par chalega, sirf Python ki standard library use karega, aur aapki file nahi badlega.");
        return new ActionRisk(PermissionTier.Level3Execute, true, card, Describe(r));
    }

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, VaaniLanguage.Default, ct);

    public Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        if (_s?.Model is null) return Task.FromResult(new ActionHandlerResult(false, "not connected", DocumentReadText.NotConnected(lang)));
        if (Problem(r, _s.DataRoot, out var file) is { } why) return Task.FromResult(new ActionHandlerResult(false, "refused: " + why, DocumentReadText.BadTarget(lang, why)));
        if (!userApproved) return Task.FromResult(new ActionHandlerResult(false, "needs the person's yes", L(lang, "I need your yes first.", "पहले आपकी हाँ चाहिए।", "Pehle aapki haan chahiye.")));
        if (_s.Permissions.IsKillSwitchEngaged) return Task.FromResult(new ActionHandlerResult(false, "kill switch", L(lang, "Everything is stopped right now.", "अभी सब रुका हुआ है।", "Abhi sab ruka hua hai.")));
        var ext = Path.GetExtension(file).ToLowerInvariant();
        var title = L(lang, $"Writing a reader for {ext}", $"{ext} के लिए रीडर बना रही हूँ", $"{ext} ka reader bana rahi hoon");
        var work = new HandlerWork(title, (wl, report, wct) => BuildAsync(file, ext, wl, report, wct));
        return Task.FromResult(new ActionHandlerResult(true, "building a reader for " + ext, L(lang,
            $"I am writing and testing a reader for {ext} now; I will tell you when it works.",
            $"मैं {ext} का रीडर लिखकर जाँच रही हूँ; चलते ही बताऊँगी।",
            $"Main {ext} ka reader likh kar test kar rahi hoon; chal gaya to bataungi.")) { Work = work });
    }

    /// <summary>What Vaani can see of an unknown format, for the task note (size, first bytes, the start of its text strings).</summary>
    public static string FormatClues(string file)
    {
        var info = new FileInfo(file);
        var head = new byte[Math.Min(64, (int)Math.Min(info.Length, 64))];
        using (var fs = File.OpenRead(file)) _ = fs.Read(head, 0, head.Length);
        var strings = DocumentText.TextStrings(file);
        var firstStrings = string.Join("\n", strings.Split('\n').Take(25));
        return $"size: {info.Length:N0} bytes\nfirst bytes (hex): {Convert.ToHexString(head)}\nfirst bytes (latin-1): {System.Text.Encoding.Latin1.GetString(head).Replace('\0', '.')}\n"
            + (firstStrings.Length > 0 ? "text strings seen inside (start):\n" + firstStrings : "no plain text strings inside (compressed or encoded content)");
    }

    private async Task<WorkRunResult> BuildAsync(string file, string ext, LanguageCode lang, Action<WorkProgress> report, CancellationToken ct)
    {
        var s = _s!;
        var now = s.Time.GetUtcNow();
        var taskId = "rx-" + now.ToLocalTime().ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..4];
        var ws = s.Extensions.FolderFor(ext) + "-work-" + taskId;
        Directory.CreateDirectory(Path.Combine(ws, "sample"));
        var sampleName = "sample" + ext;
        File.Copy(file, Path.Combine(ws, "sample", sampleName));
        File.WriteAllText(Path.Combine(ws, ReaderExtensions.TestFile), ReaderExtensions.TestSource);
        var testSha = ReaderExtensions.Sha256Of(Path.Combine(ws, ReaderExtensions.TestFile));
        var clues = FormatClues(file);
        File.WriteAllText(Path.Combine(ws, "TASK.md"), "# New reader for " + ext + "\n\n" + clues + "\n");
        var task = $"Write reader.py in this folder with a function read_text(path) -> str that returns the human-readable text content of a '{ext}' file "
            + "(the words a person would read in it: titles, paragraphs, table cells, metadata such as names and dates; never raw bytes). The sample file "
            + $"sample/{sampleName} is a real file of this type; work out its format from its bytes (TASK.md lists what is known). Use ONLY the Python standard "
            + "library (zipfile, xml, json, struct, zlib, gzip, csv, html, email, sqlite3 ... are fine); no network, no other programs, no deleting files. "
            + "Do NOT change test_reader.py. Done when 'python -m unittest test_reader' passes.\n\nWhat is known about the format:\n" + clues;
        var scope = RepoScope.TryCreate(ws, out var scopeWhy) ?? throw new InvalidOperationException(scopeWhy);
        var grant = new RepoFolderGrant(scope.Root, taskId, now, DateTimeOffset.MaxValue, allowsTests: true);
        var audit = new RepoFixAudit(s.Audit, taskId);
        await audit.RecordAsync("grant", PermissionTier.Level3Execute, "granted", $"reader workspace={ws}; type={ext}", ct).ConfigureAwait(false);
        RepoFixReport rep;
        try
        {
            var run = new RepoRunTools(scope, s.Processes, Path.Combine(s.Extensions.Root, "_scratch", taskId), s.ToolLocator);
            var tools = new RepoFixTools(grant, scope, s.Coding, run, s.Permissions, Path.Combine(s.Extensions.Root, "_backups", taskId), audit, s.Time);
            var loop = new RepoFixLoop(s.Model!, tools, s.Options, s.Time) { StepsFolder = Path.Combine(s.Extensions.Root, "_steps", taskId), Notify = s.Notify is { } n ? t => n(t, lang) : null };
            rep = await loop.RunAsync(task, lang, (d, t) => report(new WorkProgress(d, t)), ct).ConfigureAwait(false);
        }
        finally { grant.Revoke(); }
        if (rep.End == RepoFixEnd.Cancelled) throw new OperationCanceledException("stopped");
        // Vaani's OWN verdict: her test, run by her, unchanged
        var (ok, detail) = await s.Extensions.VerifyAsync(ws, testSha, ct).ConfigureAwait(false);
        if (!ok)
        {
            LastResult = "not approved: " + detail;
            await audit.RecordAsync("end", PermissionTier.Level3Execute, "not_approved", detail, CancellationToken.None).ConfigureAwait(false);
            return new WorkRunResult(false, null, L(lang,
                $"I could not make a working reader for {ext} yet: {detail}\nNothing was installed. My notes are in {ws}.",
                $"{ext} का चलता हुआ रीडर अभी नहीं बन पाया: {detail}\nकुछ भी लगाया नहीं गया। मेरे नोट्स {ws} में हैं।",
                $"{ext} ka chalta hua reader abhi nahi ban paya: {detail}\nKuch bhi install nahi kiya. Mere notes {ws} mein hain."));
        }
        var m = s.Extensions.Approve(ws, ext, Path.GetFileName(file), taskId, s.Time.GetUtcNow());
        var preview = await s.Extensions.ReadAsync(file, ct).ConfigureAwait(false) ?? "";
        var first = string.Join("\n", preview.Split('\n').Where(l => l.Trim().Length > 0).Take(8));
        LastResult = "approved " + m.Extension + " " + m.Sha256;
        await audit.RecordAsync("end", PermissionTier.Level3Execute, "approved", $"type={m.Extension}; sha256={m.Sha256}", CancellationToken.None).ConfigureAwait(false);
        return new WorkRunResult(true, L(lang,
            $"Done: I can read {ext} files now (my own test passed; reader pinned as {m.Sha256[..12]}…). The start of {Path.GetFileName(file)}:\n{first}",
            $"हो गया: अब मैं {ext} फ़ाइलें पढ़ सकती हूँ (मेरा टेस्ट पास हुआ)। {Path.GetFileName(file)} की शुरुआत:\n{first}",
            $"Ho gaya: ab main {ext} files padh sakti hoon (mera test pass hua; reader {m.Sha256[..12]}… par pinned). {Path.GetFileName(file)} ki shuruaat:\n{first}"), null);
    }
}
