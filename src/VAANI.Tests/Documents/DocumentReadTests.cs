// Owner 2026-12-15 (option 2, "read this file and answer, with all file types, no cap"): read_document through a scripted brain and the REAL
// TurnExecutor: every part of every file is read (proved part by part), notes too long for one window are merged (never cut), a brain outage pauses
// and goes on, secret places are refused, the planner's note / rescue, and the catalogue entry.
using System.Text;
using System.Text.RegularExpressions;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Storage;
using VAANI.Tests.Wiring.Actions;
using VAANI.Wiring;
using VAANI.Wiring.Actions;
using VAANI.Wiring.Documents;
using VAANI.Wiring.RepoFix;
using Xunit;

namespace VAANI.Tests.Documents;

public sealed class DocumentReadTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-docread-" + Guid.NewGuid().ToString("N"));
    private readonly string _work;
    private static readonly DocumentHooks NoHooks = new(null, null);

    public DocumentReadTests()
    {
        Directory.CreateDirectory(_dir);
        _work = Path.Combine(_dir, "work");
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (Exception) { } }

    private string P(string name) => Path.Combine(_dir, name);

    private static DocumentReadOptions Fast(int window = 8192) => new()
    {
        ContextTokens = window, RetryDelays = new[] { TimeSpan.Zero }, PauseWait = _ => Task.CompletedTask, CommitFreeGb = () => null, Hooks = NoHooks,
    };

    /// <summary>A scripted brain: notes name the markers they saw, merges keep every marker, the answer lists them.</summary>
    private sealed class Brain
    {
        public readonly List<ModelRequest> Calls = new();
        public int MaxPromptTokens;
        public Func<ModelRequest, string>? Override;
        public Task<string> Ask(ModelRequest r, CancellationToken ct)
        {
            lock (Calls) Calls.Add(r);
            MaxPromptTokens = Math.Max(MaxPromptTokens, RepoFixPrompt.EstimateTokens(r.System) + RepoFixPrompt.EstimateTokens(r.Prompt));
            if (Override?.Invoke(r) is { } o) return Task.FromResult(o);
            var markers = string.Join(" ", Regex.Matches(r.Prompt, @"MARK\d+").Select(m => m.Value).Distinct());
            if (r.System == DocumentReader.NotesSystem) return Task.FromResult(markers.Length == 0 ? "NONE" : "seen " + markers);
            if (r.System == DocumentReader.MergeSystem) return Task.FromResult("merged " + markers);
            return Task.FromResult("<think>private</think>ANSWER " + markers);
        }
    }

    [Fact]
    public async Task A_small_file_is_answered_from_its_text_in_one_call()
    {
        File.WriteAllText(P("bill.txt"), "Invoice MARK1 total 250 rupees");
        var b = new Brain();
        var rep = await new DocumentReader(b.Ask, Fast()).RunAsync(P("bill.txt"), "what is the total?", LanguageCode.English, Path.Combine(_work, "t1"), null, default);
        Assert.Single(b.Calls);
        Assert.Contains("Invoice MARK1 total 250 rupees", b.Calls[0].Prompt);
        Assert.Contains("what is the total?", b.Calls[0].Prompt);
        Assert.Equal("ANSWER MARK1", rep.Answer);   // the think block is never shown
        Assert.Contains("Write in English", b.Calls[0].System);
        Assert.True(File.Exists(Path.Combine(_work, "t1", "answer.md")));
    }

    [Fact]
    public async Task A_large_file_is_read_part_by_part_to_its_end_and_every_part_reaches_the_brain()
    {
        // ~2.3 MB: far beyond one 8,192-token window
        var sb = new StringBuilder();
        for (var i = 0; i < 40_000; i++) sb.Append("line ").Append(i).Append(i % 1000 == 0 ? $" MARK{i / 1000} " : " filler words of the report").Append('\n');
        File.WriteAllText(P("big.log"), sb.ToString());
        var b = new Brain();
        var progress = new List<(int, int)>();
        var rep = await new DocumentReader(b.Ask, Fast()).RunAsync(P("big.log"), "list every mark", LanguageCode.English, Path.Combine(_work, "t2"), (d, t) => progress.Add((d, t)), default);
        var noteCalls = b.Calls.Where(c => c.System == DocumentReader.NotesSystem).ToList();
        Assert.Equal(rep.Parts, noteCalls.Count);
        Assert.True(rep.Parts > 50, "parts " + rep.Parts);
        // every character of the file was sent: the parts in order are the file
        var sent = string.Concat(noteCalls.Select(c => Regex.Match(c.Prompt, "<<<DATA>>>\n([\\s\\S]*)\n<<<DATA>>>\nNotes:").Groups[1].Value));
        Assert.Equal(sb.ToString(), sent);
        for (var m = 0; m < 40; m++) Assert.Contains("MARK" + m + " ", rep.Answer + " ");   // nothing lost through the merges
        Assert.True(b.MaxPromptTokens <= 8192 - 600, "every call fits the window, max " + b.MaxPromptTokens);
        Assert.Equal(progress[^1].Item1, progress[^1].Item2);
        Assert.Equal(sb.Length, rep.Characters);
    }

    [Fact]
    public async Task Many_notes_are_merged_batch_by_batch_until_they_fit_never_cut()
    {
        var sb = new StringBuilder();
        for (var i = 0; i < 300; i++) sb.Append($"MARK{i} ").Append(new string('z', 900)).Append('\n');
        File.WriteAllText(P("many.txt"), sb.ToString());
        var b = new Brain();
        // a long note per part: forces several merge rounds in a small window
        b.Override = r => r.System == DocumentReader.NotesSystem ? "seen " + string.Join(" ", Regex.Matches(r.Prompt, @"MARK\d+").Select(m => m.Value)) + " " + new string('n', 600) : null;
        var rep = await new DocumentReader(b.Ask, Fast(4096)).RunAsync(P("many.txt"), "marks?", LanguageCode.English, Path.Combine(_work, "t3"), null, default);
        Assert.Contains(b.Calls, c => c.System == DocumentReader.MergeSystem);
        for (var m = 0; m < 300; m++) Assert.Contains("MARK" + m + " ", rep.Answer + " ");
        Assert.True(b.MaxPromptTokens <= 4096 - 600, "max " + b.MaxPromptTokens);
    }

    [Fact]
    public async Task When_no_part_helps_the_answer_says_so_without_inventing()
    {
        var sb = new StringBuilder();
        for (var i = 0; i < 3000; i++) sb.Append("plain words without any marker at all\n");
        File.WriteAllText(P("plain.txt"), sb.ToString());
        var b = new Brain();
        var rep = await new DocumentReader(b.Ask, Fast(2048)).RunAsync(P("plain.txt"), "where is the treasure?", LanguageCode.Hinglish, Path.Combine(_work, "t4"), null, default);
        Assert.DoesNotContain(b.Calls, c => c.System != DocumentReader.NotesSystem);
        Assert.Contains("kuch nahi mila", rep.Answer);
        Assert.Contains("where is the treasure?", rep.Answer);
    }

    [Fact]
    public async Task A_folder_reads_every_kind_and_lists_files_without_text()
    {
        var f = P("case");
        Directory.CreateDirectory(Path.Combine(f, "sub"));
        File.WriteAllText(Path.Combine(f, "a.md"), "alpha MARK1");
        DocumentTextTests.Docx(Path.Combine(f, "sub", "b.docx"), "bravo MARK2");
        File.WriteAllText(Path.Combine(f, "c.rtf"), @"{\rtf1 charlie MARK3\par}");
        File.WriteAllBytes(Path.Combine(f, "d.png"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(f, "e.bin"), new byte[] { 0, 0, 1 });
        var opts = Fast() with { Hooks = new DocumentHooks((_, _) => Task.FromResult<string?>("delta MARK4"), null) };
        var b = new Brain();
        var rep = await new DocumentReader(b.Ask, opts).RunAsync(f, "what marks?", LanguageCode.English, Path.Combine(_work, "t5"), null, default);
        Assert.Single(b.Calls);
        for (var m = 1; m <= 4; m++) Assert.Contains("MARK" + m, rep.Answer);
        Assert.Contains("[text read from the picture by OCR]", b.Calls[0].Prompt);
        Assert.Contains(rep.NoText, n => n.StartsWith("e.bin: a binary file", StringComparison.Ordinal));
        Assert.Equal(4, rep.FilesRead.Count);
        Assert.Contains("e.bin", rep.Markdown(LanguageCode.English));
    }

    [Fact]
    public async Task A_brain_outage_pauses_says_why_and_goes_on()
    {
        File.WriteAllText(P("x.txt"), "MARK9 data");
        var fails = 3;
        var b = new Brain();
        b.Override = r => fails-- > 0 ? throw new HttpRequestException("hosting down") : null;
        var said = new List<string>();
        var reader = new DocumentReader(b.Ask, Fast()) { Notify = said.Add };
        var rep = await reader.RunAsync(P("x.txt"), "q", LanguageCode.English, Path.Combine(_work, "t6"), null, default);
        Assert.Equal("ANSWER MARK9", rep.Answer);
        Assert.Contains(said, s => s.Contains("Reading paused") && s.Contains("hosting down"));
        Assert.Contains(said, s => s.Contains("reading goes on"));
    }

    [Fact]
    public async Task Low_memory_pauses_before_the_brain_is_called()
    {
        File.WriteAllText(P("y.txt"), "MARK5");
        var free = new Queue<double?>(new double?[] { 2.0, 3.0, 20.0 });
        var b = new Brain();
        var said = new List<string>();
        var opts = Fast() with { CommitFreeGb = () => free.Count > 0 ? free.Dequeue() : 20.0 };
        var rep = await new DocumentReader(b.Ask, opts) { Notify = said.Add }.RunAsync(P("y.txt"), "q", LanguageCode.English, Path.Combine(_work, "t7"), null, default);
        Assert.Single(b.Calls);
        Assert.Contains(said, s => s.Contains("low on memory"));
        Assert.Equal("ANSWER MARK5", rep.Answer);
    }

    [Fact]
    public async Task Stop_cancels_the_read()
    {
        var sb = new StringBuilder();
        for (var i = 0; i < 20_000; i++) sb.Append("MARK1 some text here\n");
        File.WriteAllText(P("z.txt"), sb.ToString());
        using var cts = new CancellationTokenSource();
        var b = new Brain();
        b.Override = r => { if (b.Calls.Count >= 3) cts.Cancel(); return null; };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DocumentReader(b.Ask, Fast()).RunAsync(P("z.txt"), "q", LanguageCode.English, Path.Combine(_work, "t8"), null, cts.Token));
        Assert.True(b.Calls.Count <= 4);
    }

    [Theory]
    [InlineData(".env")]
    [InlineData("id_rsa")]
    [InlineData("server.pem")]
    [InlineData("api.key")]
    [InlineData("acc_key.txt")]
    [InlineData("credentials.json")]
    public void Secret_files_are_never_read(string name)
    {
        File.WriteAllText(P(name), "TOKEN=abc");
        Assert.Contains("secret", DocumentReadHandler.Refusal(P(name), null));
    }

    [Fact]
    public void Secret_places_vaani_data_and_missing_paths_are_refused()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appData = Path.Combine(local, "Vaani");
        if (Directory.Exists(appData)) Assert.Contains("secrets", DocumentReadHandler.Refusal(appData, null));
        Directory.CreateDirectory(P(".ssh"));
        File.WriteAllText(Path.Combine(P(".ssh"), "config"), "Host x");
        Assert.Contains(".ssh", DocumentReadHandler.Refusal(Path.Combine(P(".ssh"), "config"), null));
        var data = P("kdata");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "a.txt"), "x");
        Assert.Contains("Vaani's own data", DocumentReadHandler.Refusal(Path.Combine(data, "a.txt"), data));
        Assert.Contains("Vaani's own data", DocumentReadHandler.Refusal(_dir, data));   // a folder that holds Vaani's data
        Assert.Contains("does not exist", DocumentReadHandler.Refusal(P("nope.pdf"), null));
        File.WriteAllText(P("ok.txt"), "fine");
        Assert.Null(DocumentReadHandler.Refusal(P("ok.txt"), data));
    }

    private (TurnExecutor Exec, DocumentReadHandler H, List<WorkItemView> Work, Brain B, DocumentSentences S) Rig(bool withModel = true)
    {
        var b = new Brain();
        var s = new DocumentSentences();
        var h = new DocumentReadHandler(new DocumentReadServices { Model = withModel ? b.Ask : null, WorkRoot = _work, DataRoot = P("vaani-data"), Options = Fast(), Sentences = s });
        var exec = new TurnExecutor(new ActionPorts(new IActionHandler[] { h }, null, null, null, null), new PermissionManager(new NonDestructiveGuard()), (_, _) => Task.FromResult(""));
        var work = new List<WorkItemView>();
        exec.WorkChanged += w => { lock (work) work.Add(w); };
        return (exec, h, work, b, s);
    }

    [Fact]
    public async Task Through_the_executor_it_runs_at_once_as_work_and_answers_the_persons_full_sentence()
    {
        File.WriteAllText(P("report.txt"), "Revenue MARK7 grew");
        var (exec, h, work, b, s) = Rig();
        var sentence = $"{P("report.txt")} is file mein revenue ke baare mein kya likha hai?";
        Assert.NotNull(DocumentWiring.Hint(sentence, s));
        var o = await exec.ExecuteAsync(VAANI.Tests.Actions.ExecRig.Act("read_document", P("report.txt")), "t1", default);
        Assert.Null(o.ActFailure);
        Assert.Contains("padh rahi hoon", o.SpokenReply);
        await exec.WhenWorkIdleAsync();
        WorkItemView done;
        lock (work) done = work.Last(w => w.State is WorkItemState.Done or WorkItemState.Failed);
        Assert.Equal(WorkItemState.Done, done.State);
        Assert.Contains("ANSWER MARK7", done.Result);
        Assert.Contains("revenue ke baare mein kya likha hai", b.Calls[0].Prompt);   // the question is the person's sentence
        Assert.True(Directory.EnumerateFiles(Path.Combine(_work, "documents"), "answer.md", SearchOption.AllDirectories).Any());
        await exec.DisposeAsync();
    }

    [Fact]
    public async Task Through_the_executor_a_secret_file_or_no_brain_does_nothing_and_says_why()
    {
        File.WriteAllText(P(".env"), "KEY=1");
        var (exec, _, work, b, _) = Rig();
        var o = await exec.ExecuteAsync(VAANI.Tests.Actions.ExecRig.Act("read_document", P(".env")), "t1", default);
        Assert.NotNull(o.ActFailure);
        Assert.Empty(b.Calls);
        Assert.Empty(work);
        await exec.DisposeAsync();
        File.WriteAllText(P("fine.txt"), "x");
        var (exec2, _, work2, _, _) = Rig(withModel: false);
        var o2 = await exec2.ExecuteAsync(VAANI.Tests.Actions.ExecRig.Act("read_document", P("fine.txt")), "t1", default);
        Assert.NotNull(o2.ActFailure);
        Assert.Contains("brain", o2.SpokenReply);
        await exec2.DisposeAsync();
    }

    [Fact]
    public void Paths_with_spaces_quotes_and_punctuation_are_found_only_when_they_exist()
    {
        var spaced = P("My Docs");
        Directory.CreateDirectory(spaced);
        File.WriteAllText(Path.Combine(spaced, "Q3 report final.pdf"), "%PDF-1.4");
        var file = Path.Combine(spaced, "Q3 report final.pdf");
        Assert.Equal(new[] { file }, DocumentWiring.Paths($"summarize {file} please"));
        Assert.Equal(new[] { file }, DocumentWiring.Paths($"read \"{file}\"?"));
        Assert.Equal(new[] { spaced }, DocumentWiring.Paths($"what is in {spaced}, tell me"));
        Assert.Empty(DocumentWiring.Paths(@"read Z:\no\such\file.pdf"));
        Assert.Empty(DocumentWiring.Paths(@"what is on C:\ drive"));
        Assert.Empty(DocumentWiring.Paths("no path here"));
    }

    [Fact]
    public void The_note_offers_read_document_for_documents_and_questions_but_leaves_code_changes_to_repo_fix()
    {
        File.WriteAllText(P("scan.pdf"), "%PDF-1.4");
        File.WriteAllText(P("app.py"), "print(1)");
        var s = new DocumentSentences();
        var pdfNote = DocumentWiring.Hint($"{P("scan.pdf")} mein error kya likha hai", s);   // "error" is a change word, but a PDF is a document
        Assert.NotNull(pdfNote);
        Assert.Contains("read_document", pdfNote);
        Assert.True(pdfNote!.Length < 500, "the turn notes share 500 characters");
        Assert.NotNull(DocumentWiring.Hint($"explain {P("app.py")}", s));
        Assert.Null(DocumentWiring.Hint($"fix the bug in {P("app.py")}", s));   // code change -> repo_fix's note
        Assert.Null(DocumentWiring.Hint($"fix the bug in {_dir}", s));
        Assert.Null(DocumentWiring.Hint("what is the time", s));
        Assert.Null(DocumentWiring.Hint(@"read Z:\missing\x.pdf", s));
    }

    [Fact]
    public void The_owners_folder_sentence_gets_the_note()
    {
        var f = P("office-papers");
        Directory.CreateDirectory(f);
        var note = DocumentWiring.Hint(f + " is folder ki saari files padh ke batao: delivery kab hai, receipt mein amount kitna hai, aur budget kitna hai?", new DocumentSentences());
        Assert.NotNull(note);
        Assert.Contains(f, note);
    }

    [Fact]
    public void The_offer_is_shown_as_an_available_action_apart_from_the_data_notes()
    {
        File.WriteAllText(P("memo.pdf"), "%PDF-1.4");
        var hint = DocumentWiring.Hint($"{P("memo.pdf")} mein kya hai?", new DocumentSentences());
        Assert.StartsWith(ConversationPrompt.ActionLinePrefix, hint);
        var ctx = ConversationContext.Empty with { TurnHints = hint + "\nA plain fact line." };
        var lines = ConversationPrompt.HintLines(ctx);
        var actionAt = lines.IndexOf(ConversationPrompt.TurnActionsHeader, StringComparison.Ordinal);
        var notesAt = lines.IndexOf(ConversationPrompt.TurnHintsHeader, StringComparison.Ordinal);
        Assert.True(actionAt >= 0 && notesAt > actionAt, lines);
        Assert.Contains("read_document target", lines[actionAt..notesAt]);
        Assert.DoesNotContain("[action]", lines);
        Assert.Contains("A plain fact line.", lines[notesAt..]);
    }

    [Fact]
    public void The_rescue_runs_after_repo_fix_and_only_for_the_noted_sentence()
    {
        File.WriteAllText(P("doc.pdf"), "%PDF-1.4");
        var s = new DocumentSentences();
        var sentence = $"summarize {P("doc.pdf")}";
        DocumentWiring.Hint(sentence, s);
        var rescue = DocumentWiring.Rescue(null, s);
        var act = rescue(sentence);
        Assert.Equal("read_document", act!.Action);
        Assert.Equal(P("doc.pdf"), act.Target);
        Assert.Null(rescue("another sentence"));
        var repoFirst = DocumentWiring.Rescue(_ => new ActionRequest("repo_fix", _dir, new Dictionary<string, string>()), s);
        Assert.Equal("repo_fix", repoFirst(sentence)!.Action);
    }

    [Fact]
    public void The_catalogue_entry_is_contextual_level_2_with_its_handler_tier()
    {
        var spec = ActionCatalog.Find("read_document");
        Assert.NotNull(spec);
        Assert.Equal(PermissionTier.Level2Assist, spec!.Tier);
        Assert.Contains(ActionCatalog.Contextual, c => c.Name == "read_document");
        Assert.Equal(spec.Tier, new DocumentReadHandler(null).Tier);
        Assert.Contains("padh kar", ActionCatalog.ConfirmLine(new ActionRequest("read_document", @"D:\a.pdf", new Dictionary<string, string>()), LanguageCode.Hinglish));
    }
}
