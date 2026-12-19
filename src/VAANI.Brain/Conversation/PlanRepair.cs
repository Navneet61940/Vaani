// What a NEAR-VALID planner reply got wrong, in closed field names (owner acceptance run1 2026-12-14: the cloud brain answered in 4-8 s and every reply
// was thrown away for one missing field, with no second chance on the key route). The planner's ONE bounded retry names exactly these fields
// (ConversationPrompt.BuildRepairRequest). Nothing here makes a reply valid: the retry's answer goes through the same strict validator; a field is never
// invented (no default confidence, no default privacy beyond the validator's own fail-safe "private"). Never echoes reply text. Never throws.
using System.Text.Json;

namespace VAANI.Brain.Conversation;

/// <summary>Closed field names that were missing / had a value the contract does not allow, and whether the object was cut off.</summary>
public sealed record PlanRepairProblems(IReadOnlyList<string> Missing, IReadOnlyList<string> Invalid, bool CutOff)
{
    public static PlanRepairProblems None { get; } = new(Array.Empty<string>(), Array.Empty<string>(), false);
    public bool IsEmpty => Missing.Count == 0 && Invalid.Count == 0 && !CutOff;

    /// <summary>For the log: "missing:confidence,privacy;invalid:kind;cut_off" (closed words only).</summary>
    public string Describe()
    {
        var p = new List<string>();
        if (Missing.Count > 0) p.Add("missing:" + string.Join(",", Missing));
        if (Invalid.Count > 0) p.Add("invalid:" + string.Join(",", Invalid));
        if (CutOff) p.Add("cut_off");
        return string.Join(";", p);
    }
}

public static class PlanRepair
{
    private static readonly HashSet<string> Known = new(ConversationPrompt.RepairFieldOrder, StringComparer.Ordinal);

    /// <summary>The problems of an unusable reply that a repair can name. Empty (<see cref="PlanRepairProblems.None"/>) when the reply holds no JSON object at
    /// all (prose, empty): then the generic reminder is used.</summary>
    public static PlanRepairProblems Diagnose(string? raw, ModelConversationPlanner.ReplyAssessment? assessment)
    {
        try
        {
            if (assessment?.Shape == PlanReplyShapes.TruncatedJson) return new(Array.Empty<string>(), Array.Empty<string>(), true);
            var norm = PlanReplyNormalizer.Normalize(raw);
            if (norm.Json is null) return norm.FailShape == PlanReplyShapes.TruncatedJson ? new(Array.Empty<string>(), Array.Empty<string>(), true) : PlanRepairProblems.None;
            using var doc = JsonDocument.Parse(norm.Json, new JsonDocumentOptions { MaxDepth = 64 });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return PlanRepairProblems.None;
            var root = doc.RootElement;
            bool Has(string k) => root.TryGetProperty(k, out var v) && v.ValueKind != JsonValueKind.Null;
            var missing = new List<string>();
            if (!Has("kind")) missing.Add("kind");
            if (!Has("language")) missing.Add("language");
            var kind = root.TryGetProperty("kind", out var kv) && kv.ValueKind == JsonValueKind.String ? kv.GetString() : null;
            if ((kind is null or "reply") && !Has("reply")) missing.Add("reply");
            if (!Has("confidence")) missing.Add("confidence");
            if (!Has("privacy")) missing.Add("privacy");
            if (kind is "act" or "work" or "remember" && !Has("why")) missing.Add("why");
            if (kind == "act" && !Has("action")) missing.Add("action");
            if (kind == "work" && !Has("work")) missing.Add("work");
            if (kind == "remember" && !Has("memory")) missing.Add("memory");

            var invalid = new List<string>();
            var field = PlanReplyShapes.FieldOf(assessment?.Reason);
            if (Known.Contains(field) && !missing.Contains(field)) invalid.Add(field);
            if (missing.Count == 0 && invalid.Count == 0) return PlanRepairProblems.None;
            return new(Order(missing), Order(invalid), false);
        }
        catch (Exception)
        {
            return PlanRepairProblems.None;
        }
    }

    private static IReadOnlyList<string> Order(List<string> names) =>
        ConversationPrompt.RepairFieldOrder.Where(names.Contains).ToList();
}
