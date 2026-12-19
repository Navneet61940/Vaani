// Small supporting classes: take history, error log, diagnostics.
using System.Runtime.InteropServices;
using VAANI.Native.Stt;
using Microsoft.Win32;

namespace VAANI.MicLab.Core;

public sealed record TakeHistoryEntry(Take Take, TranscribeResult Result, DateTimeOffset AddedAt);

/// <summary>The takes of this run with their results, newest first. Bounded (<see cref="MaxEntries"/>) because every take keeps its audio in memory.</summary>
public sealed class TakeHistory
{
    public const int MaxEntries = 50;
    private readonly object _gate = new();
    private readonly List<TakeHistoryEntry> _entries = new();
    private readonly TimeProvider _time;

    public TakeHistory(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    public event Action? Changed;

    public IReadOnlyList<TakeHistoryEntry> Entries { get { lock (_gate) return _entries.ToList(); } }

    public void Add(Take take, TranscribeResult result)
    {
        lock (_gate)
        {
            _entries.Insert(0, new TakeHistoryEntry(take, result, _time.GetUtcNow()));
            if (_entries.Count > MaxEntries) _entries.RemoveRange(MaxEntries, _entries.Count - MaxEntries);
        }
        Changed?.Invoke();
    }

    public void Clear() { lock (_gate) _entries.Clear(); Changed?.Invoke(); }
}

/// <summary>Keeps the last 50 errors verbatim (newest first) and writes each to the session log when one is attached. Nothing is summarised or dropped except by age.</summary>
public sealed class LabErrorLog
{
    public const int MaxEntries = 50;
    private readonly object _gate = new();
    private readonly List<string> _recent = new();
    private ILabSession? _session;

    public LabErrorLog(ILabSession? session = null) => _session = session;

    public event Action? Changed;

    public IReadOnlyList<string> Recent { get { lock (_gate) return _recent.ToList(); } }

    public void AttachSession(ILabSession? session) { lock (_gate) _session = session; }

    public void Add(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        ILabSession? s;
        lock (_gate)
        {
            _recent.Insert(0, message);
            if (_recent.Count > MaxEntries) _recent.RemoveRange(MaxEntries, _recent.Count - MaxEntries);
            s = _session;
        }
        try { s?.Log("ERROR " + message); } catch (Exception) { /* the in-memory list still has it */ }
        Changed?.Invoke();
    }

    public void Add(Exception ex, string context) => Add($"{context}: {ex.GetType().Name}: {ex.Message}");
}

/// <summary>Facts about this machine and the chosen model for the Diagnostics panel and bug reports. Reads only (registry value, file info, probe of whisper.dll).</summary>
public sealed record DiagnosticsInfo(string CpuName, int LogicalCores, int ThreadsUsed, bool WhisperRuntimeFound, string WhisperDllPath, string WhisperDllDetail,
    string ModelPath, long ModelSizeBytes, string ModelSha256Prefix, string ModelStatus, string OperatingSystem)
{
    public static DiagnosticsInfo Collect(ModelInfo? model, int threads)
    {
        var rt = WhisperNetTranscriber.ProbeRuntime();
        return new DiagnosticsInfo(ReadCpuName(), Environment.ProcessorCount, threads, rt.Found, rt.Found ? rt.Detail ?? "" : "", rt.Detail ?? "",
            model?.Path ?? "", model?.SizeBytes ?? 0, model?.Sha256Prefix ?? "",
            model is null ? "no model chosen" : model.Usable ? "usable" : "not usable: " + model.Problem, RuntimeInformation.OSDescription);
    }

    /// <summary>HKLM\HARDWARE\DESCRIPTION\System\CentralProcessor\0 ProcessorNameString (read only); a readable fallback text when it is not there.</summary>
    public static string ReadCpuName()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", writable: false);
            if (k?.GetValue("ProcessorNameString") is string s && !string.IsNullOrWhiteSpace(s)) return string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            return "unknown CPU (registry value ProcessorNameString not found)";
        }
        catch (Exception e) { return $"unknown CPU (registry not readable: {e.Message})"; }
    }

    public string ToText() => string.Join(Environment.NewLine, new[]
    {
        $"CPU: {CpuName}", $"Logical cores: {LogicalCores}", $"Threads used: {ThreadsUsed}", $"OS: {OperatingSystem}",
        $"whisper.dll: {(WhisperRuntimeFound ? WhisperDllPath : "NOT FOUND - " + WhisperDllDetail)}",
        $"Model: {(ModelPath.Length == 0 ? "-" : ModelPath)}", $"Model size: {ModelSizeBytes / 1048576.0:F1} MiB", $"Model sha256 (first 12): {ModelSha256Prefix}", $"Model status: {ModelStatus}",
    });
}
