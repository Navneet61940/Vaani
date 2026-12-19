// EXAMINER shared sandbox fixture (independent examiner, 2026-12-12). Test-only code; it never changes product behaviour.
// Every examiner test:
//   * runs in a fresh temp directory (prefix "vaani-examiner-") that is deleted afterwards (ExamSandbox),
//   * uses only the scripted model transport / fake mic / fake voice / fake screen from IntegrationKit (no network, no GPU),
//   * uses sentinel secrets (ExamSecrets.*) - never a real key - and greps every file it produced for them (SecretScan),
//   * never touches %LOCALAPPDATA%\Vaani, the real vaani.db, local-test-state, storage/api-token or any key file.
// Tags: [Trait("Examiner","Check")] for expected-pass checks, [Trait("Examiner","Defect")] + finding id in the test name for a test that
// exposes a product defect (it must FAIL honestly; never weaken it to pass).
using System.Text;
using VAANI.Core.Models;
using VAANI.Tests.Integration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace VAANI.Tests.Examiner;

/// <summary>Sentinel secrets. They look like keys but are worthless. Any appearance in a file / log / URL / ToString / exception is a leak.</summary>
internal static class ExamSecrets
{
    public const string OpenAiKey = "sk-TEST-SENTINEL-0000";
    public const string AnthropicKey = "sk-ant-TEST-SENTINEL-0001";
    public const string GeminiKey = "AIza-TEST-SENTINEL-0002";
    public const string GenericKey = "TEST-SENTINEL-KEY-0003";
    /// <summary>The model key the IntegrationRig puts into the environment for its own lifetime (also a test value).</summary>
    public const string RigModelKey = "sk-TEST-SENTINEL-RIG-0001";
    public const string Pin = "4711";

    /// <summary>Every sentinel plus the common distinctive core "TEST-SENTINEL" so partial / truncated leaks are caught too.</summary>
    public static readonly string[] All = { OpenAiKey, AnthropicKey, GeminiKey, GenericKey, RigModelKey, "TEST-SENTINEL" };
}

/// <summary>A fresh temp profile for one test. Sub-folders data/ (the VaaniPaths root used by IntegrationRig), docs/, logs/, scratch/.</summary>
internal sealed class ExamSandbox : IDisposable
{
    public const string Prefix = "vaani-examiner-";
    public IntTemp Temp { get; }
    public string Dir => Temp.Dir;
    public string Data => Temp.Sub("data");
    public string Docs { get; }
    public string Logs { get; }
    public string Scratch { get; }
    public CapturingLoggerProvider LoggerProvider { get; } = new();

    public ExamSandbox()
    {
        Temp = new IntTemp();
        // IntTemp's folder name is vaani-w6c-*; keep a marker so a leftover is recognisable as ours.
        File.WriteAllText(Path.Combine(Dir, ".vaani-examiner"), "examiner sandbox " + DateTime.UtcNow.ToString("O"));
        Docs = Directory.CreateDirectory(Temp.Sub("docs")).FullName;
        Logs = Directory.CreateDirectory(Temp.Sub("logs")).FullName;
        Scratch = Directory.CreateDirectory(Temp.Sub("scratch")).FullName;
    }

    public string Sub(string name) => Temp.Sub(name);

    /// <summary>The vaani.db path IntegrationRig's graph uses under this sandbox.</summary>
    public string DatabasePath => Path.Combine(Data, "vaani.db");

    /// <summary>Asserts a path stays inside this sandbox (use it before ANY file write/delete a test performs itself).</summary>
    public string Inside(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetFullPath(Dir).TrimEnd('\\') + "\\";
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("EXAMINER sandbox violation: " + full + " is outside " + root);
        return full;
    }

    /// <summary>Starts the REAL runtime graph (IntegrationRig) on this sandbox. The sandbox (not the rig) owns and deletes the temp dir.</summary>
    public Task<IntegrationRig> StartRigAsync(Action<IntegrationRig>? configure = null, LoopbackModelServer? server = null, bool voice = true,
        VAANI.Shell.Composition.IUiDispatcher? ui = null, bool initializeShell = true) =>
        IntegrationRig.StartAsync(Temp, configure, server, voice, ownTemp: false, ui: ui, initializeShell: initializeShell);

    /// <summary>Seeds settings before the graph is built.</summary>
    public Task SeedAsync(params (string Key, string Value)[] settings) => IntegrationRig.SeedSettingsAsync(Temp, settings);

