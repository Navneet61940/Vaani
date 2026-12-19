// Vaani integration of the OS atlas (Jarvis contract): the planner sees only a per-sentence shortlist; os_do takes its tier from the ATLAS entry
// (L1 runs, L2 runs and says so, L3 asks every time with the exact command); the NonDestructiveGuard keeps its veto; another OS / GUI / admin is
// explained, never run; troubleshooting asks once, then runs read-only checks and proposes fixes; with no brain the offline rung runs a sure
// read-only match. Everything goes through the REAL TurnExecutor + PermissionManager + audit with a fake process runner (nothing is started).
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.OsAtlas;
using VAANI.Tests.Actions;
using VAANI.Tests.BrainConversation;
using VAANI.Wiring.Actions;
using Xunit;

namespace VAANI.Tests.Atlas;

public class AtlasVaaniIntegrationTests
{
    private static (ExecRig Rig, FakeRunner Runner, OsAtlasService Svc) Rig(OsHost? host = null)
    {
        var runner = new FakeRunner();
        var svc = AtlasFx.Service(AtlasCatalog.Shipped, runner, host);
        return (new ExecRig(OsAtlasHandlers.Create(svc).ToArray()), runner, svc);
    }

    [Fact]
    public async Task A_read_only_atlas_action_runs_at_once_and_is_audited()
    {
        var (rig, runner, _) = Rig();
        var o = await rig.Exec.ExecuteAsync(ExecRig.Act("os_do", "net.ip.show"), "t1", CancellationToken.None);
        Assert.False(o.NeedsConfirmation);
        Assert.Null(o.ActFailure);
        Assert.Contains("Get-NetIPAddress", o.SpokenReply);
        Assert.Single(runner.Plans);
        Assert.Equal(new[] { "authorized", "done" }, rig.Audit.Rows.Where(r => r.Action == "os_do").Select(r => r.Outcome));
        Assert.Equal(PermissionTier.Level1Read, rig.Audit.Rows.First(r => r.Action == "os_do").Tier);
    }

    [Fact]
    public async Task A_reversible_change_runs_at_level_2_and_says_what_it_did()
    {
        var (rig, runner, _) = Rig();
        var o = await rig.Exec.ExecuteAsync(ExecRig.Act("os_do", "net.ip.renew", LanguageCode.English), "t1", CancellationToken.None);
        Assert.False(o.NeedsConfirmation);
        Assert.Contains("ipconfig /renew", o.SpokenReply);
        Assert.Equal(PermissionTier.Level2Assist, rig.Audit.Rows.First(r => r.Action == "os_do").Tier);
        Assert.Single(runner.Plans);
    }

    [Theory]
    [InlineData(LanguageCode.English, "I would run: Stop-Process -Id 4242.")]
    [InlineData(LanguageCode.Hindi, "मैं यह चलाऊँगी: Stop-Process -Id 4242।")]
    [InlineData(LanguageCode.Hinglish, "Main yeh chalaungi: Stop-Process -Id 4242.")]
    public async Task A_serious_action_asks_with_the_exact_command_and_runs_only_after_yes(LanguageCode lang, string start)
    {
        var (rig, runner, _) = Rig();
        var held = await rig.Exec.ExecuteAsync(ExecRig.Act("os_do", "proc.kill", lang, ("pid", "4242")), "t1", CancellationToken.None);
        Assert.True(held.NeedsConfirmation);
        Assert.StartsWith(start, held.SpokenReply);
        Assert.EndsWith("?", held.SpokenReply);
        Assert.Empty(runner.Plans);
        Assert.Contains(rig.Audit.Rows, r => r.Outcome == "held_for_yes" && r.Tier == PermissionTier.Level3Execute);
        rig.Confirm.Enqueue(ExecRig.Yes());
        var done = await rig.Exec.TryResolvePendingAsync("haan", CancellationToken.None);
        Assert.True(done.Handled);
        Assert.Null(done.Outcome!.ActFailure);
        Assert.Contains("Stop-Process -Id 4242", Assert.Single(runner.Plans).Script);   // an int is validated, then written as digits
    }

