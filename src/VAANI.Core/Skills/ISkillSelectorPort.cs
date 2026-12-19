// The "Vaani uses a skill when a request needs it" side of the skills engine (owner SK, 2026-12-14). VAANI.Skills implements it; the runtime
// (VAANI.Wiring) asks it on every planned turn. Intent retrieval over an in-memory inverted index (no model call, milliseconds); the planner
// prompt never carries the library: only a confident hit adds a SHORT shortlist (<= 500 chars) to that turn's user message.
// Skill text is DATA of lower authority: it never grants permission, widens a tier, changes the voice or the language setting.
namespace VAANI.Core.Skills;

/// <summary>One retrieved skill. <see cref="Line"/> = one short line about it (from its description). <see cref="Confident"/> = the evidence is
/// strong enough to offer it to the planner without being asked.</summary>
public sealed record SkillHit(string SkillId, string PackId, string Name, string Line, double Score, bool Confident, string Why);

/// <summary>A loaded skill for THIS turn / work: <see cref="Text"/> = the SKILL.md body without frontmatter, capped and neutralised;
/// <see cref="Scripts"/> = script files that ship with it (listed, never run by Vaani on her own).</summary>
public sealed record SkillGuidance(string SkillId, string PackId, string Name, string Text, IReadOnlyList<string> Scripts, bool Clipped);

public interface ISkillSelectorPort
{
    /// <summary>The best enabled, not blocked skills for a request, best first (at most <paramref name="topK"/>). Never throws; [] when nothing fits.</summary>
    IReadOnlyList<SkillHit> FindSkills(string request, int topK);

    /// <summary>The planner's shortlist line for a request (<= 500 chars), or null when no hit is confident.</summary>
    string? ShortlistFor(string request);

    /// <summary>The guidance of one enabled, not blocked skill (null = unknown / disabled / blocked / unreadable). <paramref name="maxChars"/> caps the body.</summary>
    SkillGuidance? LoadGuidance(string skillId, int maxChars);

    /// <summary>Light learning: the skill was used for a request and helped (true) or the result failed (false). Never enables anything.</summary>
    void RecordOutcome(string skillId, bool helped);
}

/// <summary>Library details the Settings page may show next to <see cref="ISkillLibraryPort"/> (kept apart so fakes of the contract stay valid).</summary>
public interface ISkillLibraryDetails
{
    /// <summary>Trust of a pack (Blocked = never selected, never loaded, cannot be enabled until the trust changes).</summary>
    void SetPackTrust(string packId, SkillTrust trust);

    /// <summary>Bytes used by all packs and the cap (default 2 GB).</summary>
    (long UsedBytes, long CapBytes) Usage();

    /// <summary>Plain problems (a corrupt pack that disabled itself, an unreadable registry). Empty = healthy.</summary>
    IReadOnlyList<string> Problems();

    /// <summary>The scripts / hooks / MCP servers a pack ships (relative paths / server names): listed, never started.</summary>
    IReadOnlyList<string> Inert(string packId);
}