    /// <summary>Scans every file in the sandbox (db, -wal, -shm, logs, documents, reports) plus the captured log lines for every sentinel.</summary>
    public IReadOnlyList<string> Leaks(params string[] extraTexts)
    {
        SqliteConnection.ClearAllPools();
        var scan = SecretScan.ScanDirectory(Dir);
        // FX 2026-12-14: a -wal / -shm file listed and then deleted before it was read (SQLite removes them when a late write - e.g. the async
        // work-record persist - closes the last connection) is not a leak and not unreadable: scan the WHOLE directory again once things settle.
        // A file that stays unreadable, or any sentinel hit, is still reported.
        for (var i = 0; i < 20 && scan.Any(h => h.Contains(SecretScan.VanishedMarker, StringComparison.Ordinal)); i++)
        {
            Thread.Sleep(100);
            SqliteConnection.ClearAllPools();
            scan = SecretScan.ScanDirectory(Dir);
        }
        var hits = new List<string>(scan);
        hits.AddRange(SecretScan.ScanTexts("captured-log", LoggerProvider.Lines));
        hits.AddRange(SecretScan.ScanTexts("extra", extraTexts));
        return hits;
    }

    public void Dispose()
    {
        LoggerProvider.Dispose();
        Temp.Dispose();
    }
}

/// <summary>Byte-level secret scanner: finds a sentinel as UTF-8, UTF-16LE, upper/lower case, and base64 of the UTF-8 form.</summary>
internal static class SecretScan
{
    /// <summary>Marks a file that was listed but gone when it was opened (see ExamSandbox.Leaks, which scans again).</summary>
    public const string VanishedMarker = "vanished while scanning";

    public static IReadOnlyList<string> ScanDirectory(string dir, IEnumerable<string>? needles = null)
    {
        var list = (needles ?? ExamSecrets.All).ToArray();
        var hits = new List<string>();
        if (!Directory.Exists(dir)) return hits;
        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            byte[] bytes;
            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var ms = new MemoryStream();
                fs.CopyTo(ms);
                bytes = ms.ToArray();
            }
            catch (FileNotFoundException e) { hits.Add(file + ": UNREADABLE (" + VanishedMarker + ": " + e.Message + ")"); continue; }
            catch (IOException e) { hits.Add(file + ": UNREADABLE (" + e.Message + ")"); continue; }
            foreach (var n in list)
                foreach (var form in Forms(n))
                    if (IndexOf(bytes, form.Bytes) >= 0) { hits.Add(file + ": contains " + n + " (" + form.Name + ")"); break; }
        }
        return hits;
    }

    public static IReadOnlyList<string> ScanTexts(string label, IEnumerable<string?> texts, IEnumerable<string>? needles = null)
    {
        var list = (needles ?? ExamSecrets.All).ToArray();
        var hits = new List<string>();
        var i = 0;
        foreach (var t in texts)
        {
            if (t is not null)
                foreach (var n in list)
                    if (t.Contains(n, StringComparison.OrdinalIgnoreCase)
                        || t.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes(n)), StringComparison.Ordinal))
                        hits.Add(label + "[" + i + "]: contains " + n);
            i++;
        }
        return hits;
    }

    private static IEnumerable<(string Name, byte[] Bytes)> Forms(string n)
    {
        yield return ("utf8", Encoding.UTF8.GetBytes(n));
        yield return ("utf16", Encoding.Unicode.GetBytes(n));
        yield return ("utf8-lower", Encoding.UTF8.GetBytes(n.ToLowerInvariant()));
        yield return ("utf8-upper", Encoding.UTF8.GetBytes(n.ToUpperInvariant()));
        yield return ("base64", Encoding.ASCII.GetBytes(Convert.ToBase64String(Encoding.UTF8.GetBytes(n))));
    }

    private static int IndexOf(byte[] hay, byte[] needle)
    {
        if (needle.Length == 0 || hay.Length < needle.Length) return -1;
        for (var i = 0; i <= hay.Length - needle.Length; i++)
        {
            if (hay[i] != needle[0]) continue;
            var ok = true;
            for (var j = 1; j < needle.Length; j++) if (hay[i + j] != needle[j]) { ok = false; break; }
            if (ok) return i;
        }
        return -1;
    }
}

