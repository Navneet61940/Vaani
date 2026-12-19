// Owner 2026-12-19 (classroom teaching): "go back", "explain again" and "next" on a part already taught come from a temporary JSON memory at once (no model call);
// the memory is erased when the Live session ends unless live.docs.keep is on (default off).
using VAANI.Brain.Conversation;
using VAANI.Brain.Screen;
using VAANI.Core.Models;
using VAANI.Wiring.LiveMode;
using Xunit;

namespace VAANI.Tests.LiveMode;

public class LiveDocReplayTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-livereplay-" + Guid.NewGuid().ToString("N")[..8]);
    public LiveDocReplayTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (Exception) { } }

    private static ScreenContext Window(string title) => new(new ScreenWindow(title, "chrome", new ScreenRect(0, 0, 800, 600)), new List<ScreenItem>());

    private void MakeBook()
    {
        var b = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = b.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        void Page(string head, string body) { var p = b.AddPage(595, 842); p.AddText(head, 14, new UglyToad.PdfPig.Core.PdfPoint(40, 780), font); p.AddText(body, 11, new UglyToad.PdfPig.Core.PdfPoint(40, 740), font); }
        Page("Contents", "Alpha overview and Beta models and Gamma end");
        Page("Chapter 1 Alpha", "Alpha text about rivers and mountains.");
        Page("Rivers continue", "More about rivers, still chapter one.");
        Page("Chapter 2 Beta", "Beta text: attention lets a model weigh words.");
        Page("Beta details", "Attention uses queries and keys.");
        Page("Chapter 3 Gamma", "Gamma text, the last part.");
        File.WriteAllBytes(Path.Combine(_dir, "Little Book.pdf"), b.Build());
    }

    private (LiveDocumentReader Reader, List<string> Calls) Make(bool keep = false)
    {
        MakeBook(); var calls = new List<string>(); var n = 0;
        var r = new LiveDocumentReader((rq, _) => { lock (calls) calls.Add(rq.Prompt); return Task.FromResult("Part " + (++n) + " explained."); }, Path.Combine(_dir, "vaani-data"), new[] { _dir }) { KeepMemory = () => keep };
        return (r, calls);
    }

    private string MemoryFolder => Path.Combine(_dir, "vaani-data", "live-docs");

    [Fact]
    public async Task Back_again_and_next_on_taught_parts_come_from_the_memory_without_the_model()
    {
        var (r, calls) = Make(); var w = Window("Little Book - Google Chrome");
        var p1 = await r.ReadStepAsync(w, "explain this pdf", LanguageCode.English, default);   // contents page
        var p2 = await r.ReadStepAsync(w, "next", LanguageCode.English, default);               // chapter 1
        Assert.Equal(2, calls.Count);
        var back = await r.ReadStepAsync(w, "back", LanguageCode.English, default);
        Assert.True(back.Replayed); Assert.Equal(p1.Spoken, back.Spoken); Assert.Equal(p1.From, back.From);
        var again = await r.ReadStepAsync(w, "again", LanguageCode.English, default);
        Assert.True(again.Replayed); Assert.Equal(p1.Spoken, again.Spoken);
        var fwd = await r.ReadStepAsync(w, "next", LanguageCode.English, default);              // the part after it was taught before: replayed, not re-asked
        Assert.True(fwd.Replayed); Assert.Equal(p2.Spoken, fwd.Spoken);
        Assert.Equal(2, calls.Count);                                                           // not one model call for the three replays
        var fresh = await r.ReadStepAsync(w, "next", LanguageCode.English, default);            // past the memory: a real, new part
        Assert.False(fresh.Replayed); Assert.Equal(3, calls.Count);
        var first = await r.ReadStepAsync(w, "back", LanguageCode.English, default); await r.ReadStepAsync(w, "back", LanguageCode.English, default); var none = await r.ReadStepAsync(w, "back", LanguageCode.English, default);
        Assert.Null(none.Spoken); Assert.Contains("first part", none.Why);                      // nothing before the first part: said honestly
    }

    [Fact]
    public async Task The_memory_is_one_json_file_erased_when_the_session_ends_unless_keep_is_on()
    {
        var (r, _) = Make(keep: false); var w = Window("Little Book - Google Chrome");
        await r.ReadStepAsync(w, "explain this pdf", LanguageCode.English, default);
        var files = Directory.GetFiles(MemoryFolder, "*.json"); Assert.Single(files);
        var json = File.ReadAllText(files[0]); Assert.Contains("Part 1 explained.", json); Assert.Contains("Little Book.pdf", json);
        r.EndSession();
        Assert.False(Directory.Exists(MemoryFolder) && Directory.GetFiles(MemoryFolder).Length > 0);   // default off: nothing is left behind

        var (k, kcalls) = Make(keep: true);
        await k.ReadStepAsync(w, "explain this pdf", LanguageCode.English, default);
        k.EndSession();
        Assert.Single(Directory.GetFiles(MemoryFolder, "*.json"));                                  // keep on: the file stays
        var (again, acalls) = Make(keep: true);                                                      // a later session on the same file: the taught part is remembered
        await again.ReadStepAsync(w, "explain this pdf", LanguageCode.English, default);
        var back = await again.ReadStepAsync(w, "again", LanguageCode.English, default);
        Assert.True(back.Replayed); Assert.Contains("Part 1", back.Spoken);
    }

    [Theory]
    [InlineData("go back", "back")] [InlineData("Go back.", "back")] [InlineData("previous page", "back")] [InlineData("go to the previous page", "back")] [InlineData("rewind", "back")]
    [InlineData("go back and explain again", "back")] [InlineData("previous page explain again", "back")] [InlineData("okay Vaani go back", "back")]
    [InlineData("explain again", "again")] [InlineData("say that again", "again")] [InlineData("repeat that", "again")] [InlineData("once more", "again")] [InlineData("again", "again")]
    [InlineData("\u092a\u0940\u091b\u0947 \u091c\u093e\u0913", "back")] [InlineData("\u0935\u093e\u0923\u0940, \u092a\u093f\u091b\u0932\u093e \u092a\u0947\u091c", "back")] [InlineData("peeche jao", "back")] [InlineData("wapas jao", "back")]
    [InlineData("\u092b\u093f\u0930 \u0938\u0947 \u0938\u092e\u091d\u093e\u0913", "again")] [InlineData("\u0935\u093e\u0923\u0940, \u0926\u094b\u092c\u093e\u0930\u093e", "again")] [InlineData("dobara samjhao", "again")] [InlineData("phir se batao", "again")]
    [InlineData("\u092b\u093f\u0930 \u0938\u0947 \u0938\u092e\u091a\u093e\u0913\u0964", "again")] [InlineData("Biche jiao", "back")]
    [InlineData("go back to chrome", null)] [InlineData("go back to the browser and search", null)] [InlineData("open the previous file", null)] [InlineData("can you explain again?", null)] [InlineData("what is attention", null)]
    public async Task Only_a_whole_short_back_or_again_sentence_is_a_replay(string said, string? kind)
    {
        var (r, _) = Make(); var w = Window("Little Book - Google Chrome");
        Assert.Null(r.ReplayKind("go back"));                                                       // nothing taught yet: never a replay
        await r.ReadStepAsync(w, "explain this pdf", LanguageCode.English, default);
        Assert.Equal(kind, r.ReplayKind(said));
    }

    [Fact]
    public async Task EndSession_forgets_the_open_reading()
    {
        var (r, _) = Make(); var w = Window("Little Book - Google Chrome");
        await r.ReadStepAsync(w, "explain this pdf", LanguageCode.English, default);
        r.EndSession();
        Assert.Null(r.ReplayKind("go back")); Assert.False(r.IsContinue("next"));
    }
}
