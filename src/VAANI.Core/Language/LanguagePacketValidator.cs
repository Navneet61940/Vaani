// STRICT validation of the language/wake packet a model returns (wave 2, A3.1). Modelled on VAANI.Brain/Ears/ValidatorEarsPacket.cs but
// deliberately stricter: the Ears validator cuts the first '{'..last '}' out of any text and defaults a bad confidence to 0.5; this one does
// NOT guess. Accepted input is exactly one JSON object with exactly these four members:
//   language      : "english" | "hindi" | "hinglish"           (JSON string, exact lower-case)
//   switchRequest : "none" | "english" | "hindi" | "hinglish"  (JSON string, exact lower-case)
//   addressed     : "yes" | "no" | "unsure"                     (JSON string, exact lower-case)
//   confidence    : JSON number, finite, 0 <= c <= 1
// Rejected (typed LanguagePacketFailure, the packet is null): empty input, more than MaxRawChars characters, anything that is not a single
// JSON object (prose before/after, code fences, arrays, NaN / Infinity literals, comments, trailing commas), unknown or duplicate members,
// a missing member, a wrong-case or unknown enum value, a non-string enum value, a confidence that is a string / bool / null or outside 0..1.
// One tolerance, documented: a single CLOSED <think>...</think> block at the very start is dropped (reasoning models emit it before the
// answer); an unclosed <think> is rejected. Never throws.
using System.Text.Json;

namespace VAANI.Core.Language;

public static class LanguagePacketValidator
{
    public const int MaxRawChars = 1024;
    private const int MaxDepth = 4;
    private const string ThinkOpen = "<think>", ThinkClose = "</think>";

    private static readonly JsonDocumentOptions Options = new()
    {
        MaxDepth = MaxDepth,
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
    };

    /// <summary>Validates one model answer. <paramref name="by"/> is stamped on the packet ("model" by default).</summary>
    public static LanguagePacketValidation Validate(string? raw, string by = LanguageWire.By_Model)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(raw)) return Fail(LanguagePacketFailure.Empty, "empty answer");
            if (raw.Length > MaxRawChars) return Fail(LanguagePacketFailure.TooLarge, $"answer longer than {MaxRawChars} characters");

            var s = raw.Trim();
            if (s.StartsWith(ThinkOpen, StringComparison.Ordinal))
            {
                var close = s.IndexOf(ThinkClose, ThinkOpen.Length, StringComparison.Ordinal);
                if (close < 0) return Fail(LanguagePacketFailure.NotJson, "unclosed <think> block");
                s = s[(close + ThinkClose.Length)..].Trim();
            }
            if (s.Length == 0) return Fail(LanguagePacketFailure.Empty, "nothing after the <think> block");
            if (s[0] != '{' || s[^1] != '}') return Fail(LanguagePacketFailure.NotJson, "answer is not exactly one JSON object");

            JsonDocument doc;
            try { doc = JsonDocument.Parse(s, Options); }
            catch (JsonException) { return Fail(LanguagePacketFailure.NotJson, "answer is not valid JSON"); }

            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return Fail(LanguagePacketFailure.NotObject, "answer is not a JSON object");

                JsonElement? lang = null, sw = null, addr = null, conf = null;
                foreach (var p in root.EnumerateObject())
                {
                    switch (p.Name)
                    {
                        case LanguageWire.FieldLanguage:
                            if (lang is not null) return Dup(p.Name);
                            lang = p.Value; break;
                        case LanguageWire.FieldSwitch:
                            if (sw is not null) return Dup(p.Name);
                            sw = p.Value; break;
                        case LanguageWire.FieldAddressed:
                            if (addr is not null) return Dup(p.Name);
                            addr = p.Value; break;
                        case LanguageWire.FieldConfidence:
                            if (conf is not null) return Dup(p.Name);
                            conf = p.Value; break;
                        default:
                            return Fail(LanguagePacketFailure.UnknownField, "unknown member in the answer");
                    }
                }

                if (lang is null) return Missing(LanguageWire.FieldLanguage);
                if (sw is null) return Missing(LanguageWire.FieldSwitch);
                if (addr is null) return Missing(LanguageWire.FieldAddressed);
                if (conf is null) return Missing(LanguageWire.FieldConfidence);

                if (lang.Value.ValueKind != JsonValueKind.String || !LanguageWire.TryParseLanguage(lang.Value.GetString(), out var language))
                    return Fail(LanguagePacketFailure.BadEnum, "language is not one of english|hindi|hinglish");
                if (sw.Value.ValueKind != JsonValueKind.String || !LanguageWire.TryParseSwitch(sw.Value.GetString(), out var switchRequest))
                    return Fail(LanguagePacketFailure.BadEnum, "switchRequest is not one of none|english|hindi|hinglish");
                if (addr.Value.ValueKind != JsonValueKind.String || !LanguageWire.TryParseAddressed(addr.Value.GetString(), out var addressed))
                    return Fail(LanguagePacketFailure.BadEnum, "addressed is not one of yes|no|unsure");

                if (conf.Value.ValueKind != JsonValueKind.Number || !conf.Value.TryGetDouble(out var c) || !double.IsFinite(c) || c < 0 || c > 1)
                    return Fail(LanguagePacketFailure.BadConfidence, "confidence is not a number in 0..1");

                return new LanguagePacketValidation(new LanguagePacket(language, switchRequest, addressed, c, by), LanguagePacketFailure.None, "");
            }
        }
        catch (Exception)
        {
            // depth overflow, out-of-memory on a pathological string, etc.: an unusable answer is a typed failure, never a crash
            return Fail(LanguagePacketFailure.NotJson, "answer could not be read");
        }
    }

    private static LanguagePacketValidation Fail(LanguagePacketFailure f, string detail) => new(null, f, detail);
    private static LanguagePacketValidation Dup(string name) => Fail(LanguagePacketFailure.DuplicateField, $"member '{name}' appears twice");
    private static LanguagePacketValidation Missing(string name) => Fail(LanguagePacketFailure.MissingField, $"member '{name}' is missing");
}