/// <summary>An ILoggerProvider that keeps every formatted line (and exception text) in memory, for secret / trigger assertions.</summary>
internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly List<string> _lines = new();
    public IReadOnlyList<string> Lines { get { lock (_lines) return _lines.ToList(); } }
    public ILogger CreateLogger(string categoryName) => new Capturing(this, categoryName);
    public ILogger Logger(string category = "examiner") => CreateLogger(category);
    internal void Add(string line) { lock (_lines) _lines.Add(line); }
    public void Dispose() { }

    private sealed class Capturing : ILogger
    {
        private readonly CapturingLoggerProvider _p; private readonly string _cat;
        public Capturing(CapturingLoggerProvider p, string cat) { _p = p; _cat = cat; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _p.Add($"{logLevel} {_cat}: {formatter(state, exception)}{(exception is null ? "" : " | " + exception)}");
    }
}

/// <summary>Captures Console.Out / Console.Error / Trace output for the duration of a using block.</summary>
internal sealed class ConsoleCapture : IDisposable
{
    private readonly TextWriter _out = Console.Out, _err = Console.Error;
    private readonly StringWriter _buf = new();
    private readonly System.Diagnostics.TextWriterTraceListener _trace;
    public ConsoleCapture()
    {
        Console.SetOut(_buf); Console.SetError(_buf);
        _trace = new System.Diagnostics.TextWriterTraceListener(_buf);
        System.Diagnostics.Trace.Listeners.Add(_trace);
    }
    public string Text { get { lock (_buf) return _buf.ToString(); } }
    public void Dispose()
    {
        System.Diagnostics.Trace.Listeners.Remove(_trace);
        Console.SetOut(_out); Console.SetError(_err);
    }
}

/// <summary>Language helpers: every language dimension must be examined in English, Hindi (Devanagari) and Hinglish (Roman Hindi).</summary>
internal static class ExamLang
{
    public static readonly (LanguageCode Code, string Wire)[] All =
    {
        (LanguageCode.English, "english"), (LanguageCode.Hindi, "hindi"), (LanguageCode.Hinglish, "hinglish"),
    };

    /// <summary>True when the text contains Devanagari letters.</summary>
    public static bool HasDevanagari(string? s) => s is not null && s.Any(c => c >= 'ऀ' && c <= 'ॿ');

    /// <summary>Loose check that a refusal / plain-words text matches the user's language: Hindi => Devanagari present; English/Hinglish => no Devanagari.</summary>
    public static bool LooksLike(LanguageCode lang, string? text) =>
        !string.IsNullOrWhiteSpace(text) && (lang == LanguageCode.Hindi ? HasDevanagari(text) : !HasDevanagari(text));
}

/// <summary>Scripted-model helpers on top of IntegrationKit's ScriptedModelTransport / Wire.</summary>
internal static class ExamModel
{
    /// <summary>A raw planner packet the test controls completely (malformed / oversized / extra-field / out-of-enum JSON).</summary>
    public static void PlanRaw(this ScriptedModelTransport m, string key, string rawContent) => m.Plans[key] = rawContent;

    /// <summary>Makes every call of the given role hang until cancelled (a model that times out / hangs).</summary>
    public static void HangRole(this ScriptedModelTransport m, string role) =>
        m.Before = async (r, _, ct) => { if (r == role) await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false); };

    /// <summary>Makes every call of the given role fail with an exception (model unavailable).</summary>
    public static void FailRole(this ScriptedModelTransport m, string role) =>
        m.Before = (r, _, _) => r == role ? throw new HttpRequestException("examiner: model server unavailable") : Task.CompletedTask;

    /// <summary>Everything the product sent anywhere other than the local model port / loopback server (external provider attempts included).</summary>
    public static IReadOnlyList<Uri> OffMachine(this ScriptedModelTransport m) => m.OtherRequests.Concat(m.ExternalCalls).ToList();

    public static readonly string OversizedReply = Wire.Reply("english", new string('x', 2_000_000));
}

/// <summary>Leak checks across many cycles: unobserved task exceptions and thread growth.</summary>
internal sealed class UnobservedTaskWatch : IDisposable
{
    private readonly List<Exception> _seen = new();
    public UnobservedTaskWatch() => TaskScheduler.UnobservedTaskException += On;
    private void On(object? s, UnobservedTaskExceptionEventArgs e) { lock (_seen) _seen.Add(e.Exception); }
    public IReadOnlyList<Exception> Collect()
    {
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        lock (_seen) return _seen.ToList();
    }
    public void Dispose() => TaskScheduler.UnobservedTaskException -= On;
}
