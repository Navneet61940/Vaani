// W4Aa shared fakes: temp dirs, a reversible fake protector (no DPAPI state), scripted HTTP transport (no network), temp SQLite db.
// Only sentinel keys are used anywhere; no hosting-state or key file is read.
using System.Text;
using VAANI.Brain.Gateway;
using VAANI.Brain.Gateway.Http;
using VAANI.Storage;
using VAANI.Wiring.Secrets;
using Microsoft.Data.Sqlite;
using Xunit;

namespace VAANI.Tests.Wiring.Persistence;

internal sealed class W4aTemp : IDisposable
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "vaani-w4aa-" + Guid.NewGuid().ToString("N"));
    public W4aTemp() => Directory.CreateDirectory(Dir);
    public string Path_(string name) => Path.Combine(Dir, name);
    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(Dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

internal static class W4aKit
{
    public const string Sentinel = "SENTINEL-KEY-do-not-leak-7f3a91";
    public const string SentinelB = "SENTINEL-OTHER-5c0e44";

    public static async Task<VaaniDatabase> NewDbAsync(string path)
    {
        var db = new VaaniDatabase(path);
        await db.InitializeAsync();
        return db;
    }
}

/// <summary>Reversible, but not plain text on disk (so tests can check the file does not contain the key).</summary>
internal sealed class W4aFakeProtector : ISecretProtector
{
    public bool FailUnprotect;
    public string? ThrowText;
    public string Protect(string plain) => "FAKE:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(new string(plain.Reverse().ToArray())));
    public string Unprotect(string cipher)
    {
        if (FailUnprotect) throw new InvalidOperationException(ThrowText ?? "cannot decrypt");
        if (!cipher.StartsWith("FAKE:", StringComparison.Ordinal)) throw new FormatException(ThrowText ?? "not a fake blob");
        return new string(Encoding.UTF8.GetString(Convert.FromBase64String(cipher[5..])).Reverse().ToArray());
    }
}

/// <summary>Scripted transport: records every request (host + header NAMES + body, never values) and answers from a function.</summary>
internal sealed class W4aTransport : IHttpTransport
{
    public readonly List<(Uri Url, string Body, bool HadSecretHeader)> Calls = new();
    public Func<HttpTransportRequest, HttpTransportResponse>? Respond;
    public Exception? Throw;

    public static string OpenAiBody(string content, int tin = 10, int tout = 5) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { role = "assistant", content }, finish_reason = "stop" } },
            usage = new { prompt_tokens = tin, completion_tokens = tout }
        });

    public int CallsTo(string host) => Calls.Count(c => c.Url.Host == host);

    public Task<HttpTransportResponse> SendAsync(HttpTransportRequest request, CancellationToken ct)
    {
        Calls.Add((request.Url, request.JsonBody ?? "", request.SecretHeaders.Count > 0));
        if (Throw is not null) throw Throw;
        return Task.FromResult(Respond?.Invoke(request) ?? new HttpTransportResponse(200, OpenAiBody("ok")));
    }

    public Task<HttpTransportStream> OpenStreamAsync(HttpTransportRequest request, CancellationToken ct) =>
        throw new InvalidOperationException("streaming must not be used (Streaming=false)");
}

internal sealed class W4aGateway
{
    public required VAANI.Storage.VaaniDatabase Db { get; init; }
    public required VAANI.App.Core.SettingsService Settings { get; init; }
    public required VAANI.Wiring.Persistence.ProviderSettingsStore Store { get; init; }
    public required VAANI.Wiring.Models.GatewayHub Hub { get; init; }
    public required VAANI.Wiring.Models.BrainActivity Activity { get; init; }
    public required VAANI.Wiring.Persistence.PersistentSpendLog Spend { get; init; }
    public required W4aTransport Transport { get; init; }
    public required DpapiSecretProvider Secrets { get; init; }

    public static IReadOnlyList<VAANI.Wiring.Persistence.ProviderDefinition> Defs() => new[]
    {
        new VAANI.Wiring.Persistence.ProviderDefinition("local-test", "Local test server", BrainProviderKind.Local, new Uri("http://127.0.0.1:8780"), "test-model", SecretNames.GeminiKey, new ProviderCapabilities(false, 8192)),
        new VAANI.Wiring.Persistence.ProviderDefinition("openai", "OpenAI", BrainProviderKind.OpenAiCompatible, new Uri("https://api.openai.com"), "gpt-test", SecretNames.OpenAiKey, new ProviderCapabilities(false)),
        new VAANI.Wiring.Persistence.ProviderDefinition("remote-nokey", "Remote", BrainProviderKind.OpenAiCompatible, new Uri("https://llm.example.com"), "m", null, new ProviderCapabilities(false)),
    };

    /// <summary>Opens (or re-opens = restart) a gateway over the db file in <paramref name="t"/>.</summary>
    public static async Task<W4aGateway> OpenAsync(W4aTemp t, W4aTransport? transport = null, bool reload = true, TimeProvider? time = null)
    {
        var db = await W4aKit.NewDbAsync(t.Path_("vaani.db"));
        var settings = new VAANI.App.Core.SettingsService(new VAANI.Storage.SettingsRepository(db));
        var store = new VAANI.Wiring.Persistence.ProviderSettingsStore(settings, Defs());
        var secrets = new DpapiSecretProvider(t.Path_("secrets"), new W4aFakeProtector());
        if (!secrets.Has(SecretNames.GeminiKey)) secrets.Set(SecretNames.GeminiKey, W4aKit.Sentinel);   // the local test server wants a bearer key, like a real local server with auth
        transport ??= new W4aTransport();
        var activity = new VAANI.Wiring.Models.BrainActivity();
        var spend = new VAANI.Wiring.Persistence.PersistentSpendLog(db);
        var hub = new VAANI.Wiring.Models.GatewayHub(Defs(), store, secrets, transport, activity, spend, time);
        if (reload) Assert.Null(await hub.ReloadAsync());
        return new W4aGateway { Db = db, Settings = settings, Store = store, Hub = hub, Activity = activity, Spend = spend, Transport = transport, Secrets = secrets };
    }
}
