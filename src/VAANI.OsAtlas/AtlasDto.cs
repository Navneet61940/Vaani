// OS ATLAS raw records (schema v1, docs/OS_ATLAS.md). These classes are exactly the JSON files in data/osatlas (snake_case field names); an unknown
// field is a load error (strict), so a typo never silently drops data. The validator (AtlasValidator) checks every value; the compiled, typed form
// that the runtime uses is AtlasModel.cs. Keep this file and data/osatlas/schema/osatlas.v1.schema.json in step.
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VAANI.OsAtlas;

/// <summary>The closed word lists of schema v1. Anything outside them is a validator error.</summary>
public static class AtlasVocabulary
{
    public const int SchemaVersion = 1;

    /// <summary>The eight OS keys every action carries a variant for (or an explicit not_available with a reason).</summary>
    public static readonly IReadOnlyList<string> OsKeys = new[] { "windows11", "windows10", "linux_generic", "ubuntu", "centos", "macos", "android", "ios" };

    public static readonly IReadOnlySet<string> Domains = new HashSet<string>(StringComparer.Ordinal)
    {
        "files", "apps", "processes", "services", "network", "power", "display", "audio", "input", "clipboard", "screenshot", "users", "security",
        "packages", "disk", "hardware", "system", "time", "logs", "settings", "accessibility", "notifications", "scheduling", "backup", "virtualization",
        "troubleshooting", "bluetooth", "printing", "shell",
    };

    public static readonly IReadOnlySet<string> Methods = new HashSet<string>(StringComparer.Ordinal) { "cli", "api", "uri", "shortcut", "gui_steps", "not_available" };
    public static readonly IReadOnlySet<string> Shells = new HashSet<string>(StringComparer.Ordinal) { "powershell", "cmd", "bash", "zsh", "adb", "shortcuts_app", "none" };
    public static readonly IReadOnlySet<string> Privileges = new HashSet<string>(StringComparer.Ordinal) { "user", "admin", "root", "device_owner" };
    public static readonly IReadOnlySet<string> Risks = new HashSet<string>(StringComparer.Ordinal) { "L1", "L2", "L3" };
    public static readonly IReadOnlySet<string> Verified = new HashSet<string>(StringComparer.Ordinal) { "VERIFIED_LOCAL", "HELP_CHECKED", "REFERENCE_ONLY" };
    public static readonly IReadOnlySet<string> ArgTypes = new HashSet<string>(StringComparer.Ordinal) { "path", "string", "int", "enum", "bool" };
    public static readonly IReadOnlySet<string> OutputParse = new HashSet<string>(StringComparer.Ordinal) { "table", "list", "text", "lines", "json", "key_value", "none" };
    public static readonly IReadOnlySet<string> Origins = new HashSet<string>(StringComparer.Ordinal) { "discovered", "confirmed_by_person", "imported", "model_proposed" };
    public static readonly IReadOnlySet<string> Statuses = new HashSet<string>(StringComparer.Ordinal) { "quarantined", "active", "retired" };

    /// <summary>The OS a host of this kind can VERIFY_LOCAL (only the Windows keys on this Windows build machine).</summary>
    public static bool IsWindows(string os) => os is "windows11" or "windows10";
    public static bool IsLinux(string os) => os is "linux_generic" or "ubuntu" or "centos";
}

public sealed class AtlasFileDto
{
    public int SchemaVersion { get; set; }
    public List<AtlasActionDto>? Actions { get; set; }
    public List<AtlasPlaybookDto>? Playbooks { get; set; }
}

public sealed class IntentsDto
{
    public List<string>? En { get; set; }
    public List<string>? Hi { get; set; }
    public List<string>? Hinglish { get; set; }
}

public sealed class ConfirmDto
{
    public string? En { get; set; }
    public string? Hi { get; set; }
    public string? Hinglish { get; set; }
}

