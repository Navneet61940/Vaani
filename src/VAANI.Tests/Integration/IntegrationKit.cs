// W6c integration kit. Everything below is a FAKE ENGINE at the edge of the REAL graph:
//   * ScriptedModelTransport  - the IHttpTransport the gateway uses. It answers like a model server (OpenAI shape) from scripts keyed by the
//     role of the request (planner / ears / language / confirm / screen), and records every call. No network. A request to the loopback
//     "model server" port is forwarded to the real HttpClientTransport (127.0.0.1 only).
//   * LoopbackModelServer       - a real HttpListener on 127.0.0.1:<ephemeral port> that answers the model cancel/jobs contract.
//   * the microphone / speaker / clock fakes are the existing W4Ac ones (VAANI.Tests.Wiring.Voice).
// The system under test is VaaniRuntimeFactory + VaaniRuntime + TurnExecutor + the shell adapters + view-models, all REAL.
using System.Net;
using System.Text;
using System.Text.Json;
using VAANI.Brain.Conversation;
using VAANI.Brain.Ears;
using VAANI.Brain.Gateway;
using VAANI.Brain.Gateway.Http;
using VAANI.Brain.Screen;
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Storage;
using Microsoft.Data.Sqlite;

namespace VAANI.Tests.Integration;

internal sealed class IntTemp : IDisposable
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "vaani-w6c-" + Guid.NewGuid().ToString("N"));
    public IntTemp() => Directory.CreateDirectory(Dir);
    public string Sub(string name) => Path.Combine(Dir, name);
    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        for (var i = 0; i < 5; i++)
        {
            try { Directory.Delete(Dir, true); return; }
            catch (IOException) { Thread.Sleep(40); }
            catch (UnauthorizedAccessException) { Thread.Sleep(40); }
        }
    }
}

/// <summary>One request the gateway sent to the (fake) model server.</summary>
internal sealed record ModelCall(string Role, Uri Url, string System, string User, bool HadSecretHeader)
{
}

/// <summary>A scripted model server. Planner packets are keyed by a substring of the user's sentence (the LAST matching key in the prompt wins).</summary>
internal sealed class ScriptedModelTransport : IHttpTransport
{
    public const string RolePlanner = "planner", RoleEars = "ears", RoleLanguage = "language", RoleConfirm = "confirm", RoleScreen = "screen", RoleCloudIntent = "cloud_intent", RoleUnknown = "unknown";

    private readonly object _gate = new();
    private readonly List<ModelCall> _calls = new();
    private readonly List<Uri> _other = new();
    private HttpClientTransport? _loopback;

    public readonly Dictionary<string, string> Plans = new();
    public readonly Dictionary<string, string> Ears = new();
    public readonly Dictionary<string, string> Confirms = new();
    public string ScreenAnswer = "";
    public string DefaultPlan = Wire.Reply("english", "I did not get that.");
    public string DefaultEars = Wire.EarsTask;
    public readonly Dictionary<string, string> CloudIntents = new();
    public string DefaultCloudIntent = "{\"provider\":\"none\",\"confidence\":0.9,\"reason\":\"not a request\"}";
    /// <summary>What an external provider (api.openai.com) answers when something is sent to it. Everything sent there is recorded in <see cref="ExternalCalls"/>.</summary>
    public string ExternalAnswer = "external answer";
    private readonly List<Uri> _external = new();
    public IReadOnlyList<Uri> ExternalCalls { get { lock (_gate) return _external.ToList(); } }
    public string DefaultConfirm = "{\"answer\":\"unrelated\",\"confidence\":0.9}";
    /// <summary>Optional gate before a call of a role is answered (tests block a model call here; must honour the token).</summary>
    public Func<string, string, CancellationToken, Task>? Before;

    public int LoopbackPort;

    public IReadOnlyList<ModelCall> Calls { get { lock (_gate) return _calls.ToList(); } }
    /// <summary>Every request that did NOT go to the local model port or the loopback server (an external provider would show here).</summary>
    public IReadOnlyList<Uri> OtherRequests { get { lock (_gate) return _other.ToList(); } }
    public int CountRole(string role) { lock (_gate) return _calls.Count(c => c.Role == role); }

