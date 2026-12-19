// One WebSocket session with the voicemic sidecar = one utterance (or one whole WAV). Loopback only: the address is checked before connecting.
using System;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VAANI.Native.Stt.VoiceMic;

/// <summary>What one session produced: the final events in order and the sidecar's totals (null when it never said "stopped").</summary>
public sealed record VoiceMicSessionResult(IReadOnlyList<VoiceMicEvent> Finals, VoiceMicStats? Stats, bool StoppedCleanly, string? Error);

public sealed class VoiceMicSession : IAsyncDisposable
{
    private readonly ClientWebSocket _ws;
    private readonly SemaphoreSlim _send = new(1, 1);
    private readonly CancellationTokenSource _life = new();
    private readonly List<VoiceMicEvent> _finals = new();
    private readonly object _gate = new();
    private readonly TaskCompletionSource<VoiceMicSessionResult> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? _receive;
    private string? _error;
    private int _disposed;

    private VoiceMicSession(ClientWebSocket ws) => _ws = ws;

    /// <summary>Every event of the sidecar, raised on the receive thread (a throwing subscriber is ignored).</summary>
    public event Action<VoiceMicEvent>? Event;

    /// <summary>The model load time the sidecar reported in its per-connection "ready".</summary>
    public double? LoadMs { get; private set; }

