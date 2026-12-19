// Port of legacy evolution.status
//   the earlier prototype's IpcDispatcher.cs lines 783-789
// Legacy: SelfEvolutionEngine.GetStatusAsync() (VAANI.Agents) returned to the UI. Typed here, read-only.
// (evolution.recordCorrection / exportDataset, lines 791-815, are outside this task.)
using VAANI.Agents;

namespace VAANI.App.Work;

public interface IEvolutionStatusSource
{
    Task<EvolutionStatusSnapshot> GetStatusAsync(CancellationToken ct);
}

public sealed class SelfEvolutionStatusSource : IEvolutionStatusSource
{
    private readonly SelfEvolutionEngine _engine;
    public SelfEvolutionStatusSource(SelfEvolutionEngine engine) => _engine = engine;
    public Task<EvolutionStatusSnapshot> GetStatusAsync(CancellationToken ct) => _engine.GetStatusAsync(ct);
}

public sealed record EvolutionStatusResult(
    bool Succeeded,
    GuardedRefusalKind Refusal,
    EvolutionStatusSnapshot? Snapshot,
    string Detail);

public sealed class EvolutionStatusService
{
    private readonly IEvolutionStatusSource _source;
    public EvolutionStatusService(IEvolutionStatusSource source) => _source = source;

    public async Task<EvolutionStatusResult> GetAsync(CancellationToken ct = default)
    {
        try
        {
            var s = await _source.GetStatusAsync(ct).ConfigureAwait(false);
            return new(true, GuardedRefusalKind.None, s,
                $"Level {s.ActiveLevel}: {s.CorrectionsLearned} correction(s), {s.SkillsCreated} skill(s), {s.ValidatedUpgradesApproved} approved upgrade(s).");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new(false, GuardedRefusalKind.BackendFailed, null, $"Evolution status unavailable: {ex.Message}");
        }
    }
}
