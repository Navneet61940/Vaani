// Owner 2026-12-15 ("she adds new functionality herself"): add_file_reader through the REAL TurnExecutor with a scripted brain that writes reader.py,
// REAL python running Vaani's own test, the hash pin, and DocumentText using the new reader. Plus the safety rules: a changed test, a banned import,
// a failing reader and a tampered reader are never approved / never run.
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using VAANI.Agents;
using VAANI.Agents.RepoFix;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Core.Voe;
using VAANI.Storage;
using VAANI.Tests.RepoFix;
using VAANI.Wiring;
using VAANI.Wiring.Actions;
using VAANI.Wiring.Documents;
using Xunit;

namespace VAANI.Tests.Documents;

[Collection("DocumentTextHooks")]
public sealed class SelfReaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-selfreader-" + Guid.NewGuid().ToString("N"));
    private readonly Func<string, CancellationToken, string?>? _savedExt = DocumentText.ExtensionReader;

    public SelfReaderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        DocumentText.ExtensionReader = _savedExt;
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (Exception) { }
    }

    private string P(string n) => Path.Combine(_dir, n);

    private static bool PythonHere() => RepoToolLocator.Find("python", null, null, out _) is not null;

    /// <summary>A made-up format: "KBK1" + zlib(JSON {title, chapters:[{text}]}).</summary>
    private string WriteKbook(string name, string title, params string[] chapters)
    {
        var json = JsonSerializer.Serialize(new { title, chapters = chapters.Select(c => new { text = c }) });
        using var ms = new MemoryStream();
        ms.Write("KBK1"u8);
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true)) z.Write(Encoding.UTF8.GetBytes(json));
        File.WriteAllBytes(P(name), ms.ToArray());
        return P(name);
    }

    private const string GoodReader = "import json, zlib\n\ndef read_text(path):\n    data = open(path, 'rb').read()\n    obj = json.loads(zlib.decompress(data[4:]).decode('utf-8'))\n    return obj['title'] + '\\n' + '\\n'.join(c['text'] for c in obj['chapters'])\n";

    private static CodingAssistantService Coding(PermissionManager perm, string data)
    {
        var db = new VAANI.Storage.VaaniDatabase(Path.Combine(data, "audit.db"));
        db.InitializeAsync().GetAwaiter().GetResult();
        return new CodingAssistantService(perm, new VoeVerifier(), new AuditLogService(db.ConnectionString));
    }

    private static string Json(string tool, object args) => JsonSerializer.Serialize(new { note = "", tool, args });

    private (TurnExecutor Exec, AddReaderHandler H, ReaderExtensions Ext, Queue<string> Script, List<WorkItemView> Work) Rig()
    {
        var data = P("data");
        Directory.CreateDirectory(data);
        var perm = new PermissionManager(new NonDestructiveGuard());
        var script = new Queue<string>();
        var ext = new ReaderExtensions(data);
        var h = new AddReaderHandler(new AddReaderServices
        {
            Permissions = perm,
            Coding = Coding(perm, data),
            Model = (r, ct) => Task.FromResult(script.Count > 0 ? script.Dequeue() : Json("give_up", new { reason = "script ended" })),
            Extensions = ext,
            DataRoot = data,
            Options = new VAANI.Wiring.RepoFix.RepoFixOptions { AutoScout = false, CommitFreeGb = () => null, PauseWait = _ => Task.CompletedTask, BrainRetryDelays = new[] { TimeSpan.Zero } },
        });
        var exec = new TurnExecutor(new ActionPorts(new IActionHandler[] { h }, null, null, null, null), perm,
            (_, _) => Task.FromResult("{\"answer\":\"confirm\",\"confidence\":0.95}"));
        var work = new List<WorkItemView>();
        exec.WorkChanged += w => { lock (work) work.Add(w); };
        return (exec, h, ext, script, work);
    }

    [Fact]
    public async Task Vaani_writes_tests_pins_and_then_uses_a_reader_for_a_new_file_type()
    {
        if (!PythonHere()) return;
        var book = WriteKbook("story.kbook", "The Jaipur Ledger", "Chapter one: the shop opened in 1998.", "Chapter two: Meera took over.");
        Assert.NotEqual("own-reader", DocumentText.Extract(book, default, new DocumentHooks(null, null)).Method);   // before: no reader of her own
        var (exec, h, ext, script, work) = Rig();
        script.Enqueue(Json("edit_file", new { path = "reader.py", old = "", @new = GoodReader }));
        script.Enqueue(Json("run_tests", new { command = "python -m unittest test_reader" }));
        script.Enqueue(Json("finish", new { summary = "reader.py decodes KBK1 + zlib JSON" }));
        var o = await exec.ExecuteAsync(VAANI.Tests.Actions.ExecRig.Act("add_file_reader", book, LanguageCode.English), "t1", default);
        Assert.Null(o.ActFailure);
        await exec.TryResolvePendingAsync("yes", default);   // the ONE card (Level 3, asked every time): the person's yes
        await exec.WhenWorkIdleAsync();
        WorkItemView done;
        lock (work) done = work.Last(w => w.State is WorkItemState.Done or WorkItemState.Failed);
        Assert.True(done.State == WorkItemState.Done, done.Result + " / " + h.LastResult);
        Assert.Contains("The Jaipur Ledger", done.Result);
        var man = ext.Approved(".kbook");
        Assert.NotNull(man);
        Assert.Equal(ReaderExtensions.Sha256Of(Path.Combine(ext.FolderFor(".kbook"), ReaderExtensions.ReaderFile)), man!.Sha256);
        // from now on DocumentText reads the type through her reader
        DocumentText.ExtensionReader = (path, ct) => ext.ReadAsync(path, ct).GetAwaiter().GetResult();
        var other = WriteKbook("second.kbook", "Udaipur Notes", "Lake Pichola trip on Sunday.");
        var x = DocumentText.Extract(other, default, new DocumentHooks(null, null));
        Assert.Equal("own-reader", x.Method);
        Assert.Contains("Lake Pichola trip on Sunday.", x.Text);
        Assert.Contains(".kbook", ext.ApprovedTypes());
        await exec.DisposeAsync();
    }

    private async Task<(bool Ok, string Detail)> VerifyWith(string readerSource, bool changeTest = false)
    {
        var ws = P("ws-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(Path.Combine(ws, "sample"));
        File.Copy(WriteKbook("s" + Guid.NewGuid().ToString("N")[..4] + ".kbook", "Title of the sample book", "Some chapter text here."), Path.Combine(ws, "sample", "sample.kbook"));
        File.WriteAllText(Path.Combine(ws, ReaderExtensions.TestFile), ReaderExtensions.TestSource);
        var sha = ReaderExtensions.Sha256Of(Path.Combine(ws, ReaderExtensions.TestFile));
        File.WriteAllText(Path.Combine(ws, ReaderExtensions.ReaderFile), readerSource);
        if (changeTest) File.AppendAllText(Path.Combine(ws, ReaderExtensions.TestFile), "\n# weakened\n");
        return await new ReaderExtensions(P("data2")).VerifyAsync(ws, sha, default);
    }

    [Fact]
    public async Task Only_vaani_own_unchanged_test_and_safe_standard_library_code_is_approved()
    {
        if (!PythonHere()) return;
        Assert.True((await VerifyWith(GoodReader)).Ok);
        Assert.Contains("test file was changed", (await VerifyWith(GoodReader, changeTest: true)).Detail);
        Assert.False((await VerifyWith("import socket\n" + GoodReader)).Ok);                       // network
        Assert.False((await VerifyWith("import subprocess\n" + GoodReader)).Ok);                   // other programs
        Assert.False((await VerifyWith("import os\n" + GoodReader.Replace("data = open", "os.system('echo x')\n    data = open"))).Ok);
        Assert.False((await VerifyWith("import numpy\n" + GoodReader)).Ok);                        // not the standard library
        Assert.False((await VerifyWith("def read_text(path):\n    return 'x'\n")).Ok);              // too little text
    }

    [Fact]
    public async Task A_reader_changed_after_approval_is_never_run()
    {
        if (!PythonHere()) return;
        var ext = new ReaderExtensions(P("data3"));
        var ws = P("ws-tamper");
        Directory.CreateDirectory(ws);
        File.WriteAllText(Path.Combine(ws, ReaderExtensions.ReaderFile), GoodReader);
        ext.Approve(ws, ".kbook", "x.kbook", "t", DateTimeOffset.UtcNow);
        var book = WriteKbook("t.kbook", "Tamper test title", "Chapter text for tamper test.");
        Assert.Contains("Tamper test title", await ext.ReadAsync(book, default));
        File.AppendAllText(Path.Combine(ext.FolderFor(".kbook"), ReaderExtensions.ReaderFile), "\n# changed later\n");
        Assert.Null(ext.Approved(".kbook"));
        Assert.Null(await ext.ReadAsync(book, default));
    }

    [Fact]
    public void The_offer_appears_only_for_a_type_without_a_reader_and_the_entry_asks_every_time()
    {
        var book = WriteKbook("n.kbook", "Some title for the offer", "Body text of the offer test.");
        File.WriteAllText(P("plain.txt"), "hello");
        var saved = DocumentWiring.HasOwnReader;
        try
        {
            DocumentWiring.HasOwnReader = _ => false;
            Assert.Contains("add_file_reader", DocumentWiring.Hint($"{book} ka reader banao", new DocumentSentences()));
            Assert.DoesNotContain("add_file_reader", DocumentWiring.Hint($"{P("plain.txt")} padho", new DocumentSentences()));
            DocumentWiring.HasOwnReader = _ => true;
            Assert.DoesNotContain("add_file_reader", DocumentWiring.Hint($"{book} padho", new DocumentSentences()));
        }
        finally { DocumentWiring.HasOwnReader = saved; }
        var spec = ActionCatalog.Find("add_file_reader")!;
        Assert.Equal(PermissionTier.Level3Execute, spec.Tier);
        Assert.True(spec.AsksEachTime);
        Assert.True(new AddReaderHandler(null).AsksEachTime);
    }
}
