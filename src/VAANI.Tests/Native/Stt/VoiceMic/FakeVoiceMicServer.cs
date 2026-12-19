// A tiny in-test voicemic sidecar: a real WebSocket server on 127.0.0.1 (TcpListener + the RFC 6455 handshake by hand + WebSocket.CreateFromStream),
// speaking the sidecar's protocol from a script. No Python, no model, no microphone, no network beyond loopback.
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using VAANI.Native.Stt.VoiceMic;

namespace VAANI.Tests.Native.Stt.VoiceMic;

internal sealed class FakeVoiceMicServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _accept;
    private int _busy;

    /// <summary>Everything the client sent, in order: "bin:&lt;bytes&gt;" or "txt:&lt;command&gt;".</summary>
    public readonly ConcurrentQueue<string> Received = new();
    public long BinaryBytes;
    public int Connections;
    public readonly ConcurrentQueue<string> Paths = new();

    /// <summary>Sent after every this many audio bytes: a partial with the given text (null = no partials).</summary>
    public int PartialEveryBytes = 16000;
    public Func<int, string>? PartialText = n => "partial " + n;
    /// <summary>Final texts sent when "stop" arrives (empty = nothing heard).</summary>
    public List<string> Finals = new() { "Hi Vaani", "open notepad" };
    public string Language = "hi";
    public double LoadMs = 120.5;
    /// <summary>When set, the server never answers "stop" (to test the finish timeout).</summary>
    public bool HangOnStop;
    /// <summary>When set, a second simultaneous connection is refused with 1013 like the real sidecar.</summary>
    public bool OneSpeaker = true;

    public FakeVoiceMicServer()
    {
        _listener.Start();
        _accept = Task.Run(AcceptLoop);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    private async Task AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await _listener.AcceptTcpClientAsync(_cts.Token); } catch (Exception) { return; }
            _ = Task.Run(() => Serve(c));
        }
    }

    private static async Task<string> ReadHeaders(NetworkStream s, CancellationToken ct)
    {
        var sb = new StringBuilder(); var one = new byte[1];
        while (!sb.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            if (await s.ReadAsync(one, ct) == 0) break;
            sb.Append((char)one[0]);
        }
        return sb.ToString();
    }

    private async Task Serve(TcpClient client)
    {
        using var _c = client;
        var stream = client.GetStream();
        var head = await ReadHeaders(stream, _cts.Token);
        var path = head.Split("\r\n")[0].Split(' ').ElementAtOrDefault(1) ?? "";
        Paths.Enqueue(path);
        var key = head.Split("\r\n").FirstOrDefault(l => l.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))?.Split(':', 2)[1].Trim() ?? "";
        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        var resp = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(resp), _cts.Token);
        using var ws = WebSocket.CreateFromStream(stream, isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.Zero);
        Interlocked.Increment(ref Connections);
        if (OneSpeaker && Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
        {
            await ws.CloseAsync((WebSocketCloseStatus)1013, "another speaker is using this worker", CancellationToken.None);
            return;
        }
        try
        {
            await Send(ws, $"{{\"type\":\"ready\",\"load_ms\":{LoadMs.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"engine\":\"fake\"}}");
            long bytes = 0, nextPartial = PartialEveryBytes; var partials = 0; var started = false;
            var buf = new byte[64 * 1024];
            while (ws.State == WebSocketState.Open)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult r;
                do { r = await ws.ReceiveAsync(buf, _cts.Token); if (r.MessageType == WebSocketMessageType.Close) return; ms.Write(buf, 0, r.Count); } while (!r.EndOfMessage);
                if (r.MessageType == WebSocketMessageType.Binary)
                {
                    bytes += ms.Length; Interlocked.Add(ref BinaryBytes, ms.Length);
                    Received.Enqueue("bin:" + ms.Length);
                    if (!started) { started = true; await Send(ws, "{\"type\":\"speech_started\",\"time\":0.0}"); }
                    while (PartialEveryBytes > 0 && PartialText is not null && bytes >= nextPartial)
                    {
                        partials++; nextPartial += PartialEveryBytes;
                        await Send(ws, $"{{\"type\":\"partial\",\"committed\":\"\",\"pending\":\"{PartialText(partials)}\",\"text\":\"{PartialText(partials)}\",\"language\":\"{Language}\",\"audio_seconds\":{bytes / 32000.0:0.###},\"pass_ms\":{40 + partials},\"lag_ms\":{100 + partials}}}");
                    }
                    continue;
                }
                var cmd = Encoding.UTF8.GetString(ms.ToArray());
                Received.Enqueue("txt:" + cmd);
                if (cmd == "pause") await Send(ws, "{\"type\":\"paused\"}");
                else if (cmd == "resume") await Send(ws, "{\"type\":\"resumed\"}");
                else if (cmd == "stop")
                {
                    if (HangOnStop) { await Task.Delay(Timeout.Infinite, _cts.Token); return; }
                    foreach (var f in Finals)
                        await Send(ws, $"{{\"type\":\"final\",\"text\":\"{f}\",\"raw_text\":\"{f}\",\"language\":\"{Language}\",\"start\":0.0,\"end\":1.0,\"reason\":\"stopped\",\"finalize_ms\":3.0}}");
                    if (started) await Send(ws, $"{{\"type\":\"speech_ended\",\"time\":1.0,\"reason\":\"stopped\",\"had_text\":{(Finals.Count > 0 ? "true" : "false")}}}");
                    await Send(ws, "{\"type\":\"stopped\",\"stats\":{\"audio_seconds\":1.0,\"speech_seconds\":1.0,\"engine_passes\":2,\"mean_pass_ms\":41.0,\"max_pass_ms\":42.0,\"realtime_factor\":12.5,\"dropped_samples\":0}}");
                    await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
                    return;
                }
            }
        }
        catch (Exception) { /* the client went away */ }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    private static Task Send(WebSocket ws, string json) => ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None);

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        try { await _accept; } catch (Exception) { }
        _cts.Dispose();
    }
}

