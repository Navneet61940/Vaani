using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace VAANI.Shell.Ports;

public sealed record WorkJobInfo(string JobId, string Title, string ProgressSentence, TimeSpan Elapsed, bool IsFinished, string? ResultSummary, string Outcome = "done");

public interface IWorkPort
{
    Task<PortResult<IReadOnlyList<WorkJobInfo>>> ListJobsAsync(CancellationToken ct);
    Task<PortResult> StopAsync(string jobId, CancellationToken ct);
    Task<PortResult> StopAllAsync(CancellationToken ct);
    event Action? JobsChanged;
}