    /// <summary>Connects to <paramref name="endpoint"/> (must be ws://loopback), waits for "ready" and starts reading events.</summary>
    public static async Task<VoiceMicSession> ConnectAsync(Uri endpoint, TimeSpan timeout, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (!string.Equals(endpoint.Scheme, "ws", StringComparison.OrdinalIgnoreCase) || !VoiceMicProtocol.IsLoopbackHost(endpoint.Host))
            throw new VoiceMicException(VoiceMicFaultKind.NotLoopback, "the speech sidecar address must be ws:// on the loopback address (127.0.0.1 or ::1)");
        var ws = new ClientWebSocket();
        ws.Options.Proxy = null;                                  // loopback: never through a proxy
        ws.Options.KeepAliveInterval = TimeSpan.Zero;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await ws.ConnectAsync(endpoint, cts.Token).ConfigureAwait(false);
            var first = await ReceiveTextAsync(ws, cts.Token).ConfigureAwait(false);
            if (first is null)
            {
                var busy = ws.CloseStatus == (WebSocketCloseStatus)1013;
                throw new VoiceMicException(busy ? VoiceMicFaultKind.Busy : VoiceMicFaultKind.ProtocolError,
                    busy ? "the speech sidecar is busy with another speaker" : "the speech sidecar closed the connection before it was ready (" + (ws.CloseStatusDescription ?? "no reason") + ")");
            }
            var ev = VoiceMicProtocol.Parse(first);
            if (ev is not { Type: "ready" }) throw new VoiceMicException(VoiceMicFaultKind.ProtocolError, "the speech sidecar did not start the session with 'ready'");
            var s = new VoiceMicSession(ws) { LoadMs = ev.LoadMs };
            s._receive = Task.Run(s.ReceiveLoopAsync);
            return s;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            ws.Abort(); ws.Dispose();
            throw new VoiceMicException(VoiceMicFaultKind.ConnectFailed, $"the speech sidecar did not answer within {timeout.TotalSeconds:0.#} s");
        }
        catch (VoiceMicException) { ws.Abort(); ws.Dispose(); throw; }
        catch (OperationCanceledException) { ws.Abort(); ws.Dispose(); throw; }
        catch (Exception e)
        {
            ws.Abort(); ws.Dispose();
            throw new VoiceMicException(VoiceMicFaultKind.ConnectFailed, "the speech sidecar could not be reached (" + e.GetType().Name + ")");
        }
    }

    private static async Task<string?> ReceiveTextAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buf = new byte[16 * 1024];
        using var ms = new System.IO.MemoryStream();
        while (true)
        {
            var r = await ws.ReceiveAsync(buf, ct).ConfigureAwait(false);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buf, 0, r.Count);
            if (r.EndOfMessage)
            {
                if (r.MessageType != WebSocketMessageType.Text) { ms.SetLength(0); continue; }   // the sidecar sends text only
                return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            }
        }
    }

    private async Task ReceiveLoopAsync()
    {
        VoiceMicStats? stats = null; var stopped = false;
        try
        {
            while (_ws.State == WebSocketState.Open || _ws.State == WebSocketState.CloseSent)
            {
                var text = await ReceiveTextAsync(_ws, _life.Token).ConfigureAwait(false);
                if (text is null) break;
                var ev = VoiceMicProtocol.Parse(text);
                if (ev is null) continue;
                if (ev.Type == "final") lock (_gate) _finals.Add(ev);
                else if (ev.Type == "error" && ev.Fatal) lock (_gate) _error ??= "the speech engine stopped: " + Short(ev.Message);
                else if (ev.Type == "stopped") { stats = ev.Stats; stopped = true; }
                try { Event?.Invoke(ev); } catch (Exception) { /* a subscriber never breaks the session */ }
                if (stopped) break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { lock (_gate) _error ??= "the speech sidecar connection broke (" + e.GetType().Name + ")"; }
        VoiceMicEvent[] finals; string? error;
        lock (_gate) { finals = _finals.ToArray(); error = _error; }
        if (!stopped && error is null) error = "the speech sidecar closed the session before it finished";
        _done.TrySetResult(new VoiceMicSessionResult(finals, stats, stopped, error));
    }

    private static string Short(string? s) => string.IsNullOrEmpty(s) ? "no reason" : s.Length > 160 ? s[..160] : s;

    /// <summary>Completes when the session ended (after "stop", a close or a broken link).</summary>
    public Task<VoiceMicSessionResult> Completion => _done.Task;

    /// <summary>Sends 16-bit mono PCM (one binary message).</summary>
    public Task SendPcmAsync(ReadOnlyMemory<byte> pcm, CancellationToken ct) => SendAsync(pcm, WebSocketMessageType.Binary, ct);

    /// <summary>Sends a text command: stop, pause, resume, ping.</summary>
    public Task SendCommandAsync(string command, CancellationToken ct) => SendAsync(Encoding.UTF8.GetBytes(command), WebSocketMessageType.Text, ct);

    private async Task SendAsync(ReadOnlyMemory<byte> data, WebSocketMessageType type, CancellationToken ct)
    {
        await _send.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_ws.State != WebSocketState.Open) throw new VoiceMicException(VoiceMicFaultKind.ConnectFailed, "the speech sidecar connection is closed");
            await _ws.SendAsync(data, type, true, ct).ConfigureAwait(false);
        }
        catch (WebSocketException e) { throw new VoiceMicException(VoiceMicFaultKind.ConnectFailed, "sending to the speech sidecar failed (" + e.WebSocketErrorCode + ")"); }
        finally { _send.Release(); }
    }

    /// <summary>Sends "stop" and waits for the rest of the text and the sidecar's totals.</summary>
    public async Task<VoiceMicSessionResult> StopAsync(TimeSpan timeout, CancellationToken ct)
    {
        try { await SendCommandAsync("stop", ct).ConfigureAwait(false); }
        catch (VoiceMicException) { /* the result says what happened */ }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try { return await _done.Task.WaitAsync(cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Abort();
            VoiceMicEvent[] finals; lock (_gate) finals = _finals.ToArray();
            return new VoiceMicSessionResult(finals, null, false, $"the speech sidecar did not finish within {timeout.TotalSeconds:0.#} s");
        }
    }

    /// <summary>Drops the connection at once (no more text is wanted).</summary>
    public void Abort()
    {
        try { _life.Cancel(); } catch (ObjectDisposedException) { }
        try { _ws.Abort(); } catch (Exception) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Abort();
        if (_receive is { } r) { try { await r.ConfigureAwait(false); } catch (Exception) { } }
        _ws.Dispose();
        _life.Dispose();
        _send.Dispose();
    }
}
