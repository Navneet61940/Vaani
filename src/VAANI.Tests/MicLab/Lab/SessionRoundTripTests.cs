using System.IO;
using VAANI.MicLab.Core;
using Xunit;

namespace VAANI.Tests.MicLab.Lab;

/// <summary>Session folder write + reload, always in a temp directory (never the real Documents folder).</summary>
public class SessionRoundTripTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vaani-miclab-sess-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    [Fact]
    public async Task Controller_run_is_written_and_read_back_with_scores()
    {
        var store = new SessionStore(_root);
        var session = store.CreateSession(new DateTimeOffset(2026, 12, 13, 10, 30, 0, TimeSpan.Zero));
        Assert.StartsWith(_root, session.Folder);

        var reference = new ReferenceSentence("en-x", LabLanguage.English, "open the calculator", "apps", false);
        var a = new FakeLabAudio(); var t = new FakeLabTranscriber { Reply = "open the calculator please" };
        var c = new LabController(a, t, session) { Settings = LabTestData.Settings(), CurrentReference = reference, CurrentIsSynthetic = true };
        c.StartRecording(0); c.StopRecording();
        Assert.True(await LabTestData.WaitFor(c, LabState.Idle));
        await c.PipelineTask;

        var files = c.WriteReport();
        Assert.NotNull(files);
        Assert.All(files!, f => Assert.True(File.Exists(f), f));
        var wav = Path.Combine(session.Folder, "takes", a.NextTake.Id + ".wav");
        Assert.True(File.Exists(wav));
        Assert.Equal(44 + a.NextTake.Pcm16k.Length * 2, new FileInfo(wav).Length);
        Assert.True(File.Exists(session.LogPath));
        Assert.Contains("Recording -> Transcribing", File.ReadAllText(session.LogPath));

        var data = SessionStore.Load(session.Folder);
        var row = Assert.Single(data.Rows);
        Assert.Equal(a.NextTake.Id, row.TakeId);
        Assert.Equal("open the calculator please", row.Result.Text);
        Assert.Equal("en-x", row.ReferenceId);
        Assert.True(row.Synthetic);
        Assert.Equal(1, row.Wer!.Insertions);
        Assert.Equal(1 / 3.0, row.Wer.Rate, 3);
        Assert.NotNull(data.OverallWer);
        Assert.Equal(1 / 3.0, data.OverallWer!.Value, 3);

        var md = File.ReadAllText(Path.Combine(session.Folder, "summary.md"));
        Assert.Contains("open the calculator", md);
        Assert.DoesNotContain("<html", md, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(a.NextTake.Id, File.ReadAllText(Path.Combine(session.Folder, "results.csv")));
    }

    [Fact]
    public void Hindi_text_survives_the_json_round_trip()
    {
        var session = new SessionStore(_root).CreateSession(DateTimeOffset.Now);
        var take = LabTestData.SpeechTake();
        var r = new ReferenceSentence("hi-x", LabLanguage.Hindi, "कैलकुलेटर खोलो", "apps", false);
        var res = new TranscribeResult(true, "कैलकुलेटर खोलो", "hi", 0.8, take.AudioSeconds, new StageTimings(1, 2, 0, 3), 0.1, "fake", null, LabTestData.Settings(lang: LabLanguage.Hindi));
        session.SaveTakeWav(take);
        session.RecordResult(take, res, r, AccuracyScorer.Score(r, res.Text, take.Id, false, res));
        session.WriteReport(null, Array.Empty<CompareTable>(), Array.Empty<StreamingSummary>());
        var row = Assert.Single(SessionStore.Load(session.Folder).Rows);
        Assert.Equal("कैलकुलेटर खोलो", row.Result.Text);
        Assert.Equal("कैलकुलेटर खोलो", row.ReferenceText);
    }

    [Fact]
    public void Loading_a_missing_or_corrupt_session_throws_with_the_reason()
    {
        Directory.CreateDirectory(_root);
        Assert.Throws<FileNotFoundException>(() => SessionStore.Load(_root));
        File.WriteAllText(Path.Combine(_root, "results.json"), "{ not json");
        Assert.Throws<InvalidDataException>(() => SessionStore.Load(_root));
    }

    [Fact]
    public void Two_sessions_in_the_same_second_get_different_folders()
    {
        var store = new SessionStore(_root);
        var now = DateTimeOffset.Now;
        var s1 = store.CreateSession(now); var s2 = store.CreateSession(now);
        Assert.NotEqual(s1.Folder, s2.Folder);
    }
}
