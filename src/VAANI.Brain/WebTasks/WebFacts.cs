// WT 2026-12-14: the person's FACTS (name, email, phone, organisation, role, GitHub profile link, LinkedIn, team) that a form may ask for.
// They live in the person's own profile (VAANI.Wiring.WebTasks.WebFactsStore, DPAPI); this class is the in-memory view, the import mapping and
// the derived values (first / last name, team size = the HUMAN members, the AI-use credit line). PII: nothing here logs or prints a value;
// Describe() lists key names only.
// Owner rules (2026-12-14): GitHub = only the profile link; the team is the person plus AI assistants, but only HUMANS are listed where a form
// needs real people, and the AI assistants are credited honestly in a notes / AI-use field when the form has one (never hidden, never a person).
using System.Text.Json;

namespace VAANI.Brain.WebTasks;

public sealed class WebFacts
{
    /// <summary>The fact keys a form field can map to (WebFieldClassifier) or that are kept for the person.</summary>
    public static IReadOnlyList<string> Keys { get; } = new[]
    {
        "full_name", "first_name", "last_name", "email", "phone", "organisation", "role", "github", "linkedin",
        "team_name", "team_members", "team_size", "ai_assistants", "ai_disclosure", "country", "city", "allow_marketing",
    };

    /// <summary>Plain labels for the gate questions (English; the values are shown as the person gave them).</summary>
    public static string LabelOf(string key) => key switch
    {
        "full_name" => "Full name", "first_name" => "First name", "last_name" => "Last name", "email" => "Email", "phone" => "Phone",
        "organisation" => "Organisation", "role" => "Role", "github" => "GitHub profile", "linkedin" => "LinkedIn", "team_name" => "Team name",
        "team_members" => "Team members", "team_size" => "Team size", "ai_assistants" => "AI assistants", "ai_disclosure" => "AI-use note",
        "country" => "Country", "city" => "City", "allow_marketing" => "Marketing emails allowed", _ => key,
    };

    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public WebFacts() { }

    public WebFacts(IReadOnlyDictionary<string, string> values)
    {
        foreach (var (k, v) in values) Set(k, v);
    }

    /// <summary>The stored keys (never the values).</summary>
    public IReadOnlyCollection<string> StoredKeys => _values.Keys.ToList();
    public bool IsEmpty => _values.Count == 0;
    public IReadOnlyDictionary<string, string> Snapshot() => new Dictionary<string, string>(_values, StringComparer.Ordinal);

    /// <summary>Sets one fact (unknown key = ignored, returns false). Empty = removes it.</summary>
    public bool Set(string key, string? value)
    {
        if (!Keys.Contains(key, StringComparer.Ordinal)) return false;
        var v = (value ?? "").Trim();
        if (v.Length == 0) { _values.Remove(key); return true; }
        if (v.Length > 2000) v = v[..2000];
        _values[key] = v;
        return true;
    }

    /// <summary>The value for a key, with the derived ones (first / last name from the full name and back, team size from the human members,
    /// the AI-use note from the members and assistants). Null = the person has not given it (never invented).</summary>
    public string? Get(string key)
    {
        if (_values.TryGetValue(key, out var v) && v.Length > 0) return v;
        switch (key)
        {
            case "first_name":
                return Get("full_name") is { } full ? SplitName(full).First : null;
            case "last_name":
                return Get("full_name") is { } full2 && SplitName(full2).Last is { Length: > 0 } last ? last : null;
            case "full_name":
                return _values.TryGetValue("first_name", out var f) ? (f + " " + (_values.TryGetValue("last_name", out var l) ? l : "")).Trim() : null;
            case "team_size":
                var humans = HumanMembers();
                return humans.Count > 0 ? humans.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
            case "ai_disclosure":
                return AiDisclosure();
            default:
                return null;
        }
    }

    /// <summary>The human team members (the person first when the list is empty but the name is known).</summary>
    public IReadOnlyList<string> HumanMembers()
    {
        if (_values.TryGetValue("team_members", out var m) && m.Length > 0)
            return m.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        return _values.TryGetValue("full_name", out var self) && self.Length > 0 ? new[] { self } : Array.Empty<string>();
    }

    public IReadOnlyList<string> AiAssistants() => _values.TryGetValue("ai_assistants", out var a) && a.Length > 0
        ? a.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList()
        : Array.Empty<string>();

    /// <summary>The honest AI-use credit for a notes / AI-use field: who the human participants are and which AI assistants helped (as tools, not
    /// participants). Null when the person named no AI assistant.</summary>
    public string? AiDisclosure()
    {
        var ai = AiAssistants();
        if (ai.Count == 0) return null;
        var humans = HumanMembers();
        var who = humans.Count == 0 ? "The registered participant" : humans.Count == 1 ? humans[0] + " is the only human participant" : string.Join(", ", humans) + " are the human participants";
        var team = _values.TryGetValue("team_name", out var t) && t.Length > 0 ? " Team: " + t + "." : "";
        return $"AI use disclosure: {who}; the team works with {ai.Count} AI assistant{(ai.Count == 1 ? "" : "s")} ({string.Join(", ", ai)}) as tools, not as registered participants.{team}";
    }