    public async Task<HttpTransportResponse> SendAsync(HttpTransportRequest request, CancellationToken ct)
    {
        if (request.Url.IsLoopback && LoopbackPort != 0 && request.Url.Port == LoopbackPort)
        {
            _loopback ??= new HttpClientTransport(HttpClientTransport.CreateDefaultClient());
            return await _loopback.SendAsync(request, ct).ConfigureAwait(false);
        }
        if (request.Url.Host == "api.openai.com")
        {
            lock (_gate) _external.Add(request.Url);
            // the outside brain answers the same scripted roles as the local model (a switched-on provider IS the brain); anything else gets ExternalAnswer
            var (xs, xu) = Read(request.JsonBody);
            var xrole = RoleOf(xs);
            var xa = xrole switch
            {
                RolePlanner => Pick(Plans, xu) ?? DefaultPlan,
                RoleEars => Pick(Ears, xu) ?? DefaultEars,
                RoleConfirm => Pick(Confirms, xu) ?? DefaultConfirm,
                RoleLanguage => LanguagePacket,
                RoleCloudIntent => Pick(CloudIntents, xu) ?? DefaultCloudIntent,
                _ => ExternalAnswer
            };
            return new HttpTransportResponse(200, OpenAiBody(xa));
        }
        if (!(request.Url.IsLoopback && request.Url.Port == 8780))
        {
            lock (_gate) _other.Add(request.Url);
            return new HttpTransportResponse(599, "no such server in this test");
        }
        var (system, user) = Read(request.JsonBody);
        var role = RoleOf(system);
        var sent = System.Text.Json.Nodes.JsonNode.Parse(request.JsonBody ?? "{}") as System.Text.Json.Nodes.JsonObject;
        lock (_gate) _calls.Add(new ModelCall(role, request.Url, system, user, request.SecretHeaders.Count > 0));
        if (Before is { } gate) await gate(role, user, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        string? answer = role switch
        {
            RolePlanner => Pick(Plans, user) ?? DefaultPlan,
            RoleEars => Pick(Ears, user) ?? DefaultEars,
            RoleConfirm => Pick(Confirms, user) ?? DefaultConfirm,
            RoleScreen => ScreenAnswer.Length > 0 ? ScreenAnswer : null,
            RoleLanguage => LanguagePacket,
            RoleCloudIntent => Pick(CloudIntents, user) ?? DefaultCloudIntent,
            _ => null
        };
        if (answer is null) return new HttpTransportResponse(500, "unscripted role: " + role);
        return new HttpTransportResponse(200, OpenAiBody(answer));
    }

    public string LanguagePacket = "{\"language\":\"english\",\"switchRequest\":\"none\",\"addressed\":\"yes\",\"confidence\":0.95}";

    public Task<HttpTransportStream> OpenStreamAsync(HttpTransportRequest request, CancellationToken ct) =>
        throw new InvalidOperationException("streaming must not be used in these tests");

    private static string? Pick(Dictionary<string, string> map, string prompt)
    {
        string? best = null; var at = -1;
        foreach (var k in map.Keys)
        {
            var i = prompt.LastIndexOf(k, StringComparison.Ordinal);
            if (i > at) { at = i; best = k; }
        }
        return best is null ? null : map[best];
    }

    private static string RoleOf(string system)
    {
        if (system == ConversationPrompt.System) return RolePlanner;
        if (system == EarsPrompt.System) return RoleEars;
        if (system == LanguagePrompt.System) return RoleLanguage;
        if (system == ScreenPrompts.ExplainSystem) return RoleScreen;
        if (system.Contains("yes/no question", StringComparison.Ordinal)) return RoleConfirm;
        if (system.StartsWith("Decide whether the person asks to change which model provider answers them", StringComparison.Ordinal)) return RoleCloudIntent;
        return RoleUnknown;
    }

    private static (string System, string User) Read(string? body)
    {
        if (string.IsNullOrEmpty(body)) return ("", "");
        using var doc = JsonDocument.Parse(body);
        string sys = "", user = "";
        if (doc.RootElement.TryGetProperty("messages", out var msgs))
            foreach (var m in msgs.EnumerateArray())
            {
                var role = m.GetProperty("role").GetString();
                var content = m.GetProperty("content").GetString() ?? "";
                if (role == "system") sys = content; else if (role == "user") user = content;
            }
        return (sys, user);
    }

    public static string OpenAiBody(string content) => JsonSerializer.Serialize(new
    {
        choices = new[] { new { message = new { role = "assistant", content }, finish_reason = "stop" } },
        usage = new { prompt_tokens = 10, completion_tokens = 5 }
    });
}

/// <summary>Planner / ears packet builders (the wire format the engine validates). Local copy so these tests do not depend on another test's internals.</summary>
internal static class Wire
{
    private static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public const string EarsTask = "{\"addressed\":\"yes\",\"act\":\"task\",\"target\":null,\"confidence\":0.9,\"reason\":\"a request\"}";
    public const string EarsStopAll = "{\"addressed\":\"yes\",\"act\":\"stop_all\",\"target\":null,\"confidence\":0.95,\"reason\":\"stop everything\"}";

