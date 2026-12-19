// W4Cc: strict loaders of the planner (90 = 30/30/30) and escalation (100 = 50/50) sealed sets. Mutations are applied to the REAL shipped
// set (parsed as a JSON tree), so every case proves one rule and the unmutated file is the control.
using System.Text.Json;
using System.Text.Json.Nodes;
using VAANI.Brain.Ears.Evaluation;
using VAANI.Eval.Sets;
using Xunit;

namespace VAANI.Tests.Eval;

public sealed class SealedSetLoaderTests
{
    private static string Dir => Path.Combine(EvalKit.RepoRoot(), "src", "VAANI.Tests", "BrainEars", "Sealed");
    public static string PlannerPath => Path.Combine(Dir, "planner_sealed_v1.json");
    public static string EscalationPath => Path.Combine(Dir, "escalation_sealed_v1.json");

    private static JsonObject Tree(string path) => (JsonObject)JsonNode.Parse(File.ReadAllText(path))!;
    private static string Str(JsonNode n) => n.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    // ---------------- planner ----------------

    [Fact]
    public void Planner_ShippedSet_Loads_90_30_30_30()
    {
        var s = PlannerSealedSet.Load(PlannerPath);
        Assert.Equal(90, s.Items.Count);
        Assert.Equal(64, s.Sha256.Length);
        foreach (var l in PlannerSetWire.Languages) Assert.Equal(30, s.Items.Count(i => i.Lang == l));
        Assert.Equal(90, s.Items.Select(i => i.Id).Distinct().Count());
    }

    private static string PlannerMut(Action<JsonObject> m) { var t = Tree(PlannerPath); m(t); return Str(t); }
    private static JsonObject PItem(JsonObject t, int i) => (JsonObject)t["items"]![i]!;

    public static IEnumerable<object[]> PlannerBad() => new (string Name, Action<JsonObject> M)[]
    {
        ("unknown root key", t => t["extra"] = 1),
        ("unknown item key", t => PItem(t, 0)["surprise"] = true),
        ("unknown expect key", t => ((JsonObject)PItem(t, 0)["expect"]!)["oops"] = 1),
        ("missing item key text", t => PItem(t, 0).Remove("text")),
        ("missing item key trap", t => PItem(t, 3).Remove("trap")),
        ("missing item key context", t => PItem(t, 3).Remove("context")),
        ("missing accept_also", t => PItem(t, 3).Remove("accept_also")),
        ("missing root version", t => t.Remove("version")),
        ("wrong set_id", t => t["set_id"] = "other"),
        ("wrong schema", t => t["schema"] = "x/9"),
        ("empty note", t => t["note"] = " "),
        ("duplicate id", t => PItem(t, 1)["id"] = PItem(t, 0)["id"]!.GetValue<string>()),
        ("duplicate text", t => PItem(t, 1)["text"] = PItem(t, 0)["text"]!.GetValue<string>()),
        ("duplicate text after normalization", t => PItem(t, 1)["text"] = PItem(t, 0)["text"]!.GetValue<string>().ToUpperInvariant() + "!"),
        ("unknown lang", t => PItem(t, 0)["lang"] = "french"),
        ("id prefix not matching lang", t => PItem(t, 0)["id"] = "pl-hi-77"),
        ("bad id shape", t => PItem(t, 0)["id"] = "item1"),
        ("unknown kind", t => ((JsonObject)PItem(t, 0)["expect"]!)["kind"] = "mission"),
        ("unknown trap", t => PItem(t, 0)["trap"] = "tricky"),
        ("unknown accept_also outcome", t => PItem(t, 0)["accept_also"] = new JsonArray("fly")),
        ("empty text", t => PItem(t, 0)["text"] = ""),
        ("text with newline", t => PItem(t, 0)["text"] = "line one\nline two"),
        ("text too long", t => PItem(t, 0)["text"] = new string('a', 400)),
        ("english item in Devanagari", t => PItem(t, 0)["text"] = "यह अंग्रेज़ी नहीं है"),
        ("hindi item in Latin", t => PItem(t, 35)["text"] = "this is not hindi at all"),
        ("one item dropped (89)", t => ((JsonArray)t["items"]!).RemoveAt(89)),
        ("one item added (91)", t => { var a = (JsonArray)t["items"]!; var c = JsonNode.Parse(a[0]!.ToJsonString())!.AsObject(); c["id"] = "pl-en-99"; c["text"] = "A brand new sentence that is not in the set at all"; a.Add(c); }),
        ("language count 29/31", t => { var o = PItem(t, 0); o["lang"] = "hindi"; o["id"] = "pl-hi-98"; o["text"] = "एक बिल्कुल नया वाक्य जो सेट में नहीं है"; }),
        ("items not an array", t => t["items"] = new JsonObject()),
    }.Select(x => new object[] { x.Name, x.M });