    [Fact]
    public async Task A_no_means_nothing_runs()
    {
        var (rig, runner, _) = Rig();
        await rig.Exec.ExecuteAsync(ExecRig.Act("os_do", "proc.kill", LanguageCode.English, ("pid", "4242")), "t1", CancellationToken.None);
        rig.Confirm.Enqueue(ExecRig.No);
        await rig.Exec.TryResolvePendingAsync("no", CancellationToken.None);
        Assert.Empty(runner.Plans);
    }

    [Theory]
    [InlineData("power.restart")]
    [InlineData("power.shutdown")]
    [InlineData("disk.temp.clean")]
    public async Task The_non_destructive_guard_keeps_its_veto_over_atlas_commands(string id)
    {
        // FX 2026-12-14 (owner decision A): the old assertion (refused even after a yes) encoded the decision the owner changed. Now the guard's veto over
        // a FIXED L3 atlas command becomes "ask first with the exact command": nothing runs on the first turn, it runs only after the explicit yes
        // (see VAANI.Tests.Fx.FxAtlasDecisionTests for the yes / no / grant / kill-switch / free-text cases).
        var (rig, runner, _) = Rig();
        var o = await rig.Exec.ExecuteAsync(ExecRig.Act("os_do", id, LanguageCode.English), "t1", CancellationToken.None);
        Assert.True(o.NeedsConfirmation);
        Assert.Empty(runner.Plans);
        Assert.Contains(rig.Audit.Rows, r => r.Action == "os_do" && r.Outcome == "held_for_yes");
        Assert.DoesNotContain(rig.Audit.Rows, r => r.Action == "os_do" && r.Outcome is "authorized" or "done");
    }

    [Fact]
    public async Task An_admin_action_is_explained_never_elevated()
    {
        var (rig, runner, _) = Rig();
        var o = await rig.Exec.ExecuteAsync(ExecRig.Act("os_do", "net.dns.flush", LanguageCode.Hinglish), "t1", CancellationToken.None);
        Assert.NotNull(o.ActFailure);
        Assert.Contains("admin", o.SpokenReply);
        Assert.Contains("Clear-DnsClientCache", o.SpokenReply);
        Assert.Empty(runner.Plans);
    }

    [Fact]
    public async Task On_a_reference_only_host_everything_is_explained_not_run()
    {
        var (rig, runner, _) = Rig(new OsHost("macos", "15", 0, false, "reference only"));
        var o = await rig.Exec.ExecuteAsync(ExecRig.Act("os_do", "net.wifi.list", LanguageCode.English), "t1", CancellationToken.None);
        Assert.Contains("system_profiler", o.SpokenReply);
        Assert.Empty(runner.Plans);
    }

    [Theory]
    [InlineData("host", "1.1.1.1; rm -rf /")]
    [InlineData("host", "1.1.1.1 && del /s C:\\")]
    [InlineData("host", "$(calc)")]
    [InlineData("extra", "x")]
    public async Task Injected_or_unknown_args_never_reach_a_process(string key, string value)
    {
        var (rig, runner, _) = Rig();
        var o = await rig.Exec.ExecuteAsync(ExecRig.Act("os_do", "net.ping", LanguageCode.English, (key, value)), "t1", CancellationToken.None);
        Assert.NotNull(o.ActFailure);
        Assert.Empty(runner.Plans);
    }

    [Fact]
    public async Task An_unknown_id_is_refused_honestly()
    {
        var (rig, runner, _) = Rig();
        var o = await rig.Exec.ExecuteAsync(ExecRig.Act("os_do", "disk.wipe.everything", LanguageCode.English), "t1", CancellationToken.None);
        Assert.Contains("not in my OS list", o.SpokenReply);
        Assert.Empty(runner.Plans);
    }

