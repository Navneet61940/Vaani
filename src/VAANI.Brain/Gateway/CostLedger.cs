// Cost ledger + monthly cap (PLAN_2026-12-12 section 9 rule 3 / gate G8: every external call logged with provider, tokens
// and cost; stops at the monthly limit). The cap is checked BEFORE the call against a pre-estimate (estimated prompt tokens +
// the request's max tokens), with a reservation so parallel requests cannot jointly overrun it; actual usage is booked after.
namespace VAANI.Brain.Gateway;

/// <summary>Price per 1M tokens (in the ledger currency, e.g. USD).</summary>
public sealed record ProviderPrice(decimal InputPerMillion, decimal OutputPerMillion);

public sealed record LedgerEntry(
    string RequestId,
    string ProviderId,
    BrainProviderKind Kind,
    string? Model,
    int TokensIn,
    int TokensOut,
    bool UsageEstimated,
    decimal Cost,
    bool Priced,
    string Month,
    DateTimeOffset At);

public sealed class LedgerReservation
{
    internal LedgerReservation(string providerId, BrainProviderKind kind, string? model, decimal estimate, string month)
    {
        ProviderId = providerId;
        Kind = kind;
        Model = model;
        Estimate = estimate;
        Month = month;
    }

    public string ProviderId { get; }
    public BrainProviderKind Kind { get; }
    public string? Model { get; }
    public decimal Estimate { get; }
    public string Month { get; }
    internal bool Closed { get; set; }
}

public sealed class CostLedger
{
    private readonly object _gate = new();
    private readonly IReadOnlyDictionary<string, ProviderPrice> _prices;
    private readonly TimeProvider _time;
    private readonly List<LedgerEntry> _entries = new();
    private readonly Dictionary<string, decimal> _pending = new(StringComparer.Ordinal);

    /// <param name="prices">Keyed by "providerId/model" (checked first) or "providerId". Case-insensitive.</param>
    /// <param name="monthlyCap">Spending cap per calendar month (UTC); null = no cap.</param>
    public CostLedger(IReadOnlyDictionary<string, ProviderPrice> prices, decimal? monthlyCap, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(prices);
        if (monthlyCap is < 0) throw new ArgumentOutOfRangeException(nameof(monthlyCap));
        _prices = new Dictionary<string, ProviderPrice>(prices, StringComparer.OrdinalIgnoreCase);
        MonthlyCap = monthlyCap;
        _time = time ?? TimeProvider.System;
    }

    public decimal? MonthlyCap { get; }

    public static string MonthKey(DateTimeOffset at)
    {
        var u = at.ToUniversalTime();
        return $"{u.Year:D4}-{u.Month:D2}";
    }

    public bool TryGetPrice(string providerId, string? model, out ProviderPrice? price)
    {
        if (model is not null && _prices.TryGetValue($"{providerId}/{model}", out var p1)) { price = p1; return true; }
        if (_prices.TryGetValue(providerId, out var p2)) { price = p2; return true; }
        price = null;
        return false;
    }

    /// <summary>Cost of a call; local providers cost 0 unless priced. <paramref name="priced"/> is false when an external
    /// provider has no price entry (cost then reported as 0 but marked unpriced).</summary>
    public decimal Cost(string providerId, BrainProviderKind kind, string? model, int tokensIn, int tokensOut, out bool priced)
    {
        if (TryGetPrice(providerId, model, out var price) && price is not null)
        {
            priced = true;
            return (Math.Max(0, tokensIn) * price.InputPerMillion + Math.Max(0, tokensOut) * price.OutputPerMillion) / 1_000_000m;
        }
        priced = kind == BrainProviderKind.Local;
        return 0m;
    }

