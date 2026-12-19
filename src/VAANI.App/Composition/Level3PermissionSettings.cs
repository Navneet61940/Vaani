// Level 3 (Execute) is the user's standing grant, persisted as the setting "permissions.level3".
// Default (missing / empty / unreadable) = OFF. Values:
//   off | false | 0 | no | (empty)         -> nobody
//   on | true | 1 | yes | * | all          -> every actor ("*")
//   "coding-agent, windows-agent" (comma / semicolon / space separated) -> only those actors
// Anything else is read as an actor list; the grant is never widened by a value that is not clearly "on".
using VAANI.App.Core;
using VAANI.Security;

namespace VAANI.App.Composition;

public sealed record Level3Grant(bool AllActors, IReadOnlyList<string> Actors)
{
    public static readonly Level3Grant Off = new(false, Array.Empty<string>());
    public bool IsOff => !AllActors && Actors.Count == 0;
}

public sealed class Level3PermissionSettings
{
    public const string SettingKey = "permissions.level3";

    private static readonly HashSet<string> OffWords = new(StringComparer.OrdinalIgnoreCase) { "", "off", "false", "0", "no", "none" };
    private static readonly HashSet<string> OnWords = new(StringComparer.OrdinalIgnoreCase) { "on", "true", "1", "yes", "*", "all" };

    private readonly SettingsService _settings;
    private readonly PermissionManager _permissions;
    private readonly object _sync = new();
    private HashSet<string> _applied = new(StringComparer.OrdinalIgnoreCase);
    private bool _appliedAll;

    public Level3PermissionSettings(SettingsService settings, PermissionManager permissions)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
    }

    public static Level3Grant Parse(string? value)
    {
        var v = (value ?? string.Empty).Trim();
        if (OffWords.Contains(v)) return Level3Grant.Off;
        if (OnWords.Contains(v)) return new Level3Grant(true, Array.Empty<string>());
        var actors = v.Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(a => !OffWords.Contains(a) && a != "*")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        // A list that also names "*"/"on" words is treated as that explicit word list only when it has real actors.
        return actors.Count == 0 ? Level3Grant.Off : new Level3Grant(false, actors);
    }

    /// <summary>Reads the persisted setting and applies it to the PermissionManager, revoking what the previous call granted.
    /// A settings store that cannot be read leaves Level 3 OFF (fail closed) and is reported in the result.</summary>
    public async Task<A1aOutcome<Level3Grant>> ApplyAsync(CancellationToken ct = default)
    {
        var all = await _settings.GetAllAsync(ct).ConfigureAwait(false);
        if (!all.Ok)
        {
            Apply(Level3Grant.Off);
            return A1aOutcome<Level3Grant>.Fail(all.Error!.Code, "Level 3 kept OFF: " + all.Error.Message);
        }
        all.Value!.TryGetValue(SettingKey, out var raw);
        var grant = Parse(raw);
        Apply(grant);
        return A1aOutcome<Level3Grant>.Success(grant);
    }

    /// <summary>Persists the setting (the user's choice) and applies it at once.</summary>
    public async Task<A1aOutcome<Level3Grant>> SetAsync(string value, CancellationToken ct = default)
    {
        var saved = await _settings.UpdateAsync(SettingKey, value, ct).ConfigureAwait(false);
        if (!saved.Ok) return A1aOutcome<Level3Grant>.Fail(saved.Error!.Code, saved.Error.Message);
        var grant = Parse(value);
        Apply(grant);
        return A1aOutcome<Level3Grant>.Success(grant);
    }

    private void Apply(Level3Grant grant)
    {
        lock (_sync)
        {
            foreach (var a in _applied) _permissions.ConfigureLevel3Permission(a, false);
            _permissions.ConfigureLevel3Permission("*", false);
            _applied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _appliedAll = false;
            if (grant.AllActors) { _permissions.ConfigureLevel3Permission("*", true); _appliedAll = true; }
            foreach (var a in grant.Actors) { _permissions.ConfigureLevel3Permission(a, true); _applied.Add(a); }
        }
    }

    public bool AppliedForAll { get { lock (_sync) return _appliedAll; } }
}
