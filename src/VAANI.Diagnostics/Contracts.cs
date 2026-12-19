// CONTRACT FILE (DX lead, published in docs/DIAGNOSTICS.md). Owner of the implementation: DX-a. Other agents code against these types.
// Change a signature here only together with docs/DIAGNOSTICS.md and say so in the report.
// Rules: logging never throws, never blocks the caller (UI thread included), and every text passes LogRedaction BEFORE it is written.
// Default = metadata only. Recognised text / transcripts are written ONLY through IVaaniLog.WriteSupportText, which drops them unless
// SupportMode.IsOn. Audio is kept ONLY by IVoiceTakeStore while SupportMode.IsOn.
using System.Text.Json.Nodes;

namespace VAANI.Diagnostics;

/// <summary>Log levels (own enum: no clash with Microsoft.Extensions.Logging.LogLevel).</summary>
public enum KLogLevel { Trace = 0, Debug = 1, Info = 2, Warn = 3, Error = 4, Fatal = 5 }

/// <summary>Stage names of a conversation turn for the one-line <c>turn.summary</c> event (closed list).</summary>
public static class TurnStages
{
    public const string Heard = "heard";       // speech start -> end of speech (VAD)
    public const string Stt = "stt";           // transcribe call
    public const string Planning = "planning"; // understanding / planner model call
    public const string Brain = "brain";       // big-brain gateway call(s)
    public const string Tool = "tool";         // action / work execution
    public const string Tts = "tts";           // reply text -> first audio
    public static readonly IReadOnlyList<string> All = new[] { Heard, Stt, Planning, Brain, Tool, Tts };
}

/// <summary>One conversation turn. Created by <see cref="VaaniLog.BeginTurn"/>; flows with the async context (AsyncLocal), so code deeper in the
/// call chain (gateway, TTS) can add to it through <see cref="VaaniLog.CurrentTurn"/>. Dispose writes ONE <c>turn.summary</c> line with
/// every stage duration (ms), total ms, the outcome and the extra metadata fields. Never throws.</summary>
public interface ITurnScope : IDisposable
{
    /// <summary>Correlation id (short, random, e.g. "t-5f3a9c21"). Every log line written inside the scope carries it as "turn".</summary>
    string TurnId { get; }
    /// <summary>Adds <paramref name="ms"/> to the stage (a stage can be marked more than once, e.g. two brain calls).</summary>
    void Mark(string stage, long ms);
    /// <summary>Times a stage: the returned handle adds the elapsed ms to <paramref name="stage"/> on Dispose.</summary>
    IDisposable Time(string stage);
    /// <summary>Extra metadata on the summary line (numbers, enums, ids, short codes). NEVER conversation text.</summary>
    void Set(string key, object? value);
    /// <summary>Outcome code of the turn ("handled", "stt_failed", "cancelled", ...). Default "unknown".</summary>
    void Outcome(string outcome);
}

/// <summary>The process logger. Implementations: the rolling JSON-lines writer (DX-a), <see cref="NullVaaniLog"/>, test capture sinks.</summary>
public interface IVaaniLog
{
    bool IsEnabled(KLogLevel level);

    /// <summary>Writes one event. <paramref name="eventName"/> is a dotted name ("stt.call", "gateway.http", "app.start").
    /// <paramref name="fields"/> = an anonymous object or a dictionary of METADATA (numbers, enums, ids, host names, sizes, timings,
    /// error types and redacted messages). <paramref name="error"/> adds type, redacted message, HResult and a redacted stack.</summary>
    void Write(KLogLevel level, string eventName, object? fields = null, Exception? error = null);

    /// <summary>SUPPORT MODE ONLY: content such as the recognised text. Dropped (not written, not buffered) unless <see cref="SupportMode.IsOn"/>.
    /// Written as event "<paramref name="eventName"/>" with "support": true and the texts under "text".</summary>
    void WriteSupportText(string eventName, object? fields, IReadOnlyDictionary<string, string> texts);

    /// <summary>Starts a turn scope (see <see cref="ITurnScope"/>). <paramref name="kind"/> = "voice" | "typed".</summary>
    ITurnScope BeginTurn(string kind);
}