    [Theory]
    [InlineData("list wifi networks", "macos", "system_profiler")]
    [InlineData("ping a website", "ios", "not possible on ios")]
    [InlineData("show my ip address", "android", "adb shell ip addr")]
    [InlineData("मेरा आईपी एड्रेस दिखाओ", "ubuntu", "ip -brief address show")]
    public async Task How_to_questions_are_explained_for_any_os_without_running_anything(string question, string os, string expected)
    {
        var (rig, runner, _) = Rig();
        var o = await rig.Exec.ExecuteAsync(ExecRig.Act("os_find", question, LanguageCode.English, ("os", os)), "t1", CancellationToken.None);
        Assert.Contains(expected, o.SpokenReply);
        Assert.Empty(runner.Plans);
    }

    [Fact]
    public async Task Troubleshooting_asks_once_runs_only_read_only_checks_and_proposes_fixes()
    {
        var (rig, runner, _) = Rig();
        var held = await rig.Exec.ExecuteAsync(ExecRig.Act("os_troubleshoot", "internet nahi chal raha"), "t1", CancellationToken.None);
        Assert.True(held.NeedsConfirmation);
        Assert.Contains("read-only", held.SpokenReply);
        Assert.Empty(runner.Plans);
        rig.Confirm.Enqueue(ExecRig.Yes());
        var done = await rig.Exec.TryResolvePendingAsync("haan", CancellationToken.None);
        var text = done.Outcome!.SpokenReply!;
        Assert.Contains("1. ", text);
        Assert.Contains("net.ip.renew", text);
        Assert.Equal(7, runner.Plans.Count);   // the seven read-only diagnose steps of pb.no_internet
        Assert.All(runner.Plans, p => Assert.Equal(AtlasRisk.L1, AtlasCatalog.Shipped.Get(p.ActionId)!.For("windows11")!.Risk));

        // the second run in the same session does not ask again
        var again = await rig.Exec.ExecuteAsync(ExecRig.Act("os_troubleshoot", "pb.no_sound"), "t2", CancellationToken.None);
        Assert.False(again.NeedsConfirmation);
        Assert.DoesNotContain(runner.Plans, p => p.ActionId == "audio.volume.get");   // an api step is explained, not run
    }

    [Fact]
    public void The_atlas_actions_are_contextual_catalogue_entries_and_not_in_the_system_prompt()
    {
        foreach (var n in new[] { "os_find", "os_do", "os_troubleshoot" })
        {
            var s = ActionCatalog.Find(n);
            Assert.NotNull(s);
            Assert.Contains(s, ActionCatalog.Contextual);
            Assert.DoesNotContain(s, ActionCatalog.All);
            Assert.Equal(PermissionTier.Level1Read, s!.Tier);
            var r = new ActionRequest(n, "net.ip.show", new Dictionary<string, string>());
            var lines = new[] { LanguageCode.English, LanguageCode.Hindi, LanguageCode.Hinglish }.Select(l => s.Confirm(r, l)).ToList();
            Assert.All(lines, l => Assert.EndsWith("?", l));
            Assert.Equal(3, lines.Distinct().Count());
            Assert.All(lines, l => Assert.Equal(0, FeminineVoiceGuard.CountMasculineFirstPerson(l)));
        }
        Assert.DoesNotContain("os_do", ConversationPrompt.System);
        Assert.True(ActionCatalog.Find("os_do")!.RisesPerRequest);
        Assert.True(ActionCatalog.Find("os_troubleshoot")!.RisesPerRequest);
    }

    [Fact]
    public void Every_atlas_handler_matches_its_catalogue_entry()
    {
        foreach (var h in OsAtlasHandlers.Create(null))
        {
            var s = ActionCatalog.Find(h.Name)!;
            Assert.Equal(s.Tier, h.Tier);
            Assert.Equal(s.RisesPerRequest, h is IRequestRiskHandler);
        }
    }