    /// <summary>Pre-call check. Refuses with <see cref="GatewayErrorCode.BudgetExceeded"/> when the month's spend
    /// (booked + reserved) plus this estimate would pass the cap, or when an external provider is unpriced while a cap is
    /// set (the cap could not be enforced). Calls estimated at 0 cost are never refused.</summary>
    public GatewayError? TryReserve(string providerId, BrainProviderKind kind, string? model, int estimatedTokensIn,
        int maxTokensOut, out LedgerReservation? reservation)
    {
        reservation = null;
        var estimate = Cost(providerId, kind, model, estimatedTokensIn, maxTokensOut, out var priced);
        var month = MonthKey(_time.GetUtcNow());

        lock (_gate)
        {
            if (MonthlyCap is decimal cap)
            {
                if (!priced)
                    return new GatewayError(GatewayErrorCode.BudgetExceeded,
                        $"No price configured for external provider '{providerId}'; the monthly cap cannot be enforced, call refused.", providerId);

                if (estimate > 0m)
                {
                    var spent = SpentLocked(month) + PendingLocked(month);
                    if (spent >= cap || spent + estimate > cap)
                        return new GatewayError(GatewayErrorCode.BudgetExceeded,
                            $"Monthly cap {cap} for {month} reached or would be exceeded (spent+reserved {spent}, this call up to {estimate}).", providerId);
                }
            }

            _pending[month] = PendingLocked(month) + estimate;
            reservation = new LedgerReservation(providerId, kind, model, estimate, month);
            return null;
        }
    }

    /// <summary>Books the actual usage of a reserved call.</summary>
    public LedgerEntry Commit(LedgerReservation reservation, string requestId, int tokensIn, int tokensOut, bool usageEstimated)
    {
        ArgumentNullException.ThrowIfNull(reservation);
        lock (_gate)
        {
            ReleaseLocked(reservation);
            return AddLocked(requestId, reservation.ProviderId, reservation.Kind, reservation.Model, tokensIn, tokensOut, usageEstimated);
        }
    }

    /// <summary>Drops a reservation of a call that failed (nothing billed).</summary>
    public void Release(LedgerReservation reservation)
    {
        ArgumentNullException.ThrowIfNull(reservation);
        lock (_gate) ReleaseLocked(reservation);
    }

    /// <summary>Books a call made outside the router (no reservation).</summary>
    public LedgerEntry Record(string requestId, string providerId, BrainProviderKind kind, string? model, int tokensIn, int tokensOut, bool usageEstimated)
    {
        lock (_gate) return AddLocked(requestId, providerId, kind, model, tokensIn, tokensOut, usageEstimated);
    }

    public decimal SpentInMonth(int year, int month)
    {
        lock (_gate) return SpentLocked($"{year:D4}-{month:D2}");
    }

    public decimal SpentThisMonth()
    {
        var key = MonthKey(_time.GetUtcNow());
        lock (_gate) return SpentLocked(key);
    }

    public IReadOnlyList<LedgerEntry> Entries()
    {
        lock (_gate) return _entries.ToList();
    }

    public IReadOnlyDictionary<string, decimal> TotalsByProvider(int year, int month)
    {
        var key = $"{year:D4}-{month:D2}";
        lock (_gate)
        {
            return _entries.Where(e => e.Month == key)
                .GroupBy(e => e.ProviderId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Sum(e => e.Cost), StringComparer.OrdinalIgnoreCase);
        }
    }

    private LedgerEntry AddLocked(string requestId, string providerId, BrainProviderKind kind, string? model, int tokensIn, int tokensOut, bool usageEstimated)
    {
        var at = _time.GetUtcNow();
        var cost = Cost(providerId, kind, model, tokensIn, tokensOut, out var priced);
        var entry = new LedgerEntry(requestId, providerId, kind, model, Math.Max(0, tokensIn), Math.Max(0, tokensOut),
            usageEstimated, cost, priced, MonthKey(at), at);
        _entries.Add(entry);
        return entry;
    }

    private void ReleaseLocked(LedgerReservation r)
    {
        if (r.Closed) return;
        r.Closed = true;
        _pending[r.Month] = Math.Max(0m, PendingLocked(r.Month) - r.Estimate);
    }

    private decimal SpentLocked(string month) => _entries.Where(e => e.Month == month).Sum(e => e.Cost);

    private decimal PendingLocked(string month) => _pending.TryGetValue(month, out var v) ? v : 0m;
}