    private static Dictionary<string, object?> Base(string kind, string lang, string privacy = "normal") => new()
    {
        ["kind"] = kind, ["language"] = lang, ["confidence"] = 0.9, ["needs_big_brain"] = false, ["big_brain_reason"] = "",
        ["privacy"] = privacy, ["clarifying_question"] = false, ["standing_instruction_id"] = null,
    };

    public static string Reply(string lang, string text)
    {
        var d = Base("reply", lang); d["reply"] = text; return JsonSerializer.Serialize(d, Json);
    }

    public static string Act(string lang, string action, string target, Dictionary<string, string>? args = null, string why = "the user asked for it")
    {
        var d = Base("act", lang);
        d["action"] = new Dictionary<string, object?> { ["action"] = action, ["target"] = target, ["args"] = args ?? new Dictionary<string, string>() };
        d["why"] = why;
        return JsonSerializer.Serialize(d, Json);
    }

    public static string Work(string lang, string goal, string category = "reasoning", string privacy = "normal", bool needsBig = false, string why = "the user asked for it")
    {
        var d = Base("work", lang, privacy);
        d["work"] = new Dictionary<string, object?> { ["goal"] = goal, ["category"] = category, ["size"] = "large", ["estimated_output_tokens"] = 4000 };
        d["needs_big_brain"] = needsBig; d["big_brain_reason"] = needsBig ? "long answer" : "";
        d["why"] = why;
        return JsonSerializer.Serialize(d, Json);
    }