    [Fact]
    public void The_catalogue_check_accepts_atlas_args_by_name_shape_only()
    {
        Assert.True(ActionCatalog.Check(new ActionRequest("os_do", "net.ping", new Dictionary<string, string> { ["host"] = "1.1.1.1" })).Ok);
        Assert.Equal(ActionCheckCode.UnknownArg, ActionCatalog.Check(new ActionRequest("os_do", "net.ping", new Dictionary<string, string> { ["bad key!"] = "x" })).Code);
        Assert.Equal(ActionCheckCode.MissingTarget, ActionCatalog.Check(new ActionRequest("os_do", "", new Dictionary<string, string>())).Code);
        Assert.Equal(ActionCheckCode.UnknownArg, ActionCatalog.Check(new ActionRequest("os_find", "x", new Dictionary<string, string> { ["host"] = "y" })).Code);
    }

    [Fact]
    public void The_turn_prompt_carries_the_shortlist_only_when_there_is_one()
    {
        var svc = AtlasFx.Service(AtlasCatalog.Shipped);
        var list = svc.Shortlist("internet nahi chal raha");
        Assert.Contains("pb.no_internet", list);
        Assert.True(list.Length <= OsAtlasService.ShortlistMaxChars);
        var with = ConversationPrompt.BuildUserPrompt("internet nahi chal raha", Kit.Ctx() with { OsAtlasShortlist = list });
        Assert.Contains(ConversationPrompt.AtlasShortlistHeader, with);
        Assert.Contains("pb.no_internet", with);
        var without = ConversationPrompt.BuildUserPrompt("hello", Kit.Ctx());
        Assert.DoesNotContain("os_do", without);
        Assert.Equal("", svc.Shortlist("qwxz plorf"));
    }

    [Theory]
    [InlineData("internet nahi chal raha")]
    [InlineData("मेरा आईपी एड्रेस दिखाओ")]
    [InlineData("which program is using the most cpu and memory and how much disk space is free and is my wifi connected")]
    public void The_shortlist_never_exceeds_600_characters(string sentence) =>
        Assert.True(AtlasFx.Service(AtlasCatalog.Shipped).Shortlist(sentence, 8).Length <= 600);

    [Fact]
    public async Task The_engine_fills_the_shortlist_into_the_planner_context()
    {
        ConversationContext? seen = null;
        var planner = new ScriptedPlanner((_, ctx, _) => { seen = ctx; return Task.FromResult(new PlannerResult(null, PlannerErrors.NoModel)); });
        var engine = new ConversationEngine(planner, new ListTriggerLog()) { AtlasShortlist = t => "net.ip.show() - show this device's IP addresses" };
        await engine.TurnAsync("what is my ip address right now please", Kit.Ctx());
        Assert.Equal("net.ip.show() - show this device's IP addresses", seen!.OsAtlasShortlist);
    }

    [Fact]
    public async Task With_no_brain_the_offline_rung_turns_a_sure_read_only_match_into_os_do()
    {
        var svc = AtlasFx.Service(AtlasCatalog.Shipped);
        var log = new ListTriggerLog();
        var engine = new ConversationEngine(new ScriptedPlanner((_, _, _) => Task.FromResult(new PlannerResult(null, PlannerErrors.NoModel))), log)
        {
            AtlasReflex = t => VAANI.Wiring.Atlas.OsAtlasWiring.Reflex(svc, t),
        };
        var r = await engine.TurnAsync("mera ip address dikhao", Kit.Ctx(LanguageCode.Hinglish));
        Assert.Equal(TurnKind.Act, r.Kind);
        Assert.Equal("os_do", r.Action!.Action);
        Assert.Equal("net.ip.show", r.Action.Target);
        Assert.Single(log.Entries);

        // a serious or ambiguous sentence is not run by the offline rung
        var serious = await engine.TurnAsync("computer band karo", Kit.Ctx(LanguageCode.Hinglish));
        Assert.NotEqual(TurnKind.Act, serious.Kind);
    }

