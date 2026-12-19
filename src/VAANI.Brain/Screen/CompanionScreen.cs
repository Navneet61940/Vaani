// Port of the original screen-explain design ScreenCompanion (lines 165-193): explain() with one corrective retry, honest failure codes, clear().
// The model is an injected delegate (no network / GPU here); the screen comes from an IScreenContextSource.
using System.Diagnostics;

namespace VAANI.Brain.Screen;

/// <summary>Honest failure codes (wire names are the legacy ones).</summary>
public enum ScreenFailureCode { NoModel, ScreenUnreadable, NothingToRead, NoGroundedItems, BadModelAnswer, ModelError }

public static class ScreenFailureCodes
{
    public static string ToWire(this ScreenFailureCode c) => c switch
    {
        ScreenFailureCode.NoModel => "NO_MODEL",
        ScreenFailureCode.ScreenUnreadable => "SCREEN_UNREADABLE",
        ScreenFailureCode.NothingToRead => "NOTHING_TO_READ",
        ScreenFailureCode.NoGroundedItems => "NO_GROUNDED_ITEMS",
        ScreenFailureCode.BadModelAnswer => "BAD_MODEL_ANSWER",
        _ => "MODEL_ERROR",
    };
}

/// <summary>system prompt, user prompt, cancellation -> the model's raw text answer.</summary>
public delegate Task<string> ScreenModel(string system, string prompt, CancellationToken ct);

public sealed record ScreenExplainResult(
    bool Ok, ScreenFailureCode? Code, string? Error, string Reply, long Ms,
    Overlay? Overlay = null,
    IReadOnlyList<DroppedItem>? Dropped = null,
    IReadOnlyList<string>? Limits = null,
    string? OcrLang = null,
    ScreenLang Lang = ScreenLang.English)
{
    public string? CodeWire => Code?.ToWire();
}

public sealed record ScreenClearResult(bool Ok, bool Cleared, string Reply);

public sealed class ScreenCompanion
{
    private readonly ScreenModel? _model;
    private readonly IScreenContextSource _source;
    private readonly TimeProvider _time;
    private readonly Action<string, IReadOnlyDictionary<string, object?>>? _onEvent;

    public OverlayStore Store { get; }

    public ScreenCompanion(ScreenModel? model, IScreenContextSource source, OverlayStore? store = null, TimeProvider? time = null,
        Action<string, IReadOnlyDictionary<string, object?>>? onEvent = null)
    {
        _model = model; _source = source; _time = time ?? TimeProvider.System; Store = store ?? new OverlayStore(_time); _onEvent = onEvent;
    }

    public Overlay? Current() => Store.Get();

    public ScreenClearResult Clear(ScreenLang lang = ScreenLang.English)
    {
        var had = Store.Clear();
        _onEvent?.Invoke("OVERLAY_CLEARED", new Dictionary<string, object?> { ["had"] = had });
        var say = ScreenSay.For(lang);
        return new ScreenClearResult(true, had, had ? say.Cleared : say.None);
    }

    /// <summary>
    /// Explain the window the person is looking at. The language is <paramref name="lang"/> when given, else picked from the request
    /// (named language > <paramref name="fallbackLang"/> if not English > request script / Hinglish words).
    /// </summary>
    public async Task<ScreenExplainResult> ExplainAsync(string request, ScreenLang? lang = null, ScreenLang fallbackLang = ScreenLang.English, CancellationToken ct = default)
    {
        var l = lang ?? ScreenLanguage.Pick(request, fallbackLang);
        var sw = Stopwatch.StartNew();
        ScreenExplainResult Fail(ScreenFailureCode code, string why) =>
            new(false, code, why, ScreenSay.For(l).Fail(why), sw.ElapsedMilliseconds, Lang: l);

        if (_model is null) return Fail(ScreenFailureCode.NoModel, "no language model is ready");
        var ctx = await _source.ReadAsync(ct).ConfigureAwait(false);
        if (ctx is null || !ctx.Ok) return Fail(ScreenFailureCode.ScreenUnreadable, ctx?.Error ?? "the screen could not be read");
        if (ctx.Items.Count == 0 && ctx.DocText.Count == 0)
        {
            var t = ctx.Window.Title; if (t.Length > 40) t = t[..40];
            return Fail(ScreenFailureCode.NothingToRead, $"nothing readable in \"{t}\" ({(ctx.Notes.Count > 0 ? string.Join("; ", ctx.Notes) : "no text found")})");
        }

        SpecValidation? res = null; string? bad = null;
        for (var attempt = 0; attempt < 2 && res is null; attempt++)
        {
            var prompt = ScreenPrompts.PromptFor(request, l, ctx) + (bad is not null ? $"\n(Your last answer was rejected: {bad}. Answer again, correctly.)" : "");
            string raw;
            try { raw = await _model(ScreenPrompts.ExplainSystem, prompt, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e) { var m = e.Message; return Fail(ScreenFailureCode.ModelError, m.Length > 160 ? m[..160] : m); }

            var v = ScreenSpecValidator.Validate(raw, ctx, l);
            if (v is null) { bad = "it was not valid JSON"; continue; }
            if (v.IsEmpty)
            {
                bad = $"no item was anchored to the screen ({(v.Dropped > 0 ? string.Join("; ", v.DroppedItems.Select(d => d.Why).Take(3)) : "empty")})";
                if (attempt == 1) return Fail(ScreenFailureCode.NoGroundedItems, bad);
                continue;
            }
            if (v.Spec.LangMismatch > 0 && attempt == 0)
            {
                bad = $"{v.Spec.LangMismatch} text(s) were not in {ScreenLanguage.ToWire(l)}. {ScreenLanguage.LangRule(l)}";
                continue;
            }
            res = v;
        }
        if (res is null) return Fail(ScreenFailureCode.BadModelAnswer, bad ?? "the model gave no usable answer");

        var shapes = OverlayLayout.Layout(res.Spec, ctx);
        var req = ScreenContextTools.Clip(request, 200);
        var overlay = Store.Set(new Overlay("", default, default, l, res.Spec.Title, res.Spec.Spoken, ctx.Window, ctx.Screen, shapes, req));
        var limits = ctx.Notes.ToList();
        if (res.Spec.LangMismatch > 0) limits.Add($"{res.Spec.LangMismatch} text(s) are not fully in {ScreenLanguage.ToWire(l)}");
        _onEvent?.Invoke("OVERLAY_SHOWN", new Dictionary<string, object?> { ["id"] = overlay.Id, ["items"] = res.Spec.Items.Count, ["dropped"] = res.Dropped, ["window"] = ctx.Window.Title });
        var reply = $"{(res.Spec.Spoken.Length > 0 ? res.Spec.Spoken + " " : "")}{ScreenSay.For(l).Placed(res.Spec.Items.Count, res.Dropped)}".Trim();
        return new ScreenExplainResult(true, null, null, reply, sw.ElapsedMilliseconds, overlay, res.DroppedItems, limits, ctx.OcrLang, l);
    }
}