public sealed class ArgDto
{
    public string? Name { get; set; }
    public string? Type { get; set; }
    public bool Required { get; set; }
    public string? Pattern { get; set; }
    public long? Min { get; set; }
    public long? Max { get; set; }
    public List<string>? Values { get; set; }
    public bool Sensitive { get; set; }
    public string? Hint { get; set; }
    /// <summary>A string/path value may start with '-' only when this is true (option injection guard).</summary>
    public bool AllowLeadingDash { get; set; }
}

/// <summary>An undo or verify step: another atlas action, a literal argv (no placeholders), or plain GUI steps.</summary>
public sealed class StepRefDto
{
    public string? ActionId { get; set; }
    public List<string>? Argv { get; set; }
    public List<string>? Steps { get; set; }
    public string? Note { get; set; }
}

public sealed class VariantDto
{
    /// <summary>Copy every field of this sibling variant first (e.g. windows10 inherits windows11), then apply the fields set here. "verified"
    /// is NEVER inherited: each variant states its own verification level.</summary>
    public string? Inherit { get; set; }
    public string? Method { get; set; }
    public string? Shell { get; set; }
    public List<string>? Argv { get; set; }
    public string? Uri { get; set; }
    public string? Api { get; set; }
    public string? Shortcut { get; set; }
    public List<string>? Steps { get; set; }
    public string? Privilege { get; set; }
    public string? Risk { get; set; }
    public bool? Reversible { get; set; }
    public bool? Irreversible { get; set; }
    public StepRefDto? Undo { get; set; }
    public StepRefDto? Verify { get; set; }
    public string? OutputParse { get; set; }
    public List<string>? Requires { get; set; }
    public string? Since { get; set; }
    public string? Until { get; set; }
    public string? Source { get; set; }
    public string? Verified { get; set; }
    public string? VerifiedEvidence { get; set; }
    public string? Reason { get; set; }
    public string? Notes { get; set; }
    public int? TimeoutS { get; set; }

    public VariantDto Clone() => (VariantDto)MemberwiseClone();
}

/// <summary>Extra fields of a LEARNED entry (the writable overlay, docs/OS_ATLAS.md "Dynamic learning").</summary>
public sealed class LearnedMetaDto
{
    public string? Origin { get; set; }
    public string? DiscoveredAt { get; set; }
    public string? Evidence { get; set; }
    public string? Status { get; set; }
    public string? PreviousStatus { get; set; }
    public string? Hash { get; set; }
    public string? Os { get; set; }
    public string? ApprovedBy { get; set; }
    public string? ConflictNote { get; set; }
    public bool RanOk { get; set; }
}

public sealed class AtlasActionDto
{
    public string? Id { get; set; }
    public string? Domain { get; set; }
    public string? Title { get; set; }
    public string? Summary { get; set; }
    public IntentsDto? Intents { get; set; }
    public List<ArgDto>? Args { get; set; }
    public ConfirmDto? Confirm { get; set; }
    public Dictionary<string, VariantDto>? Variants { get; set; }
    public List<string>? Tags { get; set; }
    /// <summary>Safe sample values for the args (used by verify-local, the tests and the docs). Each must pass the arg's own check.</summary>
    public Dictionary<string, string>? ExampleArgs { get; set; }
    public LearnedMetaDto? Learned { get; set; }
}

public sealed class PlaybookStepDto
{
    public string? ActionId { get; set; }
    public Dictionary<string, string>? Args { get; set; }
    public string? Why { get; set; }
    public string? Risk { get; set; }
    public ConfirmDto? Confirm { get; set; }
    public string? When { get; set; }
}

public sealed class AtlasPlaybookDto
{
    public string? Id { get; set; }
    public string? Title { get; set; }
    public string? Summary { get; set; }
    public IntentsDto? Intents { get; set; }
    public List<PlaybookStepDto>? Diagnose { get; set; }
    public List<string>? Hints { get; set; }
    public List<PlaybookStepDto>? Fixes { get; set; }
    public List<PlaybookStepDto>? Verify { get; set; }
}

public static class AtlasJson
{
    /// <summary>Strict reader: snake_case names, an unknown field is an error, comments and trailing commas allowed (hand-edited files).</summary>
    public static JsonSerializerOptions Options { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}