    [Fact]
    public async Task The_offline_rung_never_acts_on_a_cancelled_turn()
    {
        var engine = new ConversationEngine(new ScriptedPlanner((_, _, _) => Task.FromResult(new PlannerResult(null, PlannerErrors.Cancelled))), new ListTriggerLog())
        {
            AtlasReflex = _ => new ActionRequest("os_do", "net.ip.show", new Dictionary<string, string>()),
        };
        var r = await engine.TurnAsync("mera ip address dikhao", Kit.Ctx());
        Assert.NotEqual(TurnKind.Act, r.Kind);
    }

    [Fact]
    public void The_reflex_refuses_on_a_reference_only_host_and_for_actions_with_required_args()
    {
        var mac = AtlasFx.Service(AtlasCatalog.Shipped, host: new OsHost("macos", "15", 0, false, "ref"));
        Assert.Null(mac.Reflex("mera ip address dikhao"));
        var win = AtlasFx.Service(AtlasCatalog.Shipped);
        Assert.Null(win.Reflex("ping karke dekho"));          // needs a host
        Assert.NotNull(win.Reflex("mera ip address dikhao"));
    }

    [Theory]
    [InlineData("कृपया मेरे नोट्स अभी खोलो")]     // one shared verb ("खोलो") once picked the reliability monitor (full-suite regression, fixed)
    [InlineData("please open my notes now")]
    [InlineData("mujhe meri notes dikhao, jaldi karo")]
    [InlineData("reliability monitor kholo")]       // opens a window: never from the offline rung
    public void The_offline_reflex_never_fires_on_one_shared_word_or_a_window_opener(string sentence) =>
        Assert.Null(AtlasFx.Service(AtlasCatalog.Shipped).Reflex(sentence));

    [Fact]
    public async Task No_secret_reaches_the_spoken_reply_or_the_audit()
    {
        var runner = new FakeRunner { Answer = _ => new ProcessOutcome(0, "Profile : Home\n    Key Content : MyWifiPass99\n", "", false, false, false, 1) };
        var svc = AtlasFx.Service(AtlasCatalog.Shipped, runner);
        var rig = new ExecRig(OsAtlasHandlers.Create(svc).ToArray());
        var o = await rig.Exec.ExecuteAsync(ExecRig.Act("os_do", "net.wifi.status", LanguageCode.English), "t1", CancellationToken.None);
        Assert.DoesNotContain("MyWifiPass99", o.SpokenReply);
        Assert.DoesNotContain(rig.Audit.Rows, r => (r.Extra ?? "").Contains("MyWifiPass99") || (r.Why ?? "").Contains("MyWifiPass99"));
    }

    [Fact]
    public async Task The_health_probe_reports_counts_and_green_for_a_clean_base()
    {
        var probe = new VAANI.Wiring.Atlas.OsAtlasHealthProbe(AtlasFx.Service(AtlasCatalog.Shipped));
        var r = await probe.RunAsync(new VAANI.Diagnostics.ProbeContext(TimeSpan.FromSeconds(5), false), CancellationToken.None);
        Assert.Equal(VAANI.Diagnostics.HealthStatus.Green, r.Health.Single().Status);
        Assert.Equal("health.osatlas.title", r.Health.Single().TitleKey);
        Assert.Equal(AtlasCatalog.Shipped.Actions.Count, (int)r.Data["shipped_actions"]!);
    }

    [Fact]
    public void The_windows_help_probe_passes_the_name_as_data_only()
    {
        var p = VAANI.Wiring.Atlas.WindowsHelpProbe.Plan("Get-NetNeighbor").Plan!;
        Assert.Equal("Get-NetNeighbor", p.Environment["VAANI_ARG_NAME"]);
        Assert.DoesNotContain("Get-NetNeighbor", p.Script);
        Assert.False(VAANI.Wiring.Atlas.WindowsHelpProbe.Plan("Get-X; calc").Ok);
    }

    [Theory]
    [InlineData("off", false)]
    [InlineData("on", true)]
    [InlineData(null, null)]
    [InlineData("maybe", null)]
    public void The_learning_switch_is_parsed_strictly(string? v, bool? expected) => Assert.Equal(expected, VAANI.Wiring.Atlas.OsAtlasWiring.ParseOn(v));
}
