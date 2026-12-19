// Shared fixtures for the A6b tests (layout / store / companion). Ported from SkillPacks tests/unit/screen-explain.test.mjs lines 7-18, 63-64.
using System.Text.Json;
using VAANI.Brain.Screen;

namespace VAANI.Tests.BrainScreen;

internal sealed class A6bFakeTime : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan t) => _now += t;
}

internal sealed class A6bFakeSource : IScreenContextSource
{
    private readonly ScreenContext? _ctx;
    public int Reads;
    public A6bFakeSource(ScreenContext? ctx) { _ctx = ctx; }
    public Task<ScreenContext?> ReadAsync(CancellationToken ct) { Reads++; return Task.FromResult(_ctx); }
}

/// <summary>A scripted model: each call returns / throws the next answer; the calls are recorded.</summary>
internal sealed class A6bScriptedModel
{
    private readonly Queue<object> _answers;
    public readonly List<(string System, string Prompt)> Calls = new();
    public A6bScriptedModel(params object[] answers) { _answers = new Queue<object>(answers); }
    public ScreenModel Delegate => (sys, prompt, ct) =>
    {
        Calls.Add((sys, prompt));
        var a = _answers.Dequeue();
        if (a is Exception e) throw e;
        return Task.FromResult(a is string s ? s : JsonSerializer.Serialize(a));
    };
}

internal static class A6bFx
{
    public const string RawJson = """
    { "ok": true, "ms": 300, "ocrLang": "en-US",
      "window": { "title": "Quarterly report - Word", "process": "WINWORD", "x": 100, "y": 50, "w": 1000, "h": 700, "screen": { "x": 0, "y": 0, "w": 1920, "h": 1080 } },
      "ocr": [
        { "text": "Revenue grew 12 percent in Q3", "x": 160, "y": 200, "w": 420, "h": 24, "words": [ { "t": "Revenue", "x": 160, "y": 200, "w": 80, "h": 24 }, { "t": "grew", "x": 246, "y": 200, "w": 50, "h": 24 } ] },
        { "text": "Costs fell because of the new supplier", "x": 160, "y": 260, "w": 460, "h": 24, "words": [ { "t": "Costs", "x": 160, "y": 260, "w": 60, "h": 24 } ] },
        { "text": "Net profit doubled year on year", "x": 160, "y": 320, "w": 440, "h": 24, "words": [ { "t": "Net", "x": 160, "y": 320, "w": 40, "h": 24 } ] }
      ],
      "uia": [ { "id": 1, "type": "Button", "name": "Save", "x": 120, "y": 60, "w": 60, "h": 30 }, { "id": 2, "type": "Edit", "name": "", "x": 160, "y": 190, "w": 700, "h": 400 } ],
      "docText": [ { "type": "Edit", "name": "Body", "text": "Revenue grew 12 percent in Q3. Costs fell because of the new supplier.", "x": 160, "y": 190, "w": 700, "h": 400 } ] }
    """;

    public static ScreenContext Ctx() => ScreenContextTools.Normalize(RawJson);

    public static ScreenContext Empty() => ScreenContextTools.Normalize("""{ "ok": true, "window": { "title": "Blank", "process": "x", "x": 0, "y": 0, "w": 800, "h": 600 }, "ocr": [], "uia": [] }""");

    public static ScreenSpec Spec(string json, ScreenContext ctx, ScreenLang lang = ScreenLang.English) =>
        ScreenSpecValidator.Validate(json, ctx, lang)!.Spec;

    /// <summary>JS GOOD(): one note on o1 + one 2-node diagram.</summary>
    public static string Good(string? title = null, string? spoken = null, string? noteText = null, string? extraItems = null) =>
        $$"""
        {"title":{{JsonSerializer.Serialize(title ?? "Report")}},"spoken":{{JsonSerializer.Serialize(spoken ?? "This is a quarterly summary.")}},"items":[
          {"type":"note","anchor":"o1","text":{{JsonSerializer.Serialize(noteText ?? "Revenue means sales income.")}}},
          {"type":"diagram","title":"Flow","nodes":[{"id":"a","label":"Supplier"},{"id":"b","label":"Profit"}],"edges":[{"from":"a","to":"b"}]}{{(extraItems is null ? "" : "," + extraItems)}}
        ]}
        """;

    /// <summary>JS hi(t): title, spoken and a note all = t.</summary>
    public static string OneNote(string t) =>
        $$"""{"title":{{JsonSerializer.Serialize(t)}},"spoken":{{JsonSerializer.Serialize(t)}},"items":[{"type":"note","anchor":"o1","text":{{JsonSerializer.Serialize(t)}}}]}""";

    public static bool Overlap(double ax, double ay, double aw, double ah, double bx, double by, double bw, double bh) =>
        Math.Min(ax + aw, bx + bw) > Math.Max(ax, bx) && Math.Min(ay + ah, by + bh) > Math.Max(ay, by);
}