/// <summary>Writes nothing. The default before <see cref="VaaniLog.Configure"/> (so tests and tools never write to the real profile).</summary>
public sealed class NullVaaniLog : IVaaniLog
{
    public static readonly NullVaaniLog Instance = new();
    public bool IsEnabled(KLogLevel level) => false;
    public void Write(KLogLevel level, string eventName, object? fields = null, Exception? error = null) { }
    public void WriteSupportText(string eventName, object? fields, IReadOnlyDictionary<string, string> texts) { }
    public ITurnScope BeginTurn(string kind) => NullTurnScope.Instance;

    private sealed class NullTurnScope : ITurnScope
    {
        public static readonly NullTurnScope Instance = new();
        public string TurnId => "";
        public void Mark(string stage, long ms) { }
        public IDisposable Time(string stage) => this;
        public void Set(string key, object? value) { }
        public void Outcome(string outcome) { }
        public void Dispose() { }
    }
}

/// <summary>Static facade used by instrumentation (one line per call site). Pure delegation to <see cref="Current"/>; never throws.</summary>
public static class VaaniLog
{
    private static IVaaniLog _global = NullVaaniLog.Instance;
    private static readonly AsyncLocal<IVaaniLog?> _override = new();
    private static readonly AsyncLocal<ITurnScope?> _turn = new();

    /// <summary>The logger for this async context: a <see cref="Capture"/> override (tests) or the configured global one.</summary>
    public static IVaaniLog Current => _override.Value ?? _global;

    /// <summary>Sets the process logger (App start-up). Null = <see cref="NullVaaniLog"/>.</summary>
    public static void Configure(IVaaniLog? log) => _global = log ?? NullVaaniLog.Instance;

    /// <summary>Test helper: routes this async context (and its children) to <paramref name="log"/> until disposed.</summary>
    public static IDisposable Capture(IVaaniLog log)
    {
        var previous = _override.Value;
        _override.Value = log;
        return new Restore(() => _override.Value = previous);
    }

    /// <summary>The turn scope of this async context, or null outside a turn.</summary>
    public static ITurnScope? CurrentTurn => _turn.Value;

    /// <summary>Starts a turn and makes it <see cref="CurrentTurn"/> for this async context until disposed.</summary>
    public static ITurnScope BeginTurn(string kind)
    {
        ITurnScope scope;
        try { scope = Current.BeginTurn(kind); } catch (Exception) { scope = NullVaaniLog.Instance.BeginTurn(kind); }
        var previous = _turn.Value;
        _turn.Value = scope;
        return new TurnHandle(scope, () => _turn.Value = previous);
    }

    public static void Trace(string eventName, object? fields = null) => Safe(KLogLevel.Trace, eventName, fields, null);
    public static void Debug(string eventName, object? fields = null) => Safe(KLogLevel.Debug, eventName, fields, null);
    public static void Info(string eventName, object? fields = null) => Safe(KLogLevel.Info, eventName, fields, null);
    public static void Warn(string eventName, object? fields = null, Exception? error = null) => Safe(KLogLevel.Warn, eventName, fields, error);
    public static void Error(string eventName, object? fields = null, Exception? error = null) => Safe(KLogLevel.Error, eventName, fields, error);
    public static void Fatal(string eventName, object? fields = null, Exception? error = null) => Safe(KLogLevel.Fatal, eventName, fields, error);

    /// <summary>Support-mode-only text (see <see cref="IVaaniLog.WriteSupportText"/>).</summary>
    public static void SupportText(string eventName, object? fields, IReadOnlyDictionary<string, string> texts)
    {
        try { Current.WriteSupportText(eventName, fields, texts); } catch (Exception) { /* logging never throws */ }
    }

    private static void Safe(KLogLevel level, string eventName, object? fields, Exception? error)
    {
        try { var log = Current; if (log.IsEnabled(level)) log.Write(level, eventName, fields, error); } catch (Exception) { /* logging never throws */ }
    }

    private sealed class Restore : IDisposable
    {
        private Action? _undo;
        public Restore(Action undo) => _undo = undo;
        public void Dispose() { Interlocked.Exchange(ref _undo, null)?.Invoke(); }
    }

