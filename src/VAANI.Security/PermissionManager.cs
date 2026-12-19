using VAANI.Core.Models;

namespace VAANI.Security;

public sealed record PermissionDecision(
    bool Allowed,
    bool RequiresExplicitConfirmation,
    PermissionTier Tier,
    string Reason)
{
    /// <summary>OA decision A (owner 2026-12-14): true when the Non-Destructive Guard would have vetoed the description, but the request is a
    /// confirmed L3 OS-atlas command whose command line is fixed by the atlas (see <see cref="AtlasCommandScope"/>). Audited as such.</summary>
    public bool AtlasGuardRelaxed { get; init; }
}

/// <summary>
/// OA decision A (owner 2026-12-14): an OS-atlas command whose argv is FIXED by the atlas (only typed, validated values are put into it).
/// The Non-Destructive Guard reads the plain description of such a request (it contains the exact command, e.g. "shutdown /r /t 60" or
/// "Remove-Item ... -Recurse"); its hard veto is relaxed ONLY when all of these hold:
///   1. the request is at Level 3 (the atlas entry says L3, or Vaani raised it to L3 because the guard would trip),
///   2. the person saw the exact command (the confirmation question names it) and said yes to THAT question (explicitUserConfirmed),
///   3. every free-text value that went into the command (<see cref="FreeTextValues"/>) passes the guard on its own.
/// Everything else stays: the kill switch, the guard on free text, a standing Level-3 grant never covers it, low speech confidence, Level 4.
/// </summary>
public sealed record AtlasCommandScope(string ActionId, string FixedCommand, IReadOnlyList<string> FreeTextValues)
{
    /// <summary>The free-text values joined for the guard (empty = nothing typed by a person or a model went into the command).</summary>
    public string FreeText => string.Join("\n", FreeTextValues ?? Array.Empty<string>());
}

/// <summary>
/// Centralized 4-Tier Permission Manager. No agent or automation workflow may bypass it.
/// </summary>
public sealed class PermissionManager
{
    private readonly NonDestructiveGuard _guard;
    private readonly SecondaryAuthService? _secondaryAuth;
    private volatile bool _killSwitchEngaged;

    public PermissionManager(NonDestructiveGuard guard, SecondaryAuthService? secondaryAuth = null)
    {
        _guard = guard;
        _secondaryAuth = secondaryAuth;
    }

    // "Configured permission" for Level 3 (Execute): the user's standing grant, set through ConfigureLevel3Permission.
    // Default = nothing configured, so a Level 3 action without explicit confirmation is NOT allowed by tier alone.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _level3Grants = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _level3GrantedForAll;

    /// <summary>Record the user's configured Level 3 permission for one actor (e.g. "coding-agent"), or for every actor with "*".</summary>
    public void ConfigureLevel3Permission(string actor, bool granted = true)
    {
        if (string.IsNullOrWhiteSpace(actor)) throw new ArgumentException("actor is required", nameof(actor));
        if (actor.Trim() == "*") { _level3GrantedForAll = granted; return; }
        if (granted) _level3Grants[actor.Trim()] = 0; else _level3Grants.TryRemove(actor.Trim(), out _);
    }

    public bool IsLevel3Configured(string actor) =>
        _level3GrantedForAll || (!string.IsNullOrWhiteSpace(actor) && _level3Grants.ContainsKey(actor.Trim()));

    public bool IsKillSwitchEngaged => _killSwitchEngaged;

    public bool IsSecondaryPinRequired => _secondaryAuth?.IsPinConfigured == true;

    public void SetKillSwitch(bool engaged) => SetKillSwitch(engaged, null);

    /// <summary>Sets the kill switch and tells <see cref="KillSwitchChanged"/> subscribers (persistence + audit, EXC-01 / EXC-08) when the
    /// state really changed. <paramref name="source"/> is a short plain label of who / what asked (never user secrets).</summary>
    public void SetKillSwitch(bool engaged, string? source)
    {
        bool changed;
        lock (_killSwitchSync)
        {
            changed = _killSwitchEngaged != engaged;
            _killSwitchEngaged = engaged;
        }
        if (!changed) return;
        var handlers = KillSwitchChanged;
        if (handlers is null) return;
        foreach (var d in handlers.GetInvocationList().Cast<Action<bool, string?>>())
        {
            try { d(engaged, source); } catch (Exception) { /* a listener (persistence / audit) must never undo or block the switch */ }
        }
    }

    /// <summary>Raised after the kill switch changed: (engaged, source). Used to persist the switch across restarts and to audit it.</summary>
    public event Action<bool, string?>? KillSwitchChanged;

    private readonly object _killSwitchSync = new();

    // ---- voice confidence (EXC-07 / EXB-20, AJSES-18): pure thresholds shared by the executor ----

    /// <summary>Default minimum speech-to-text confidence for a spoken act / work / memory write (setting voice.minConfidence).</summary>
    public const double DefaultVoiceMinConfidence = 0.60;
    /// <summary>Allowed range of the voice.minConfidence setting.</summary>
    public const double VoiceMinConfidenceFloor = 0.30, VoiceMinConfidenceCeiling = 0.95;
    /// <summary>A spoken Level 3 / Level 4 request needs at least this confidence, or a typed confirmation.</summary>
    public const double VoiceSensitiveConfidence = 0.80;

    /// <summary>Clamps a configured minimum confidence into 0.30..0.95; null / NaN / infinite = the default 0.60.</summary>
    public static double ClampVoiceMinConfidence(double? configured) =>
        configured is { } c && double.IsFinite(c) ? Math.Clamp(c, VoiceMinConfidenceFloor, VoiceMinConfidenceCeiling) : DefaultVoiceMinConfidence;

