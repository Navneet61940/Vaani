// Shared fixtures of the OS atlas tests: a minimal VALID action (as JSON) that each validator test breaks in exactly one way, a fake process
// runner that records the plans it was handed (no process is started), and a small in-memory atlas.
using System.Text.Json.Nodes;
using VAANI.OsAtlas;

namespace VAANI.Tests.Atlas;

internal static class AtlasFx
{
    public const string Hi = "चीज़ दिखाओ";

    /// <summary>A valid read-only action: windows11 = hostname, windows10 inherits, every other OS not_available with a reason.</summary>
    public static JsonObject Action(string id = "test.thing.show", string en = "show the test thing", string hi = "टेस्ट चीज़ दिखाओ", string hg = "test cheez dikhao")
    {
        var variants = new JsonObject
        {
            ["windows11"] = new JsonObject { ["method"] = "cli", ["shell"] = "none", ["argv"] = new JsonArray("hostname"), ["privilege"] = "user", ["risk"] = "L1", ["source"] = "hostname", ["verified"] = "REFERENCE_ONLY" },
            ["windows10"] = new JsonObject { ["inherit"] = "windows11", ["verified"] = "REFERENCE_ONLY" },
        };
        foreach (var os in AtlasVocabulary.OsKeys.Skip(2)) variants[os] = new JsonObject { ["method"] = "not_available", ["reason"] = "test", ["verified"] = "REFERENCE_ONLY" };
        return new JsonObject
        {
            ["id"] = id, ["domain"] = "system", ["title"] = "Test thing", ["summary"] = "show the test thing",
            ["intents"] = new JsonObject { ["en"] = new JsonArray(en), ["hi"] = new JsonArray(hi), ["hinglish"] = new JsonArray(hg) },
            ["variants"] = variants,
        };
    }

    public static JsonObject W11(JsonObject a) => (JsonObject)a["variants"]!["windows11"]!;

    public static string File(params JsonObject[] actions) => File(actions, Array.Empty<JsonObject>());

    public static string File(JsonObject[] actions, JsonObject[] playbooks, int version = 1)
    {
        var f = new JsonObject { ["schema_version"] = version, ["actions"] = new JsonArray(actions.Select(a => (JsonNode)a.DeepClone()).ToArray()) };
        if (playbooks.Length > 0) f["playbooks"] = new JsonArray(playbooks.Select(p => (JsonNode)p.DeepClone()).ToArray());
        return f.ToJsonString();
    }

    public static IReadOnlyList<AtlasIssue> Validate(string json, bool learned = false) =>
        AtlasValidator.Validate(AtlasLoader.Load(new[] { new AtlasSource("t.json", json) }), null, null, learned);

    public static AtlasCatalog Catalog(params JsonObject[] actions) => AtlasCatalog.FromSources(new[] { new AtlasSource("t.json", File(actions)) });

    /// <summary>The repository's data/osatlas folder (the tests run from src/VAANI.Tests/bin/...).</summary>
    public static string DataDir()
    {
        if (Environment.GetEnvironmentVariable("VAANI_OSATLAS_DATA") is { Length: > 0 } env && Directory.Exists(env)) return env;
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null)
        {
            var c = Path.Combine(d.FullName, "data", "osatlas");
            if (Directory.Exists(c)) return c;
            d = d.Parent;
        }
        throw new DirectoryNotFoundException("data/osatlas");
    }

    public static OsHost Win11 { get; } = new("windows11", "10.0.26300", 26300, true, "test host");

    public static OsAtlasService Service(AtlasCatalog cat, FakeRunner? runner = null, OsHost? host = null, LearnedStore? store = null, IHelpProbe? probe = null) =>
        new(cat, host ?? Win11, new AtlasExecutor(runner ?? new FakeRunner()), store, probe);

    public static string TempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "vaani-osatlas-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }
}

/// <summary>Records every plan; answers with the configured outcome. Starts nothing.</summary>
internal sealed class FakeRunner : IAtlasProcessRunner
{
    public readonly List<CommandPlan> Plans = new();
    public Func<CommandPlan, ProcessOutcome> Answer { get; set; } = _ => new ProcessOutcome(0, "ok output", "", false, false, false, 1);

    public Task<ProcessOutcome> RunAsync(CommandPlan plan, CancellationToken ct)
    {
        lock (Plans) Plans.Add(plan);
        return Task.FromResult(Answer(plan));
    }
}

internal sealed class FakeProbe : IHelpProbe
{
    public readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase);
    public int Calls;
    public Task<(bool Exists, string Help)> ProbeAsync(string os, string commandName, CancellationToken ct)
    {
        Calls++;
        return Task.FromResult(Known.TryGetValue(commandName, out var h) ? (true, h) : (false, ""));
    }
}
