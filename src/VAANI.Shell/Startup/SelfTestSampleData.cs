using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Shell.Ports;
using VAANI.Shell.ViewModels;

namespace VAANI.Shell.Startup;

/// <summary>
/// SAMPLE DATA, used ONLY by `--selftest <png>` so a screenshot shows every turn kind, the work tray and a live ribbon.
/// Nothing here is reachable from a normal start; the window shows a visible "SAMPLE DATA" badge whenever it is applied.
/// The sample text is not engine output and is not a claim about what Vaani can do.
/// </summary>
public static class SelfTestSampleData
{
    /// <summary>Builds the view-model with sample status + work ports and sample turns. <paramref name="post"/> marshals to the UI thread.</summary>
    public static MainViewModel Create(IAvatarHostPort? avatar, Action<Action> post, DateTimeOffset now, string badgeText)
    {
        var sample = new SampleSelfTestServices();
        var vm = ShellComposition.Create(work: new SampleWorkPort(), status: new SampleStatusPort(), avatar: avatar, post: post, now: () => now,
            diagnostics: () => sample.Diagnostics);
        vm.SampleBadge = badgeText;
        SampleSelfTestServices.Prime(vm);       // DX-c: the Settings screenshot shows the hosting + diagnostics cards filled with SAMPLE data
        var t = now.AddMinutes(-6);
        TurnViewModel Turn(TurnKind k, string text, string? why = null, bool undo = false, bool user = false)
        {
            t = t.AddSeconds(40);
            return new TurnViewModel(k, text, why, undo, t, user, undo ? "sample" : null, null, undo ? _ => { } : null);
        }
        var turns = vm.Conversation.Turns;
        turns.Add(Turn(TurnKind.Reply, "kal subah 9 baje meeting hai, yaad dila dena", user: true));
        turns.Add(Turn(TurnKind.Remember, "Meeting kal subah 9 baje"));
        turns.Add(Turn(TurnKind.Reply, "Theek hai, maine note kar liya. Kal subah 8:45 par bata dungi."));
        turns.Add(Turn(TurnKind.Reply, "open the Q4 reports folder", user: true));
        turns.Add(Turn(TurnKind.Act, "Opened the folder Documents\\Reports\\2026-Q4.", "You said: \"open the Q4 reports folder\"", undo: true));
        turns.Add(Turn(TurnKind.Reply, "इस हफ़्ते की मुख्य खबरों का सार बताओ", user: true));
        turns.Add(Turn(TurnKind.Work, "इस हफ़्ते की खबरें पढ़ रही हूँ। काम ट्रे में चल रहा है।", "You asked for a summary of this week's news"));
        return vm;
    }

    public sealed class SampleStatusPort : IStatusPort
    {
        public event Action? StatusChanged { add { } remove { } }
        public Task<PortResult<StatusSnapshot>> GetStatusAsync(CancellationToken ct) =>
            Task.FromResult(PortResult<StatusSnapshot>.Ok(new StatusSnapshot(BrainKind.Self, null, false, "", false)));
        public Task<PortResult> EngageEStopAsync(CancellationToken ct) => Task.FromResult(PortResult.Ok());
    }

    public sealed class SampleWorkPort : IWorkPort
    {
        public event Action? JobsChanged { add { } remove { } }
        public Task<PortResult<IReadOnlyList<WorkJobInfo>>> ListJobsAsync(CancellationToken ct)
        {
            IReadOnlyList<WorkJobInfo> jobs = new[]
            {
                new WorkJobInfo("s1", "इस हफ़्ते की खबरें", "11 में से 4 स्रोत पढ़े", TimeSpan.FromSeconds(83), false, null),
                new WorkJobInfo("s2", "Compare two laptop offers", "", TimeSpan.FromSeconds(212), true,
                    "Offer B is 12 % cheaper over three years; offer A has the longer warranty."),
            };
            return Task.FromResult(PortResult<IReadOnlyList<WorkJobInfo>>.Ok(jobs));
        }
        public Task<PortResult> StopAsync(string jobId, CancellationToken ct) => Task.FromResult(PortResult.Ok());
        public Task<PortResult> StopAllAsync(CancellationToken ct) => Task.FromResult(PortResult.Ok());
    }
}