/// <summary>A fake child process: prints the ready line (pointing at a fake server) when told, can crash, records Kill / Dispose.</summary>
internal sealed class FakeSidecarProcess : IVoiceMicProcess
{
    private static int s_ids = 90000;
    public int Id { get; } = Interlocked.Increment(ref s_ids);
    public volatile bool Exited_;
    public int? Code;
    public bool HasExited => Exited_;
    public int? ExitCode => Code;
    private Action<string>? _stdout;
    private readonly List<string> _pending = new();
    public event Action<string>? StdoutLine
    {
        add { string[] flush; lock (_pending) { _stdout += value; flush = _pending.ToArray(); _pending.Clear(); } foreach (var l in flush) value?.Invoke(l); }
        remove { lock (_pending) _stdout -= value; }
    }
    public event Action<string>? StderrLine;
    public event Action? Exited;
    public int Kills, Disposes;
    public IReadOnlyList<string> Args = Array.Empty<string>();
    public long? WorkingSetBytes => Exited_ ? null : 150L * 1024 * 1024;
    public long? PeakWorkingSetBytes => 170L * 1024 * 1024;

    private void Out(string line)
    {
        Action<string>? h;
        lock (_pending) { h = _stdout; if (h is null) { _pending.Add(line); return; } }
        h(line);
    }
    public void SayReady(int port, double loadMs = 99) => Out($"{{\"type\":\"ready\",\"port\":{port},\"load_ms\":{loadMs},\"engine\":\"fake\",\"pid\":{Id}}}");
    public void SayFatal(string msg) => Out("{\"type\":\"fatal\",\"message\":\"" + msg + "\"}");
    public void Stderr(string line) => StderrLine?.Invoke(line);
    public void Crash(int code = 3) { if (Exited_) return; Exited_ = true; Code = code; Exited?.Invoke(); }
    public void Kill() { Kills++; Crash(-1); }
    public void Dispose() => Disposes++;
}

internal sealed class FakeLauncher : IVoiceMicProcessLauncher
{
    public readonly List<FakeSidecarProcess> Started = new();
    /// <summary>What a new process does right after it was started (default: ready on <see cref="Port"/>).</summary>
    public Action<FakeSidecarProcess>? OnStart;
    public int Port;
    public string? LastFile;

    public IVoiceMicProcess Start(string fileName, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment)
    {
        var p = new FakeSidecarProcess { Args = arguments.ToList() };
        LastFile = fileName;
        lock (Started) Started.Add(p);
        var act = OnStart ?? (x => x.SayReady(Port));
        _ = Task.Run(async () => { await Task.Delay(20); act(p); });
        return p;
    }
}
