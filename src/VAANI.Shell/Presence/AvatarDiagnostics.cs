using System;
using System.Collections.Generic;
using System.Linq;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;

namespace VAANI.Shell.Presence;

/// <summary>
/// The human-readable avatar lines: the diagnostics line under the presence (replaces the raw debug text), the About line and the
/// attribution. Pure; every phrase goes through <see cref="UiText"/>.
/// </summary>
public static class AvatarDiagnostics
{
    /// <summary>Exact English text of the honest fallback label (the doc and tests pin it).</summary>
    public const string ApproximateLipSync = "lip-sync: approximate (no viseme data)";

    /// <summary>"Avatar: Seed-san (VRM) - VRM Public License 1.0", or the honest clay-bust label when no VRM is loaded.</summary>
    public static string AboutLine(AvatarModelInfo info) => info.PortraitLabel.Length > 0 ? UiText.Format("about.avatar.portrait", info.PortraitLabel) : info.IsVrm
        ? UiText.Format("about.avatar.vrm", info.Name, string.IsNullOrWhiteSpace(info.Licence) ? UiText.Get("about.avatar.licence.unknown") : info.Licence)
        : UiText.Get("about.avatar.clay");

    /// <summary>The attribution text, only when the loaded model's meta asks for one; otherwise "".</summary>
    public static string Attribution(AvatarModelInfo info) => info.IsVrm && !string.IsNullOrWhiteSpace(info.Attribution) ? info.Attribution!.Trim() : "";

    /// <summary>The lip-sync part of the diagnostics line.</summary>
    public static string LipSyncPhrase(AvatarModelInfo info) =>
        UiText.Get(info.LipSyncUnknown ? "avatar.diag.lipsync.idle" : info.VisemeLipSync ? "avatar.diag.lipsync.real" : "avatar.diag.lipsync.approx");

    /// <summary>One line: model, lip-sync truth, expression gaps (as the face engine reported them) and the device.</summary>
    public static string Line(AvatarModelInfo info)
    {
        // The clay bust has its own honest capability label in Device (no lip-sync claim of ours); only a VRM carries the lip-sync phrase.
        var parts = new List<string>(4) { info.PortraitLabel.Length > 0 ? UiText.Format("avatar.diag.portrait", info.PortraitLabel) : info.IsVrm ? UiText.Format("avatar.diag.model", info.Name) : UiText.Get("avatar.diag.clay") };
        if (info.IsVrm) parts.Add(LipSyncPhrase(info));
        if (info.ExpressionGaps.Count > 0) parts.Add(UiText.Format("avatar.diag.gaps", string.Join(", ", info.ExpressionGaps)));
        if (!string.IsNullOrWhiteSpace(info.Failure)) parts.Add(UiText.Format("avatar.diag.failure", info.Failure!));
        if (!string.IsNullOrWhiteSpace(info.Device)) parts.Add(info.Device);
        return string.Join(" | ", parts);
    }
}
