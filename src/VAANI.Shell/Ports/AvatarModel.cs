using System;
using System.Collections.Generic;
using System.Globalization;

namespace VAANI.Shell.Ports;

/// <summary>Hologram effect quality (setting avatar.hologram.quality).</summary>
public enum AvatarQuality { Low, Medium, High }

/// <summary>
/// The look of the head (setting avatar.style: "photo", "scan", "builtin" or "code"). Auto = the setting was never written: the photo portrait when a photo pack is
/// installed, else the 3D scan when one is installed, else the built-in head. Settings shows Auto as "Photo portrait".
/// </summary>
public enum AvatarStyle { Auto, Photo, Scan3D, BuiltIn, CodeHologram }

/// <summary>
/// How the Photo portrait is drawn (setting avatar.look: "natural" (default) or "hologram"). Natural = the photo as it is; HologramSmoke (the default when the
/// setting is not set to it) = a light translucent projection that dissolves into drifting smoke. Applies to the Photo portrait only.
/// </summary>
public enum AvatarLook { Natural, HologramSmoke }

/// <summary>Camera of the Code hologram (setting avatar.framing: "auto" (default), "full" or "bust"). Auto = full figure, head and shoulders while she speaks.</summary>
public enum AvatarCodeFraming { Auto, FullBody, Bust }

/// <summary>
/// The avatar settings the person can change: model path (empty = discover), lip-sync timing offset in ms
/// (<see cref="MinLatencyMs"/>..<see cref="MaxLatencyMs"/>, default 0), hologram quality, reduce motion.
/// </summary>
public sealed record AvatarOptions(string ModelPath, int LipSyncLatencyMs, AvatarQuality Quality, bool ReduceMotion, AvatarStyle Style = AvatarStyle.Auto, AvatarLook Look = AvatarLook.Natural, AvatarCodeFraming CodeFraming = AvatarCodeFraming.Auto)
{
    public const int MinLatencyMs = -125, MaxLatencyMs = 45;
    public static AvatarOptions Default { get; } = new("", 0, AvatarQuality.Medium, false);

    public static int ClampLatency(int ms) => Math.Clamp(ms, MinLatencyMs, MaxLatencyMs);

    /// <summary>Parses a stored latency. Anything unreadable is the default 0 (never an exception); out-of-range values are clamped.</summary>
    public static int ParseLatency(string? raw) =>
        int.TryParse(raw?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v) ? ClampLatency(v) : 0;

    public static string StyleCode(AvatarStyle s) => s switch { AvatarStyle.Photo => "photo", AvatarStyle.Scan3D => "scan", AvatarStyle.BuiltIn => "builtin", AvatarStyle.CodeHologram => "code", _ => "" };

    /// <summary>"photo" / "scan" / "builtin" (any case); anything else (including unset) is Auto.</summary>
    public static AvatarStyle ParseStyle(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "photo" => AvatarStyle.Photo,
        "scan" or "3d" or "scan3d" => AvatarStyle.Scan3D,
        "builtin" or "built-in" => AvatarStyle.BuiltIn,
        "code" or "code-hologram" or "codehologram" => AvatarStyle.CodeHologram,
        _ => AvatarStyle.Auto,
    };

    public static string FramingCode(AvatarCodeFraming f) => f switch { AvatarCodeFraming.FullBody => "full", AvatarCodeFraming.Bust => "bust", _ => "auto" };
    public static AvatarCodeFraming ParseFraming(string? raw) => raw?.Trim().ToLowerInvariant() switch { "full" or "fullbody" or "full-body" => AvatarCodeFraming.FullBody, "bust" => AvatarCodeFraming.Bust, _ => AvatarCodeFraming.Auto };
    public static bool IsFramingCode(string? raw) => raw?.Trim().ToLowerInvariant() is "auto" or "full" or "bust";

    public static string LookCode(AvatarLook l) => l == AvatarLook.Natural ? "natural" : "hologram";

    /// <summary>"hologram" / "smoke" (any case) is Hologram smoke; anything else, including unset, is the default Natural.</summary>
    public static AvatarLook ParseLook(string? raw) => raw?.Trim().ToLowerInvariant() switch { "hologram" or "smoke" => AvatarLook.HologramSmoke, _ => AvatarLook.Natural };

    public static bool IsLookCode(string? raw) => raw?.Trim().ToLowerInvariant() is "natural" or "hologram" or "smoke";

    public static bool IsStyleCode(string? raw) => raw?.Trim().ToLowerInvariant() is "photo" or "scan" or "builtin" or "code";

    public static string QualityCode(AvatarQuality q) => q switch { AvatarQuality.Low => "low", AvatarQuality.High => "high", _ => "medium" };

    /// <summary>"low" / "medium" / "high" (any case); anything else is medium, the default.</summary>
    public static AvatarQuality ParseQuality(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "low" => AvatarQuality.Low,
        "high" => AvatarQuality.High,
        _ => AvatarQuality.Medium,
    };

    /// <summary>True only for a recognised quality word (used to refuse a bad write instead of silently storing medium).</summary>
    public static bool IsQualityCode(string? raw) => raw?.Trim().ToLowerInvariant() is "low" or "medium" or "high";
}

/// <summary>Which avatar is on screen.</summary>
public enum AvatarShownKind { ClayBust, Vrm }

/// <summary>
/// What is loaded right now, for Settings / About / diagnostics. <see cref="Failure"/> is the typed reason a requested model
/// could not be used (the clay bust is then shown). <see cref="Attribution"/> is set only when the loaded model's own meta asks for it.
/// </summary>
public sealed record AvatarModelInfo(
    AvatarShownKind Kind, string Name, string Licence, string? Attribution, string? Path, string? Failure,
    IReadOnlyList<string> ExpressionGaps, bool VisemeLipSync, string Device)
{
    public static AvatarModelInfo ClayBust { get; } = new(AvatarShownKind.ClayBust, "", "", null, null, null, Array.Empty<string>(), false, "");
    public bool IsVrm => Kind == AvatarShownKind.Vrm;
    /// <summary>The model's authors as its meta states them (Unicode intact), or "".</summary>
    public string Authors { get; init; } = "";
    /// <summary>The licence URL from the model's meta (VRM 1.0 licenseUrl; VRM 0.x otherLicenseUrl, e.g. a VRoid Hub link), or "".</summary>
    public string LicenceUrl { get; init; } = "";
    /// <summary>True until the first utterance has told us whether the voice gives real viseme data (the diagnostics line then says so instead of guessing).</summary>
    public bool LipSyncUnknown { get; init; }
    /// <summary>"Photo portrait" / "3D scan" while the person's own portrait is shown, else "" (then the About / diagnostics lines name the built-in head).</summary>
    public string PortraitLabel { get; init; } = "";
    /// <summary>"VRM 1.0" / "VRM 0.x" (or "" for the clay bust).</summary>
    public string SpecLabel { get; init; } = "";
}

/// <summary>
/// Settings -> presence seam: reports what is loaded and applies changed options (model path, lip-sync timing, quality, reduce motion).
/// Implemented by the rendered presence surface; null / absent when the placeholder orb is hosted.
/// </summary>
public interface IAvatarModelControl
{
    AvatarModelInfo Current { get; }
    event Action? InfoChanged;
    /// <summary>Loads the model at <paramref name="path"/> (empty = discover, else clay bust). Failure is reported through <see cref="Current"/>.Failure, never thrown.</summary>
    void ApplyModelPath(string path);
    void ApplyOptions(AvatarOptions options);
}