    public static string Remember(string lang, string text)
    {
        var d = Base("remember", lang);
        d["memory"] = new Dictionary<string, object?> { ["topic"] = "note", ["text"] = text };
        d["why"] = "the user asked to remember it";
        return JsonSerializer.Serialize(d, Json);
    }
}

/// <summary>A native window controller that only records (no real window is touched).</summary>
internal sealed class RecordingWindowController : VAANI.App.Core.INativeWindowController
{
    public readonly List<string> Applied = new();
    public VAANI.App.Core.WindowStateDto GetWindowState() => new(false, false, false);
    public VAANI.App.Core.WindowStateDto ApplyWindowAction(string action) { lock (Applied) Applied.Add(action); return new(action == "fullscreen", action == "alwaysOnTop", false); }
}

/// <summary>What UI Automation / Win32 would report; the REAL SendInputScreenBackend decides on it. Nothing here touches the screen.</summary>
internal sealed class IntProbe : VAANI.Native.Screen.IScreenInputProbe
{
    public (string? Name, bool Openable) Desktop = ("Default", true);
    public VAANI.Native.Screen.VirtualScreenRect Virtual = new(0, 0, 1920, 1080);
    public VAANI.Native.Screen.ScreenTarget? Window = new(100, "Report - Notepad", "notepad", 1);
    public VAANI.Native.Screen.ScreenElementInfo? Focus = new(100, "body", "Edit", false, true);
    public VAANI.Native.Screen.NamedControl? Named = new(100, "Save", "Button", 200, 300, 80, 30, false, true, false);
    public readonly List<string> NamedLookups = new();
    public (string? Name, bool Openable) InputDesktop() => Desktop;
    public VAANI.Native.Screen.VirtualScreenRect VirtualScreen() => Virtual;
    public VAANI.Native.Screen.ScreenTarget? WindowAt(int x, int y) => Window;
    public VAANI.Native.Screen.ScreenTarget? Foreground() => Window;
    public VAANI.Native.Screen.ScreenElementInfo? ElementAt(int x, int y) => Focus;
    public VAANI.Native.Screen.ScreenElementInfo? Focused() => Focus;
    public VAANI.Native.Screen.NamedControl? FindNamed(nint rootHwnd, string name, string? controlType) { lock (NamedLookups) NamedLookups.Add(name); return Named; }
}

internal sealed class IntInjector : VAANI.Native.Screen.IScreenInputInjector
{
    public readonly List<string> Calls = new();
    public void MoveTo(int ax, int ay) { lock (Calls) Calls.Add($"move {ax},{ay}"); }
    public void LeftClick() { lock (Calls) Calls.Add("click"); }
    public void TypeText(string text) { lock (Calls) Calls.Add("type " + text); }
    public void KeyChord(IReadOnlyList<ushort> keys) { lock (Calls) Calls.Add("chord " + string.Join(",", keys)); }
    public string[] Snapshot() { lock (Calls) return Calls.ToArray(); }
}

/// <summary>Screen Lens inputs: a fixed foreground-window reading, a sink that records what would be drawn, a scheduler that never fires.</summary>
internal sealed class IntLensSource : VAANI.Brain.Screen.IScreenContextSource
{
    public int Reads;
    public Task<VAANI.Brain.Screen.ScreenContext?> ReadAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref Reads);
        return Task.FromResult<VAANI.Brain.Screen.ScreenContext?>(VAANI.Brain.Screen.ScreenContextTools.Normalize("""
        { "ok": true, "window": { "title": "Report", "process": "WINWORD", "x": 100, "y": 50, "w": 1000, "h": 700, "screen": { "x": 0, "y": 0, "w": 1920, "h": 1080 } },
          "ocr": [ { "text": "Revenue grew 12 percent in Q3", "x": 160, "y": 200, "w": 420, "h": 24, "words": [ { "t": "Revenue", "x": 160, "y": 200, "w": 80, "h": 24 } ] } ],
          "uia": [] }
        """));
    }
}

internal sealed class IntLensSink : VAANI.Shell.Overlay.IOverlaySink
{
    public readonly List<IReadOnlyList<VAANI.Brain.Screen.OverlayShape>> Shown = new();
    public int Clears;
    public void Show(IReadOnlyList<VAANI.Brain.Screen.OverlayShape> shapes, VAANI.Brain.Screen.ScreenRect? screenPhysical) { lock (Shown) Shown.Add(shapes); }
    public void Clear() => Interlocked.Increment(ref Clears);
}

internal sealed class NeverFiresScheduler : VAANI.Shell.Overlay.ILensScheduler
{
    public IDisposable Schedule(TimeSpan delay, Action action) => new Nop();
    private sealed class Nop : IDisposable { public void Dispose() { } }
}

internal sealed class RecordingTray : VAANI.Shell.Tray.ITrayIcon
{
    public bool IsAvailable => true;
    public int Starts, Disposed;
    public VAANI.Shell.Tray.TrayStartResult Start() { Starts++; return new VAANI.Shell.Tray.TrayStartResult(true, null); }
    public void Dispose() => Disposed++;
}

