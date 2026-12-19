// Owner 2026-12-15 (CCTV + camera): the actions through the REAL TurnExecutor + PermissionManager + guard against EMULATED Hikvision cameras:
// add (card, one login, DPAPI) -> list -> test -> snapshot -> watch (card, work item) -> a person comes -> the alert -> status / who came -> stop ->
// remove (card). Missing password = Vaani asks and keeps the rest; the password never appears in any reply, card, audit row or file. The planner's
// offered-action line, the catalogue entries and camera_capture (fake camera, the honest no-camera answer of this PC, the read path).
using System.Collections.Concurrent;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Native.Camera;
using VAANI.Security;
using VAANI.Tests.Actions;
using VAANI.Wiring;
using VAANI.Wiring.Actions;
using VAANI.Wiring.Cctv;
using VAANI.Wiring.Documents;
using Xunit;

namespace VAANI.Tests.Cctv;

internal sealed class CctvRig : IAsyncDisposable
{
    public readonly string Dir = Path.Combine(Path.GetTempPath(), "vaani-cctvh-" + Guid.NewGuid().ToString("N"));
    public readonly HikvisionSandbox Sandbox = HikvisionSandbox.Start(heartbeat: TimeSpan.FromSeconds(1));
    public readonly CctvServices S;
    public readonly ConcurrentQueue<(string Screen, string Spoken)> Alerts = new();
    public readonly ListAudit Audit = new();
    public readonly Queue<string> Confirm = new();
    public readonly List<ConfirmRequest> Cards = new();
    public readonly List<WorkItemView> Work = new();
    public readonly TurnExecutor Exec;

    public CctvRig(Func<IReadOnlyList<string?>>? modelFolders = null)
    {
        Directory.CreateDirectory(Dir);
        S = CctvWiring.Create(Dir, new VAANI.Wiring.Secrets.DpapiSecretProtector(), e =>
        {
            if (CctvWiring.AlertText(e, LanguageCode.Hinglish) is { } t) Alerts.Enqueue(t);
        }, null, WatchRig.Fast, modelFolders ?? (() => Array.Empty<string?>()));
        Exec = new TurnExecutor(new ActionPorts(CctvWiring.Handlers(S), null, null, null, null), new PermissionManager(new NonDestructiveGuard()),
            (_, _) => Task.FromResult(Confirm.Count > 0 ? Confirm.Dequeue() : "")) { Audit = Audit };
        Exec.ConfirmRequested += c => Cards.Add(c);
        Exec.WorkChanged += w => { lock (Work) Work.Add(w); };
    }

    public Task<ExecutionOutcome> Act(string action, string target = "", params (string K, string V)[] args) =>
        Exec.ExecuteAsync(ExecRig.Act(action, target, LanguageCode.Hinglish, args), "t" + Guid.NewGuid().ToString("N")[..6], CancellationToken.None);

    public async Task<ExecutionOutcome> Yes()
    {
        Confirm.Enqueue(ExecRig.Yes());
        var r = await Exec.TryResolvePendingAsync("haan", default);
        Assert.True(r.Handled);
        return r.Outcome!;
    }

    public async ValueTask DisposeAsync()
    {
        S.Monitor.Stop();
        await Task.Delay(300);
        await Exec.DisposeAsync();
        await Sandbox.DisposeAsync();
        try { Directory.Delete(Dir, true); } catch (Exception) { }
    }
}

public sealed class CctvHandlerTests
{
    private static async Task<bool> Until(Func<bool> c, double s)
    {
        var end = DateTime.UtcNow.AddSeconds(s);
        while (DateTime.UtcNow < end) { if (c()) return true; await Task.Delay(100); }
        return c();
    }