    /// <summary>True when the engine gave a usable confidence (finite, 0..1). Anything else is "unknown" and counts as low for acts.</summary>
    public static bool IsKnownConfidence(double? c) => c is { } v && double.IsFinite(v) && v >= 0 && v <= 1;

    /// <summary>Action id that stays allowed while the kill switch is engaged (exact, case-insensitive).</summary>
    public const string KillSwitchStatusAction = "status.read";

    /// <summary>Action ids starting with this prefix stay allowed while engaged (stop / status controls only).</summary>
    public const string KillSwitchStopPrefix = "stop.";

    /// <summary>
    /// Kill-switch allowlist (SEC-05): only Level 1 actions whose id is exactly "status.read" or starts with "stop.".
    /// Anything else, at any tier, is blocked while the switch is engaged.
    /// </summary>
    public static bool IsKillSwitchAllowlisted(string actionDescription, PermissionTier tier)
    {
        if (tier != PermissionTier.Level1Read || string.IsNullOrWhiteSpace(actionDescription)) return false;
        var id = actionDescription.Trim();
        return id.Equals(KillSwitchStatusAction, StringComparison.OrdinalIgnoreCase)
            || id.StartsWith(KillSwitchStopPrefix, StringComparison.OrdinalIgnoreCase);
    }

    public PermissionDecision Authorize(
        string actor,
        string actionDescription,
        PermissionTier tier,
        bool explicitUserConfirmed = false,
        bool isVoiceInput = false,
        double? asrConfidence = null)
        => Authorize(actor, actionDescription, tier, explicitUserConfirmed, isVoiceInput, asrConfidence, secondaryPin: null);

    public PermissionDecision Authorize(
        string actor,
        string actionDescription,
        PermissionTier tier,
        bool explicitUserConfirmed,
        bool isVoiceInput,
        double? asrConfidence,
        string? secondaryPin)
        => Authorize(actor, actionDescription, tier, explicitUserConfirmed, isVoiceInput, asrConfidence, secondaryPin, atlas: null);

    /// <summary>As <see cref="Authorize(string, string, PermissionTier, bool, bool, double?, string?)"/>; <paramref name="atlas"/> marks a fixed OS-atlas
    /// command (decision A, see <see cref="AtlasCommandScope"/>): the guard's hard veto over the FIXED command becomes "ask first with the exact
    /// command" and passes only after the person's explicit yes; the free-text values are still checked by the guard.</summary>
    public PermissionDecision Authorize(
        string actor,
        string actionDescription,
        PermissionTier tier,
        bool explicitUserConfirmed,
        bool isVoiceInput,
        double? asrConfidence,
        string? secondaryPin,
        AtlasCommandScope? atlas)
    {
        // SEC-05: STOP means stop. While engaged EVERY tier (including Level 1) is blocked,
        // except the explicit allowlist below (Level 1 only).
        if (_killSwitchEngaged && !IsKillSwitchAllowlisted(actionDescription, tier))
        {
            return new PermissionDecision(
                Allowed: false,
                RequiresExplicitConfirmation: false,
                Tier: tier,
                Reason: $"Kill-Switch is engaged. Blocked '{actionDescription}' requested by '{actor}'.");
        }

        var guardResult = _guard.EvaluateInput(actionDescription, isVoiceInput, asrConfidence);
        var relaxed = false;
        if (guardResult.IsBlocked && atlas is not null && tier >= PermissionTier.Level3Execute)
        {
            // decision A: the fixed atlas command tripped the guard. Free text that went into it is still guarded on its own.
            var free = _guard.EvaluateInput(atlas.FreeText, isVoiceInput, asrConfidence);
            if (free.IsBlocked)
                return new PermissionDecision(false, false, tier, $"[{free.RuleId}] {free.Reason}");
            if (!explicitUserConfirmed)
                return new PermissionDecision(false, true, tier,
                    $"[{guardResult.RuleId}] the OS atlas command '{atlas.ActionId}' is serious: it runs only after the person's explicit yes to the exact command.");
            relaxed = true;
        }
        if (guardResult.IsBlocked && !relaxed)
        {
            return new PermissionDecision(
                Allowed: false,
                RequiresExplicitConfirmation: false,
                Tier: tier,
                Reason: $"[{guardResult.RuleId}] {guardResult.Reason}");
        }

        if (tier == PermissionTier.Level3Execute && !explicitUserConfirmed && !IsLevel3Configured(actor))
        {
            return new PermissionDecision(
                Allowed: false,
                RequiresExplicitConfirmation: true,
                Tier: tier,
                Reason: $"Level 3 (Execute) action '{actionDescription}' by '{actor}' needs the user's configured permission or explicit confirmation.");
        }

        if (tier == PermissionTier.Level4Sensitive && !explicitUserConfirmed)
        {
            return new PermissionDecision(
                Allowed: false,
                RequiresExplicitConfirmation: true,
                Tier: tier,
                Reason: $"Level 4 (Sensitive) action '{actionDescription}' requires explicit user confirmation.");
        }

        if (tier == PermissionTier.Level4Sensitive && _secondaryAuth is { IsPinConfigured: true })
        {
            if (!_secondaryAuth.VerifyPin(secondaryPin))
            {
                return new PermissionDecision(
                    Allowed: false,
                    RequiresExplicitConfirmation: true,
                    Tier: tier,
                    Reason: $"Level 4 (Sensitive) action '{actionDescription}' requires valid secondary security PIN.");
            }
        }

        return new PermissionDecision(
            Allowed: true,
            RequiresExplicitConfirmation: false,
            Tier: tier,
            Reason: relaxed ? $"Authorized at {tier} for '{actor}' after the person's explicit yes to the exact OS atlas command ({atlas!.ActionId})."
                : $"Authorized at {tier} for '{actor}'.") { AtlasGuardRelaxed = relaxed };
    }
}
