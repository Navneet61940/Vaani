// Wave 7 (EXC-08, EXC-09, EXB-18, release condition "every critical action auditable"): the runtime's writer into the hash-chained
// audit_logs table (AuditLogService). Every act turn (allowed, held, refused, failed), every stop-class action, every E-STOP release and
// every kill-switch restore writes one row: actor = who, action = what, outcome = result, detail = "why=...; trigger=...; ..." .
// The detail always passes VAANI.Security.SecretRedactor first (EXB-23 / EXD-09 rule: no secret is written to vaani.db).
using VAANI.Core.Models;
using VAANI.Security;

namespace VAANI.Wiring.Persistence;

/// <summary>One audit row the runtime writes.</summary>
public sealed record ActionAuditRecord(string Actor, string Action, PermissionTier Tier, string Outcome, string Why, string Trigger, string? Extra = null);

/// <summary>Where the runtime's critical-action rows go. <see cref="RecordAsync"/> returns false when the row could not be written.</summary>
public interface IActionAudit
{
    Task<bool> RecordAsync(ActionAuditRecord record, CancellationToken ct = default);
}

/// <summary>IActionAudit over the hash-chained AuditLogService. Never throws.</summary>
public sealed class HashChainActionAudit : IActionAudit
{
    public const int MaxField = 300;
    private readonly AuditLogService _audit;

    public HashChainActionAudit(AuditLogService audit) => _audit = audit ?? throw new ArgumentNullException(nameof(audit));

    public async Task<bool> RecordAsync(ActionAuditRecord r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        try
        {
            var detail = Detail(r);
            await _audit.RecordAsync(Clip(r.Actor, 80), Clip(r.Action, 80), r.Tier, Clip(r.Outcome, 80), detail, CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        catch (Exception) { return false; }
    }

    /// <summary>The redacted detail text of a row (public for tests).</summary>
    public static string Detail(ActionAuditRecord r)
    {
        var s = $"who={Clip(r.Actor, 80)}; what={Clip(r.Action, 80)}; why={Clip(r.Why, MaxField)}; trigger={Clip(r.Trigger, MaxField)}; result={Clip(r.Outcome, 80)}"
                + (string.IsNullOrWhiteSpace(r.Extra) ? "" : "; " + Clip(r.Extra, MaxField));
        return SecretRedactor.Redact(s);
    }

    private static string Clip(string? s, int max)
    {
        var t = (s ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (t.Length <= max) return t;
        var cut = max;
        if (char.IsHighSurrogate(t[cut - 1])) cut--;   // never leave half a surrogate pair
        return t[..cut] + "...";
    }
}

/// <summary>
/// EXC-01: the kill switch survives a restart. Listens to PermissionManager.KillSwitchChanged, stores the state in the setting
/// <see cref="SettingKey"/> (latest value wins, writes serialised) and audits a release / restore. <see cref="RestoreAsync"/> is called once
/// at start-up, BEFORE anything can act: a stored "true" engages the switch again. Release is only ever the deliberate action
/// (PermissionManager.SetKillSwitch(false) from the kill-switch control); a restart never releases it.
/// </summary>
public sealed class KillSwitchPersistence : IAsyncDisposable
{
    public const string SettingKey = "safety.killswitch.engaged";
    private readonly PermissionManager _permissions;
    private readonly Func<string, string, CancellationToken, Task<bool>> _write;
    private readonly IActionAudit? _audit;
    private readonly object _sync = new();
    private Task _tail = Task.CompletedTask;
    private bool _restoring;

    /// <param name="write">Stores one setting (key, value); false = not stored.</param>
    public KillSwitchPersistence(PermissionManager permissions, Func<string, string, CancellationToken, Task<bool>> write, IActionAudit? audit)
    {
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _write = write ?? throw new ArgumentNullException(nameof(write));
        _audit = audit;
        _permissions.KillSwitchChanged += OnChanged;
    }

    /// <summary>The last write problem in plain words (null when the switch state is stored).</summary>
    public string? LastWriteProblem { get; private set; }

    /// <summary>True when the stored value says the switch was engaged.</summary>
    public static bool IsEngagedValue(string? v) => v is not null && bool.TryParse(v.Trim(), out var b) && b;

    /// <summary>Applies a stored state at start-up. Returns true when the switch was engaged from storage.</summary>
    public async Task<bool> RestoreAsync(string? storedValue, CancellationToken ct = default)
    {
        if (!IsEngagedValue(storedValue)) return false;
        lock (_sync) _restoring = true;
        try { _permissions.SetKillSwitch(true, "restored after restart"); }
        finally { lock (_sync) _restoring = false; }
        if (_audit is not null)
            await _audit.RecordAsync(new ActionAuditRecord("kill-switch", "killswitch.restored", PermissionTier.Level1Read, "engaged",
                "the kill switch was ON when the app last stopped; it stays ON until the deliberate release", "app start-up"), ct).ConfigureAwait(false);
        return true;
    }

    private void OnChanged(bool engaged, string? source)
    {
        VAANI.Diagnostics.VaaniLog.Warn("safety.killswitch", new { engaged, source });
        bool restoring;
        lock (_sync) restoring = _restoring;
        lock (_sync)
        {
            var prev = _tail;
            _tail = Task.Run(async () =>
            {
                try { await prev.ConfigureAwait(false); } catch (Exception) { }
                await StoreAsync(engaged, source, restoring).ConfigureAwait(false);
            });
            _ = _tail.ContinueWith(static x => _ = x.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private async Task StoreAsync(bool engaged, string? source, bool restoring)
    {
        try
        {
            var ok = await _write(SettingKey, engaged ? "true" : "false", CancellationToken.None).ConfigureAwait(false);
            LastWriteProblem = ok ? null : "the kill switch state could not be saved, so it may not survive a restart";
        }
        catch (Exception ex) { LastWriteProblem = "the kill switch state could not be saved (" + ex.GetType().Name + ")"; }
        if (_audit is null || restoring) return;
        // engage through EmergencyStop is audited there (estop.engage with its trigger); a release (and an engage from any other control) here
        if (!engaged)
            await _audit.RecordAsync(new ActionAuditRecord("kill-switch", "estop.release", PermissionTier.Level1Read, "released",
                "the person deliberately released the kill switch", string.IsNullOrWhiteSpace(source) ? "the kill-switch control" : source!)).ConfigureAwait(false);
        else if (source != "emergency-stop")
            await _audit.RecordAsync(new ActionAuditRecord("kill-switch", "killswitch.engage", PermissionTier.Level1Read, "engaged",
                "the person switched the kill switch on", string.IsNullOrWhiteSpace(source) ? "the kill-switch control" : source!)).ConfigureAwait(false);
    }

    /// <summary>Completes when every pending write / audit has finished.</summary>
    public async Task FlushAsync()
    {
        Task t;
        lock (_sync) t = _tail;
        try { await t.ConfigureAwait(false); } catch (Exception) { }
    }

    public async ValueTask DisposeAsync()
    {
        _permissions.KillSwitchChanged -= OnChanged;
        await FlushAsync().ConfigureAwait(false);
    }
}