    private sealed class TurnHandle : ITurnScope
    {
        private readonly ITurnScope _inner; private Action? _undo;
        public TurnHandle(ITurnScope inner, Action undo) { _inner = inner; _undo = undo; }
        public string TurnId => _inner.TurnId;
        public void Mark(string stage, long ms) { try { _inner.Mark(stage, ms); } catch (Exception) { } }
        public IDisposable Time(string stage) { try { return _inner.Time(stage); } catch (Exception) { return new Restore(() => { }); } }
        public void Set(string key, object? value) { try { _inner.Set(key, value); } catch (Exception) { } }
        public void Outcome(string outcome) { try { _inner.Outcome(outcome); } catch (Exception) { } }
        public void Dispose() { try { _inner.Dispose(); } catch (Exception) { } Interlocked.Exchange(ref _undo, null)?.Invoke(); }
    }
}

/// <summary>Support mode: OFF by default, expires by itself at most 24 h after it was switched on. Process-wide state; the Shell restores it from
/// the setting <see cref="SettingKey"/> at start-up and writes it when the person toggles it. Implementation (persistence glue) by DX-a / DX-c.</summary>
public static class SupportMode
{
    /// <summary>Setting key: UTC expiry as ISO-8601 ("o"); empty / missing / past = OFF.</summary>
    public const string SettingKey = "diagnostics.supportMode.untilUtc";
    public static readonly TimeSpan MaxDuration = TimeSpan.FromHours(24);

    private static long _untilTicks; // UTC ticks; 0 = off
    /// <summary>Clock used for the expiry check (tests replace it).</summary>
    public static TimeProvider Time { get; set; } = TimeProvider.System;

    public static bool IsOn => ExpiresUtc is not null;

    /// <summary>The UTC expiry while ON, else null (an expired value reads as OFF).</summary>
    public static DateTimeOffset? ExpiresUtc
    {
        get
        {
            var t = Interlocked.Read(ref _untilTicks);
            if (t == 0) return null;
            var until = new DateTimeOffset(t, TimeSpan.Zero);
            return until > Time.GetUtcNow() ? until : null;
        }
    }

    /// <summary>Switches ON until now + <see cref="MaxDuration"/> (or the given expiry, capped at 24 h from now); null switches OFF.
    /// Returns the effective expiry.</summary>
    public static DateTimeOffset? Set(DateTimeOffset? untilUtc)
    {
        if (untilUtc is null) { Interlocked.Exchange(ref _untilTicks, 0); return null; }
        var now = Time.GetUtcNow();
        var cap = now + MaxDuration;
        var v = untilUtc.Value.ToUniversalTime();
        if (v > cap) v = cap;
        if (v <= now) { Interlocked.Exchange(ref _untilTicks, 0); return null; }
        Interlocked.Exchange(ref _untilTicks, v.UtcTicks);
        return v;
    }
}

/// <summary>Where diagnostics live. Root = env VAANI_DATA_DIR when set (installer proofs, tests), else %LOCALAPPDATA%\Vaani.</summary>
public static class DiagnosticsPaths
{
    public const string DataDirEnv = "VAANI_DATA_DIR";
    public static string Root => Environment.GetEnvironmentVariable(DataDirEnv) is { } o && !string.IsNullOrWhiteSpace(o)
        ? Path.GetFullPath(o)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vaani");
    public static string Logs => Path.Combine(Root, "logs");
    public static string VoiceTakes => Path.Combine(Logs, "voice-takes");
    /// <summary>Written by the crash handlers; the next start logs "app.previous_crash" and removes it.</summary>
    public static string CrashMarker => Path.Combine(Logs, "crash.marker");
}

/// <summary>Support-mode audio: keeps the last <see cref="MaxTakes"/> voice takes as 16 kHz mono 16-bit WAV in <see cref="DiagnosticsPaths.VoiceTakes"/>.
/// <see cref="Save"/> does nothing (returns null) while support mode is OFF. Never throws.</summary>
public interface IVoiceTakeStore
{
    int MaxTakes { get; }
    /// <summary>Returns the file name written, or null (support mode off / failure, logged as a warning).</summary>
    string? Save(ReadOnlySpan<short> pcm16kMono, string? turnId);
    IReadOnlyList<string> List();
    void DeleteAll();
}

