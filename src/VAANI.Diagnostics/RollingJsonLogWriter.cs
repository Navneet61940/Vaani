// The production logger: JSON lines, one event per line, UTF-8, UTC + local time, pid / thread, turn correlation id.
// Files <logs>\vaani-<yyyyMMdd-HHmmss>-<pid>.jsonl; rolls at MaxFileBytes; at most MaxFiles files; files older than Retention are deleted.
// A bounded channel (drop-oldest, counted) feeds ONE background writer task, so a caller never waits for the disk. Never throws.
// Every string is redacted (LogRedaction) BEFORE it is queued; field values of secret-named keys become <set> / <empty>.
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace VAANI.Diagnostics;

public sealed class RollingLogOptions
{
    public int MaxFiles { get; init; } = 10;
    public long MaxFileBytes { get; init; } = 5L * 1024 * 1024;
    public TimeSpan Retention { get; init; } = TimeSpan.FromDays(14);
    public int ChannelCapacity { get; init; } = 10_000;
    public TimeProvider Time { get; init; } = TimeProvider.System;
}

public sealed class RollingJsonLogWriter : IVaaniLog, IDisposable
{
    public const string FilePrefix = "vaani-";
    public const string FileExtension = ".jsonl";
    private const int MaxFieldString = 2000;

    private readonly string _dir;
    private readonly RollingLogOptions _o;
    private readonly Channel<Item> _channel;
    private readonly Task _pump;
    private readonly int _pid = Environment.ProcessId;
    private long _dropped;
    private long _reportedDropped;
    private volatile bool _disabled;
    private volatile string? _lastError;
    private int _disposed;

    private FileStream? _file;
    private long _fileBytes;
    private string? _filePath;

    private readonly struct Item
    {
        public readonly string? Line;
        public readonly TaskCompletionSource? Flush;
        public Item(string? line, TaskCompletionSource? flush) { Line = line; Flush = flush; }
    }

    /// <summary>Minimum level that is written (default Info).</summary>
    public KLogLevel MinLevel { get; set; } = KLogLevel.Info;
    public string Directory => _dir;
    /// <summary>True after a disk error: writing is switched off (reported once by the Health check).</summary>
    public bool IsDisabled => _disabled;
    public string? LastError => _lastError;
    public long DroppedCount => Interlocked.Read(ref _dropped);
    public string? CurrentFile => _filePath;

    public RollingJsonLogWriter(string logsDirectory, RollingLogOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(logsDirectory);
        try { _dir = Path.GetFullPath(logsDirectory); } catch (Exception) { _dir = logsDirectory; }   // an impossible path only switches writing off later (reported by Health)
        _o = options ?? new RollingLogOptions();
        _channel = Channel.CreateBounded<Item>(new BoundedChannelOptions(Math.Max(16, _o.ChannelCapacity))
        {
            FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = false, AllowSynchronousContinuations = false,
        }, OnDropped);
        _pump = Task.Factory.StartNew(PumpAsync, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
    }

    private void OnDropped(Item item)
    {
        if (item.Flush is not null) { item.Flush.TrySetResult(); return; }
        Interlocked.Increment(ref _dropped);
    }

    public bool IsEnabled(KLogLevel level) => !_disabled && Volatile.Read(ref _disposed) == 0 && level >= MinLevel;

    // ------------------------------------------------------------------ IVaaniLog

    public void Write(KLogLevel level, string eventName, object? fields = null, Exception? error = null)
    {
        try
        {
            if (!IsEnabled(level)) return;
            Enqueue(BuildLine(level, eventName, fields, error, support: false, texts: null));
        }
        catch (Exception) { /* logging never throws */ }
    }

    public void WriteSupportText(string eventName, object? fields, IReadOnlyDictionary<string, string> texts)
    {
        try
        {
            if (!SupportMode.IsOn || _disabled || Volatile.Read(ref _disposed) != 0) return;
            Enqueue(BuildLine(KLogLevel.Info, eventName, fields, null, support: true, texts: texts));
        }
        catch (Exception) { /* logging never throws */ }
    }

    public ITurnScope BeginTurn(string kind) => new TurnScope(this, kind);

    /// <summary>Completes when everything queued before the call has been written to the file.</summary>
    public Task FlushAsync(TimeSpan? timeout = null)
    {
        try
        {
            if (Volatile.Read(ref _disposed) != 0 || _disabled) return Task.CompletedTask;
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_channel.Writer.TryWrite(new Item(null, tcs))) return Task.CompletedTask;
            return tcs.Task.WaitAsync(timeout ?? TimeSpan.FromSeconds(5)).ContinueWith(_ => { }, TaskScheduler.Default);
        }
        catch (Exception) { return Task.CompletedTask; }
    }

