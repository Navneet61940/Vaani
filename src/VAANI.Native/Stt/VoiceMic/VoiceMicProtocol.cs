// The voicemic sidecar's wire format (tools/voicemic-sidecar/server.py): JSON text events from the sidecar, binary PCM + text commands to it.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Text.Json;

namespace VAANI.Native.Stt.VoiceMic;

/// <summary>Running totals the sidecar sends with "stopped" (engine speed, not text).</summary>
public sealed record VoiceMicStats(double? AudioSeconds, double? SpeechSeconds, int? EnginePasses, double? MeanPassMs, double? MaxPassMs, double? RealtimeFactor, long? DroppedSamples);

/// <summary>One event from the sidecar. Type: ready, speech_started, partial, final, speech_ended, error, paused, resumed, pong, stopped, fatal.</summary>
public sealed record VoiceMicEvent(string Type)
{
    public string? Text { get; init; }
    public string? Committed { get; init; }
    public string? Pending { get; init; }
    public string? RawText { get; init; }
    public string? Language { get; init; }
    public double? PassMs { get; init; }
    public double? LagMs { get; init; }
    public double? AudioSeconds { get; init; }
    public double? Start { get; init; }
    public double? End { get; init; }
    public string? Reason { get; init; }
    public double? LoadMs { get; init; }
    public string? Message { get; init; }
    public bool Fatal { get; init; }
    public int? Port { get; init; }
    public int? Pid { get; init; }
    public string? Engine { get; init; }
    public VoiceMicStats? Stats { get; init; }

    /// <summary>The live text of a partial: firm words + the current guess.</summary>
    public string PartialText => !string.IsNullOrWhiteSpace(Text) ? Text!.Trim() : ((Committed ?? "") + " " + (Pending ?? "")).Trim();
}

public static class VoiceMicProtocol
{
    public const int SampleRate = 16000;
    public const string Path = "/voice";

    /// <summary>Parses one JSON event; null when it is not a JSON object with a "type".</summary>
    public static VoiceMicEvent? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("type", out var t) || t.ValueKind != JsonValueKind.String) return null;
            VoiceMicStats? stats = null;
            if (r.TryGetProperty("stats", out var s) && s.ValueKind == JsonValueKind.Object)
                stats = new VoiceMicStats(Num(s, "audio_seconds"), Num(s, "speech_seconds"), (int?)Num(s, "engine_passes"), Num(s, "mean_pass_ms"),
                    Num(s, "max_pass_ms"), Num(s, "realtime_factor"), (long?)Num(s, "dropped_samples"));
            return new VoiceMicEvent(t.GetString()!)
            {
                Text = Str(r, "text"), Committed = Str(r, "committed"), Pending = Str(r, "pending"), RawText = Str(r, "raw_text"),
                Language = Str(r, "language"), PassMs = Num(r, "pass_ms"), LagMs = Num(r, "lag_ms"), AudioSeconds = Num(r, "audio_seconds"),
                Start = Num(r, "start"), End = Num(r, "end"), Reason = Str(r, "reason"), LoadMs = Num(r, "load_ms"), Message = Str(r, "message"),
                Fatal = r.TryGetProperty("fatal", out var f) && f.ValueKind == JsonValueKind.True,
                Port = (int?)Num(r, "port"), Pid = (int?)Num(r, "pid"), Engine = Str(r, "engine"), Stats = stats,
            };
        }
        catch (JsonException) { return null; }
    }

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;

    /// <summary>Vaani's language tag -> the sidecar's language: en* -> "en"; hi / hinglish and a missing / empty / "auto" / unknown tag -> "hi"
    /// (Hinglish, the default, is decoded as Hindi). Never null: owner decision 2026-12-13, the sidecar never auto-detects.</summary>
    public static string MapLanguage(string? tag)
    {
        var t = (tag ?? "").Trim().ToLowerInvariant();
        if (t.StartsWith("en", StringComparison.Ordinal)) return "en";
        return "hi";   // hi, hinglish, and no / auto / unknown tag (= Hinglish)
    }

    /// <summary>True only for the loopback addresses 127.0.0.0/8 and ::1 (never a name that has to be resolved).</summary>
    public static bool IsLoopbackHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        var h = host.Trim().Trim('[', ']');
        return IPAddress.TryParse(h, out var ip) && IPAddress.IsLoopback(ip);
    }

    /// <summary>ws://127.0.0.1:port/voice?rate=16000[&amp;language=xx]. Throws when the host is not a loopback address.</summary>
    public static Uri VoiceUri(string host, int port, string? language)
    {
        if (!IsLoopbackHost(host)) throw new VoiceMicException(VoiceMicFaultKind.NotLoopback, $"the speech sidecar must be on the loopback address, not '{host}'");
        if (port is <= 0 or > 65535) throw new VoiceMicException(VoiceMicFaultKind.ProtocolError, "the speech sidecar reported no usable port");
        var h = host.Contains(':') && !host.StartsWith('[') ? "[" + host + "]" : host;
        var q = "rate=" + SampleRate.ToString(CultureInfo.InvariantCulture) + (language is null ? "" : "&language=" + Uri.EscapeDataString(language));
        return new Uri($"ws://{h}:{port.ToString(CultureInfo.InvariantCulture)}{Path}?{q}");
    }

    /// <summary>16-bit little-endian bytes of the samples.</summary>
    public static byte[] ToBytes(short[] pcm)
    {
        var b = new byte[pcm.Length * 2];
        Buffer.BlockCopy(pcm, 0, b, 0, b.Length);
        return b;
    }

    /// <summary>The finished text of an utterance: the final texts in order, joined by a space.</summary>
    public static string JoinFinals(IEnumerable<VoiceMicEvent> finals)
    {
        var parts = new List<string>();
        foreach (var f in finals) if (!string.IsNullOrWhiteSpace(f.Text)) parts.Add(f.Text!.Trim());
        return string.Join(" ", parts);
    }
}

public enum VoiceMicFaultKind
{
    /// <summary>No python.exe was found (setting stt.voicemic.python, the known venvs, PATH).</summary>
    PythonMissing,
    /// <summary>tools\voicemic-sidecar\server.py was not found.</summary>
    ScriptMissing,
    /// <summary>The model file (default %USERPROFILE%\.voicemic\shruti.cact) is missing or too small.</summary>
    ModelMissing,
    /// <summary>The child process could not be started at all.</summary>
    StartFailed,
    /// <summary>The sidecar ended before it said ready (missing package, bad model, refused keyword ...).</summary>
    ExitedBeforeReady,
    /// <summary>The sidecar did not say ready in time (it was stopped).</summary>
    ReadyTimeout,
    /// <summary>The sidecar stopped while in use, again after its one restart.</summary>
    Crashed,
    ConnectFailed,
    Busy,
    NotLoopback,
    ProtocolError,
    Disposed,
}

public sealed record VoiceMicFault(VoiceMicFaultKind Kind, string Reason);

/// <summary>A typed sidecar failure; <see cref="Exception.Message"/> is the plain reason (no speech text, no secret).</summary>
public sealed class VoiceMicException : Exception
{
    public VoiceMicException(VoiceMicFaultKind kind, string reason) : base(reason) => Kind = kind;
    public VoiceMicFaultKind Kind { get; }
    public VoiceMicFault Fault => new(Kind, Message);
}