// ---------------------------------------------------------------- probes, health check, export ----------------------------------------------------

public enum HealthStatus { Green, Amber, Red }

/// <summary>One line of the Health check list. <see cref="TitleKey"/> / <see cref="FixKey"/> are UiText keys (EN / HI / Hinglish entries live in the
/// Shell, file UiTextDiagnostics.cs, DX-c); every key a probe can return is listed in docs/DIAGNOSTICS.md. <see cref="Detail"/> = measured facts
/// in plain English (numbers, names, versions; redacted; not translated). FixKey is null when Green.</summary>
public sealed record HealthItem(string Id, HealthStatus Status, string TitleKey, string Detail, string? FixKey = null);

/// <summary>Result of one probe. <see cref="Data"/> becomes the zip entry "<see cref="EntryName"/>" (pretty JSON, redacted before writing).</summary>
public sealed record ProbeResult(string EntryName, JsonNode Data, IReadOnlyList<HealthItem> Health, long ElapsedMs, string? Error = null);

public sealed record ProbeContext(TimeSpan Timeout, bool ForExport);

/// <summary>A diagnostics probe. Never throws (a failure is a Red/Amber HealthItem + Error); honours the timeout; no secret ever in Data.</summary>
public interface IDiagnosticProbe
{
    /// <summary>Stable id, e.g. "system", "audio", "speech", "voices", "network", "brain", "settings", "audit".</summary>
    string Name { get; }
    Task<ProbeResult> RunAsync(ProbeContext context, CancellationToken ct);
}

/// <summary>The probes known to this process (composition adds the Native / Wiring / Hosting ones). Thread-safe.</summary>
public sealed class DiagnosticsRegistry
{
    private readonly object _gate = new();
    private readonly List<IDiagnosticProbe> _probes = new();
    public static DiagnosticsRegistry Default { get; } = new();

    /// <summary>Adds a probe; a second probe with the same Name replaces the first.</summary>
    public void Add(IDiagnosticProbe probe)
    {
        ArgumentNullException.ThrowIfNull(probe);
        lock (_gate)
        {
            _probes.RemoveAll(p => string.Equals(p.Name, probe.Name, StringComparison.OrdinalIgnoreCase));
            _probes.Add(probe);
        }
    }

    public IReadOnlyList<IDiagnosticProbe> Probes { get { lock (_gate) return _probes.ToArray(); } }
}

/// <summary>A secret-like pattern found by the redaction self-check. Never carries the matched value.</summary>
public sealed record RedactionFinding(string Entry, string Rule, int Line);

/// <summary>What the export dialog shows BEFORE exporting (and asks about the optional parts).</summary>
public sealed record ExportPlan(IReadOnlyList<string> Entries, int LogFiles, long LogBytes, int VoiceTakes, bool HasSupportText, bool SupportModeOn);

public sealed record ExportOptions(string OutputZipPath, bool IncludeVoiceTakes = false, bool IncludeSupportText = false)
{
    public TimeSpan ProbeTimeout { get; init; } = TimeSpan.FromSeconds(20);
}

/// <summary>Export outcome. On a redaction self-check hit: Ok = false, the zip is deleted, <see cref="Blocked"/> lists every rule hit.</summary>
public sealed record ExportResult(bool Ok, string? ZipPath, IReadOnlyList<string> Entries, IReadOnlyList<RedactionFinding> Blocked, string? Error, long ZipBytes = 0);

/// <summary>The facade the Shell (Settings > Diagnostics, CLI --diagnostics / --health-check) uses. Implemented by DX-a.</summary>
public interface IDiagnosticsService
{
    string LogFolder { get; }
    KLogLevel MinLevel { get; set; }
    ExportPlan PlanExport();
    Task<ExportResult> ExportAsync(ExportOptions options, CancellationToken ct = default);
    Task<IReadOnlyList<HealthItem>> RunHealthCheckAsync(CancellationToken ct = default);
}