    // ------------------------------------------------------------------ line building

    private void Enqueue(string line)
    {
        if (!_channel.Writer.TryWrite(new Item(line, null))) Interlocked.Increment(ref _dropped);
    }

    private string BuildLine(KLogLevel level, string eventName, object? fields, Exception? error, bool support, IReadOnlyDictionary<string, string>? texts)
    {
        var now = _o.Time.GetUtcNow();
        var obj = new JsonObject
        {
            ["t"] = now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
            ["lt"] = now.ToLocalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture),
            ["lvl"] = LevelName(level),
            ["ev"] = LogRedaction.Apply(Truncate(eventName ?? "", 120)),
        };
        var turn = VaaniLog.CurrentTurn?.TurnId;
        if (!string.IsNullOrEmpty(turn)) obj["turn"] = turn;
        obj["pid"] = _pid;
        obj["th"] = Environment.CurrentManagedThreadId;
        if (support) obj["support"] = true;
        var f = ToNode(fields);
        if (f is not null) obj["f"] = f;
        if (texts is not null)
        {
            var t = new JsonObject();
            foreach (var kv in texts) t[kv.Key] = LogRedaction.Apply(Truncate(kv.Value ?? "", 8000));
            obj["text"] = t;
        }
        if (error is not null) obj["err"] = ErrorNode(error);
        var line = obj.ToJsonString(LineOptions);
        // belt and braces: whatever still matches a built-in rule is redacted on the whole line; if it still does, only the event is kept
        if (LogRedaction.Scan(line).Count > 0)
        {
            var again = LogRedaction.Apply(line);
            if (LogRedaction.Scan(again).Count > 0 || !IsJson(again))
            {
                obj.Remove("f"); obj.Remove("text"); obj.Remove("err");
                obj["redaction"] = "blocked";
                return obj.ToJsonString(LineOptions);
            }
            return again;
        }
        return line;
    }

    private static readonly JsonSerializerOptions LineOptions = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    private static bool IsJson(string s) { try { using var _ = JsonDocument.Parse(s); return true; } catch (JsonException) { return false; } }

    private static string LevelName(KLogLevel l) => l switch
    {
        KLogLevel.Trace => "trace", KLogLevel.Debug => "debug", KLogLevel.Info => "info", KLogLevel.Warn => "warn", KLogLevel.Error => "error", _ => "fatal",
    };

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "...(+" + (s.Length - max) + " chars)";

    private static JsonNode? ToNode(object? fields)
    {
        if (fields is null) return null;
        try
        {
            JsonNode? n = fields switch
            {
                JsonNode jn => jn.DeepClone(),
                _ => JsonSerializer.SerializeToNode(fields, LineOptions),
            };
            return Sanitize(n, null, 0);
        }
        catch (Exception e) { return new JsonObject { ["fields_error"] = e.GetType().Name }; }
    }

    /// <summary>Redacts every string, masks values of secret-named keys, caps depth and string length.</summary>
    internal static JsonNode? Sanitize(JsonNode? node, string? keyName, int depth)
    {
        if (node is null) return null;
        if (keyName is not null && LogRedaction.IsSecretName(keyName))
            return JsonValue.Create(LogRedaction.MaskSecret(node is JsonValue v0 ? v0.ToString() : node.ToJsonString()));
        if (depth > 6) return JsonValue.Create("(too deep)");
        switch (node)
        {
            case JsonObject o:
            {
                var r = new JsonObject();
                foreach (var kv in o) r[kv.Key] = Sanitize(kv.Value, kv.Key, depth + 1);
                return r;
            }
            case JsonArray a:
            {
                var r = new JsonArray();
                var i = 0;
                foreach (var x in a) { if (i++ >= 200) { r.Add("(+" + (a.Count - 200) + " more)"); break; } r.Add(Sanitize(x, null, depth + 1)); }
                return r;
            }
            case JsonValue v when v.TryGetValue<string>(out var s):
                return JsonValue.Create(LogRedaction.Apply(Truncate(s, MaxFieldString)));
            default:
                return node.DeepClone();
        }
    }

    private static JsonObject ErrorNode(Exception e)
    {
        var o = new JsonObject
        {
            ["type"] = e.GetType().FullName,
            ["msg"] = LogRedaction.Apply(Truncate(e.Message ?? "", 600)),
            ["hresult"] = "0x" + e.HResult.ToString("X8", CultureInfo.InvariantCulture),
        };
        if (e.StackTrace is { Length: > 0 } st) o["stack"] = LogRedaction.Apply(Truncate(st, 4000));
        if (e.InnerException is { } inner) o["inner"] = inner.GetType().FullName + ": " + LogRedaction.Apply(Truncate(inner.Message ?? "", 300));
        return o;
    }

    // ------------------------------------------------------------------ background writer

    private async Task PumpAsync()
    {
        var reader = _channel.Reader;
        try
        {
            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (reader.TryRead(out var item))
                {
                    try
                    {
                        if (item.Line is not null) WriteLineToFile(item.Line);
                        else if (item.Flush is not null)
                        {
                            ReportDropped();
                            try { _file?.Flush(); } catch (Exception) { }
                            item.Flush.TrySetResult();
                        }
                    }
                    catch (Exception e) { Disable(e); item.Flush?.TrySetResult(); }
                }
                ReportDropped();
                try { _file?.Flush(); } catch (Exception) { }
            }
        }
        catch (Exception e) { Disable(e); }
        finally { try { _file?.Dispose(); } catch (Exception) { } _file = null; }
    }

    private void ReportDropped()
    {
        var d = Interlocked.Read(ref _dropped);
        if (d == _reportedDropped) return;
        var delta = d - _reportedDropped;
        _reportedDropped = d;
        var line = new JsonObject
        {
            ["t"] = _o.Time.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
            ["lvl"] = "warn", ["ev"] = "log.dropped", ["pid"] = _pid, ["f"] = new JsonObject { ["dropped"] = delta, ["total"] = d },
        }.ToJsonString(LineOptions);
        try { WriteLineToFile(line); } catch (Exception e) { Disable(e); }
    }

    private void Disable(Exception e)
    {
        _disabled = true;
        _lastError = e.GetType().Name + ": " + LogRedaction.Apply(e.Message ?? "");
    }

    private void WriteLineToFile(string line)
    {
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        if (_file is null || _fileBytes + bytes.Length > _o.MaxFileBytes && _fileBytes > 0) Roll();
        _file!.Write(bytes, 0, bytes.Length);
        _fileBytes += bytes.Length;
    }

    private void Roll()
    {
        try { _file?.Flush(); _file?.Dispose(); } catch (Exception) { }
        _file = null; _filePath = null;   // the closed file now counts like any other old file when pruning
        System.IO.Directory.CreateDirectory(_dir);
        Prune(keepRoom: true);
        var stamp = _o.Time.GetUtcNow().UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var path = Path.Combine(_dir, FilePrefix + stamp + "-" + _pid + FileExtension);
        var n = 1;
        while (File.Exists(path)) path = Path.Combine(_dir, FilePrefix + stamp + "-" + _pid + "-" + (++n) + FileExtension);
        _file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.None);
        _filePath = path;
        _fileBytes = 0;
    }

    /// <summary>Deletes files older than the retention and the oldest files beyond MaxFiles (leaving room for the new file when asked).</summary>
    private void Prune(bool keepRoom)
    {
        try
        {
            var files = new DirectoryInfo(_dir).GetFiles(FilePrefix + "*" + FileExtension)
                .Where(f => !string.Equals(f.FullName, _filePath, StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f.LastWriteTimeUtc).ToList();
            var cutoff = _o.Time.GetUtcNow().UtcDateTime - _o.Retention;
            foreach (var f in files.Where(f => f.LastWriteTimeUtc < cutoff).ToList()) { TryDelete(f); files.Remove(f); }
            var allowed = Math.Max(1, _o.MaxFiles) - (keepRoom ? 1 : 0);
            while (files.Count > allowed) { TryDelete(files[0]); files.RemoveAt(0); }
        }
        catch (Exception) { /* pruning is best effort */ }
    }

    private static void TryDelete(FileInfo f) { try { f.Delete(); } catch (Exception) { } }

    // ------------------------------------------------------------------ turn scope

    private sealed class TurnScope : ITurnScope
    {
        private readonly RollingJsonLogWriter _log;
        private readonly string _kind;
        private readonly Stopwatch _sw = Stopwatch.StartNew();
        private readonly object _gate = new();
        private readonly Dictionary<string, long> _stages = new(StringComparer.Ordinal);
        private readonly Dictionary<string, object?> _extra = new(StringComparer.Ordinal);
        private string _outcome = "unknown";
        private bool _done;

        public TurnScope(RollingJsonLogWriter log, string kind)
        {
            _log = log; _kind = string.IsNullOrWhiteSpace(kind) ? "turn" : kind.Trim();
            TurnId = "t-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
        }

        public string TurnId { get; }

        public void Mark(string stage, long ms)
        {
            if (string.IsNullOrWhiteSpace(stage) || ms < 0) return;
            lock (_gate) { if (_done) return; _stages[stage] = _stages.GetValueOrDefault(stage) + ms; }
        }

        public IDisposable Time(string stage) => new Timer(this, stage);

        public void Set(string key, object? value)
        {
            if (string.IsNullOrWhiteSpace(key)) return;
            lock (_gate) { if (!_done) _extra[key] = value; }
        }

        public void Outcome(string outcome)
        {
            if (string.IsNullOrWhiteSpace(outcome)) return;
            lock (_gate) { if (!_done) _outcome = outcome; }
        }

        public void Dispose()
        {
            Dictionary<string, long> stages; Dictionary<string, object?> extra; string outcome;
            lock (_gate)
            {
                if (_done) return;
                _done = true; stages = new(_stages); extra = new(_extra); outcome = _outcome;
            }
            try
            {
                var f = new Dictionary<string, object?> { ["kind"] = _kind, ["outcome"] = outcome };
                foreach (var s in TurnStages.All) f[s + "_ms"] = stages.GetValueOrDefault(s);
                foreach (var kv in stages) if (!TurnStages.All.Contains(kv.Key)) f[kv.Key + "_ms"] = kv.Value;
                f["total_ms"] = _sw.ElapsedMilliseconds;
                foreach (var kv in extra) f[kv.Key] = kv.Value;
                _log.Write(KLogLevel.Info, "turn.summary", f);
            }
            catch (Exception) { /* logging never throws */ }
        }

        private sealed class Timer : IDisposable
        {
            private readonly TurnScope _scope; private readonly string _stage; private readonly long _start = Stopwatch.GetTimestamp(); private int _done;
            public Timer(TurnScope scope, string stage) { _scope = scope; _stage = stage; }
            public void Dispose()
            {
                if (Interlocked.Exchange(ref _done, 1) == 1) return;
                _scope.Mark(_stage, (long)Stopwatch.GetElapsedTime(_start).TotalMilliseconds);
            }
        }
    }

    // ------------------------------------------------------------------ lifetime

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        try { _channel.Writer.TryComplete(); _pump.Wait(TimeSpan.FromSeconds(5)); } catch (Exception) { }
    }
}
