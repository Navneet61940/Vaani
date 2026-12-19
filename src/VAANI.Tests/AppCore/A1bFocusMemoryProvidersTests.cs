using VAANI.AI;
using VAANI.App.Core;
using VAANI.Core.Models;
using VAANI.Memory;
using VAANI.Security;
using VAANI.Storage;
using Xunit;

namespace VAANI.Tests.AppCore;

public sealed class A1bFocusMemoryProvidersTests : IDisposable
{
    private readonly string _dir;
    private readonly VaaniDatabase _db;

    public A1bFocusMemoryProvidersTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "vaani-a1b-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _db = new VaaniDatabase(Path.Combine(_dir, "a1b.db"));
        _db.InitializeAsync().GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private FocusService Focus() => new(new FocusTaskRepository(_db));
    private MemoryFacade Memory(AuditLogService? audit = null) => new(new MemoryService(_db), audit, Path.Combine(_dir, "Backups"));

    private sealed class FakeProvider(string name, bool reachable = true, bool genOk = true, bool throwOnHealth = false) : IRuntimeProvider
    {
        public string Name => name;
        public string ProviderKind => "fake";
        public string Endpoint => "memory://" + name;
        public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken ct = default)
            => throwOnHealth ? throw new InvalidOperationException("boom")
                : Task.FromResult(new ProviderHealthStatus(name, "fake", Endpoint, reachable, 3, reachable ? "ok" : "down", "m1"));
        public Task<ChatCompletionResponse> GenerateAsync(ChatCompletionRequest r, CancellationToken ct = default)
            => Task.FromResult(genOk
                ? new ChatCompletionResponse(true, name, "m1", "1,2,3,4,5,6,7,8,9,10", null, null, new InferenceMetrics(5, 50, 0, 20, 20, 400, "stop", null))
                : new ChatCompletionResponse(false, name, "m1", "", "model offline", "offline"));
        public async Task<ChatCompletionResponse> GenerateStreamAsync(ChatCompletionRequest r, Func<string, Task> onToken, CancellationToken ct = default)
        {
            var res = await GenerateAsync(r, ct);
            if (res.Succeeded) await onToken(res.Content);
            return res;
        }
    }

    // ---- Focus ----
    [Fact]
    public async Task Focus_AddToggleDelete_RoundTrip()
    {
        var f = Focus();
        var added = await f.AddAsync("  Ship native app  ");
        Assert.True(added.IsOk);
        var task = Assert.Single(added.Value!);
        Assert.Equal("Ship native app", task.Title);
        Assert.False(task.IsDone);

        var toggled = await f.ToggleAsync(task.Id);
        Assert.True(Assert.Single(toggled.Value!).IsDone);

        var deleted = await f.DeleteAsync(task.Id);
        Assert.True(deleted.IsOk);
        Assert.Empty(deleted.Value!);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Focus_EmptyTitle_IsTypedError_AndNothingSaved(string? title)
    {
        var f = Focus();
        var r = await f.AddAsync(title);
        Assert.False(r.IsOk);
        Assert.Equal(A1bError.EmptyText, r.Error);
        Assert.Empty(await f.ListAsync());
    }

    [Fact]
    public async Task Focus_MissingAndUnknownId_AreTypedErrors()
    {
        var f = Focus();
        await f.AddAsync("keep me");
        Assert.Equal(A1bError.MissingId, (await f.ToggleAsync(" ")).Error);
        Assert.Equal(A1bError.MissingId, (await f.DeleteAsync(null)).Error);
        Assert.Equal(A1bError.NotFound, (await f.ToggleAsync("nope")).Error);
        Assert.Equal(A1bError.NotFound, (await f.DeleteAsync("nope")).Error);
        Assert.Single(await f.ListAsync());
    }

    [Fact]
    public async Task Focus_HindiAndHinglishTitles_Preserved()
    {
        var f = Focus();
        await f.AddAsync("आज की रिपोर्ट भेजनी है");
        var r = await f.AddAsync("kal meeting ki taiyari karni hai");
        Assert.Equal(2, r.Value!.Count);
        Assert.Contains(r.Value!, t => t.Title == "आज की रिपोर्ट भेजनी है");
    }

    // ---- Memory ----
    [Fact]
    public async Task Memory_AddListEditDelete_WithProvenanceAndAudit()
    {
        var audit = new AuditLogService(_db.ConnectionString);
        var m = Memory(audit);
        var add = await m.AddAsync("favourite chai", "adrak wali chai", null, MemorySource.UserExplicit);
        Assert.True(add.IsOk);
        Assert.Equal("user_preference", add.Value!.Layer);
        Assert.Equal("user_explicit", add.Value.Source);

        var found = await m.ListAsync("chai");
        Assert.Single(found);
        Assert.Empty(await m.ListAsync("zzz-no-match"));

        var edit = await m.EditAsync(add.Value.Id, "favourite chai", "masala chai", "habits");
        Assert.True(edit.IsOk);
        Assert.Equal("masala chai", edit.Value!.Content);
        Assert.Equal("user_explicit", edit.Value.Source);

        var del = await m.DeleteAsync(add.Value.Id);
        Assert.True(del.IsOk);
        Assert.Empty(await m.ListAsync());

        var snap = await audit.GetSnapshotAsync(25);
        Assert.True(snap.ChainIntact);
        Assert.Equal(3, snap.TotalEntries);
    }

    [Fact]
    public async Task Memory_Negative_EmptyMissingAndUnknown()
    {
        var m = Memory();
        Assert.Equal(A1bError.EmptyText, (await m.AddAsync("", "x")).Error);
        Assert.Equal(A1bError.EmptyText, (await m.AddAsync("k", "  ")).Error);
        Assert.Equal(A1bError.MissingId, (await m.EditAsync(null, "k", "c")).Error);
        Assert.Equal(A1bError.EmptyText, (await m.EditAsync("id", "k", "")).Error);
        Assert.Equal(A1bError.NotFound, (await m.EditAsync("ghost", "k", "c")).Error);
        Assert.Equal(A1bError.MissingId, (await m.DeleteAsync("")).Error);
        Assert.Equal(A1bError.NotFound, (await m.DeleteAsync("ghost")).Error);
        Assert.Empty(await m.ListAsync());
    }

    [Fact]
    public async Task Memory_HindiHinglishContent_RoundTripsThroughExportAndImport()
    {
        var m = Memory();
        await m.AddAsync("नाम", "मेरा नाम नवनीत है", "profile", MemorySource.UserExplicit);
        await m.AddAsync("kaam", "mujhe subah 9 baje reminder chahiye", "habits", MemorySource.AiInferred);

        var export = await m.ExportAsync();
        Assert.True(export.IsOk);
        Assert.True(export.Value!.Verified);
        Assert.Equal(2, export.Value.ItemCount);
        Assert.True(File.Exists(export.Value.FilePath));

        // fresh database: restore
        var db2 = new VaaniDatabase(Path.Combine(_dir, "restore.db"));
        await db2.InitializeAsync();
        var m2 = new MemoryFacade(new MemoryService(db2), null, Path.Combine(_dir, "B2"));
        var imp = await m2.ImportFromFileAsync(export.Value.FilePath);
        Assert.True(imp.IsOk);
        Assert.Equal(2, imp.Value!.Imported);

        var items = await m2.ListAsync();
        Assert.Contains(items, i => i.Key == "नाम" && i.Source == "user_explicit");
        // provenance never promoted
        Assert.Contains(items, i => i.Key == "kaam" && i.Source == "ai_inferred");
    }

    [Fact]
    public async Task Memory_Import_SkipsDuplicates()
    {
        var m = Memory();
        await m.AddAsync("a", "b");
        var export = await m.ExportAsync();
        var again = await m.ImportFromFileAsync(export.Value!.FilePath);
        Assert.True(again.IsOk);
        Assert.Equal(0, again.Value!.Imported);
        Assert.Equal(1, again.Value.InBackup);
        Assert.Single(await m.ListAsync());
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("{\"a\":1}")]
    [InlineData("[null]")]
    [InlineData("null")]
    public async Task Memory_CorruptedImport_RejectedAndNothingChanged(string bad)
    {
        var m = Memory();
        await m.AddAsync("keep", "me");
        var r = await m.ImportAsync(bad);
        Assert.False(r.IsOk);
        Assert.Equal(A1bError.CorruptedImport, r.Error);
        Assert.Single(await m.ListAsync());
    }

    [Fact]
    public async Task Memory_Import_EmptyTextAndMissingFile_AreTypedErrors()
    {
        var m = Memory();
        Assert.Equal(A1bError.EmptyText, (await m.ImportAsync("  ")).Error);
        Assert.Equal(A1bError.MissingId, (await m.ImportFromFileAsync(null)).Error);
        Assert.Equal(A1bError.NotFound, (await m.ImportFromFileAsync(Path.Combine(_dir, "nope.json"))).Error);
    }

    [Fact]
    public async Task Memory_Export_ToUnwritableLocation_IsTypedError()
    {
        var blocker = Path.Combine(_dir, "afile");
        await File.WriteAllTextAsync(blocker, "x");
        var m = new MemoryFacade(new MemoryService(_db), null, Path.Combine(blocker, "sub"));
        var r = await m.ExportAsync();
        Assert.False(r.IsOk);
        Assert.Equal(A1bError.ExportFailed, r.Error);
    }

    // ---- Providers ----
    [Fact]
    public async Task Providers_Health_ReportsEveryProvider()
    {
        var svc = new ProvidersService(new IRuntimeProvider[] { new FakeProvider("local"), new FakeProvider("ollama", reachable: false) });
        var r = await svc.HealthAsync();
        Assert.True(r.IsOk);
        Assert.Equal(2, r.Value!.Count);
        Assert.True(r.Value[0].IsReachable);
        Assert.False(r.Value[1].IsReachable);
    }

    [Fact]
    public async Task Providers_Health_NoProviders_And_ThrowingProvider_AreTypedErrors()
    {
        Assert.Equal(A1bError.NoProviders, (await new ProvidersService(Array.Empty<IRuntimeProvider>()).HealthAsync()).Error);
        var bad = new ProvidersService(new IRuntimeProvider[] { new FakeProvider("x", throwOnHealth: true) });
        Assert.Equal(A1bError.ProviderFailed, (await bad.HealthAsync()).Error);
    }

    [Fact]
    public async Task Providers_Benchmark_DefaultsToFirst_AndSelectsByName()
    {
        var svc = new ProvidersService(new IRuntimeProvider[] { new FakeProvider("local"), new FakeProvider("ollama") });
        var first = await svc.BenchmarkAsync();
        Assert.True(first.IsOk);
        Assert.Equal("local", first.Value!.ProviderName);
        Assert.Equal(400, first.Value.TokensPerSecond);
        var named = await svc.BenchmarkAsync("OLLAMA");
        Assert.Equal("ollama", named.Value!.ProviderName);
    }

    [Fact]
    public async Task Providers_Benchmark_Negative_NoneMissingFailing()
    {
        Assert.Equal(A1bError.NoProviders, (await new ProvidersService(Array.Empty<IRuntimeProvider>()).BenchmarkAsync()).Error);
        var svc = new ProvidersService(new IRuntimeProvider[] { new FakeProvider("local", genOk: false) });
        Assert.Equal(A1bError.ProviderNotFound, (await svc.BenchmarkAsync("lmstudio")).Error);
        var failed = await svc.BenchmarkAsync();
        Assert.False(failed.IsOk);
        Assert.Equal(A1bError.ProviderFailed, failed.Error);
        Assert.NotNull(failed.Value);
        Assert.Contains("model offline", failed.Message);
    }

    // ---- Embedding ----
    [Fact]
    public async Task Embedding_Unavailable_ThrowsTypedException()
    {
        IEmbeddingService svc = new UnavailableEmbeddingService();
        var ex = await Assert.ThrowsAsync<EmbeddingUnavailableException>(() => svc.EmbedAsync("hello"));
        Assert.Equal("native embedding engine is not installed", ex.Message);
        await Assert.ThrowsAsync<EmbeddingUnavailableException>(() => svc.EmbedAsync(null));
    }
}
