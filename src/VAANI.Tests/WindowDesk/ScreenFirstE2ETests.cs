// End to end through the REAL runtime graph with the hosting DOWN: the self brain's screen mode (a stand-in llama-server at the transport edge) reads window work,
// the person is asked, says yes, the windows move on a fake desk, and "pehle jaisa kar do" really goes back. The brain's answers are scripted: this proves the
// wiring (planner -> confirmation -> executor -> handler -> trail), NOT the model's accuracy (that is the sealed bench in tools/screenbrain-bench).
using VAANI.Brain.Gateway;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Native.Screen;
using VAANI.Tests.Integration;
using VAANI.Tests.SelfBrainLadder;
using VAANI.Wiring.Models;
using Xunit;

namespace VAANI.Tests.WindowDesk;

public class ScreenFirstE2ETests
{
    private sealed class DownTransport(ScriptedModelTransport inner, SseTransport self, int selfPort) : IHttpTransport
    {
        public Task<HttpTransportResponse> SendAsync(HttpTransportRequest request, CancellationToken ct)
        {
            if (request.Url.IsLoopback && request.Url.Port == 8780) throw new HttpRequestException("connection refused (hosting is down in this test)");
            return inner.SendAsync(request, ct);
        }
        public Task<HttpTransportStream> OpenStreamAsync(HttpTransportRequest request, CancellationToken ct) =>
            request.Url.IsLoopback && request.Url.Port == selfPort ? self.OpenStreamAsync(request, ct) : inner.OpenStreamAsync(request, ct);
    }

    // the request body is JSON, so the prompt's own quotes arrive escaped (can_back + backslash-u0022 + colon + true)
    private static bool CanBack(string body) => System.Text.RegularExpressions.Regex.IsMatch(body, @"can_back(\\u0022|\\""|"")\s*:\s*true");

    private static string Screen(string doo, string target = "", string args = "{}") => $"{{\"do\":\"{doo}\",\"target\":\"{target}\",\"args\":{args},\"language\":\"hinglish\",\"reply\":\"\"}}";

    private static async Task<(IntegrationRig Rig, FakeWindowDesk Desk, SseTransport Self)> StartAsync(IntTemp temp, Func<string, string> screenAnswer)
    {
        var desk = new FakeWindowDesk();
        desk.Add("Untitled - Notepad", "notepad", new DeskRect(50, 50, 700, 500), pid: 10);
        desk.Add("Calculator", "calculator", new DeskRect(900, 80, 400, 600), pid: 11);
        var endpoint = new FakeEndpoint { Port = 49781 };
        var self = new SseTransport
        {
            Answer = r => r.JsonBody!.Contains("yes/no question", StringComparison.Ordinal) ? "{\"answer\":\"confirm\",\"confidence\":0.95}"
                : r.JsonBody!.Contains("SCREEN MODE", StringComparison.Ordinal) ? screenAnswer(r.JsonBody!)
                : ScriptedSelfBrain.Json("reply", "Theek hai."),
        };
        var rig = await IntegrationRig.StartAsync(temp, r =>
        {
            r.Options.Transport = new DownTransport(r.Model, self, endpoint.Port);
            r.Options.SelfBrainLadder = true;
            r.Options.SelfBrain = endpoint;
            r.Options.WebLookup = new FakeWebLookup();
            r.Options.WindowDesk = desk;
            r.Options.ScreenFirst = true;
        }, voice: false);
        rig.UseLanguage(LanguageCode.Hinglish);
        return (rig, desk, self);
    }

