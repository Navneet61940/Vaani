// Owner 2026-12-15 ("Rahul aaya" / "koi anjaan insaan"): known faces end to end with the REAL models (skipped with the reason when they are not on
// this PC): the known-people file is DPAPI-encrypted and forgetting removes a person; enrolling goes through the REAL executor (card first, exactly
// one face, only features kept); the watch on an EMULATED camera whose "person" is a real photo says the enrolled name for a different photo of the
// same man, and "unknown person" for another man; the person detector (not the picture-change check) decides.
using System.Collections.Concurrent;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Native.Camera;
using VAANI.Tests.Actions;
using VAANI.Wiring.Cctv;
using VAANI.Wiring.Secrets;
using Xunit;

namespace VAANI.Tests.Cctv;

public sealed class CctvPeopleTests
{
    private static string Fixture(string n) => Path.Combine(VisionPaths.Faces, n);
    private static Func<IReadOnlyList<string?>> Folders => () => new[] { VisionPaths.Models };

    private static async Task<float[]> FeatureOf(CctvVision v, string fixture) => (await v.OneFaceAsync(await File.ReadAllBytesAsync(Fixture(fixture)), default)).Feature!;

    [VisionFact]
    public async Task The_known_people_file_is_encrypted_matches_the_same_man_and_forgets_completely()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vaani-people-" + Guid.NewGuid().ToString("N"));
        try
        {
            var people = new KnownPeople(dir, new DpapiSecretProtector());
            var v = new CctvVision(people, Folders);
            people.Enroll("Rahul", await FeatureOf(v, "obama_a.jpg"), DateTimeOffset.UtcNow);
            Assert.DoesNotContain("Rahul", File.ReadAllText(people.FilePath));
            var again = new KnownPeople(dir, new DpapiSecretProtector());
            Assert.Equal("Rahul", again.Match(await FeatureOf(v, "obama_b.jpg"))!.Name);
            Assert.Null(again.Match(await FeatureOf(v, "biden_a.jpg")));
            Assert.True(again.Forget("rahul"));
            Assert.Empty(new KnownPeople(dir, new DpapiSecretProtector()).Names);
        }
        finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
    }

    [VisionFact]
    public async Task Enrolling_asks_first_needs_exactly_one_face_and_keeps_no_photo()
    {
        await using var r = new CctvRig(Folders);
        var o = await r.Act("cctv_enroll", "Rahul", ("photo", Fixture("obama_a.jpg")));
        Assert.True(o.NeedsConfirmation);
        Assert.Contains("Rahul", o.Confirm!.PlainQuestion);
        Assert.Empty(r.S.Vision!.People.Names);
        var y = await r.Yes();
        Assert.Contains("Rahul ko chehre se pehchanungi", y.SpokenReply);
        Assert.Equal(new[] { "Rahul" }, r.S.Vision.People.Names);
        Assert.Empty(Directory.GetFiles(r.Dir, "*.jpg", SearchOption.AllDirectories));   // no copy of the photo
        Assert.Contains("Rahul (1)", (await r.Act("cctv_people")).SpokenReply);
        // a picture without a face
        await using var sb = HikvisionSandbox.Start();
        var empty = Path.Combine(r.Dir, "empty.png");
        await File.WriteAllBytesAsync(empty, await sb["cam1"].FrameAsync(DateTimeOffset.UtcNow));
        await r.Act("cctv_enroll", "Amit", ("photo", empty));
        Assert.Contains("koi chehra nahi dikha", (await r.Yes()).SpokenReply);
        // forget: asks, then gone
        var f = await r.Act("cctv_forget", "Rahul");
        Assert.True(f.NeedsConfirmation);
        Assert.Contains("bhula diya", (await r.Yes()).SpokenReply);
        Assert.Empty(r.S.Vision.People.Names);
    }

    [VisionFact]
    public async Task The_watch_says_the_known_name_for_another_photo_of_the_same_man_and_unknown_for_a_stranger()
    {
        await using var r = new CctvRig(Folders);
        r.S.Vision!.People.Enroll("Rahul", await FeatureOf(r.S.Vision, "obama_a.jpg"), DateTimeOffset.UtcNow);
        var cam = r.Sandbox["cam3"];   // a basic motion-only camera: Vaani's detector decides
        r.S.Registry.Upsert(new CameraEntry { Id = "cam3", Name = "Back Yard", Host = "127.0.0.1", Port = cam.Port }, cam.Password);
        var known = await ImageCodec.DecodeBgraAsync(await File.ReadAllBytesAsync(Fixture("obama_b.jpg")), 800);
        var stranger = await ImageCodec.DecodeBgraAsync(await File.ReadAllBytesAsync(Fixture("biden_a.jpg")), 800);
        var events = new ConcurrentQueue<CctvEvent>();
        var monitor = new CctvMonitor(r.S.Registry, Path.Combine(r.Dir, "watch2"), e => events.Enqueue(e), null, WatchRig.Fast) { Vision = r.S.Vision };
        using var cts = new CancellationTokenSource();
        var run = Task.Run(() => monitor.RunAsync(cts.Token));
        try
        {
            Assert.True(await Until(() => monitor.Status().Any(s => s.Status == "online"), 15));
            cam.Enter("person", walkMs: 1000, dwellMs: 3000, photo: known);
            Assert.True(await Until(() => events.Any(e => e.Kind is CctvEventKind.Person or CctvEventKind.Identified && e.Known.Contains("Rahul")), 15),
                string.Join(" | ", events.Select(e => $"{e.Kind} known=[{string.Join(",", e.Known)}] faces={e.Faces} {e.Why}")));
            var p = events.First(e => e.Kind == CctvEventKind.Person);
            Assert.Contains("Vaani person detector", p.ConfirmedBy);
            Assert.True(await Until(() => events.Any(e => e.Kind == CctvEventKind.VisitEnded), 20));
            var alert = CctvWiring.AlertText(events.First(e => e.Known.Contains("Rahul")), LanguageCode.Hinglish)!.Value;
            Assert.Contains("Rahul", alert.Spoken);

            cam.Enter("person", walkMs: 1000, dwellMs: 3000, photo: stranger);
            Assert.True(await Until(() => events.Count(e => e.Kind == CctvEventKind.Person) >= 2 && events.Last(e => e.Kind == CctvEventKind.Person).Faces > 0
                || events.Any(e => e.Kind == CctvEventKind.Person && e.Strangers > 0), 15), string.Join(" | ", events.Select(e => $"{e.Kind} s={e.Strangers} f={e.Faces}")));
            var s2 = events.Where(e => e.Kind == CctvEventKind.Person).Last();
            Assert.DoesNotContain("Rahul", s2.Known);
            Assert.True(s2.Strangers > 0, $"the stranger's face was not seen (faces {s2.Faces})");
            Assert.Contains("koi anjaan insaan", CctvWiring.AlertText(s2, LanguageCode.Hinglish)!.Value.Spoken);
            // a cat is still nobody
            cam.Enter("cat", walkMs: 1200, dwellMs: 800);
            var persons = events.Count(e => e.Kind == CctvEventKind.Person);
            await Task.Delay(4000);
            Assert.Equal(persons, events.Count(e => e.Kind == CctvEventKind.Person));
        }
        finally { cts.Cancel(); try { await run.WaitAsync(TimeSpan.FromSeconds(10)); } catch (Exception) { } }
    }

    [Fact]
    public void The_note_offers_the_face_actions_for_face_sentences()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vaani-facen-" + Guid.NewGuid().ToString("N"));
        try
        {
            var s = CctvWiring.Create(dir, new PlainProtector(), _ => { });
            s.LastPhoto = @"C:\x\v-1-Gate.jpg";
            var h = CctvWiring.Hint("is photo mein Rahul hai, yaad rakho", s, new CameraSentences())!;
            Assert.Contains("cctv_enroll target", h);
            Assert.Contains("v-1-Gate.jpg", h);
            Assert.NotNull(CctvWiring.Hint("Rahul ka chehra bhool jao", s, new CameraSentences()));
            Assert.Null(CctvWiring.Hint("kal ki meeting yaad dilana", s, new CameraSentences()));
            var lines = ConversationPrompt.HintLines(ConversationContext.Empty with { TurnHints = h });
            Assert.Contains("cctv_enroll", lines);
        }
        finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
    }

    private static async Task<bool> Until(Func<bool> c, double s)
    {
        var end = DateTime.UtcNow.AddSeconds(s);
        while (DateTime.UtcNow < end) { if (c()) return true; await Task.Delay(100); }
        return c();
    }
}
