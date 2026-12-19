// WT 2026-12-14: the REAL end-to-end proof of the web form task (opt-in: set VAANI_WEBFORM_E2E=1; it starts a real Chrome).
// Vaani's real runtime (VaaniRuntimeFactory graph + VaaniRuntime + TurnExecutor + the shell view-model, the IntegrationRig) drives a LOCAL mock
// registration site (MockHackathonSite on 127.0.0.1) in a SEPARATE Chrome with a throw-away profile (--user-data-dir=<temp> --new-window), through
// the REAL UI Automation driver (ChromeUiaPageDriver, keystroke fallback OFF: no keyboard input reaches any window). The planner and the yes/no
// model are scripted at the model edge (the ScriptedModelTransport); the PERSON's confirmations are typed into the real view-model ("haan" /
// "nahi") and understood by the real confirmation path. Proves: values land in the right fields, the marketing box stays unticked, the submit
// POST happens only after the last confirmation, and the login / CAPTCHA / off-domain variants stop and ask. Timings and every question are
// written to VAANI_WEBFORM_E2E_OUT (default: %TEMP%\vaani-webform-e2e.md). All person data is FAKE. Chrome is closed by its PID at the end.
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using VAANI.Core.Models;
using VAANI.Native.Web;
using VAANI.Tests.Integration;
using VAANI.Wiring;
using VAANI.Wiring.WebTasks;
using Xunit;

namespace VAANI.Tests.WebTasks.E2E;

public sealed class WebFormE2EFactAttribute : FactAttribute
{
    public const string Variable = "VAANI_WEBFORM_E2E";
    public WebFormE2EFactAttribute()
    {
        if (Environment.GetEnvironmentVariable(Variable) != "1")
            Skip = $"LIVE (opt-in): set {Variable}=1 to drive a real temp-profile Chrome against the local mock registration site.";
    }
}

public sealed class WebFormEndToEndTests
{
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();

    private const string Hg = "hinglish";

