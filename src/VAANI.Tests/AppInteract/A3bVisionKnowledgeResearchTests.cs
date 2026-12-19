using VAANI.AI;
using VAANI.App.Interact;
using VAANI.Core.Voe;
using VAANI.Research;
using VAANI.Storage;
using VAANI.Vision;
using Microsoft.Data.Sqlite;
using Xunit;

namespace VAANI.Tests.AppInteract;

public sealed class A3bVisionKnowledgeResearchTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "a3b-" + Guid.NewGuid().ToString("N"));

    public A3bVisionKnowledgeResearchTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, true); } catch { /* temp cleanup best effort */ }
    }

    // ---- fakes ----
    private sealed class FakeEngine(Func<ScreenCaptureResult> f) : IScreenAwarenessEngine
    {
        public int Calls;
        public ScreenCaptureScope? LastScope;
        public Task<ScreenCaptureResult> CapturePermittedAsync(ScreenCaptureScope scope, CancellationToken ct = default)
        { Calls++; LastScope = scope; ct.ThrowIfCancellationRequested(); return Task.FromResult(f()); }
    }

    private sealed class FakeProvider(Func<ChatCompletionRequest, ChatCompletionResponse> f) : IRuntimeProvider
    {
        public string? LastPrompt;
        public string Name => "fake"; public string ProviderKind => "fake"; public string Endpoint => "none";
        public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken ct = default)
            => Task.FromResult(new ProviderHealthStatus("fake", "fake", "none", true, 0, "ok"));
        public Task<ChatCompletionResponse> GenerateAsync(ChatCompletionRequest r, CancellationToken ct = default)
        { LastPrompt = r.Prompt; return Task.FromResult(f(r)); }
        public Task<ChatCompletionResponse> GenerateStreamAsync(ChatCompletionRequest r, Func<string, Task> t, CancellationToken ct = default)
            => GenerateAsync(r, ct);
    }

    private sealed class FakeVoe(bool ok) : IVoeVerifier
    {
        public Task<VoeVerificationResult> VerifyFileReadBackAsync(string p, string? e = null, CancellationToken ct = default)
            => Task.FromResult(new VoeVerificationResult(ok, "file", ok ? "read-back ok" : "mismatch", DateTimeOffset.UtcNow));
        public VoeVerificationResult VerifyProcessRunning(int pid, string? n = null)
            => new(ok, "proc", "", DateTimeOffset.UtcNow);
    }

    private sealed class FakeSearch(Func<KnowledgeSearchResult> f) : IKnowledgeSearch
    {
        public Task<KnowledgeSearchResult> SearchAsync(KnowledgeSearchRequest r, CancellationToken ct = default)
        { ct.ThrowIfCancellationRequested(); return Task.FromResult(f()); }
    }

    private static ScreenCaptureResult Cap(bool permitted, string? text) =>
        new(permitted, ScreenCaptureScope.ActiveWindow, "Notepad", text, DateTimeOffset.UtcNow);

    private KnowledgeService NewKnowledge()
        => new(new KnowledgeLibraryService(new VaaniDatabase(Path.Combine(_root, Guid.NewGuid().ToString("N") + ".db"))));

    private string Docs(params (string name, string text)[] files)
    {
        var d = Path.Combine(_root, "docs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        foreach (var (n, t) in files) File.WriteAllText(Path.Combine(d, n), t);
        return d;
    }

    // ---- Vision ----
    [Theory]
    [InlineData("Invoice total is 4500 rupees", "en")]
    [InlineData("इनवॉइस का कुल योग 4500 रुपये है", "hi")]
    [InlineData("Invoice ka total 4500 rupaye hai", "hinglish")]
    public async Task Vision_capture_and_explain_in_three_languages(string screenText, string lang)
    {
        var engine = new FakeEngine(() => Cap(true, screenText));
        var prov = new FakeProvider(_ => new ChatCompletionResponse(true, "fake", "m", "explained", null));
        var res = await new VisionService(engine, prov).CaptureAsync(new VisionCaptureRequest(TargetLanguage: lang));
        Assert.Equal(VisionStatus.Ok, res.Status);
        Assert.Equal("explained", res.Explanation);
        Assert.Contains(screenText, prov.LastPrompt);
        Assert.StartsWith("Explain what is currently on the user's screen concisely:", prov.LastPrompt);
        Assert.Equal(ScreenCaptureScope.ActiveWindow, engine.LastScope);
    }

    [Fact]
    public async Task Vision_without_explainer_returns_capture_only()
    {
        var res = await new VisionService(new FakeEngine(() => Cap(true, "text"))).CaptureAsync();
        Assert.Equal(VisionStatus.Ok, res.Status);
        Assert.Null(res.Explanation);
    }

    [Fact]
    public async Task Vision_not_permitted_does_not_call_model()
    {
        var prov = new FakeProvider(_ => throw new InvalidOperationException("must not be called"));
        var res = await new VisionService(new FakeEngine(() => Cap(false, "secret")), prov).CaptureAsync();
        Assert.Equal(VisionStatus.NotPermitted, res.Status);
        Assert.Null(prov.LastPrompt);
    }

    [Fact]
    public async Task Vision_blank_text_is_NoText_not_success()
    {
        var res = await new VisionService(new FakeEngine(() => Cap(true, "   "))).CaptureAsync();
        Assert.Equal(VisionStatus.NoText, res.Status);
        Assert.False(res.Succeeded);
    }

    [Fact]
    public async Task Vision_capture_exception_is_typed_failure()
    {
        var res = await new VisionService(new FakeEngine(() => throw new InvalidOperationException("no display"))).CaptureAsync();
        Assert.Equal(VisionStatus.CaptureFailed, res.Status);
        Assert.Contains("no display", res.ErrorMessage);
    }

    [Fact]
    public async Task Vision_explain_failure_keeps_capture_and_reports_error()
    {
        var prov = new FakeProvider(_ => new ChatCompletionResponse(false, "fake", "m", "", "model offline", "offline"));
        var res = await new VisionService(new FakeEngine(() => Cap(true, "hello")), prov).CaptureAsync();
        Assert.Equal(VisionStatus.ExplainFailed, res.Status);
        Assert.NotNull(res.Capture);
        Assert.Equal("model offline", res.ErrorMessage);
    }

    [Fact]
    public async Task Vision_cancelled_token_is_Cancelled_and_engine_untouched()
    {
        var engine = new FakeEngine(() => Cap(true, "x"));
        using var cts = new CancellationTokenSource(); cts.Cancel();
        var res = await new VisionService(engine).CaptureAsync(null, cts.Token);
        Assert.Equal(VisionStatus.Cancelled, res.Status);
        Assert.Equal(0, engine.Calls);
    }

    // ---- Knowledge ----
    [Fact]
    public async Task Knowledge_search_on_empty_index_is_NoResults()
    {
        var res = await NewKnowledge().SearchAsync(new KnowledgeSearchRequest("anything"));
        Assert.Equal(KnowledgeStatus.NoResults, res.Status);
        Assert.Empty(res.Hits);
    }

    [Fact]
    public async Task Knowledge_empty_query_and_empty_folder_are_EmptyInput()
    {
        var k = NewKnowledge();
        Assert.Equal(KnowledgeStatus.EmptyInput, (await k.SearchAsync(new KnowledgeSearchRequest("  "))).Status);
        Assert.Equal(KnowledgeStatus.EmptyInput, (await k.IndexAsync(new KnowledgeIndexRequest(""))).Status);
    }

    [Fact]
    public async Task Knowledge_missing_folder_is_FolderNotFound()
    {
        var r = await NewKnowledge().IndexAsync(new KnowledgeIndexRequest(Path.Combine(_root, "nope")));
        Assert.Equal(KnowledgeStatus.FolderNotFound, r.Status);
    }

    [Fact]
    public async Task Knowledge_folder_without_supported_files_is_NothingIndexed()
    {
        // owner 2026-12-15 (every document): any TEXT file is read whatever its extension, so "no supported file" now means real binary content
        var d = Docs(("photo.bin", "xx\0\u0001xx"));
        var r = await NewKnowledge().IndexAsync(new KnowledgeIndexRequest(d));
        Assert.Equal(KnowledgeStatus.NothingIndexed, r.Status);
    }

    [Fact]
    public async Task Knowledge_index_and_search_english_hindi_hinglish_pick_the_right_file()
    {
        var d = Docs(
            ("en.txt", "Quarterly budget planning meeting notes with finance team and forecast"),
            ("hi.txt", "किसान को सिंचाई के लिए सरकारी योजना से सब्सिडी मिलती है"),
            ("hing.txt", "Mujhe kal subah doctor ke paas jaana hai blood report dikhane"));
        var k = NewKnowledge();
        var idx = await k.IndexAsync(new KnowledgeIndexRequest(d));
        Assert.Equal(KnowledgeStatus.Ok, idx.Status);
        Assert.Equal(3, idx.FilesIndexed);
        Assert.True(idx.ChunksStored >= 3);

        var en = await k.SearchAsync(new KnowledgeSearchRequest("budget forecast finance"));
        Assert.Equal("en.txt", Path.GetFileName(en.Hits[0].FilePath));

        var hi = await k.SearchAsync(new KnowledgeSearchRequest("सिंचाई सब्सिडी योजना"));
        Assert.Equal(KnowledgeStatus.Ok, hi.Status);
        Assert.Equal("hi.txt", Path.GetFileName(hi.Hits[0].FilePath));

        var hing = await k.SearchAsync(new KnowledgeSearchRequest("doctor ke paas blood report"));
        Assert.Equal("hing.txt", Path.GetFileName(hing.Hits[0].FilePath));

        // negative: a query sharing no tokens must not match anything
        var none = await k.SearchAsync(new KnowledgeSearchRequest("zzqqxx"));
        Assert.Equal(KnowledgeStatus.NoResults, none.Status);
    }

    [Fact]
    public async Task Knowledge_cancelled_index_is_Cancelled()
    {
        var d = Docs(("a.txt", "hello world content"));
        using var cts = new CancellationTokenSource(); cts.Cancel();
        var r = await NewKnowledge().IndexAsync(new KnowledgeIndexRequest(d), cts.Token);
        Assert.Equal(KnowledgeStatus.Cancelled, r.Status);
    }

    // ---- Research ----
    private ResearchService NewResearch(IKnowledgeSearch? k, bool voeOk = true, string? sub = null)
        => new(new DeepResearchEngine(new FakeVoe(voeOk)), k, Path.Combine(_root, sub ?? "reports"),
            () => new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc));

    [Theory]
    [InlineData("solar panel subsidy")]
    [InlineData("सौर पैनल सब्सिडी")]
    [InlineData("solar panel subsidy kaise milti hai")]
    public async Task Research_with_local_citations_exports_report_in_three_languages(string topic)
    {
        var d = Docs(("n.txt", "solar panel subsidy सौर पैनल सब्सिडी kaise milti hai government scheme"));
        var k = NewKnowledge();
        await k.IndexAsync(new KnowledgeIndexRequest(d));
        var res = await NewResearch(k).RunAsync(new ResearchRequest(topic));
        Assert.Equal(ResearchStatus.Ok, res.Status);
        Assert.True(res.LocalCitationCount >= 1);
        Assert.True(File.Exists(res.FilePath));
        Assert.StartsWith(Path.Combine(_root, "reports"), res.FilePath);
        var md = await File.ReadAllTextAsync(res.FilePath!);
        Assert.Contains(topic, md);
        Assert.Contains("n.txt", md);
    }

    [Fact]
    public async Task Research_without_sources_is_honest_hypothesis_only_report()
    {
        var res = await NewResearch(NewKnowledge()).RunAsync(new ResearchRequest("topic with no data"));
        Assert.Equal(ResearchStatus.Ok, res.Status);
        Assert.Equal(0, res.LocalCitationCount);
        Assert.Empty(res.Report!.VerifiedFacts);
        Assert.Contains("No external or local sources", res.Report.OpenHypotheses[0]);
    }

    [Fact]
    public async Task Research_empty_topic_is_rejected()
    {
        var res = await NewResearch(null).RunAsync(new ResearchRequest("   "));
        Assert.Equal(ResearchStatus.EmptyTopic, res.Status);
    }

    [Fact]
    public async Task Research_knowledge_failure_is_typed_failure_not_empty_report()
    {
        var k = new FakeSearch(() => new KnowledgeSearchResult(KnowledgeStatus.Failed, Array.Empty<KnowledgeSearchHit>(), "db locked"));
        var res = await NewResearch(k).RunAsync(new ResearchRequest("x topic"));
        Assert.Equal(ResearchStatus.Failed, res.Status);
        Assert.Equal("db locked", res.ErrorMessage);
        Assert.False(Directory.Exists(Path.Combine(_root, "reports")));
    }

    [Fact]
    public async Task Research_voe_mismatch_is_ExportUnverified()
    {
        var res = await NewResearch(null, voeOk: false).RunAsync(new ResearchRequest("some topic"));
        Assert.Equal(ResearchStatus.ExportUnverified, res.Status);
        Assert.False(res.Succeeded);
    }

    [Fact]
    public async Task Research_cancelled_token_is_Cancelled_and_writes_nothing()
    {
        using var cts = new CancellationTokenSource(); cts.Cancel();
        var res = await NewResearch(null).RunAsync(new ResearchRequest("topic"), cts.Token);
        Assert.Equal(ResearchStatus.Cancelled, res.Status);
        Assert.False(Directory.Exists(Path.Combine(_root, "reports")));
    }

    [Fact]
    public async Task Research_export_to_unwritable_path_is_Failed()
    {
        var blocker = Path.Combine(_root, "blocker"); File.WriteAllText(blocker, "file, not a dir");
        var res = await NewResearch(null, sub: Path.Combine("blocker", "sub")).RunAsync(new ResearchRequest("topic"));
        Assert.Equal(ResearchStatus.Failed, res.Status);
    }

    [Theory]
    [InlineData("a b/c:d", "abcd")]
    [InlineData("सौर पैनल", "सौरपैनल")]
    [InlineData("???", "research")]
    public void Research_slug_keeps_unicode_letters_and_marks(string topic, string slug)
        => Assert.Equal(slug, ResearchService.Slug(topic));
}