    [Fact]
    public async Task Add_list_snapshot_watch_alert_status_stop_remove_end_to_end_and_the_password_is_never_shown()
    {
        await using var r = new CctvRig();
        var gate = r.Sandbox["cam1"];
        var pw = gate.Password;
        var said = new List<string>();

        // add: ONE card (Level 3) naming the camera, no password in it; nothing stored before the yes
        var o = await r.Act("cctv_add", "Gate", ("host", "127.0.0.1"), ("port", gate.Port.ToString()), ("user", "admin"), ("password", pw));
        Assert.True(o.NeedsConfirmation);
        Assert.Contains("Gate", o.Confirm!.PlainQuestion);
        Assert.DoesNotContain(pw, o.Confirm.PlainQuestion);
        Assert.Empty(r.S.Registry.All);
        var y = await r.Yes();
        said.Add(y.SpokenReply ?? "");
        Assert.Contains("add kar diya", y.SpokenReply);
        Assert.Contains("DS-2CD2386G2", y.SpokenReply);
        Assert.Single(r.S.Registry.All);
        Assert.Equal(0, gate.FailedLogins);

        // list / test / snapshot run at once
        var list = await r.Act("cctv_list");
        said.Add(list.SpokenReply!);
        Assert.Contains("Gate", list.SpokenReply);
        Assert.False(list.NeedsConfirmation);
        var test = await r.Act("cctv_test", "gate");
        said.Add(test.SpokenReply!);
        Assert.Contains("login theek", test.SpokenReply);
        var snap = await r.Act("cctv_snapshot", "gate");
        said.Add(snap.SpokenReply!);
        Assert.Contains("picture li", snap.SpokenReply);
        Assert.Contains("khaali scene", snap.SpokenReply);   // no baseline yet: no claim about people
        var snapFile = Directory.GetFiles(Path.Combine(r.S.Dir, "snapshots"), "snap-*.jpg").SingleOrDefault();
        Assert.Contains(snapFile!, snap.SpokenReply);

        // watch: a card, then a work item
        var w = await r.Act("cctv_watch", "start");
        Assert.True(w.NeedsConfirmation);
        Assert.Contains("nazar", w.Confirm!.PlainQuestion);
        var wy = await r.Yes();
        said.Add(wy.SpokenReply ?? "");
        Assert.True(await Until(() => r.S.Monitor.Running && r.S.Monitor.Status().Any(s => s.Status == "online"), 15));
        lock (r.Work) Assert.Contains(r.Work, x => x.Title.Contains("CCTV"));

        // someone comes: ONE alert, spoken short, the chat line carries the photo
        gate.Enter("person", walkMs: 800, dwellMs: 2500);
        Assert.True(await Until(() => !r.Alerts.IsEmpty, 10), "no alert");
        var alert = r.Alerts.First();
        Assert.Contains("Gate par koi aaya hai", alert.Screen);
        Assert.DoesNotContain("Photo", alert.Screen);   // owner 2026-12-15: no picture is kept, none is named
        Assert.DoesNotContain(".jpg", alert.Screen);
        Assert.DoesNotContain("Photo", alert.Spoken);
        Assert.Contains("koi aaya hai", alert.Spoken);
        Assert.True(await Until(() => r.S.Monitor.Log.Read(DateTimeOffset.UtcNow.AddHours(-1)).Any(e => e.Kind == CctvEventKind.VisitEnded), 15));
        Assert.Single(r.Alerts);
        // the only picture on disk is the one the person asked for (cctv_snapshot)
        Assert.Equal(new[] { snapFile }, Directory.GetFiles(r.S.Dir, "*.jpg", SearchOption.AllDirectories));

        // who came
        var st = await r.Act("cctv_status");
        said.Add(st.SpokenReply!);
        Assert.Contains("Nigrani chalu", st.SpokenReply);
        Assert.Contains("1 baar koi aaya", st.SpokenReply);
        Assert.Contains("ruke", st.SpokenReply);

        // stop: never asks
        var stop = await r.Act("cctv_watch", "stop");
        Assert.False(stop.NeedsConfirmation);
        said.Add(stop.SpokenReply!);
        Assert.True(await Until(() => !r.S.Monitor.Running, 10));
        var st2 = await r.Act("cctv_status");
        Assert.Contains("Nigrani band", st2.SpokenReply);

        // remove: a card, then the camera and its stored login are gone
        var rm = await r.Act("cctv_remove", "gate");
        Assert.True(rm.NeedsConfirmation);
        Assert.Contains("Gate", rm.Confirm!.PlainQuestion);
        var rmy = await r.Yes();
        said.Add(rmy.SpokenReply ?? "");
        Assert.Contains("hata diya", rmy.SpokenReply);
        Assert.Empty(r.S.Registry.All);

        // the password is nowhere: replies, cards, audit, files
        foreach (var s in said) Assert.DoesNotContain(pw, s);
        foreach (var c in r.Cards) { Assert.DoesNotContain(pw, c.PlainQuestion); Assert.DoesNotContain(pw, c.ActionSummary); }
        foreach (var row in r.Audit.Rows) Assert.DoesNotContain(pw, VAANI.Wiring.Persistence.HashChainActionAudit.Detail(row));
        foreach (var f in Directory.GetFiles(r.Dir, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".jpg"))) Assert.DoesNotContain(pw, File.ReadAllText(f));
        foreach (var s in said.Concat(r.Alerts.Select(a => a.Screen + a.Spoken))) Assert.Equal(0, FeminineVoiceGuard.CountMasculineFirstPerson(s));
        Assert.NotNull(snapFile);
        Assert.True(File.Exists(snapFile));
    }

    [Fact]
    public async Task Without_a_password_Vaani_asks_for_it_keeps_the_rest_and_the_next_answer_completes_the_camera()
    {
        await using var r = new CctvRig();
        var cam = r.Sandbox["cam2"];
        var o = await r.Act("cctv_add", "Parking", ("host", "127.0.0.1"), ("port", cam.Port.ToString()));
        Assert.False(o.NeedsConfirmation);   // nothing is stored, so no card: she asks
        Assert.Contains("password kya hai", o.SpokenReply);
        Assert.Empty(r.S.Registry.All);
        Assert.NotNull(r.S.Drafts.Current);
        // the turn's note offers to complete it
        var hint = CctvWiring.Hint("password hai " + cam.Password, r.S, new CameraSentences());
        Assert.Contains("cctv_add target \"Parking\"", hint);
        var o2 = await r.Act("cctv_add", "Parking", ("password", cam.Password));
        Assert.True(o2.NeedsConfirmation);
        Assert.Contains(cam.Port.ToString(), o2.Confirm!.PlainQuestion);
        var y = await r.Yes();
        Assert.Contains("add kar diya", y.SpokenReply);
        Assert.Equal(cam.Port, r.S.Registry.All.Single().Port);
        Assert.Null(r.S.Drafts.Current);
    }

    [Fact]
    public async Task A_wrong_password_is_ONE_login_nothing_is_stored_and_she_says_why()
    {
        await using var r = new CctvRig();
        var cam = r.Sandbox["cam1"];
        await r.Act("cctv_add", "Gate", ("host", "127.0.0.1"), ("port", cam.Port.ToString()), ("password", "galat-password"));
        var y = await r.Yes();
        Assert.Contains("login mana kiya", y.SpokenReply);
        Assert.Contains("sirf ek baar", y.SpokenReply);
        Assert.DoesNotContain("galat-password", y.SpokenReply);
        Assert.Empty(r.S.Registry.All);
        Assert.Equal(1, cam.FailedLogins);
    }

    [Fact]
    public async Task A_public_address_is_refused_before_any_login()
    {
        await using var r = new CctvRig();
        await r.Act("cctv_add", "Office", ("host", "8.8.8.8"), ("password", "x"));
        var y = await r.Yes();
        Assert.Contains("not an address on this network", y.SpokenReply);
        Assert.Empty(r.S.Registry.All);
    }

    [Fact]
    public async Task Actions_without_cameras_say_how_to_add_one()
    {
        await using var r = new CctvRig();
        foreach (var a in new[] { "cctv_list", "cctv_status" })
            Assert.Contains("add nahi hai", (await r.Act(a)).SpokenReply);
        var w = await r.Act("cctv_watch", "start");
        Assert.False(w.NeedsConfirmation);
        Assert.Contains("add nahi hai", w.SpokenReply);
        Assert.Contains("add nahi hai", (await r.Act("cctv_snapshot", "kitchen")).SpokenReply);
    }

    [Fact]
    public void The_note_offers_the_camera_actions_only_for_camera_sentences_and_names_the_cameras()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vaani-cctvn-" + Guid.NewGuid().ToString("N"));
        try
        {
            var s = CctvWiring.Create(dir, new PlainProtector(), _ => { });
            var cam = new CameraSentences();
            Assert.Null(CctvWiring.Hint("aaj mausam kaisa hai", s, cam));
            Assert.Null(CctvWiring.Hint("kaun aaya tha?", s, cam));   // no camera yet: "who came" is not about CCTV
            var h = CctvWiring.Hint("CCTV camera add karo naam Gate IP 192.168.1.64 password abc", s, cam)!;
            Assert.StartsWith(ConversationPrompt.ActionLinePrefix, h);
            Assert.Contains("cctv_add", h);
            Assert.Contains("camera_capture", h);
            Assert.Contains("none yet", h);
            s.Registry.Upsert(new CameraEntry { Id = "cam1", Name = "Main Gate", Host = "192.168.1.64" }, "p");
            var who = CctvWiring.Hint("aaj kaun aaya tha?", s, cam)!;
            Assert.Contains("cctv_status", who);
            Assert.Contains("\"Main Gate\"", who);
            Assert.NotNull(CctvWiring.Hint("main gate ki photo dikhao", s, cam));
            Assert.NotNull(CctvWiring.Hint("कैमरे से फ़ोटो लो", s, cam));
            // the offered actions fit their budget with room for another offer
            var lines = ConversationPrompt.HintLines(ConversationContext.Empty with { TurnHints = h });
            Assert.Contains("cctv_watch target start|stop", lines);
            Assert.True(h.Length < ConversationPrompt.TurnActionsMax - 250, h.Length.ToString());
        }
        finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
    }

    [Fact]
    public void The_catalogue_entries_are_contextual_with_their_handler_tiers()
    {
        var handlers = CctvWiring.Handlers(null).Append(new CameraCaptureHandler(null)).ToList();
        foreach (var h in handlers)
        {
            var spec = ActionCatalog.Find(h.Name);
            Assert.NotNull(spec);
            Assert.Contains(spec, ActionCatalog.Contextual);
            Assert.DoesNotContain(spec, ActionCatalog.All);
            Assert.Equal(spec!.Tier, h.Tier);
        }
        Assert.True(ActionCatalog.Find("cctv_add")!.RisesPerRequest);
        Assert.True(ActionCatalog.Find("cctv_watch")!.RisesPerRequest);
        Assert.Equal(PermissionTier.Level1Read, ActionCatalog.Find("cctv_status")!.Tier);
        Assert.Equal(PermissionTier.Level2Assist, ActionCatalog.Find("camera_capture")!.Tier);
        Assert.True(ActionCatalog.Check(new ActionRequest("cctv_add", "Gate", new Dictionary<string, string> { ["host"] = "192.168.1.64", ["password"] = "x", ["port"] = "80", ["channel"] = "1" })).Ok);
        Assert.False(ActionCatalog.Check(new ActionRequest("cctv_add", "Gate", new Dictionary<string, string> { ["port"] = "99999" })).Ok);
    }

    // ------------------------------------------------------------ camera_capture

    private sealed class FakeCamera(LocalCameraShot? fail = null) : ILocalCamera
    {
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(new[] { "Test Cam" });
        public async Task<LocalCameraShot> CaptureAsync(string folder, string? preferredName, CancellationToken ct)
        {
            if (fail is not null) return fail;
            Directory.CreateDirectory(folder);
            var p = Path.Combine(folder, "photo-test.jpg");
            var rgb = new byte[64 * 48 * 3];
            Array.Fill(rgb, (byte)200);
            await File.WriteAllBytesAsync(p, await ImageCodec.EncodeJpegAsync(rgb, 64, 48), ct);
            return new LocalCameraShot(LocalCameraProblem.None, p, "Test Cam", new FileInfo(p).Length, null);
        }
    }

    [Fact]
    public async Task Camera_capture_takes_a_photo_at_once_and_says_where_it_is()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vaani-camcap-" + Guid.NewGuid().ToString("N"));
        try
        {
            var h = new CameraCaptureHandler(new CameraCaptureServices { Camera = new FakeCamera(), WorkRoot = dir });
            var exec = new TurnExecutor(new ActionPorts(new IActionHandler[] { h }, null, null, null, null), new PermissionManager(new NonDestructiveGuard()), (_, _) => Task.FromResult(""));
            var o = await exec.ExecuteAsync(ExecRig.Act("camera_capture"), "t1", default);
            Assert.False(o.NeedsConfirmation);
            Assert.Contains("photo li", o.SpokenReply);
            Assert.NotNull(h.LastPhoto);
            Assert.StartsWith(Path.Combine(dir, "camera"), h.LastPhoto);
            Assert.True(File.Exists(h.LastPhoto));
        }
        finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
    }

    [Fact]
    public async Task Camera_capture_with_a_question_reads_the_text_in_the_photo_and_answers_through_the_document_reader()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vaani-camread-" + Guid.NewGuid().ToString("N"));
        try
        {
            var asked = new List<ModelRequest>();
            var opts = new DocumentReadOptions
            {
                RetryDelays = new[] { TimeSpan.Zero }, PauseWait = _ => Task.CompletedTask, CommitFreeGb = () => null,
                Hooks = new VAANI.Storage.DocumentHooks((_, _) => Task.FromResult<string?>("RECIPES: Poha - poha, onion, peanuts. Upma - rava, mustard."), null),
            };
            var h = new CameraCaptureHandler(new CameraCaptureServices
            {
                Camera = new FakeCamera(), WorkRoot = dir, ReadOptions = opts,
                Model = (r, _) => { lock (asked) asked.Add(r); return Task.FromResult("Best: Poha (poha, onion, peanuts)."); },
                LastSentence = () => "camera se yeh recipe list padho aur best recipe batao",
            });
            var exec = new TurnExecutor(new ActionPorts(new IActionHandler[] { h }, null, null, null, null), new PermissionManager(new NonDestructiveGuard()), (_, _) => Task.FromResult(""));
            var done = new TaskCompletionSource<WorkItemView>();
            exec.WorkChanged += w => { if (w.State is WorkItemState.Done or WorkItemState.Failed) done.TrySetResult(w); };
            var o = await exec.ExecuteAsync(ExecRig.Act("camera_capture", "", LanguageCode.Hinglish, ("question", "best recipe")), "t1", default);
            Assert.Contains("padh kar jawab", o.SpokenReply);
            var w = await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(WorkItemState.Done, w.State);
            Assert.Contains("Poha", w.Result);
            Assert.Contains(asked, r => r.Prompt.Contains("RECIPES") && r.Prompt.Contains("best recipe batao"));
        }
        finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
    }

    [Theory]
    [InlineData(LocalCameraProblem.NoCamera, "koi camera nahi")]
    [InlineData(LocalCameraProblem.AccessDenied, "Privacy & security > Camera")]
    [InlineData(LocalCameraProblem.Busy, "kisi aur app")]
    public async Task Camera_problems_are_said_honestly(LocalCameraProblem p, string words)
    {
        var h = new CameraCaptureHandler(new CameraCaptureServices { Camera = new FakeCamera(new LocalCameraShot(p, null, "Cam", 0, "detail")), WorkRoot = Path.GetTempPath() });
        var r = await h.RunAsync(new ActionRequest("camera_capture", "", new Dictionary<string, string>()), false, LanguageCode.Hinglish, default);
        Assert.False(r.Succeeded);
        Assert.Contains(words, r.Spoken);
    }

    [Fact]
    public async Task This_PCs_real_camera_answer_is_honest()
    {
        var cam = new WindowsLocalCamera { ExposureSettle = TimeSpan.Zero };
        var names = await cam.ListAsync(default);
        var dir = Path.Combine(Path.GetTempPath(), "vaani-realcam-" + Guid.NewGuid().ToString("N"));
        try
        {
            var shot = await cam.CaptureAsync(dir, null, default);
            if (names.Count == 0)
            {
                Assert.Equal(LocalCameraProblem.NoCamera, shot.Problem);
                Assert.Null(shot.Path);
            }
            else Assert.True(shot.Ok || shot.Problem is LocalCameraProblem.AccessDenied or LocalCameraProblem.Busy or LocalCameraProblem.Failed, shot.Detail);
        }
        finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
    }
}
