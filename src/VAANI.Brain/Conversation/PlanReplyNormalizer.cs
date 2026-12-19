// Tolerant extraction of the planner's JSON object (tester PC 2026-12-13: the cloud brain became Qwen4-35B-A3B; its replies were ALLOWED and answered
// within ~4 s, yet every turn was "the answer could not be used"). This layer sits IN FRONT of the strict ConversationPlanValidator: the planner first
// validates the raw text strictly; only when that fails does it normalise the text here and validate the result again with the SAME strict validator.
// Nothing here can make a plan pass a check it would fail: it never invents a field, never changes an enum value, never drops a duplicate key.
//
// What is normalised (only where it is unambiguous):
//   - a leading BOM;
//   - a <think>...</think> block (or a bare "</think>") that comes BEFORE the JSON object; an unterminated leading "<think>" means everything after it is
//     reasoning (no answer: has_think_block). Tags that sit inside the object's strings are content and are left alone;
//   - one Markdown fence (``` or ```json) that opens before the object: its inside is taken (text outside the fence is ignored; another language: rejected);
//   - leading prose (a visible reasoning preamble: some local servers never print special tokens, so a thinking answer arrives as "reasoning, blank lines, answer"):
//     the ONE balanced top-level object that ENDS the reply is taken (string-aware brace matching). Prose AFTER the object, or two objects, is ambiguous:
//     rejected;
//   - smart quotes used as the JSON quotes (only when the reply has no ASCII double quote at all);
//   - trailing commas before } or ] (outside strings);
//   - key case of the KNOWN keys ("Kind" -> "kind") at the root and in action / work / memory; if both spellings are present: rejected (duplicate);
//   - "true" / "false" strings for the two known boolean fields (needs_big_brain, clarifying_question) only.
// A root that is an array, a reply over ConversationPlanValidator.MaxRawChars, an empty reply, a truncated object: rejected with their shape class.
// Never throws.
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VAANI.Brain.Conversation;

/// <summary>Shape classes of an unusable planner reply (logged as brain.unusable, put on turn.summary and into the Brain note). Never text of the reply.</summary>
public static class PlanReplyShapes
{
    public const string Empty = "empty";
    public const string NoJson = "no_json";
    public const string HasThinkBlock = "has_think_block";
    public const string FencedJson = "fenced_json";
    public const string ProseThenJson = "prose_then_json";
    public const string TruncatedJson = "truncated_json";
    public const string ArrayNotObject = "array_not_object";
    public const string TooLong = "too_long";
    public const string SchemaInvalidPrefix = "schema_invalid:";

    public static string SchemaInvalid(string field) => SchemaInvalidPrefix + (string.IsNullOrWhiteSpace(field) ? "unknown" : field);

    /// <summary>True for every value this class can produce (tests: a shape is always one of the closed classes).</summary>
    public static bool IsKnown(string? shape) => shape is Empty or NoJson or HasThinkBlock or FencedJson or ProseThenJson or TruncatedJson or ArrayNotObject or TooLong
        || (shape is not null && shape.StartsWith(SchemaInvalidPrefix, StringComparison.Ordinal) && shape.Length > SchemaInvalidPrefix.Length);

    /// <summary>The field a strict validator reason names ("confidence must be ..." -> "confidence"). Closed output: a known field name, "duplicate_key",
    /// "syntax", "structure" or "unknown". Never echoes the reason text.</summary>
    public static string FieldOf(string? reason)
    {
        var r = reason ?? "";
        if (r.Length == 0) return "unknown";
        if (r.StartsWith("duplicate key", StringComparison.Ordinal)) return "duplicate_key";
        if (r.StartsWith("unparseable", StringComparison.Ordinal)) return "syntax";
        if (r.StartsWith("the answer is not one JSON object", StringComparison.Ordinal) || r.StartsWith("root is not an object", StringComparison.Ordinal)) return "structure";
        if (r.StartsWith("a clarifying question", StringComparison.Ordinal)) return "clarifying_question";
        if (r.StartsWith("needs_big_brain without", StringComparison.Ordinal)) return "big_brain_reason";
        if (r.StartsWith("act / work / remember without a why", StringComparison.Ordinal)) return "why";
        if (r.StartsWith("cited standing instruction", StringComparison.Ordinal) || r.StartsWith("standing_instruction_id", StringComparison.Ordinal)) return "standing_instruction_id";
        if (r.StartsWith("reply", StringComparison.Ordinal)) return "reply";
        if (r.StartsWith("act ", StringComparison.Ordinal) || r.StartsWith("action", StringComparison.Ordinal) || r.StartsWith("target", StringComparison.Ordinal)
            || r.StartsWith("arg", StringComparison.Ordinal) || r.StartsWith("too many args", StringComparison.Ordinal)) return "action";
        if (r.StartsWith("work", StringComparison.Ordinal) || r.StartsWith("estimated_output_tokens", StringComparison.Ordinal)) return "work";
        if (r.StartsWith("remember", StringComparison.Ordinal) || r.StartsWith("memory", StringComparison.Ordinal)) return "memory";
        foreach (var f in new[] { "kind", "language", "confidence", "privacy", "needs_big_brain", "clarifying_question", "big_brain_reason", "why" })
            if (r.StartsWith(f, StringComparison.Ordinal)) return f;
        return "unknown";
    }
}

