// A4c: the sealed-set loader rejects bad files with a typed SealedSetException naming the item and the problem. Files are written to a
// unique temp folder and deleted afterwards.
using VAANI.Brain.Ears;
using VAANI.Brain.Ears.Evaluation;
using Xunit;

namespace VAANI.Tests.BrainEars;

public sealed class A4cLoaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-a4c-loader-" + Guid.NewGuid().ToString("N"));

    public A4cLoaderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private const string Running = "[{\"id\":\"t_a\",\"title\":\"news digest\"},{\"id\":\"t_b\",\"title\":\"school website\"}]";

    private static string Item(string id = "x-001", string lang = "english", string text = "stop the news digest please",
        string via = "wake", string running = Running, string pending = "null", string addressed = "yes", string act = "cancel_one",
        string target = "\"t_a\"", string trap = "none", string extra = "", string situationExtra = "", string explicitFlag = "true") =>
        $"{{\"id\":\"{id}\",\"lang\":\"{lang}\",\"text\":\"{text}\",\"situation\":{{\"via\":\"{via}\",\"explicit\":{explicitFlag},\"speaking\":false,\"running\":{running},\"pending\":{pending}{situationExtra}}},"
        + $"\"expect\":{{\"addressed\":\"{addressed}\",\"act\":\"{act}\",\"target\":{target}}}{extra},\"trap\":\"{trap}\"}}";

    private static string SetJson(params string[] items) =>
        "{\"version\":\"test_v1\",\"note\":\"sealed test\",\"items\":[" + string.Join(",", items) + "]}";

    private string Write(string content, string name = "set.json")
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, content, new System.Text.UTF8Encoding(false));
        return path;
    }

    [Fact]
    public void ValidMinimalFile_Loads()
    {
        var set = SealedSet.Load(Write(SetJson(
            Item(),
            Item(id: "x-002", lang: "hindi", text: "हाँ, भेज दो", act: "answer_pending", target: "null", pending: "\"क्या भेज दूँ?\""),
            Item(id: "x-003", text: "what does that button do", act: "screen_explain", target: "null", extra: ",\"acceptAlso\":[\"question\"]"),
            Item(id: "x-004", lang: "hinglish", text: "haan bhai aata hoon", via: "unknown", explicitFlag: "false", addressed: "no", act: "not_for_me", target: "null", trap: "phone_call",
                situationExtra: ",\"recent\":[{\"who\":\"assistant\",\"text\":\"Shall I continue?\"}]"))));

        Assert.Equal("test_v1", set.Version);
        Assert.Equal(4, set.Items.Count);
        var a = set.Items[0];
        Assert.Equal(EarsAct.CancelOne, a.ExpectedAct);
        Assert.Equal("t_a", a.ExpectedTarget);
        Assert.Equal(EarsVia.Wake, a.Situation.Via);
        Assert.Equal(2, a.Situation.Running.Count);
        Assert.Equal("क्या भेज दूँ?", set.Items[1].Situation.Pending);
        Assert.Equal(new[] { EarsAct.Question }, set.Items[2].AcceptAlso);
        Assert.True(set.Items[2].Accepts(EarsAct.Question));
        Assert.Equal(SealedTrap.PhoneCall, set.Items[3].Trap);
        Assert.Single(set.Items[3].Situation.Recent);
        Assert.Equal(EarsVia.Unknown, set.Items[3].ToInput().Via);
    }

    public static TheoryData<string, string, string> BadSets => new()
    {
        { "unknown act", SetJson(Item(act: "shutdown", target: "null")), "unknown expect.act 'shutdown'" },
        { "act wrong case", SetJson(Item(act: "Stop_All", target: "null")), "unknown expect.act 'Stop_All'" },
        { "unknown addressed", SetJson(Item(addressed: "maybe")), "unknown expect.addressed 'maybe'" },
        { "unknown lang", SetJson(Item(lang: "tamil")), "unknown lang 'tamil'" },
        { "unknown trap", SetJson(Item(trap: "sarcasm")), "unknown trap 'sarcasm'" },
        { "unknown via", SetJson(Item(via: "telepathy")), "unknown situation.via 'telepathy'" },
        { "duplicate id", SetJson(Item(), Item(text: "drop the news one")), "x-001: duplicate id" },
        { "duplicate text", SetJson(Item(), Item(id: "x-002")), "the same text as x-001" },
        { "cancel target not running", SetJson(Item(target: "\"t_zzz\"")), "cancel_one target 't_zzz' is not in situation.running" },
        { "cancel without target", SetJson(Item(target: "null")), "cancel_one needs expect.target" },
        { "target on another act", SetJson(Item(act: "task")), "expect.target must be null for task" },
        { "answer_pending without pending", SetJson(Item(act: "answer_pending", target: "null")), "answer_pending needs situation.pending" },
        { "hindi without Devanagari", SetJson(Item(lang: "hindi")), "a hindi item must be written in Devanagari" },
        { "hinglish with Devanagari", SetJson(Item(lang: "hinglish", text: "news वाला band karo")), "must not contain Devanagari" },
        { "not_for_me addressed yes", SetJson(Item(act: "not_for_me", target: "null", explicitFlag: "false", via: "unknown")), "not_for_me goes with addressed 'no'" },
        { "addressed no on a task", SetJson(Item(addressed: "no", act: "task", target: "null")), "not_for_me goes with addressed 'no'" },
        { "explicit not_for_me", SetJson(Item(addressed: "no", act: "not_for_me", target: "null")), "not_for_me cannot be explicit" },
        { "control act in acceptAlso", SetJson(Item(act: "question", target: "null", extra: ",\"acceptAlso\":[\"stop_all\"]")), "must not contain a control act" },
        { "unknown act in acceptAlso", SetJson(Item(act: "question", target: "null", extra: ",\"acceptAlso\":[\"dance\"]")), "unknown act 'dance' in acceptAlso" },
        { "unknown key", SetJson(Item(extra: ",\"expected\":1")), "unknown key 'expected'" },
        { "double spaces", SetJson(Item(text: "stop  the news")), "single-spaced" },
        { "empty text", SetJson(Item(text: "")), "'text' must be a non-empty string" },
        { "no items", "{\"version\":\"v\",\"items\":[]}", "'items' is empty" },
        { "no version", "{\"items\":[" + Item() + "]}", "'version' must be a non-empty string" },
        { "not json", "{ this is not json", "not valid JSON" },
        { "root array", "[]", "the root must be a JSON object" },
        { "explicit not bool", SetJson(Item(explicitFlag: "\"yes\"")), "situation.explicit must be true or false" },
    };

    [Theory]
    [MemberData(nameof(BadSets))]
    public void BadFile_IsRejected_WithAClearMessage(string name, string json, string expected)
    {
        var path = Write(json, "bad.json");
        var ex = Assert.Throws<SealedSetException>(() => SealedSet.Load(path));
        Assert.True(ex.Errors.Any(e => e.Contains(expected, StringComparison.Ordinal)),
            $"{name}: expected an error containing \"{expected}\", got:\n{ex.Message}");
        Assert.Equal(path, ex.SetSource);
        Assert.Contains(expected, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AllProblems_AreListed_NotOnlyTheFirst()
    {
        var ex = Assert.Throws<SealedSetException>(() => SealedSet.Parse(SetJson(Item(act: "nope", target: "null"), Item(id: "x-002", text: "other words", lang: "klingon"))));
        Assert.Contains(ex.Errors, e => e.StartsWith("x-001:", StringComparison.Ordinal));
        Assert.Contains(ex.Errors, e => e.StartsWith("x-002:", StringComparison.Ordinal));
        Assert.Equal("(memory)", ex.SetSource);
    }

    [Fact]
    public void InvalidUtf8_AndMissingFile_AreRejected()
    {
        var path = Path.Combine(_dir, "latin1.json");
        var bytes = new System.Text.UTF8Encoding(false).GetBytes(SetJson(Item())).ToList();
        bytes.InsertRange(bytes.IndexOf((byte)'s'), new byte[] { 0xC3, 0x28 });   // an invalid 2-byte sequence
        File.WriteAllBytes(path, bytes.ToArray());
        var ex = Assert.Throws<SealedSetException>(() => SealedSet.Load(path));
        Assert.Contains("not valid UTF-8", ex.Message);

        var missing = Assert.Throws<SealedSetException>(() => SealedSet.Load(Path.Combine(_dir, "does-not-exist.json")));
        Assert.Contains("cannot read the file", missing.Message);
        Assert.Throws<SealedSetException>(() => SealedSet.Load(""));
    }

    [Fact]
    public void Bom_IsAccepted()
    {
        var path = Path.Combine(_dir, "bom.json");
        File.WriteAllText(path, SetJson(Item()), new System.Text.UTF8Encoding(true));
        Assert.Single(SealedSet.Load(path).Items);
    }
}
