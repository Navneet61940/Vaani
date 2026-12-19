// The persistent registry: &lt;profile&gt;\skills\library.json (written atomically: temp file, then replace). One record per pack with its skills,
// trust, enable flags and the light learning counters. No secret is ever stored here (sources are file names, never full paths of other users).
using System.Text.Json;
using System.Text.Json.Serialization;
using VAANI.Core.Skills;

namespace VAANI.Skills;

public sealed class SkillRecord
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "skill";
    public string Description { get; set; } = "";
    /// <summary>Path of the .md file relative to the pack folder ("skills/seo-audit/SKILL.md").</summary>
    public string Path { get; set; } = "";
    public long Bytes { get; set; }
    public bool Enabled { get; set; } = true;
    public List<string> Scripts { get; set; } = new();
    public List<string> Headings { get; set; } = new();
    public List<string> BodyTerms { get; set; } = new();
    public int Uses { get; set; }
    public int Helped { get; set; }
    public int Failed { get; set; }
}

public sealed class PackRecord
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Description { get; set; } = "";
    public string Author { get; set; } = "";
    /// <summary>Where it came from, in plain words: "zip: SearchFit SEO-1.0.0-v41.zip" / "skill pack: searchfit-seo".</summary>
    public string Source { get; set; } = "";
    public string Identity { get; set; } = "";
    public string ContentHash { get; set; } = "";
    public string? LicenceFile { get; set; }
    public long SizeBytes { get; set; }
    public int Files { get; set; }
    public bool Enabled { get; set; } = true;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public SkillTrust Trust { get; set; } = SkillTrust.Imported;
    public DateTimeOffset ImportedAt { get; set; }
    /// <summary>Null = healthy; else the plain reason the pack disabled itself (files missing / unreadable).</summary>
    public string? Health { get; set; }
    public int Hooks { get; set; }
    public List<string> McpServers { get; set; } = new();
    public List<string> Scripts { get; set; } = new();
    public List<string> Keywords { get; set; } = new();
    public List<SkillRecord> Skills { get; set; } = new();

    public int Count(string kind) => Skills.Count(s => s.Kind == kind);
}

public sealed class LibraryFile
{
    public int Version { get; set; } = 1;
    public List<PackRecord> Packs { get; set; } = new();

    public static readonly JsonSerializerOptions Json = new() { WriteIndented = false, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Reads the registry; null when the file is missing; throws on a corrupt file (the library then rebuilds from the pack folders).</summary>
    public static LibraryFile? Read(string file)
    {
        if (!File.Exists(file)) return null;
        var lf = JsonSerializer.Deserialize<LibraryFile>(File.ReadAllText(file), Json) ?? throw new InvalidDataException("empty registry");
        lf.Packs ??= new();
        foreach (var p in lf.Packs) { p.Skills ??= new(); p.Scripts ??= new(); p.McpServers ??= new(); p.Keywords ??= new(); }
        return lf;
    }

    /// <summary>Writes atomically: library.json.tmp, then replace.</summary>
    public void Write(string file)
    {
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        if (File.Exists(file)) File.Replace(tmp, file, null);
        else File.Move(tmp, file);
    }
}