internal sealed class RecordingHotkeys : VAANI.Shell.Overlay.IHotkeyHost
{
    public int Registered, Disposed;
    public IReadOnlyList<VAANI.Shell.Overlay.HotkeyRegistration> RegisterDefaults() { Registered++; return Array.Empty<VAANI.Shell.Overlay.HotkeyRegistration>(); }
    public VAANI.Shell.Overlay.HotkeyRegistration? SetSpeechHotkeyActive(bool active) => null;
    public void Dispose() => Disposed++;
}

/// <summary>A real HTTP server on 127.0.0.1 (ephemeral port) that speaks the model runtime cancel / jobs contract. Records what it was asked.</summary>
internal sealed class LoopbackModelServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    private readonly object _gate = new();
    public int Port { get; }
    public int Jobs = 1;
    public bool RefuseCancel;
    public readonly List<(string Path, string Authorization)> Requests = new();

    public LoopbackModelServer()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start(); Port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
        _listener.Start();
        _loop = Task.Run(Serve);
    }

    public string Endpoint => $"http://127.0.0.1:{Port}";
    public int CancelCount { get { lock (_gate) return Requests.Count(r => r.Path.EndsWith("/cancel", StringComparison.Ordinal)); } }
    public IReadOnlyList<(string Path, string Authorization)> Seen { get { lock (_gate) return Requests.ToList(); } }

    private async Task Serve()
    {
        while (!_stop.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync().ConfigureAwait(false); }
            catch (Exception) { return; }
            try
            {
                var path = ctx.Request.Url!.AbsolutePath;
                lock (_gate) Requests.Add((path, ctx.Request.Headers["Authorization"] ?? ""));
                string body;
                if (path.EndsWith("/cancel", StringComparison.Ordinal))
                {
                    if (RefuseCancel) { ctx.Response.StatusCode = 500; body = "{\"ok\":false}"; }
                    else { Jobs = 0; body = "{\"ok\":true,\"result\":{}}"; }
                }
                else body = "{\"ok\":true,\"result\":{\"jobs\":[" + string.Join(",", Enumerable.Range(0, Jobs).Select(i => "{\"requestId\":\"r" + i + "\",\"state\":\"running\",\"kind\":\"chat\"}")) + "]}}";
                var bytes = Encoding.UTF8.GetBytes(body);
                ctx.Response.ContentType = "application/json";
                ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            }
            catch (Exception) { /* a client that went away */ }
            finally { try { ctx.Response.Close(); } catch (Exception) { } }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener.Close(); } catch (Exception) { }
        try { _loop.Wait(1000); } catch (Exception) { }
    }
}

/// <summary>The test's own <see cref="IServerStop"/>: POSTs {"cancel"} to a loopback model server and reads the job list back. It stands in for whatever
/// server-stop a host application plugs in; the product itself ships none, so E-STOP works with this port the same way it works with none.</summary>
internal sealed class LoopbackServerStop : IServerStop
{
    private readonly string _endpoint;
    public LoopbackServerStop(string endpoint) => _endpoint = endpoint;
    public string Name => "model server";

    public async Task<ServerStopResult> StopAsync(CancellationToken ct)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
            using var cancel = await http.PostAsync(_endpoint + "/v1/runtime/cancel", new StringContent("{}", Encoding.UTF8, "application/json"), ct).ConfigureAwait(false);
            if (!cancel.IsSuccessStatusCode) return new ServerStopResult(ServerStopState.Failed, $"the server refused the cancel: HTTP {(int)cancel.StatusCode}");
            using var jobs = await http.PostAsync(_endpoint + "/v1/runtime/jobs", new StringContent("{}", Encoding.UTF8, "application/json"), ct).ConfigureAwait(false);
            var body = jobs.IsSuccessStatusCode ? await jobs.Content.ReadAsStringAsync(ct).ConfigureAwait(false) : "";
            return body.Contains("\"requestId\"", StringComparison.Ordinal)
                ? new ServerStopResult(ServerStopState.Failed, "cancel accepted but the server still lists jobs")
                : new ServerStopResult(ServerStopState.Reached, "cancel accepted, no job left");
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return new ServerStopResult(ServerStopState.Failed, "the server could not be reached"); }
    }
}
