// W4Cb (wave 4, 2026-12-12): strict JSON helpers shared by the planner (G1) and escalation (G10) sealed-set loaders.
// Same discipline as VAANI.Brain.Ears.Evaluation.SealedSet: every problem is collected (item id + field) and the whole file is rejected
// with a SealedSetException; a set is never half-loaded. Unknown keys and duplicate keys are errors; required keys must be present
// (a nullable field is written as an explicit null).
using System.Text;
using System.Text.Json;
using VAANI.Brain.Ears.Evaluation;

namespace VAANI.Eval.Sets;

internal static class SealedJson
{
    public static readonly JsonDocumentOptions Options = new() { MaxDepth = 16, AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow };

    /// <summary>Reads a file as strict UTF-8 (a BOM is allowed and removed). Throws SealedSetException when unreadable / not UTF-8.</summary>
    public static (string Json, byte[] Bytes) ReadFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new SealedSetException("(no path)", ["the path is empty"]);
        byte[] bytes;
        try { bytes = File.ReadAllBytes(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
        {
            throw new SealedSetException(path, [$"cannot read the file: {e.Message}"], e);
        }
        try
        {
            var json = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
            return (json, bytes);
        }
        catch (DecoderFallbackException e)
        {
            throw new SealedSetException(path, ["the file is not valid UTF-8"], e);
        }
    }

    /// <summary>Parses the root object (throws SealedSetException when the text is empty / not JSON / not an object).</summary>
    public static JsonDocument ParseRoot(string json, string source)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new SealedSetException(source, ["the file is empty"]);
        if (json[0] == '﻿') json = json[1..];
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, Options); }
        catch (JsonException e) { throw new SealedSetException(source, [$"not valid JSON: {e.Message}"], e); }
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            doc.Dispose();
            throw new SealedSetException(source, ["the root must be a JSON object"]);
        }
        return doc;
    }

    /// <summary>Unknown keys, duplicate keys and missing required keys of one object.</summary>
    public static void Keys(JsonElement obj, IReadOnlyCollection<string> required, IReadOnlyCollection<string> optional, string at, List<string> errors)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in obj.EnumerateObject())
        {
            if (!required.Contains(p.Name) && !optional.Contains(p.Name)) errors.Add($"{at}: unknown key '{p.Name}'");
            else if (!seen.Add(p.Name)) errors.Add($"{at}: key '{p.Name}' appears twice");
        }
        foreach (var k in required)
            if (!seen.Contains(k)) errors.Add($"{at}: missing key '{k}'");
    }

    public static string? Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static bool? Bool(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    public static int? Int(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;

    public static double? Num(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;

    /// <summary>Trimmed, no line breaks / tabs / control chars, single spaces between words.</summary>
    public static bool IsCleanLine(string? s, int max)
    {
        if (string.IsNullOrEmpty(s) || s.Length > max) return false;
        if (s != s.Trim()) return false;
        if (s.Any(char.IsControl)) return false;
        return !s.Contains("  ", StringComparison.Ordinal);
    }

    public static bool HasLatinLetter(string s) => s.Any(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z');
}