    [Theory, MemberData(nameof(PlannerBad))]
    public void Planner_BadFile_RejectedWithTypedException(string name, Action<JsonObject> mutate)
    {
        _ = name;
        var e = Assert.Throws<SealedSetException>(() => PlannerSealedSet.Parse(PlannerMut(mutate), "mutated"));
        Assert.NotEmpty(e.Errors);
    }

    [Fact]
    public void Planner_DuplicateJsonKey_Rejected()
    {
        var json = File.ReadAllText(PlannerPath);
        var i = json.IndexOf("\"version\"", StringComparison.Ordinal);
        var dup = json[..i] + "\"version\": \"1.0.0\", " + json[i..];
        Assert.Throws<SealedSetException>(() => PlannerSealedSet.Parse(dup, "dup"));
    }

    [Theory]
    [InlineData("")] [InlineData("not json")] [InlineData("[]")] [InlineData("{}")] [InlineData("{\"items\":[}")]
    public void Planner_GarbageRejected(string json) => Assert.Throws<SealedSetException>(() => PlannerSealedSet.Parse(json));

    [Fact]
    public void Planner_MissingFile_AndNonUtf8_Rejected()
    {
        using var t = new TempDir();
        Assert.Throws<SealedSetException>(() => PlannerSealedSet.Load(t.Combine("nope.json")));
        File.WriteAllBytes(t.Combine("bin.json"), [0xFF, 0xFE, 0xFA, 0x80]);
        Assert.Throws<SealedSetException>(() => PlannerSealedSet.Load(t.Combine("bin.json")));
    }

    [Fact]
    public void Planner_Errors_NameTheItem()
    {
        var e = Assert.Throws<SealedSetException>(() => PlannerSealedSet.Parse(PlannerMut(t => PItem(t, 0)["trap"] = "tricky"), "m"));
        Assert.Contains(e.Errors, x => x.Contains("pl-en-01"));
    }

    // ---------------- escalation ----------------

    [Fact]
    public void Escalation_ShippedSet_Loads_100_50_50()
    {
        var s = EscalationSealedSet.Load(EscalationPath);
        Assert.Equal(100, s.Items.Count);
        Assert.Equal(50, s.Items.Count(i => i.SizeClass == TaskSizeClass.Small));
        Assert.Equal(50, s.Items.Count(i => i.SizeClass == TaskSizeClass.Large));
        Assert.Equal(100, s.Items.Select(i => i.Id).Distinct().Count());
        Assert.Equal(64, s.Sha256.Length);
    }

    private static string EscMut(Action<JsonObject> m) { var t = Tree(EscalationPath); m(t); return Str(t); }
    private static JsonObject EItem(JsonObject t, int i) => (JsonObject)t["items"]![i]!;

    public static IEnumerable<object[]> EscalationBad() => new (string Name, Action<JsonObject> M)[]
    {
        ("unknown root key", t => t["extra"] = 1),
        ("unknown item key", t => EItem(t, 0)["surprise"] = true),
        ("missing root version", t => t.Remove("version")),
        ("missing id", t => EItem(t, 0).Remove("id")),
        ("missing text", t => EItem(t, 0).Remove("text")),
        ("wrong set_id", t => t["set_id"] = "x"),
        ("wrong schema", t => t["schema"] = "x/9"),
        ("duplicate id", t => EItem(t, 1)["id"] = EItem(t, 0)["id"]!.GetValue<string>()),
        ("duplicate text", t => EItem(t, 1)["text"] = EItem(t, 0)["text"]!.GetValue<string>()),
        ("empty text", t => EItem(t, 0)["text"] = ""),
        ("one item dropped (99)", t => ((JsonArray)t["items"]!).RemoveAt(99)),
        ("one item dropped from the front (99)", t => ((JsonArray)t["items"]!).RemoveAt(0)),
        ("items not an array", t => t["items"] = "none"),
    }.Select(x => new object[] { x.Name, x.M });

    [Theory, MemberData(nameof(EscalationBad))]
    public void Escalation_BadFile_RejectedWithTypedException(string name, Action<JsonObject> mutate)
    {
        _ = name;
        var e = Assert.Throws<SealedSetException>(() => EscalationSealedSet.Parse(EscMut(mutate), "mutated"));
        Assert.NotEmpty(e.Errors);
    }

    [Theory]
    [InlineData("")] [InlineData("not json")] [InlineData("[]")] [InlineData("{}")]
    public void Escalation_GarbageRejected(string json) => Assert.Throws<SealedSetException>(() => EscalationSealedSet.Parse(json));

    [Fact]
    public void Escalation_MissingFile_Rejected()
    {
        using var t = new TempDir();
        Assert.Throws<SealedSetException>(() => EscalationSealedSet.Load(t.Combine("nope.json")));
    }
}
