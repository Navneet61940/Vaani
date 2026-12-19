// Owner 2026-12-15 ("when app open automatically"): the CCTV watch starts by itself with the app when it was on at the last close, through the REAL
// executor: no card for Vaani's own start (its secret token), a card for any other start; stopped by the person ("band karo", cancel, stop
// everything / E-STOP) = off for the next start too; ended because the app closes = stays on; the kill switch refuses the own start.
// Also: the installer stages exactly the models (and hashes) the app pins.
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Native.Camera;
using VAANI.Wiring.Actions;
using VAANI.Wiring.Cctv;
using Xunit;

namespace VAANI.Tests.Cctv;

public sealed class CctvAutoStartTests
{
    private static async Task<bool> Until(Func<bool> c, double s)
    {
        var end = DateTime.UtcNow.AddSeconds(s);
        while (DateTime.UtcNow < end) { if (c()) return true; await Task.Delay(100); }
        return c();
    }

    private static async Task StartByCard(CctvRig r)
    {
        var gate = r.Sandbox["cam1"];
        r.S.Registry.Upsert(new CameraEntry { Id = "cam1", Name = "Gate", Host = "127.0.0.1", Port = gate.Port }, gate.Password);
        var w = await r.Act("cctv_watch", "start");
        Assert.True(w.NeedsConfirmation);   // the first switch-on asks
        await r.Yes();
        Assert.True(await Until(() => r.S.Monitor.Running, 10));
        Assert.True(r.S.WatchState.On);
    }

    [Fact]
    public async Task The_persons_stop_turns_the_watch_off_for_the_next_start()
    {
        await using var r = new CctvRig();
        r.S.ShuttingDown = () => r.Exec.ShuttingDown;
        await StartByCard(r);
        var stop = await r.Act("cctv_watch", "stop");
        Assert.Contains("apne aap shuru nahi", stop.SpokenReply);
        Assert.True(await Until(() => !r.S.Monitor.Running, 10));
        await Task.Delay(300);
        Assert.False(r.S.WatchState.On);
        Assert.Null(CctvWiring.AutoStartTurn(r.S, LanguageCode.Hinglish));
    }

    [Fact]
    public async Task Stop_everything_ends_the_watch_and_it_stays_off()
    {
        await using var r = new CctvRig();
        r.S.ShuttingDown = () => r.Exec.ShuttingDown;
        await StartByCard(r);
        r.Exec.StopLocal(LanguageCode.Hinglish);   // the machine side of stop_all / E-STOP: every work item is cancelled
        Assert.True(await Until(() => !r.S.Monitor.Running, 10));
        Assert.True(await Until(() => !r.S.WatchState.On, 5));
    }

    [Fact]
    public async Task Closing_the_app_keeps_it_on_and_the_next_start_runs_it_by_itself_without_a_card()
    {
        string dir;
        await using (var r = new CctvRig())
        {
            dir = r.Dir;
            r.S.ShuttingDown = () => r.Exec.ShuttingDown;
            await StartByCard(r);
            r.Exec.BeginShutdown();                      // the app closes: the runtime marks the shutdown, then stops the work
            r.Exec.StopLocal(LanguageCode.Hinglish);
            Assert.True(await Until(() => !r.S.Monitor.Running, 10));
            await Task.Delay(300);
            Assert.True(r.S.WatchState.On);
            Assert.True(new CctvWatchState(Path.Combine(r.Dir, "cctv")).On);   // what the next run reads
        }
    }

    [Fact]
    public async Task The_own_start_needs_no_card_but_a_planner_start_with_a_guessed_token_asks()
    {
        await using var r = new CctvRig();
        var gate = r.Sandbox["cam1"];
        r.S.Registry.Upsert(new CameraEntry { Id = "cam1", Name = "Gate", Host = "127.0.0.1", Port = gate.Port }, gate.Password);
        r.S.WatchState.Set(true);   // it was on at the last close
        var guessed = await r.Act("cctv_watch", "start", ("resume", "0123456789ABCDEF01234567"));
        Assert.True(guessed.NeedsConfirmation);
        var turn = CctvWiring.AutoStartTurn(r.S, LanguageCode.Hinglish)!;
        Assert.Equal(TriggerSource.StandingInstruction, turn.Trigger!.Source);
        var o = await r.Exec.ExecuteAsync(turn, "auto", CancellationToken.None);
        Assert.False(o.NeedsConfirmation);
        Assert.Contains("CCTV nigrani chal rahi hai: Gate", o.SpokenReply);
        Assert.True(await Until(() => r.S.Monitor.Running, 10));
        lock (r.Work) Assert.Contains(r.Work, w => w.Title.Contains("CCTV"));
    }

    [Fact]
    public async Task The_kill_switch_refuses_the_own_start()
    {
        await using var r = new CctvRig();
        var gate = r.Sandbox["cam1"];
        r.S.Registry.Upsert(new CameraEntry { Id = "cam1", Name = "Gate", Host = "127.0.0.1", Port = gate.Port }, gate.Password);
        r.S.WatchState.Set(true);
        r.Exec.Permissions.SetKillSwitch(true);
        var o = await r.Exec.ExecuteAsync(CctvWiring.AutoStartTurn(r.S, LanguageCode.Hinglish)!, "auto", CancellationToken.None);
        Assert.False(r.S.Monitor.Running);
        Assert.NotNull(o.ActFailure);
        Assert.Contains("kill switch", CctvText.AutoStartBlocked(LanguageCode.Hinglish));
        r.Exec.Permissions.SetKillSwitch(false);
    }

    [Fact]
    public void Nothing_to_start_when_it_was_off_or_there_are_no_cameras()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vaani-cctvas-" + Guid.NewGuid().ToString("N"));
        try
        {
            var s = CctvWiring.Create(dir, new PlainProtector(), _ => { });
            Assert.Null(CctvWiring.AutoStartTurn(s, LanguageCode.Hinglish));
            s.WatchState.Set(true);
            Assert.Null(CctvWiring.AutoStartTurn(s, LanguageCode.Hinglish));   // no camera
            s.Registry.Upsert(new CameraEntry { Id = "cam1", Name = "Gate", Host = "127.0.0.1" }, "p");
            Assert.NotNull(CctvWiring.AutoStartTurn(s, LanguageCode.Hinglish));
            s.WatchState.Set(false);
            Assert.Null(CctvWiring.AutoStartTurn(s, LanguageCode.Hinglish));
        }
        finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
    }

    [Fact]
    public void The_installer_stages_exactly_the_pinned_models_and_their_licenses()
    {
        var script = File.ReadAllText(Path.Combine(VAANI.Tests.Render.Model.ModelTestPaths.RepoRoot, "installer", "Build-Installer.ps1"));
        foreach (var (file, sha) in VisionModels.Pinned)
            Assert.Contains($"'{file}' = '{sha}'", script);
        foreach (var lic in new[] { "YOLOX_LICENSE.txt", "YUNET_LICENSE.txt", "SFACE_LICENSE.txt" }) Assert.Contains($"'{lic}' = '", script);
        Assert.Contains(@"models\vision", script);
        var md = File.ReadAllText(Path.Combine(VAANI.Tests.Render.Model.ModelTestPaths.RepoRoot, "docs", "MODELS.md"));
        foreach (var sha in VisionModels.Pinned.Values) Assert.Contains(sha, md);
    }
}
