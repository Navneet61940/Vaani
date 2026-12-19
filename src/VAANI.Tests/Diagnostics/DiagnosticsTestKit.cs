// Shared helpers for the diagnostics tests: temp folders, SENTINEL fake secrets, a recording logger, a settable clock. No network, no real profile.
using System.Text.Json.Nodes;
using VAANI.Diagnostics;
using Xunit;

namespace VAANI.Tests.Diagnostics;

/// <summary>Diagnostics keeps process-wide state (SupportMode, VAANI_DATA_DIR, the redactor list): every diagnostics test class shares this collection, so they run one after another.</summary>
[CollectionDefinition(DiagnosticsGlobalCollection.Name)]
public sealed class DiagnosticsGlobalCollection : ICollectionFixture<DiagnosticsGlobalFixture>
{
    public const string Name = "DiagnosticsGlobal";
}

public sealed class DiagnosticsGlobalFixture : IDisposable
{
    public DiagnosticsGlobalFixture() { SupportMode.Set(null); }
    public void Dispose() { SupportMode.Set(null); SupportMode.Time = TimeProvider.System; }
}

/// <summary>FAKE secrets. They look like the real thing but belong to nobody; no test may ever find them in a log or a zip.</summary>
public static class Sentinels
{
    public const string Jwt = "eyJhbGciOiJSUzI1NiJ9.eyJlbWFpbCI6InNlbnRpbmVsQGV4YW1wbGUuY29tIn0.c2lnbmF0dXJlU0VOVElORUw";
    public const string CfAuthorization = "CF_Authorization=" + Jwt;
    public const string CfAccessToken = "cf-access-token: " + Jwt;
    public const string BearerKey = "Bearer sk-SENTINELabcdef0123456789SENTINEL";
    public const string ApiKey = "sk-SENTINELabcdef0123456789SENTINEL";
    public const string Email = "sentinel.person@example.com";
    public const string PlainPassword = "password=SENTINELpass99";

    /// <summary>The distinctive parts that must never survive redaction.</summary>
    public static readonly string[] Fragments =
    {
        "eyJhbGciOiJSUzI1NiJ9", "c2lnbmF0dXJlU0VOVElORUw", "SENTINELabcdef0123456789SENTINEL", "SENTINELpass99", "sentinel.person@example.com",
    };
}

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vaani-diag-" + Guid.NewGuid().ToString("N")[..10]);
    public TempDir() => Directory.CreateDirectory(Path);
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose() { try { Directory.Delete(Path, true); } catch (Exception) { } }
}

/// <summary>An IVaaniLog that records instead of writing; turn scopes keep their marks.</summary>
public sealed class RecordingLog : IVaaniLog
{
    public sealed record Entry(KLogLevel Level, string Event, JsonNode? Fields, Exception? Error, string? TurnId);
    public readonly List<Entry> Entries = new();
    public readonly List<(string Event, JsonNode? Fields, IReadOnlyDictionary<string, string> Texts)> SupportTexts = new();
    public readonly List<RecScope> Turns = new();
    private readonly object _gate = new();

    public bool IsEnabled(KLogLevel level) => true;
    public void Write(KLogLevel level, string eventName, object? fields = null, Exception? error = null)
    {
        lock (_gate) Entries.Add(new Entry(level, eventName, fields is null ? null : System.Text.Json.JsonSerializer.SerializeToNode(fields), error, VaaniLog.CurrentTurn?.TurnId));
    }
    public void WriteSupportText(string eventName, object? fields, IReadOnlyDictionary<string, string> texts)
    {
        if (!SupportMode.IsOn) return;
        lock (_gate) SupportTexts.Add((eventName, fields is null ? null : System.Text.Json.JsonSerializer.SerializeToNode(fields), texts));
    }
    public ITurnScope BeginTurn(string kind) { var s = new RecScope(kind); lock (_gate) Turns.Add(s); return s; }
    public IReadOnlyList<Entry> Named(string ev) { lock (_gate) return Entries.Where(e => e.Event == ev).ToList(); }

    public sealed class RecScope : ITurnScope
    {
        public string Kind { get; }
        public readonly Dictionary<string, long> Stages = new();
        public readonly Dictionary<string, object?> Extra = new();
        public string OutcomeValue = "unknown";
        public bool Disposed;
        public RecScope(string kind) { Kind = kind; TurnId = "t-" + Guid.NewGuid().ToString("N")[..8]; }
        public string TurnId { get; }
        public void Mark(string stage, long ms) { lock (Stages) Stages[stage] = Stages.GetValueOrDefault(stage) + ms; }
        public IDisposable Time(string stage) { var sw = System.Diagnostics.Stopwatch.StartNew(); return new Done(() => Mark(stage, sw.ElapsedMilliseconds)); }
        public void Set(string key, object? value) { lock (Extra) Extra[key] = value; }
        public void Outcome(string outcome) => OutcomeValue = outcome;
        public void Dispose() => Disposed = true;
        private sealed class Done : IDisposable { private readonly Action _a; public Done(Action a) => _a = a; public void Dispose() => _a(); }
    }
}

/// <summary>A clock the test moves.</summary>
public sealed class SettableClock : TimeProvider
{
    private DateTimeOffset _now;
    public SettableClock(DateTimeOffset start) => _now = start;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now += by;
}

public static class LogFiles
{
    /// <summary>Reads every .jsonl line of a log folder (the writer keeps the file open, so FileShare.ReadWrite).</summary>
    public static List<string> Lines(string dir)
    {
        var all = new List<string>();
        if (!Directory.Exists(dir)) return all;
        foreach (var f in new DirectoryInfo(dir).GetFiles("vaani-*.jsonl").OrderBy(f => f.Name))
        {
            using var fs = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(fs);
            string? l; while ((l = r.ReadLine()) is not null) if (l.Length > 0) all.Add(l);
        }
        return all;
    }
    public static string AllText(string dir) => string.Join("\n", Lines(dir));
}
