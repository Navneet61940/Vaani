// Ports of SkillPacks tests/unit/screen-explain.test.mjs (context, grounding, diagram, three languages) and the
// normalize / pickLang parts of screen-voice-integration.test.mjs, plus hostile model answers.
using System.Text.Json;
using VAANI.Brain.Screen;
using Xunit;

namespace VAANI.Tests.BrainScreen;

public sealed class A6aContextGroundingLanguageTests
{
    private const string RawJson = """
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

    private static readonly ScreenContext Ctx = ScreenContextTools.Normalize(RawJson);

    private static SpecValidation V(string json, ScreenLang lang = ScreenLang.English) =>
        ScreenSpecValidator.Validate(json, Ctx, lang) ?? throw new Xunit.Sdk.XunitException("validator returned null for: " + json);

    // ---- context ----
    [Fact]
    public void Context_items_get_ids_boxes_and_words_and_the_model_text_carries_the_ids()
    {
        Assert.True(Ctx.Ok);
        Assert.Equal(new[] { "o1", "o2", "o3", "u1", "u2" }, Ctx.Items.Select(i => i.Id).ToArray());
        Assert.Equal(2, ScreenContextTools.ItemIndex(Ctx)["o1"].Words!.Count);
        Assert.Equal("Quarterly report - Word", Ctx.Window.Title);
        Assert.Equal("WINWORD", Ctx.Window.App);
        Assert.Equal(new ScreenRect(100, 50, 1000, 700), Ctx.Window.Rect);
        Assert.Equal(new ScreenRect(0, 0, 1920, 1080), Ctx.Screen);
        Assert.Equal("en-US", Ctx.OcrLang);
        Assert.Equal(300, Ctx.Ms);
        Assert.Single(Ctx.DocText);
        var m = ScreenContextTools.ForModel(Ctx);
        Assert.StartsWith("window: Quarterly report - Word (WINWORD) 1000x700", m);
        Assert.Contains("o2 Costs fell", m);
        Assert.Contains("u1 [Button] Save", m);
        Assert.Contains("[Edit text] Revenue grew", m);
    }

    [Fact]
    public void Context_failures_are_honest()
    {
        var locked = ScreenContextTools.Normalize("""{"ok":false,"error":"locked"}""");
        Assert.False(locked.Ok); Assert.Equal("locked", locked.Error);
        Assert.False(ScreenContextTools.Normalize("""{"ok":true,"window":{"title":"x","x":0,"y":0,"w":0,"h":0}}""").Ok);
        Assert.False(ScreenContextTools.Normalize("not json at all").Ok);
        Assert.Equal("", ScreenContextTools.ForModel(locked));
        Assert.Empty(ScreenContextTools.ItemIndex(locked));
    }

    [Fact]
    public void Context_empty_window_says_nothing_readable_and_caps_items_and_text()
    {
        var empty = ScreenContextTools.Normalize("""{"ok":true,"window":{"title":"Blank","process":"x","x":0,"y":0,"w":800,"h":600},"ocr":[],"uia":[]}""");
        Assert.True(empty.Ok); Assert.Empty(empty.Items); Assert.Contains("nothing readable was found in this window", empty.Notes);
        Assert.Equal(new ScreenRect(0, 0, 1920, 1080), empty.Screen);

        var many = string.Join(",", Enumerable.Range(0, 20).Select(i => $$"""{"text":"line {{i}}","x":1,"y":{{i * 30}},"w":50,"h":20}"""));
        var capped = ScreenContextTools.Normalize($$"""{"ok":true,"window":{"title":"t","x":0,"y":0,"w":10,"h":10},"ocr":[{{many}}]}""", maxItems: 5);
        Assert.Equal(5, capped.Items.Count);
        Assert.EndsWith("\n[cut]", ScreenContextTools.ForModel(capped, maxChars: 30));

        // an OCR line without a usable box / text is skipped but its number is kept (ids follow the raw position)
        var skip = ScreenContextTools.Normalize("""{"ok":true,"window":{"title":"t","x":0,"y":0,"w":10,"h":10},"ocr":[{"text":"","x":1,"y":1,"w":5,"h":5},{"text":"keep","x":1,"y":1,"w":5,"h":5},{"text":"nobox"}],"uiaTruncated":true,"ocrError":"engine missing"}""");
        Assert.Equal(new[] { "o2" }, skip.Items.Select(i => i.Id).ToArray());
        Assert.Contains("the control list was cut at its limit", skip.Notes);
        Assert.Contains("OCR unavailable: engine missing", skip.Notes);

        var longText = new string('a', 500) + "   \n  b";
        var clipped = ScreenContextTools.Normalize($$"""{"ok":true,"window":{"title":"t","x":0,"y":0,"w":10,"h":10},"ocr":[{"text":"{{longText.Replace("\n", "\\n")}}","x":1,"y":1,"w":5,"h":5}]}""");
        Assert.Equal(240, clipped.Items[0].Text.Length);
    }

    [Fact]
    public void Context_normalize_accepts_a_JsonElement()
    {
        using var doc = JsonDocument.Parse(RawJson);
        Assert.Equal(5, ScreenContextTools.Normalize(doc.RootElement).Items.Count);
    }

    // ---- grounding ----
    [Fact]
    public void Grounding_an_invented_anchor_is_dropped_and_counted_never_moved()
    {
        var v = V("""{"title":"T","spoken":"s","items":[{"type":"note","anchor":"o1","text":"Revenue is up"},{"type":"note","anchor":"o99","text":"invented"},{"type":"highlight","anchor":"zz"},{"type":"arrow","from":"o1","to":"o77"},{"type":"explode","anchor":"o1"}]}""");
        Assert.Equal(new[] { "note" }, v.Spec.Items.Select(i => i.Type).ToArray());
        Assert.Equal("o1", ((SpecNote)v.Spec.Items[0]).Anchor);
        Assert.Equal(4, v.Dropped);
        Assert.Contains(v.DroppedItems, d => d.Why.Contains("o99"));
        Assert.Contains(v.DroppedItems, d => d.Why.Contains("unknown item type"));
        Assert.False(v.IsEmpty);
        Assert.Null(ScreenSpecValidator.Validate("not json", Ctx, ScreenLang.English));
    }

    [Fact]
    public void Grounding_all_invented_means_empty_not_a_generic_answer()
    {
        var v = V("""{"title":"T","spoken":"s","items":[{"type":"note","anchor":"o9","text":"x"},{"type":"step","anchor":"o8","text":"y"}]}""");
        Assert.True(v.IsEmpty); Assert.Equal(2, v.Dropped);
    }

    [Fact]
    public void Item_rules_highlight_needs_anchor_step_needs_anchor_empty_text_dropped_general_note_allowed()
    {
        var v = V("""{"title":"T","spoken":"s","items":[{"type":"highlight"},{"type":"step","text":"no anchor"},{"type":"note","anchor":"o1","text":"   "},{"type":"note","anchor":null,"text":"whole page"},{"type":"step","anchor":"u1","text":"Press Save"},{"type":"arrow","from":"o1","to":"o2","label":"because"}]}""");
        Assert.Equal(3, v.Dropped);
        Assert.Contains(v.DroppedItems, d => d.Why == "a highlight needs an anchor");
        Assert.Contains(v.DroppedItems, d => d.Why == "a step needs an anchor");
        Assert.Contains(v.DroppedItems, d => d.Why == "empty text");
        Assert.Equal(3, v.Spec.Items.Count);
        Assert.Null(((SpecNote)v.Spec.Items[0]).Anchor);
        Assert.Equal("u1", ((SpecStep)v.Spec.Items[1]).Anchor);
        var arrow = Assert.IsType<SpecArrow>(v.Spec.Items[2]);
        Assert.Equal(("o1", "o2", "because"), (arrow.From, arrow.To, arrow.Label));
    }

    [Fact]
    public void Diagram_is_validated_ids_edges_one_only()
    {
        var v = V("""{"title":"Flow","spoken":"s","items":[{"type":"diagram","title":"Why profit rose","nodes":[{"id":"a","label":"New supplier"},{"id":"b","label":"Lower costs"},{"id":"c","label":"Higher profit"},{"id":"a","label":"dup"}],"edges":[{"from":"a","to":"b","label":"gives"},{"from":"b","to":"c"},{"from":"c","to":"zzz"},{"from":"a","to":"a"}]},{"type":"diagram","nodes":[{"id":"x","label":"x"},{"id":"y","label":"y"}],"edges":[]}]}""");
        Assert.Single(v.Spec.Items);
        var d = Assert.IsType<SpecDiagram>(v.Spec.Items[0]);
        Assert.Equal(3, d.Nodes.Count); Assert.Equal(2, d.Edges.Count);
        Assert.Equal("New supplier", d.Nodes[0].Label);   // the first duplicate wins
        Assert.Contains(v.DroppedItems, x => x.Why == "only one diagram");
        var one = V("""{"items":[{"type":"diagram","nodes":[{"id":"a","label":"only"}]}]}""");
        Assert.True(one.IsEmpty); Assert.Equal("a diagram needs at least 2 nodes", one.DroppedItems[0].Why);
    }

    // ---- hostile model answers ----
    [Theory]
    [InlineData("")]
    [InlineData("sorry I cannot")]
    [InlineData("[1,2,3]")]
    [InlineData("{\"items\":\"nope\"}")]
    [InlineData("{\"title\":\"no items\"}")]
    [InlineData("{ broken json")]
    [InlineData("} reversed {")]
    public void Hostile_answers_that_are_not_a_spec_return_null(string raw) =>
        Assert.Null(ScreenSpecValidator.Validate(raw, Ctx, ScreenLang.English));

    [Fact]
    public void Hostile_null_input_returns_null_and_non_object_json_elements_too()
    {
        Assert.Null(ScreenSpecValidator.Validate((string?)null, Ctx, ScreenLang.English));
        using var arr = JsonDocument.Parse("[1]");
        Assert.Null(ScreenSpecValidator.Validate(arr.RootElement, Ctx, ScreenLang.English));
        using var num = JsonDocument.Parse("5");
        Assert.Null(ScreenSpecValidator.Validate(num.RootElement, Ctx, ScreenLang.English));
    }

    [Fact]
    public void Fenced_json_think_tags_and_prose_around_it_are_accepted()
    {
        const string body = """{"title":"T","spoken":"s","items":[{"type":"highlight","anchor":"o3"}]}""";
        foreach (var raw in new[] { "```json\n" + body + "\n```", "<think>maybe {\"x\":1}</think>" + body, "Sure! Here you go: " + body + " hope it helps", "```" + body + "```" })
        {
            var v = ScreenSpecValidator.Validate(raw, Ctx, ScreenLang.English);
            Assert.NotNull(v); Assert.Single(v!.Spec.Items);
        }
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(body));   // a JSON string holding JSON
        Assert.NotNull(ScreenSpecValidator.Validate(doc.RootElement, Ctx, ScreenLang.English));
    }

    [Fact]
    public void Hostile_types_wrong_shapes_huge_text_and_too_many_items_are_survived()
    {
        var huge = new string('x', 100_000);
        var junk = V("{\"title\":123,\"spoken\":null,\"items\":[null,5,\"note\",[],{\"type\":7},{\"type\":null},{\"type\":\"note\",\"anchor\":5,\"text\":\"a\"},{\"type\":\"note\",\"anchor\":\"o1\",\"text\":{\"a\":1}},{\"type\":\"note\",\"anchor\":\"o1\",\"text\":\"" + huge + "\"},{\"type\":\"diagram\",\"nodes\":\"oops\",\"edges\":7}]}");
        Assert.Equal("123", junk.Spec.Title);
        Assert.Equal("", junk.Spec.Spoken);
        var note = Assert.Single(junk.Spec.Items.OfType<SpecNote>());
        Assert.Equal(200, note.Text.Length);   // text capped, nothing else got through
        Assert.Equal(9, junk.Dropped);

        var many = string.Join(",", Enumerable.Range(0, 30).Select(_ => """{"type":"highlight","anchor":"o1"}"""));
        var capped = V("{\"items\":[" + many + "]}");
        Assert.Equal(10, capped.Spec.Items.Count);   // 14 read, 10 kept

        var longTitle = V("{\"title\":\"" + huge + "\",\"spoken\":\"" + huge + "\",\"items\":[]}");
        Assert.Equal(50, longTitle.Spec.Title.Length); Assert.Equal(260, longTitle.Spec.Spoken.Length); Assert.True(longTitle.IsEmpty);

        var deep = "{\"items\":[" + string.Concat(Enumerable.Repeat("[", 5000)) + "]}";
        Assert.Null(ScreenSpecValidator.Validate(deep, Ctx, ScreenLang.English));   // too deep -> not JSON, no crash
    }

    [Fact]
    public void Step_text_is_capped_at_100_and_ids_are_slugged_to_16()
    {
        var v = V("{\"items\":[{\"type\":\"step\",\"anchor\":\"o1\",\"text\":\"" + new string('s', 300) + "\"},{\"type\":\"diagram\",\"nodes\":[{\"id\":\"a b!c\",\"label\":\"A\"},{\"id\":\"" + new string('z', 40) + "\",\"label\":\"B\"}],\"edges\":[]}]}");
        Assert.Equal(100, ((SpecStep)v.Spec.Items[0]).Text.Length);
        var d = (SpecDiagram)v.Spec.Items[1];
        Assert.Equal("abc", d.Nodes[0].Id); Assert.Equal(16, d.Nodes[1].Id.Length);
    }

    // ---- three languages ----
    [Theory]
    [InlineData("Revenue badh gaya hai", ScreenLang.Hinglish, true)]
    [InlineData("राजस्व बढ़ गया है", ScreenLang.Hinglish, false)]
    [InlineData("राजस्व 12 प्रतिशत बढ़ा (Q3)", ScreenLang.Hindi, true)]
    [InlineData("Revenue grew", ScreenLang.Hindi, false)]
    [InlineData("Revenue grew", ScreenLang.English, true)]
    [InlineData("राजस्व बढ़ा", ScreenLang.English, false)]
    [InlineData("123 !", ScreenLang.Hindi, true)]
    [InlineData("", ScreenLang.Hinglish, true)]
    public void LangFits_checks_the_script(string text, ScreenLang lang, bool fits) =>
        Assert.Equal(fits, ScreenLanguage.LangFits(text, lang));

    [Fact]
    public void ScriptShare_values()
    {
        Assert.Null(ScreenLanguage.ScriptShare("123 !"));
        Assert.Null(ScreenLanguage.ScriptShare(null));
        Assert.Equal(1.0, ScreenLanguage.ScriptShare("हिंदी"));
        Assert.Equal(0.0, ScreenLanguage.ScriptShare("english"));
        Assert.InRange(ScreenLanguage.ScriptShare("राजस्व revenue")!.Value, 0.01, 0.99);
    }

    [Fact]
    public void Prompt_carries_the_language_rule_the_window_text_and_the_clipped_request()
    {
        foreach (var l in ScreenLanguage.All)
        {
            var p = ScreenPrompts.PromptFor("explain", l, Ctx);
            Assert.Contains(ScreenLanguage.LangRule(l), p);
            Assert.StartsWith($"Language: {ScreenLanguage.ToWire(l)}. ", p);
            Assert.Contains("o1 Revenue grew", p);
            Assert.EndsWith("Answer:", p);
        }
        Assert.Equal(400, ScreenContextTools.Clip(new string('r', 900), 400).Length);
        Assert.Contains("never invent one", ScreenPrompts.ExplainSystem);
    }

    [Theory]
    [InlineData("english", ScreenLang.English)]
    [InlineData("HINDI", ScreenLang.Hindi)]
    [InlineData(" hinglish ", ScreenLang.Hinglish)]
    public void Wire_names_parse(string wire, ScreenLang expect)
    {
        Assert.Equal(expect, ScreenLanguage.Parse(wire));
        Assert.Equal(expect, ScreenLanguage.Parse(ScreenLanguage.ToWire(expect)));
    }

    [Fact]
    public void Unknown_wire_name_is_null_or_english()
    {
        Assert.Null(ScreenLanguage.Parse("klingon")); Assert.Null(ScreenLanguage.Parse(null));
        Assert.Equal(ScreenLang.English, ScreenLanguage.ParseOrEnglish("klingon"));
    }

    [Theory]
    [InlineData("explain this page in Hindi", ScreenLang.English, ScreenLang.Hindi)]
    [InlineData("isko Hinglish mein samjhao", ScreenLang.English, ScreenLang.Hinglish)]
    [InlineData("इस पेज को हिंदी में समझाओ", ScreenLang.English, ScreenLang.Hindi)]
    [InlineData("इसे हिन्दी मे बताओ", ScreenLang.Hinglish, ScreenLang.Hindi)]
    [InlineData("explain in English", ScreenLang.Hindi, ScreenLang.English)]
    [InlineData("english mein batao", ScreenLang.Hinglish, ScreenLang.English)]
    [InlineData("इसे अंग्रेज़ी में बताओ", ScreenLang.Hindi, ScreenLang.English)]
    [InlineData("hinglish me batao", ScreenLang.Hindi, ScreenLang.Hinglish)]
    [InlineData("इसे समझाओ", ScreenLang.English, ScreenLang.Hindi)]                 // own Devanagari script
    [InlineData("isko samjhao kya hai yeh", ScreenLang.English, ScreenLang.Hinglish)] // Hinglish words
    [InlineData("explain this page", ScreenLang.English, ScreenLang.English)]
    [InlineData("explain this page", ScreenLang.Hinglish, ScreenLang.Hinglish)]      // the page / voice language is kept
    [InlineData("samjhao", ScreenLang.English, ScreenLang.English)]                    // one Hinglish word is not enough
    [InlineData("the hindi word for water", ScreenLang.English, ScreenLang.English)]  // a language name alone is not a request
    [InlineData("", ScreenLang.Hindi, ScreenLang.Hindi)]
    public void PickLang_decides_the_language(string request, ScreenLang fallback, ScreenLang expected) =>
        Assert.Equal(expected, ScreenLanguage.Pick(request, fallback));

    [Fact]
    public void PickLang_null_request_uses_the_fallback() => Assert.Equal(ScreenLang.Hindi, ScreenLanguage.Pick(null, ScreenLang.Hindi));

    // ---- language mismatch is counted per text, in all three languages ----
    [Theory]
    [InlineData(ScreenLang.English, "Revenue means sales income", "राजस्व का मतलब बिक्री से आय है", 0, 3)]
    [InlineData(ScreenLang.Hindi, "राजस्व का मतलब बिक्री से आय है", "Revenue means sales income", 0, 3)]
    [InlineData(ScreenLang.Hinglish, "Revenue ka matlab hai bikri se kamai", "राजस्व का मतलब बिक्री से आय है", 0, 3)]
    public void LangMismatch_counts_texts_in_the_wrong_script(ScreenLang lang, string good, string bad, int goodMismatch, int badMismatch)
    {
        string Answer(string t) => JsonSerializer.Serialize(new { title = t, spoken = t, items = new object[] { new { type = "note", anchor = "o1", text = t } } });
        Assert.Equal(goodMismatch, V(Answer(good), lang).Spec.LangMismatch);
        Assert.Equal(badMismatch, V(Answer(bad), lang).Spec.LangMismatch);
        Assert.Equal(lang, V(Answer(good), lang).Spec.Lang);
    }

    [Fact]
    public void LangMismatch_looks_at_diagram_nodes_edges_and_arrow_labels_too()
    {
        var v = V("""{"title":"T","spoken":"s","items":[{"type":"arrow","from":"o1","to":"o2","label":"कारण"},{"type":"diagram","title":"फ्लो","nodes":[{"id":"a","label":"स्रोत"},{"id":"b","label":"Result"}],"edges":[{"from":"a","to":"b","label":"गives"}]}]}""");
        // English requested: arrow label, diagram title, node a, edge label (mixed, share > 0.1) are wrong; "T", "s", "Result" fit
        Assert.Equal(4, v.Spec.LangMismatch);
    }

    [Fact]
    public async Task Failure_context_helper_and_source_contract_are_usable()
    {
        var f = ScreenContext.Failure("x");
        Assert.False(f.Ok); Assert.Equal("x", f.Error);
        IScreenContextSource src = new FakeSource(Ctx);
        Assert.Same(Ctx, await src.ReadAsync(CancellationToken.None));
    }

    private sealed class FakeSource(ScreenContext c) : IScreenContextSource
    {
        public Task<ScreenContext?> ReadAsync(CancellationToken ct) => Task.FromResult<ScreenContext?>(c);
    }
}