/// <summary>Result of <see cref="PlanReplyNormalizer.Normalize"/>: either <see cref="Json"/> (one object to validate strictly) or <see cref="FailShape"/>.
/// <see cref="Wrapper"/> = what was around the object (has_think_block / fenced_json / prose_then_json) or null; <see cref="Repairs"/> = the syntax repairs
/// made (bom, smart_quotes, trailing_comma, key_case, string_bool).</summary>
public sealed record PlanReplyNormalization(string? Json, string? FailShape, string? Wrapper, IReadOnlyList<string> Repairs);

public static class PlanReplyNormalizer
{
    private static readonly HashSet<string> RootKeys = new(StringComparer.Ordinal)
    {
        "kind", "language", "reply", "action", "work", "memory", "confidence", "needs_big_brain", "big_brain_reason", "emotion", "emotion_intensity",
        "privacy", "clarifying_question", "standing_instruction_id", "why",
    };
    private static readonly HashSet<string> ActionKeys = new(StringComparer.Ordinal) { "action", "target", "args" };
    private static readonly HashSet<string> WorkKeys = new(StringComparer.Ordinal) { "goal", "category", "size", "estimated_output_tokens" };
    private static readonly HashSet<string> MemoryKeys = new(StringComparer.Ordinal) { "text", "topic" };
    private static readonly string[] BoolKeys = { "needs_big_brain", "clarifying_question" };
    private static readonly JsonSerializerOptions WriteOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static PlanReplyNormalization Fail(string shape, string? wrapper, List<string> repairs) => new(null, shape, wrapper, repairs);