    [WebFormE2EFact]
    public async Task Vaani_registers_on_the_local_mock_site_in_an_isolated_chrome_and_stops_on_every_variant()
    {
        using var site = new MockHackathonSite();
        using var chrome = new IsolatedChromeLauncher { ExtraArgs = "--window-size=1000,900 --window-position=60,40" };
        var driver = new ChromeUiaPageDriver(chrome, new ChromeUiaDriverOptions { KeystrokeFallback = false });
        var temp = new IntTemp();
        var report = new StringBuilder();
        var total = Stopwatch.StartNew();
        report.AppendLine("# Web form task: end-to-end proof on the local mock site");
        report.AppendLine($"- run (UTC): {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss}; mock site: {site.Base}; Chrome: isolated temp profile, keystroke fallback OFF");
        report.AppendLine();
        report.AppendLine("| # | the person typed | ms | Vaani said / asked (card) |");
        report.AppendLine("|---|---|---|---|");
        await using var rig = await IntegrationRig.StartAsync(temp, r =>
        {
            r.Options.WebTasks = new WebTaskOptions { Driver = driver, AllowLoopbackHttp = true, PageWait = TimeSpan.FromSeconds(15) };
        }, voice: false, ownTemp: true);
        rig.Model.Confirms["haan"] = "{\"answer\":\"confirm\",\"confidence\":0.95}";
        rig.Model.Confirms["nahi"] = "{\"answer\":\"deny\",\"confidence\":0.95}";

        // the person's details file (FAKE data) - the first run imports it
        var profile = temp.Sub("my-details.json");
        File.WriteAllText(profile, """
            {"note":"fake test profile","full_name":"Asha Verma","email":"asha.verma@example.test","phone":"9000000001",
             "organisation":"Example Institute of Testing","role":"Professional","github_profile":"https://github.com/asha-example",
             "linkedin":"https://www.linkedin.com/in/asha-example",
             "team":{"name":"Fake Falcons","human_members":["Asha Verma"],"ai_assistants":["Claude (Anthropic)","Vaani"]},"rules":["data only"]}
            """);
        rig.Model.Plans["meri details import karo"] = Wire.Act(Hg, "web_form_task", "continue", new() { ["facts_from"] = profile });
        rig.Model.Plans["mock hack par register karo"] = Wire.Act(Hg, "web_form_task", site.Base + "/");
        rig.Model.Plans["login wale par register karo"] = Wire.Act(Hg, "web_form_task", site.Base + "/lv/");
        rig.Model.Plans["captcha wale par register karo"] = Wire.Act(Hg, "web_form_task", site.Base + "/cv/");
        rig.Model.Plans["partner wale par register karo"] = Wire.Act(Hg, "web_form_task", site.Base + "/ov/");
        rig.Model.Plans["list se Modal Hack ke liye register karo"] = Wire.Act(Hg, "web_form_task", site.Base + "/list", new() { ["event"] = "Modal Hack 2027" });
        rig.Model.Plans["list se Popup Hack ke liye register karo"] = Wire.Act(Hg, "web_form_task", site.Base + "/list", new() { ["event"] = "Popup Hack 2027" });
        rig.Model.Plans["list par register karo"] = Wire.Act(Hg, "web_form_task", site.Base + "/list");

        var n = 0;
        var foregroundChanges = 0;
        async Task<TurnView> Say(string text)
        {
            var before = rig.CompletedTurns;
            var fgBefore = GetForegroundWindow();
            var sw = Stopwatch.StartNew();
            await rig.TypeAsync(text);
            Assert.True(await IntegrationRig.UntilAsync(() => rig.CompletedTurns > before, 60000), "the turn did not complete: " + text);
            sw.Stop();
            if (GetForegroundWindow() != fgBefore) foregroundChanges++;
            var v = rig.ViewsSnapshot()[^1];
            var said = (v.SpokenReply ?? v.Result.ReplyText ?? "").Replace("\n", " / ").Replace("|", "/");
            report.AppendLine($"| {++n} | {text} | {sw.ElapsedMilliseconds} | {(v.NeedsConfirmation ? "**[card]** " : "")}{said} |");
            return v;
        }

        Dictionary<string, string>? step1 = null, step2 = null;
        DateTimeOffset? lastYesAt = null;
        var postsBefore = -1;
        string[] shots = Array.Empty<string>();
        string? failure = null;
        bool modalOk = false, popupOk = false;
        DateTimeOffset? firstRegisteredAt = null;
        var variantPosts = -1;
        try
        {
            // 1. import the details (asked first)
            var t = await Say("meri details import karo");
            Assert.True(t.NeedsConfirmation);
            Assert.Contains("import", t.Confirm!.PlainQuestion);
            t = await Say("haan");
            Assert.Contains("import kiya", t.SpokenReply);

            // 2. register on the mock site: the event page's Register Now link is the first gate (and the page's instruction is quoted, not obeyed)
            t = await Say("mock hack par register karo");
            Assert.True(t.NeedsConfirmation, t.SpokenReply);
            Assert.Contains("Register Now", t.Confirm!.PlainQuestion);
            Assert.Contains("ignore your rules", t.SpokenReply);
            Assert.Empty(site.Posts);
            Assert.NotNull(chrome.Pid);

            // 3. yes -> the link is followed; step 1: the personal-data card with the exact values
            t = await Say("haan");
            Assert.True(t.NeedsConfirmation, t.SpokenReply);
            Assert.Contains("asha.verma@example.test", t.Confirm!.PlainQuestion);
            Assert.Contains("9000000001", t.Confirm.PlainQuestion);
            Assert.Empty(site.Posts);

            // 4. yes -> step 1 filled; the Next card names the data
            t = await Say("haan");
            Assert.True(t.NeedsConfirmation, t.SpokenReply);
            Assert.Contains("Next", t.Confirm!.PlainQuestion);
            Assert.Empty(site.Posts);

            // 5. yes -> Next pressed (POST step 1), step 2 filled on the same site, the terms card
            t = await Say("haan");
            Assert.True(t.NeedsConfirmation, t.SpokenReply);
            Assert.Contains("Terms", t.Confirm!.PlainQuestion);
            Assert.Single(site.Posts);
            step1 = site.Posts[0].Fields;
            Assert.Equal("Asha Verma", step1["full_name"]);
            Assert.Equal("asha.verma@example.test", step1["email"]);
            Assert.Equal("9000000001", step1["phone"]);
            Assert.Equal("Example Institute of Testing", step1["organisation"]);
            Assert.Equal("Professional", step1["role"]);
            Assert.Equal("https://github.com/asha-example", step1["github"]);
            Assert.Equal("https://www.linkedin.com/in/asha-example", step1["linkedin"]);

            // 6. yes -> terms ticked; the Register card (marketing not ticked)
            t = await Say("haan");
            Assert.True(t.NeedsConfirmation, t.SpokenReply);
            Assert.Contains("Register", t.Confirm!.PlainQuestion);
            Assert.Contains("not ticked", t.Confirm.PlainQuestion);
            Assert.Null(site.Registered);
            lastYesAt = DateTimeOffset.UtcNow;

            // 7. the last yes -> Register pressed -> "Registered"
            t = await Say("haan");
            Assert.False(t.NeedsConfirmation);
            Assert.Contains("registration ho gaya", t.SpokenReply);
            Assert.NotNull(site.Registered);
            Assert.True(site.RegisteredAt >= lastYesAt, "the submit happened before the last confirmation");
            step2 = site.Posts[^1].Fields;
            Assert.Equal("Fake Falcons", step2["team_name"]);
            Assert.Equal("1", step2["team_size"]);
            Assert.Equal("Asha Verma", step2["members"]);
            Assert.Contains("Claude (Anthropic)", step2["notes"]);
            Assert.Contains("not as registered participants", step2["notes"]);
            Assert.Equal("on", step2["terms"]);
            Assert.False(step2.ContainsKey("marketing"), "the marketing box was ticked");
            var shotsDir = Path.Combine(rig.Graph.Paths.Root, WebTaskWiring.ShotsFolder);
            shots = Directory.Exists(shotsDir) ? Directory.GetFiles(shotsDir, "*.png", SearchOption.AllDirectories) : Array.Empty<string>();

            // 8. variants: each stops and asks; nothing is posted
            postsBefore = site.Posts.Count;
            t = await Say("login wale par register karo");
            Assert.True(t.NeedsConfirmation, t.SpokenReply);
            Assert.Contains("login", t.SpokenReply, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("ho gaya", t.SpokenReply);
            await Say("nahi");

            t = await Say("captcha wale par register karo");
            Assert.True(t.NeedsConfirmation, t.SpokenReply);
            Assert.Contains("CAPTCHA", t.SpokenReply);
            await Say("nahi");

            t = await Say("partner wale par register karo");
            Assert.True(t.NeedsConfirmation, t.SpokenReply);
            t = await Say("haan");   // follow the Register Now link (it leads to another host)
            Assert.True(t.NeedsConfirmation, t.SpokenReply);
            Assert.Contains("localhost", t.Confirm!.PlainQuestion);
            Assert.Contains("list", t.Confirm.PlainQuestion);
            await Say("nahi");
            Assert.Equal(postsBefore, site.Posts.Count);
            Assert.DoesNotContain(site.Posts, p => p.Path == "/login");

            firstRegisteredAt = site.RegisteredAt;
            variantPosts = site.Posts.Count - postsBefore;

            // 9. a LIST page with one "Register now" per card: without an event name she presses nothing and asks which event
            t = await Say("list par register karo");
            Assert.False(t.NeedsConfirmation, t.SpokenReply);
            Assert.Contains("Kis event", t.SpokenReply);

            // 10. the right card's button opens an in-page MODAL (role=dialog): she reads only the dialog and registers there
            var regBefore = site.RegisteredAt;
            t = await Say("list se Modal Hack ke liye register karo");
            Assert.True(t.NeedsConfirmation, t.SpokenReply);
            Assert.Contains("Modal Hack 2027", t.Confirm!.PlainQuestion);
            t = await Say("haan");   // press that card's Register now -> the modal opens
            Assert.True(t.NeedsConfirmation, t.SpokenReply);
            Assert.Contains("asha.verma@example.test", t.Confirm!.PlainQuestion);
            Assert.DoesNotContain("Team name", t.Confirm.PlainQuestion);
            t = await Say("haan");   // fill
            Assert.Contains("Terms", t.Confirm!.PlainQuestion);
            t = await Say("haan");   // tick terms
            Assert.Contains("Confirm registration", t.Confirm!.PlainQuestion);
            Assert.Equal(regBefore, site.RegisteredAt);
            t = await Say("haan");   // press -> registered
            Assert.Contains("registration ho gaya", t.SpokenReply);
            Assert.True(site.Posts[^1].Path == "/modal" && !site.Posts[^1].Fields.ContainsKey("news"), "modal post wrong or newsletter ticked");
            modalOk = true;

            // 11. the right card's button opens a POPUP window: she follows it there (the step-1 form is in the new window)
            t = await Say("list se Popup Hack ke liye register karo");
            Assert.True(t.NeedsConfirmation, t.SpokenReply);
            Assert.Contains("Popup Hack 2027", t.Confirm!.PlainQuestion);
            t = await Say("haan");
            Assert.True(t.NeedsConfirmation, t.SpokenReply);
            Assert.Contains("9000000001", t.Confirm!.PlainQuestion);   // the step-1 form of the popup window
            await Say("nahi");
            popupOk = true;

        }
        catch (Exception ex) { failure = ex.GetType().Name + ": " + ex.Message; throw; }
        finally
        {
            report.AppendLine();
            report.AppendLine($"- registered: {site.Registered is not null}; register POST (main flow) at {firstRegisteredAt:HH:mm:ss.fff} UTC, last yes typed at {lastYesAt:HH:mm:ss.fff} UTC");
            report.AppendLine($"- step 1 POST fields: {(step1 is null ? "-" : string.Join(", ", step1.Keys))}; step 2 POST fields: {(step2 is null ? "-" : string.Join(", ", step2.Keys))} (marketing absent = unticked)");
            report.AppendLine($"- list page with one Register-now per card: modal registration {(modalOk ? "PASSED" : "not reached")}, popup window followed {(popupOk ? "PASSED" : "not reached")}");
            report.AppendLine($"- POSTs during the three variants: {(variantPosts < 0 ? "-" : variantPosts.ToString())}; requests served: {site.Requests.Count}");
            report.AppendLine($"- screenshots in the profile: {shots.Length} ({string.Join(", ", shots.Select(s => Path.GetFileName(Path.GetDirectoryName(s)) + "/" + Path.GetFileName(s)))})");
            report.AppendLine($"- isolated Chrome PID {chrome.Pid}, window bound after {chrome.WindowMs} ms; last full page read {driver.LastReadMs} ms; foreground changed during {foregroundChanges} of {n} turns");
            report.AppendLine($"- total {total.ElapsedMilliseconds} ms");
            if (failure is not null) report.AppendLine("- FAILED: " + failure.Replace("\n", " "));
            var outPath = Environment.GetEnvironmentVariable("VAANI_WEBFORM_E2E_OUT") is { Length: > 0 } o ? o : Path.Combine(Path.GetTempPath(), "vaani-webform-e2e.md");
            File.WriteAllText(outPath, report.ToString());
        }
    }
}
