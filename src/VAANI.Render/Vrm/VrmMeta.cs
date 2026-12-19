namespace VAANI.Render.Vrm;

/// <summary>
/// Licence and identity metadata read from the model file (VRMC_vrm.meta for 1.0, VRM.meta for 0.x). Strings are kept exactly
/// as stored (Unicode intact, e.g. Japanese titles); a field the file does not set is null / empty, never invented.
/// <para>Normalised permission values (VRM 1.0 vocabulary; 0.x values are mapped, the raw 0.x string is kept in
/// <see cref="RawFields"/>):</para>
/// <list type="bullet">
/// <item><see cref="AvatarPermission"/>: onlyAuthor | onlySeparatelyLicensedPerson | everyone (0.x allowedUserName OnlyAuthor |
/// ExplicitlyLicensedPerson | Everyone).</item>
/// <item><see cref="CommercialUsage"/>: personalNonProfit | personalProfit | corporation (1.0); 0.x commercialUssageName Allow ->
/// "allow", Disallow -> "disallow".</item>
/// <item><see cref="CreditNotation"/>: required | unnecessary (1.0 only; null for 0.x).</item>
/// <item><see cref="Modification"/>: prohibited | allowModification | allowModificationRedistribution (1.0 only; null for 0.x).</item>
/// </list>
/// </summary>
public sealed record VrmMeta
{
    public required VrmSpecVersion Spec { get; init; }
    /// <summary>Model name (1.0 name, 0.x title). Empty when the file has none.</summary>
    public required string Name { get; init; }
    public string? Version { get; init; }
    /// <summary>Authors (1.0 authors[], 0.x author as one entry).</summary>
    public required IReadOnlyList<string> Authors { get; init; }
    public string? CopyrightInformation { get; init; }
    public string? ContactInformation { get; init; }
    public IReadOnlyList<string> References { get; init; } = Array.Empty<string>();
    public string? ThirdPartyLicenses { get; init; }
    /// <summary>1.0 licenseUrl. For 0.x: null (see <see cref="OtherLicenseUrl"/> / <see cref="Vrm0LicenseName"/>).</summary>
    public string? LicenseUrl { get; init; }
    /// <summary>0.x otherLicenseUrl or 1.0 otherLicenseUrl. For VRoid Hub models this URL carries the licence as query parameters.</summary>
    public string? OtherLicenseUrl { get; init; }
    /// <summary>0.x otherPermissionUrl (null for 1.0).</summary>
    public string? OtherPermissionUrl { get; init; }
    /// <summary>0.x licenseName as stored (Redistribution_Prohibited, CC0, CC_BY, ..., Other); null for 1.0.</summary>
    public string? Vrm0LicenseName { get; init; }
    public string? AvatarPermission { get; init; }
    public string? CommercialUsage { get; init; }
    public string? CreditNotation { get; init; }
    public string? Modification { get; init; }
    /// <summary>1.0 allowRedistribution; null for 0.x (0.x expresses it only through licenseName / other URLs).</summary>
    public bool? AllowRedistribution { get; init; }
    public bool? AllowExcessivelyViolentUsage { get; init; }
    public bool? AllowExcessivelySexualUsage { get; init; }
    public bool? AllowPoliticalOrReligiousUsage { get; init; }
    public bool? AllowAntisocialOrHateUsage { get; init; }
    /// <summary>
    /// Derived: true when corporate commercial use is granted by the meta (1.0 commercialUsage = corporation; 0.x
    /// commercialUssageName = Allow), false when it is not, null when the file does not say.
    /// </summary>
    public bool? AllowsCorporateCommercialUse { get; init; }
    /// <summary>
    /// Derived human-readable licence name: "VRM Public License 1.0" for licenseUrl vrm.dev/licenses/1.0, the 0.x licenseName
    /// spelled out (e.g. "CC0", "CC BY 4.0", "Redistribution prohibited"), "Other licence (&lt;url&gt;)" for 0.x Other, else
    /// "Licence: &lt;url&gt;" or "Licence not stated".
    /// </summary>
    public required string LicenseName { get; init; }
    /// <summary>Query parameters of <see cref="OtherLicenseUrl"/> (VRoid Hub writes the licence there), decoded; empty when none.</summary>
    public IReadOnlyDictionary<string, string> LicenseUrlParameters { get; init; } = new Dictionary<string, string>();
    /// <summary>All meta string/bool fields exactly as stored in the file (key = JSON property name).</summary>
    public IReadOnlyDictionary<string, string> RawFields { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// About-box attribution derived from the meta, e.g. "Seed-san by VirtualCast, Inc., VRM Public License 1.0".
    /// Format: "{Name} by {Authors joined by ', '}, {LicenseName}"; a missing name is "Unnamed model", missing authors
    /// "unknown author".
    /// </summary>
    public string Attribution
    {
        get
        {
            string name = string.IsNullOrWhiteSpace(Name) ? "Unnamed model" : Name.Trim();
            string authors = Authors.Count == 0 ? "unknown author" : string.Join(", ", Authors.Select(a => a.Trim()));
            return $"{name} by {authors}, {LicenseName}";
        }
    }
}
