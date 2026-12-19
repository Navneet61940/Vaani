using System;
using System.Collections.Generic;
using System.Linq;
using VAANI.Render.Vrm;
using VAANI.Shell.Ports;

namespace VAANI.Shell.Presence;

/// <summary>Builds the shell's <see cref="AvatarModelInfo"/> from a loaded <see cref="VrmModel"/>'s own meta. Nothing is keyed to a file name.</summary>
public static class AvatarInfoFactory
{
    /// <param name="gaps">Expression gaps as the face engine reported them (never guessed here).</param>
    /// <param name="visemeLipSync">True when real viseme data drives the mouth (false = loudness only, labelled approximate).</param>
    public static AvatarModelInfo FromVrm(VrmModel model, string? path, IReadOnlyList<string> gaps, bool visemeLipSync, string device)
    {
        var meta = model.Meta;
        var url = meta.Spec == VrmSpecVersion.Vrm1 ? meta.LicenseUrl : (meta.OtherLicenseUrl ?? meta.LicenseUrl);
        return new AvatarModelInfo(AvatarShownKind.Vrm, string.IsNullOrWhiteSpace(meta.Name) ? "Unnamed model" : meta.Name.Trim(),
            LicenceName(meta), AttributionFor(meta), path, null, gaps, visemeLipSync, device)
        {
            Authors = string.Join(", ", meta.Authors.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim())),
            LicenceUrl = url?.Trim() ?? "",
            SpecLabel = meta.Spec == VrmSpecVersion.Vrm1 ? "VRM 1.0" : "VRM 0.x",
        };
    }

    /// <summary>The licence as the model names it: VRM 1.0 the derived name ("VRM Public License 1.0"), VRM 0.x its own licenseName ("Other", "CC_BY", ...) with the URL kept separately.</summary>
    public static string LicenceName(VrmMeta meta) =>
        (meta.Spec == VrmSpecVersion.Vrm0 && !string.IsNullOrWhiteSpace(meta.Vrm0LicenseName) ? meta.Vrm0LicenseName : meta.LicenseName)?.Trim() ?? "";

    /// <summary>
    /// The attribution line, or null when the model's meta does not ask for credit. VRM 1.0: creditNotation == "required".
    /// VRM 0.x: a VRoid-Hub style licence URL says credit=unnecessary / required; without that, CC0 and "unnecessary" need none and every
    /// other licence (CC BY ..., Other without statement) is credited, the safe side.
    /// </summary>
    public static string? AttributionFor(VrmMeta meta)
    {
        bool required;
        if (!string.IsNullOrWhiteSpace(meta.CreditNotation)) required = string.Equals(meta.CreditNotation, "required", StringComparison.OrdinalIgnoreCase);
        else if (meta.LicenseUrlParameters.TryGetValue("credit", out var c) && !string.IsNullOrWhiteSpace(c)) required = !string.Equals(c, "unnecessary", StringComparison.OrdinalIgnoreCase);
        else required = !string.Equals(meta.Vrm0LicenseName, "CC0", StringComparison.OrdinalIgnoreCase);
        return required ? meta.Attribution : null;
    }
}
