// Brain-Ears packet validation (A4a). 
//   lines 77-81  parseJson            -> EarsPacketValidator.ExtractObject
//   lines 84-95  validateVoicePacket  -> EarsPacketValidator.Validate
// A model answer becomes a validated packet, or null when it is not usable: it is never guessed into shape.
// Differences from the JS source (deliberate, documented):
//   - <think> stripping is a linear scan (the JS lazy regex is quadratic on many unclosed tags). An unclosed <think> keeps only the text
//     after it (a JSON object must follow it to count); a stray closing </think> (a template that pre-opened the block) keeps only the text
//     after the last one.
//   - confidence: a JSON number or a numeric string is used (as JS Number() would); null / booleans / arrays / objects / missing -> 0.5
//     (JS Number(null) and Number(false) give 0, Number(true) gives 1). Non-finite -> 0.5, then clamped to 0..1.
//   - duplicate keys: the last occurrence wins, as with JSON.parse.
//   - never throws: every exception (depth limit, malformed text, huge input) gives null.
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VAANI.Brain.Ears;

public static class EarsPacketValidator
{
    public const int ReasonMax = 100;
    public const int MaxJsonDepth = 32;
    public const string NoTargetReason = "no running task matches the name";
    public const string NoPendingReason = "no question was pending";

    private const string ThinkOpen = "<think>", ThinkClose = "</think>";
    private static readonly Regex Fence = new("```(?:json)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
    private static readonly JsonDocumentOptions JsonOptions = new() { MaxDepth = MaxJsonDepth, AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow };

    /// <summary>Port of validateVoicePacket + parseJson. Null ctx is the empty situation. Never throws.</summary>
    public static EarsPacket? Validate(string? raw, EarsContext ctx)
    {
        try
        {
            ctx ??= EarsContext.Empty;
            var json = ExtractObject(raw);
            if (json is null) return null;
            using var doc = JsonDocument.Parse(json, JsonOptions);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            JsonElement? actEl = null, addrEl = null, confEl = null, targetEl = null, reasonEl = null;
            foreach (var p in root.EnumerateObject())   // last duplicate wins, as JSON.parse
            {
                switch (p.Name)
                {
                    case "act": actEl = p.Value; break;
                    case "addressed": addrEl = p.Value; break;
                    case "confidence": confEl = p.Value; break;
                    case "target": targetEl = p.Value; break;
                    case "reason": reasonEl = p.Value; break;
                }
            }

            if (actEl is not { ValueKind: JsonValueKind.String } a || !EarsWire.TryParseAct(a.GetString(), out var act)) return null;
            if (addrEl is not { ValueKind: JsonValueKind.String } d || !EarsWire.TryParseAddressed(d.GetString(), out var addressed)) return null;

            var confidence = ReadConfidence(confEl);

            string? target = null;
            if (targetEl is { ValueKind: JsonValueKind.String } t)
            {
                var tv = t.GetString();
                if (!string.IsNullOrEmpty(tv) && (ctx.Running ?? []).Any(r => r is not null && string.Equals(r.Id, tv, StringComparison.Ordinal)))
                    target = tv;
            }

            if (act == EarsAct.CancelOne && target is null)
                return new EarsPacket(addressed, EarsAct.Unclear, null, Math.Min(confidence, 0.5), NoTargetReason, "model", InvalidTarget: true);
            if (act != EarsAct.CancelOne) target = null;
            if (act == EarsAct.AnswerPending && string.IsNullOrEmpty(ctx.Pending))
                return new EarsPacket(addressed, EarsAct.Task, null, Math.Min(confidence, 0.6), NoPendingReason, "model");

            var reason = reasonEl is { ValueKind: JsonValueKind.String } r ? EarsText.Clip(r.GetString(), ReasonMax) : "";
            return new EarsPacket(addressed, act, target, confidence, reason, "model");
        }
        catch (Exception)
        {
            // JsonException, depth overflow, regex timeout, out-of-range: an unusable answer is "no packet", never a crash of the ears.
            return null;
        }
    }

    /// <summary>
    /// Port of parseJson: drop &lt;think&gt; blocks and ``` fences, then cut from the first '{' to the last '}'. Null when there is no
    /// candidate object. Does not parse.
    /// </summary>
    public static string? ExtractObject(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return null;
        var s = StripThink(raw);
        if (s.Contains("```", StringComparison.Ordinal)) s = Fence.Replace(s, "");
        var a = s.IndexOf('{');
        var b = s.LastIndexOf('}');
        if (a < 0 || b <= a) return null;
        return s.Substring(a, b - a + 1);
    }

    private static string StripThink(string s)
    {
        // closed blocks: leftmost <think> to the nearest following </think>, repeatedly (same matches as /<think>[\s\S]*?<\/think>/g)
        if (s.Contains(ThinkOpen, StringComparison.Ordinal))
        {
            var sb = new System.Text.StringBuilder(s.Length);
            var i = 0;
            while (i < s.Length)
            {
                var open = s.IndexOf(ThinkOpen, i, StringComparison.Ordinal);
                if (open < 0) { sb.Append(s, i, s.Length - i); break; }
                var close = s.IndexOf(ThinkClose, open + ThinkOpen.Length, StringComparison.Ordinal);
                if (close < 0)
                {
                    // an unclosed <think>: only a JSON object AFTER the tag can still be the answer (no object there -> no packet)
                    return s[(open + ThinkOpen.Length)..];
                }
                sb.Append(s, i, open - i);
                i = close + ThinkClose.Length;
            }
            s = sb.ToString();
        }
        return StripStrayClose(s);
    }

    private static string StripStrayClose(string s)
    {
        var last = s.LastIndexOf(ThinkClose, StringComparison.Ordinal);
        return last < 0 ? s : s[(last + ThinkClose.Length)..];
    }

    private static double ReadConfidence(JsonElement? el)
    {
        double c;
        switch (el?.ValueKind)
        {
            case JsonValueKind.Number:
                if (!el.Value.TryGetDouble(out c)) return 0.5;
                break;
            case JsonValueKind.String:
                var s = el.Value.GetString()?.Trim();
                if (string.IsNullOrEmpty(s) || !double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out c)) return 0.5;
                break;
            default:
                return 0.5;
        }
        if (!double.IsFinite(c)) return 0.5;
        return Math.Min(1, Math.Max(0, c));
    }
}