    [Fact]
    public async Task E2E_a_window_order_is_asked_then_done_then_undone_with_the_hosting_down()
    {
        using var temp = new IntTemp();
        var (rig, desk, self) = await StartAsync(temp, body =>
            CanBack(body) ? Screen("work_back") : Screen("window_arrange", "left_right", "{\"windows\":\"notepad,calculator\"}"));
        await using var _rig = rig;
        var notepad = desk.Wins.First(w => w.Process == "notepad"); var calc = desk.Wins.First(w => w.Process == "calculator");
        var (n0, c0) = (notepad.Rect, calc.Rect);

        // 1. the order: the self brain's screen mode proposes it, and the person is ASKED first (self-brain acts are always confirmed)
        await rig.TypeAsync("notepad aur calculator ko baju baju laga do");
        Assert.True(await IntegrationRig.UntilAsync(() => rig.ViewsSnapshot().Length >= 1, 10000));
        var ask = rig.ViewsSnapshot().Last();
        Assert.True(ask.NeedsConfirmation, ask.SpokenReply ?? ask.Result.ReplyText);
        Assert.Equal(n0, notepad.Rect);                                                // nothing moved before the yes
        Assert.Equal(0, desk.PlaceCalls);

        // 2. the yes: the windows really move (left / right halves of the work area)
        await rig.TypeAsync("haan");
        Assert.True(await IntegrationRig.UntilAsync(() => rig.ViewsSnapshot().Length >= 2, 10000));
        Assert.Equal(new DeskRect(0, 0, 960, 1040), notepad.Rect);
        Assert.Equal(new DeskRect(960, 0, 960, 1040), calc.Rect);
        var done = rig.ViewsSnapshot().Last();
        Assert.Contains("baju baju", done.SpokenReply ?? done.Result.ReplyText ?? "");

        // 3. "pehle jaisa kar do": the screen mode now sees can_back = true, proposes work_back, the person says yes, the windows go back
        await rig.TypeAsync("pehle jaisa kar do");
        Assert.True(await IntegrationRig.UntilAsync(() => rig.ViewsSnapshot().Length >= 3, 10000));
        Assert.True(rig.ViewsSnapshot().Last().NeedsConfirmation);
        await rig.TypeAsync("haan");
        Assert.True(await IntegrationRig.UntilAsync(() => rig.ViewsSnapshot().Length >= 4, 10000));
        Assert.Equal(n0, notepad.Rect);
        Assert.Equal(c0, calc.Rect);
        Assert.Contains(self.Requests, r => CanBack(r.JsonBody!));   // the model was told the real trail state
    }

    [Fact]
    public async Task E2E_a_handoff_from_the_screen_mode_changes_nothing_and_the_normal_brain_answers()
    {
        using var temp = new IntTemp();
        var (rig, desk, _) = await StartAsync(temp, _ => Screen("handoff"));
        await using var _rig = rig;
        await rig.TypeAsync("ek poora hospital management system code karo");
        Assert.True(await IntegrationRig.UntilAsync(() => rig.ViewsSnapshot().Length >= 1, 10000));
        Assert.Equal(0, desk.PlaceCalls);
        Assert.False(rig.ViewsSnapshot().Last().NeedsConfirmation && (rig.ViewsSnapshot().Last().Result.Action?.Action ?? "").StartsWith("window_"));
    }

    [Fact]
    public async Task E2E_an_order_the_model_names_wrongly_is_refused_by_the_handler_not_run_blindly()
    {
        using var temp = new IntTemp();
        var (rig, desk, _) = await StartAsync(temp, _ => Screen("window_arrange", "diagonal", "{\"windows\":\"notepad\"}"));
        await using var _rig = rig;
        var before = desk.Wins.ToDictionary(w => w.Hwnd, w => w.Rect);
        await rig.TypeAsync("notepad ko tirchha laga do");
        Assert.True(await IntegrationRig.UntilAsync(() => rig.ViewsSnapshot().Length >= 1, 10000));
        await rig.TypeAsync("haan");
        Assert.True(await IntegrationRig.UntilAsync(() => rig.ViewsSnapshot().Length >= 2, 10000));
        Assert.Equal(before, desk.Wins.ToDictionary(w => w.Hwnd, w => w.Rect));
        Assert.Equal(0, desk.PlaceCalls);
    }
}