    public static PlanReplyNormalization Normalize(string? raw)
    {
        var repairs = new List<string>();
        try
        {
            if (raw is null || raw.Trim().Length == 0) return Fail(PlanReplyShapes.Empty, null, repairs);
            if (raw.Length > ConversationPlanValidator.MaxRawChars) return Fail(PlanReplyShapes.TooLong, null, repairs);
            string? wrapper = null;
            var s = raw.Trim();
            if (s.Length > 0 && s[0] == '﻿') { s = s.TrimStart('﻿').Trim(); repairs.Add("bom"); }
            if (s.Length == 0) return Fail(PlanReplyShapes.Empty, null, repairs);

            // 1. a thinking block BEFORE the object (tags inside the object's strings are content)
            var firstBrace = s.IndexOf('{');
            var open = s.IndexOf("<think>", StringComparison.Ordinal);
            if (open >= 0 && (firstBrace < 0 || open < firstBrace))
            {
                wrapper = PlanReplyShapes.HasThinkBlock;
                var close = s.IndexOf("</think>", open, StringComparison.Ordinal);
                if (close < 0) return Fail(PlanReplyShapes.HasThinkBlock, wrapper, repairs);   // unterminated: the rest is reasoning, no answer yet
                s = (s[..open] + s[(close + "</think>".Length)..]).Trim();
            }
            else
            {
                var bareClose = s.IndexOf("</think>", StringComparison.Ordinal);
                if (bareClose >= 0 && (firstBrace < 0 || bareClose < firstBrace))
                {
                    wrapper = PlanReplyShapes.HasThinkBlock;   // the template opened the reasoning, the reply only closes it
                    s = s[(bareClose + "</think>".Length)..].Trim();
                }
            }
            if (s.Length == 0) return Fail(wrapper is null ? PlanReplyShapes.Empty : PlanReplyShapes.HasThinkBlock, wrapper, repairs);

            // 2. one Markdown fence that opens before the object
            firstBrace = s.IndexOf('{');
            var fence = s.IndexOf("```", StringComparison.Ordinal);
            if (fence >= 0 && (firstBrace < 0 || fence < firstBrace))
            {
                var nl = s.IndexOf('\n', fence);
                if (nl < 0) return Fail(firstBrace < 0 ? PlanReplyShapes.NoJson : PlanReplyShapes.FencedJson, PlanReplyShapes.FencedJson, repairs);
                var lang = s[(fence + 3)..nl].Trim();
                if (lang.Length > 0 && !lang.Equals("json", StringComparison.OrdinalIgnoreCase)) return Fail(PlanReplyShapes.FencedJson, PlanReplyShapes.FencedJson, repairs);
                var end = s.IndexOf("```", nl + 1, StringComparison.Ordinal);
                s = (end < 0 ? s[(nl + 1)..] : s[(nl + 1)..end]).Trim();
                wrapper ??= PlanReplyShapes.FencedJson;
                if (s.Length == 0) return Fail(PlanReplyShapes.NoJson, wrapper, repairs);
            }

            // 3. smart quotes as the JSON quotes (only when no ASCII quote exists at all: then the meaning is unambiguous)
            if (s.IndexOf('"') < 0 && (s.IndexOf('“') >= 0 || s.IndexOf('”') >= 0))
            {
                s = s.Replace('“', '"').Replace('”', '"');
                repairs.Add("smart_quotes");
            }

            if (s[0] == '[') return Fail(PlanReplyShapes.ArrayNotObject, wrapper, repairs);

            // 4. the balanced top-level objects (string-aware; quotes outside an object are prose)
            var objects = new List<(int Start, int End)>();
            int depth = 0, start = -1;
            bool inString = false, escape = false;
            for (int i = 0; i < s.Length; i++)
            {
                var c = s[i];
                if (depth == 0)
                {
                    if (c == '{') { start = i; depth = 1; inString = false; escape = false; }
                    continue;
                }
                if (inString)
                {
                    if (escape) escape = false;
                    else if (c == '\\') escape = true;
                    else if (c == '"') inString = false;
                    continue;
                }
                if (c == '"') inString = true;
                else if (c == '{') depth++;
                else if (c == '}' && --depth == 0) objects.Add((start, i));
            }
            var unfinished = depth > 0;
            if (objects.Count == 0) return Fail(unfinished ? PlanReplyShapes.TruncatedJson : PlanReplyShapes.NoJson, wrapper, repairs);
            if (objects.Count > 1) return Fail(PlanReplyShapes.ProseThenJson, wrapper ?? PlanReplyShapes.ProseThenJson, repairs);   // two objects: which one is meant is a guess
            var (os, oe) = objects[0];
            var prefix = s[..os];
            var suffix = s[(oe + 1)..];
            if (prefix.TrimEnd().EndsWith('[')) return Fail(PlanReplyShapes.ArrayNotObject, wrapper, repairs);
            if (unfinished || suffix.Trim().Length > 0) return Fail(PlanReplyShapes.ProseThenJson, wrapper ?? PlanReplyShapes.ProseThenJson, repairs);   // prose after the object
            if (prefix.Trim().Length > 0) wrapper ??= PlanReplyShapes.ProseThenJson;
            var obj = s[os..(oe + 1)];

            // 5. trailing commas (outside strings)
            var noTrailing = RemoveTrailingCommas(obj);
            if (!ReferenceEquals(noTrailing, obj)) { obj = noTrailing; repairs.Add("trailing_comma"); }

            // 6. key case of the known keys and the two string booleans; duplicates (also by case) stay a rejection
            return KnownKeyRepairs(obj, wrapper, repairs);
        }
        catch (Exception)
        {
            return Fail(PlanReplyShapes.SchemaInvalid("syntax"), null, repairs);
        }
    }

    /// <summary>Removes a ',' that is followed only by whitespace and then '}' or ']' (outside strings). Returns the same instance when nothing changed.</summary>
    internal static string RemoveTrailingCommas(string json)
    {
        StringBuilder? sb = null;
        bool inString = false, escape = false;
        for (int i = 0; i < json.Length; i++)
        {
            var c = json[i];
            if (inString)
            {
                if (escape) escape = false;
                else if (c == '\\') escape = true;
                else if (c == '"') inString = false;
                sb?.Append(c);
                continue;
            }
            if (c == '"') { inString = true; sb?.Append(c); continue; }
            if (c == ',')
            {
                var j = i + 1;
                while (j < json.Length && char.IsWhiteSpace(json[j])) j++;
                if (j < json.Length && (json[j] == '}' || json[j] == ']'))
                {
                    sb ??= new StringBuilder(json, 0, i, json.Length);
                    continue;
                }
            }
            sb?.Append(c);
        }
        return sb is null ? json : sb.ToString();
    }