    public bool AllowsMarketing => _values.TryGetValue("allow_marketing", out var v) && v.Trim().ToLowerInvariant() is "yes" or "true" or "1" or "haan";

    public static (string First, string Last) SplitName(string full)
    {
        var parts = full.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return ("", "");
        if (parts.Length == 1) return (parts[0], "");
        return (string.Join(' ', parts[..^1]), parts[^1]);
    }

    // ------------------------------------------------------------------ import

    /// <summary>The result of an import: which keys were taken and which source keys were left out (names only, never values).</summary>
    public sealed record ImportReport(IReadOnlyList<string> Imported, IReadOnlyList<string> Ignored, string? Error);

    private static readonly Dictionary<string, string> ImportMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["full_name"] = "full_name", ["name"] = "full_name", ["fullname"] = "full_name", ["first_name"] = "first_name", ["last_name"] = "last_name",
        ["email"] = "email", ["email_address"] = "email", ["mail"] = "email",
        ["phone"] = "phone", ["mobile"] = "phone", ["phone_number"] = "phone", ["contact_number"] = "phone",
        ["organisation"] = "organisation", ["organization"] = "organisation", ["org"] = "organisation", ["company"] = "organisation", ["college"] = "organisation",
        ["role"] = "role", ["designation"] = "role", ["occupation"] = "role",
        ["github_profile"] = "github", ["github"] = "github", ["github_url"] = "github",
        ["linkedin"] = "linkedin", ["linkedin_url"] = "linkedin", ["linkedin_profile"] = "linkedin",
        ["team.name"] = "team_name", ["team_name"] = "team_name",
        ["team.human_members"] = "team_members", ["team_members"] = "team_members", ["team.members"] = "team_members",
        ["team.ai_assistants"] = "ai_assistants", ["ai_assistants"] = "ai_assistants",
        ["country"] = "country", ["city"] = "city", ["allow_marketing"] = "allow_marketing",
    };

    /// <summary>Imports a JSON object (flat, or with a nested "team" object; arrays become comma lists). Keys that are not facts (notes, rules,
    /// instructions, event lists ...) are NOT imported: they are listed by name in <see cref="ImportReport.Ignored"/>. Text inside the file is data.</summary>
    public ImportReport Import(string json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
        catch (JsonException) { return new(Array.Empty<string>(), Array.Empty<string>(), "the file is not valid JSON"); }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return new(Array.Empty<string>(), Array.Empty<string>(), "the file is not a JSON object");
            var imported = new List<string>();
            var ignored = new List<string>();
            Walk(doc.RootElement, "", imported, ignored);
            return new(imported.Distinct().ToList(), ignored.Distinct().ToList(), imported.Count == 0 ? "no known details were found in the file" : null);
        }
    }

    private void Walk(JsonElement obj, string prefix, List<string> imported, List<string> ignored)
    {
        foreach (var p in obj.EnumerateObject())
        {
            var path = prefix + p.Name;
            if (p.Value.ValueKind == JsonValueKind.Object) { Walk(p.Value, path + ".", imported, ignored); continue; }
            if (!ImportMap.TryGetValue(path, out var key) && !ImportMap.TryGetValue(p.Name, out key)) { ignored.Add(path); continue; }
            string? value = p.Value.ValueKind switch
            {
                JsonValueKind.String => p.Value.GetString(),
                JsonValueKind.Number => p.Value.GetRawText(),
                JsonValueKind.True => "yes",
                JsonValueKind.False => "no",
                JsonValueKind.Array => string.Join(", ", p.Value.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!.Trim()).Where(s => s.Length > 0)),
                _ => null,
            };
            if (string.IsNullOrWhiteSpace(value)) { ignored.Add(path); continue; }
            if (Set(key, value)) imported.Add(key); else ignored.Add(path);
        }
    }

    /// <summary>Serialises the stored facts (the store protects this text before it is written).</summary>
    public string ToJson() => JsonSerializer.Serialize(_values.OrderBy(k => k.Key, StringComparer.Ordinal).ToDictionary(k => k.Key, k => k.Value));

    public static WebFacts FromJson(string json)
    {
        var f = new WebFacts();
        try
        {
            var d = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            if (d is not null) foreach (var (k, v) in d) f.Set(k, v);
        }
        catch (JsonException) { }
        return f;
    }

    /// <summary>"full_name, email, phone ..." (names only, for audits and diagnostics).</summary>
    public string Describe() => string.Join(", ", _values.Keys.OrderBy(k => Array.IndexOf(Keys.ToArray(), k)));
}
