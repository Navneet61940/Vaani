// LIVE proof of the screen-first path with the REAL small model: the real SelfBrainServer (llama-server on CPU) + the fine-tuned 2B GGUF + the real runtime graph with the hosting DOWN.
// Opt-in (never in the normal suite):  VAANI_LIVE_SCREENBRAIN_GGUF=<path to the .gguf>   VAANI_LIVE_LLAMA_SERVER=<path to llama-server.exe>
// The window desk is the fake one (so no real window is moved by this test); the real-window proof is WindowDeskRealTests. The model is NOT scripted: if it answers
// wrongly, the test fails and tells the truth about it. Each turn waits for the real model, so this takes a few minutes.
using System.Diagnostics;
using VAANI.Brain.Conversation;
using VAANI.Brain.Gateway;
using VAANI.Brain.Gateway.Http;
using VAANI.Core.Models;
using VAANI.Native.Screen;
using VAANI.Native.SelfBrain;
using VAANI.Tests.Integration;
using VAANI.Tests.SelfBrainLadder;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.WindowDesk;

public class ScreenFirstLiveTests(ITestOutputHelper output)
{
    private static string? Gguf => Environment.GetEnvironmentVariable("VAANI_LIVE_SCREENBRAIN_GGUF");
    private static string? Server => Environment.GetEnvironmentVariable("VAANI_LIVE_LLAMA_SERVER");
    private static bool Enabled => Gguf is { Length: > 0 } && Server is { Length: > 0 } && File.Exists(Gguf) && File.Exists(Server);

    /// <summary>Hosting down (port 8780 refuses); every other loopback call (the self brain's llama-server) goes over the real network stack.</summary>
    private sealed class LiveTransport(ScriptedModelTransport inner, HttpClientTransport real) : IHttpTransport
    {
        private static bool IsSelf(HttpTransportRequest r) => r.Url.IsLoopback && r.Url.Port != 8780;
        public Task<HttpTransportResponse> SendAsync(HttpTransportRequest request, CancellationToken ct)
        {
            if (request.Url.IsLoopback && request.Url.Port == 8780) throw new HttpRequestException("connection refused (hosting is down in this test)");
            return IsSelf(request) ? real.SendAsync(request, ct) : inner.SendAsync(request, ct);
        }
        public Task<HttpTransportStream> OpenStreamAsync(HttpTransportRequest request, CancellationToken ct) =>
            IsSelf(request) ? real.OpenStreamAsync(request, ct) : inner.OpenStreamAsync(request, ct);
    }

    private async Task<bool> TurnAsync(IntegrationRig rig, string said, int expectViews, int seconds = 90)
    {
        var sw = Stopwatch.StartNew();
        await rig.TypeAsync(said);
        var ok = await IntegrationRig.UntilAsync(() => rig.ViewsSnapshot().Length >= expectViews, seconds * 1000);
        var v = rig.ViewsSnapshot().LastOrDefault();
        output.WriteLine($"[{sw.ElapsedMilliseconds,6} ms] \"{said}\" -> {(v is null ? "(none)" : (v.SpokenReply ?? v.Result.ReplyText ?? "") + $" [{v.Result.Action?.Action ?? "-"} confirm={v.NeedsConfirmation} by={v.Result.By}]")}");
        return ok;
    }

    [Fact]
    public async Task Live_real_small_model_places_windows_asks_first_undoes_and_leaves_the_rest_alone()
    {
        if (!Enabled) return;                                       // opt-in only
        var desk = new FakeWindowDesk();
        desk.Add("Untitled - Notepad", "notepad", new DeskRect(50, 50, 700, 500), pid: 10);
        desk.Add("Calculator", "calculator", new DeskRect(900, 80, 400, 600), pid: 11);
        desk.Add("Google Chrome", "chrome", new DeskRect(200, 200, 800, 600), pid: 12);
        var notepad = desk.Wins.First(w => w.Process == "notepad"); var calc = desk.Wins.First(w => w.Process == "calculator");
        var (n0, c0) = (notepad.Rect, calc.Rect);

        using var temp = new IntTemp();
        var opts = new SelfBrainServerOptions(Server!, Gguf!) { MinFreeRamBytes = 1L << 30, Threads = Math.Max(2, Environment.ProcessorCount / 2) };
        await using var brain = new SelfBrainServer(opts);
        var real = new HttpClientTransport(HttpClientTransport.CreateDefaultClient());
        await using var rig = await IntegrationRig.StartAsync(temp, r =>
        {
            r.Options.Transport = new LiveTransport(r.Model, real);
            r.Options.SelfBrainLadder = true;
            r.Options.SelfBrain = brain;
            r.Options.WebLookup = new FakeWebLookup();
            r.Options.WindowDesk = desk;
            r.Options.ScreenFirst = true;
        }, voice: false);
        rig.UseLanguage(LanguageCode.Hinglish);

        // warm the model once (the first call loads it and prefills the 1.7k-token prompt), then measure the real turns
        await brain.EnsureReadyAsync(CancellationToken.None);

        // 1. a window order: asked first, nothing moved before the yes
        Assert.True(await TurnAsync(rig, "notepad aur calculator ko baju baju laga do", 1));
        var ask = rig.ViewsSnapshot().Last();
        Assert.True(ask.NeedsConfirmation && (ask.Result.Action?.Action ?? "") == "window_arrange", "the screen mode should have proposed window_arrange and asked first");
        Assert.Equal(0, desk.PlaceCalls);
        // 2. the yes: the windows really move
        Assert.True(await TurnAsync(rig, "haan", 2));
        Assert.Equal(new DeskRect(0, 0, 960, 1040), notepad.Rect);
        Assert.Equal(new DeskRect(960, 0, 960, 1040), calc.Rect);
        // 3. undo: asked, then the windows go back
        Assert.True(await TurnAsync(rig, "pehle jaisa kar do", 3));
        Assert.True(rig.ViewsSnapshot().Last().NeedsConfirmation);
        Assert.True(await TurnAsync(rig, "haan", 4));
        Assert.Equal(n0, notepad.Rect); Assert.Equal(c0, calc.Rect);
        var moves = desk.PlaceCalls;
        // 4. things that must NOT move a window: a question about ability, reported speech, big programming work
        Assert.True(await TurnAsync(rig, "kya tum meri windows ko grid mein laga sakti ho?", 5));
        Assert.True(await TurnAsync(rig, "Rahul bol raha tha ki windows ko grid mein laga do", 6));
        Assert.True(await TurnAsync(rig, "ek poora hospital management system code karo", 7));
        Assert.Equal(moves, desk.PlaceCalls);
        foreach (var v in rig.ViewsSnapshot().Skip(4)) Assert.False((v.Result.Action?.Action ?? "").StartsWith("window_", StringComparison.Ordinal), "a window action was proposed for a sentence that is not an order");
    }
}