    private static PlanReplyNormalization KnownKeyRepairs(string obj, string? wrapper, List<string> repairs)
    {
        JsonNode? node;
        using (var doc = TryParse(obj))
        {
            if (doc is null) return new(obj, null, wrapper, repairs);   // not parseable JSON: the strict validator says so (schema_invalid:syntax)
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return new(obj, null, wrapper, repairs);
            if (HasDuplicates(doc.RootElement)) return Fail(PlanReplyShapes.SchemaInvalid("duplicate_key"), wrapper, repairs);
            if (!NeedsKeyRepair(doc.RootElement)) return new(obj, null, wrapper, repairs);
            node = JsonNode.Parse(obj);
        }
        if (node is not JsonObject root) return new(obj, null, wrapper, repairs);
        bool caseFixed = false, boolFixed = false;
        if (!FixCase(root, RootKeys, ref caseFixed)) return Fail(PlanReplyShapes.SchemaInvalid("duplicate_key"), wrapper, repairs);
        foreach (var (key, known) in new[] { ("action", ActionKeys), ("work", WorkKeys), ("memory", MemoryKeys) })
            if (root[key] is JsonObject child && !FixCase(child, known, ref caseFixed)) return Fail(PlanReplyShapes.SchemaInvalid("duplicate_key"), wrapper, repairs);
        foreach (var b in BoolKeys)
        {
            if (root[b] is JsonValue v && v.TryGetValue<string>(out var str))
            {
                var t = str.Trim();
                if (t.Equals("true", StringComparison.OrdinalIgnoreCase)) { root[b] = true; boolFixed = true; }
                else if (t.Equals("false", StringComparison.OrdinalIgnoreCase)) { root[b] = false; boolFixed = true; }
            }
        }
        if (caseFixed) repairs.Add("key_case");
        if (boolFixed) repairs.Add("string_bool");
        if (!caseFixed && !boolFixed) return new(obj, null, wrapper, repairs);
        return new(root.ToJsonString(WriteOptions), null, wrapper, repairs);
    }

    private static JsonDocument? TryParse(string json)
    {
        try { return JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 }); }
        catch (Exception) { return null; }
    }

    /// <summary>Exact duplicate keys anywhere, or two spellings of one known key (by case) at the root / in action / work / memory.</summary>
    private static bool HasDuplicates(JsonElement root)
    {
        if (HasExactDuplicates(root)) return true;
        if (CaseDuplicates(root, RootKeys)) return true;
        foreach (var p in root.EnumerateObject())
        {
            var known = p.Name.ToLowerInvariant() switch { "action" => ActionKeys, "work" => WorkKeys, "memory" => MemoryKeys, _ => null };
            if (known is not null && p.Value.ValueKind == JsonValueKind.Object && CaseDuplicates(p.Value, known)) return true;
        }
        return false;
    }

    private static bool HasExactDuplicates(JsonElement el)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Object:
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var p in el.EnumerateObject())
                {
                    if (!seen.Add(p.Name)) return true;
                    if (HasExactDuplicates(p.Value)) return true;
                }
                return false;
            case JsonValueKind.Array:
                foreach (var x in el.EnumerateArray()) if (HasExactDuplicates(x)) return true;
                return false;
            default:
                return false;
        }
    }

    private static bool CaseDuplicates(JsonElement obj, HashSet<string> known)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in obj.EnumerateObject())
        {
            var lower = p.Name.ToLowerInvariant();
            if (!known.Contains(lower)) continue;
            if (!seen.Add(lower)) return true;
        }
        return false;
    }

    private static bool NeedsKeyRepair(JsonElement root)
    {
        foreach (var p in root.EnumerateObject())
        {
            if (!RootKeys.Contains(p.Name) && RootKeys.Contains(p.Name.ToLowerInvariant())) return true;
            if (Array.IndexOf(BoolKeys, p.Name.ToLowerInvariant()) >= 0 && p.Value.ValueKind == JsonValueKind.String) return true;
            var known = p.Name.ToLowerInvariant() switch { "action" => ActionKeys, "work" => WorkKeys, "memory" => MemoryKeys, _ => null };
            if (known is not null && p.Value.ValueKind == JsonValueKind.Object)
                foreach (var q in p.Value.EnumerateObject())
                    if (!known.Contains(q.Name) && known.Contains(q.Name.ToLowerInvariant())) return true;
        }
        return false;
    }

    /// <summary>Renames keys that differ from a known key only by case. False when the canonical key is already present (ambiguous).</summary>
    private static bool FixCase(JsonObject obj, HashSet<string> known, ref bool changed)
    {
        foreach (var name in obj.Select(p => p.Key).ToList())
        {
            if (known.Contains(name)) continue;
            var lower = name.ToLowerInvariant();
            if (!known.Contains(lower)) continue;
            if (obj.ContainsKey(lower)) return false;
            var value = obj[name];
            obj.Remove(name);
            obj[lower] = value;
            changed = true;
        }
        return true;
    }
}
