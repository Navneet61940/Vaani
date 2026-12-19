// EXAMINER (EX-d-work-ui): helpers for the work / research / memory examinations. Test-only.
using VAANI.AI;
using VAANI.App.Composition;
using VAANI.Core.Models;
using VAANI.Tests.Integration;
using VAANI.Wiring;

namespace VAANI.Tests.Examiner.Work;

/// <summary>A model provider for the AGENTS / work path (not the conversation gateway) whose answer per task is scripted by the test.</summary>
internal sealed class ScriptedWorkProvider : IRuntimeProvider
{
    public string Name => "examiner-scripted";
    public string ProviderKind => "fake";
    public string Endpoint => "fake://examiner";
    /// <summary>Receives the request and a token; return a response, throw, or wait on the token.</summary>
    public Func<ChatCompletionRequest, CancellationToken, Task<ChatCompletionResponse>> OnStream { get; set; } =
        (_, _) => Task.FromResult(new ChatCompletionResponse(true, "examiner-scripted", "none", "scripted answer", null));
    public readonly List<string> Prompts = new();
    public int Cancelled;

    public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken ct = default) =>
        Task.FromResult(new ProviderHealthStatus(Name, ProviderKind, Endpoint, true, 0, "fake"));

    public Task<ChatCompletionResponse> GenerateAsync(ChatCompletionRequest request, CancellationToken ct = default) =>
        Task.FromResult(new ChatCompletionResponse(false, Name, "none", "", "no routing model in this test", "unavailable"));

    public async Task<ChatCompletionResponse> GenerateStreamAsync(ChatCompletionRequest request, Func<string, Task> onToken, CancellationToken ct = default)
    {
        lock (Prompts) Prompts.Add(request.Prompt);
        try { return await OnStream(request, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { Interlocked.Increment(ref Cancelled); throw; }
    }

    /// <summary>Waits for the token (never answers on its own).</summary>
    public static async Task<ChatCompletionResponse> Hang(CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
        return new ChatCompletionResponse(true, "examiner-scripted", "none", "never", null);
    }
}

internal static class WorkKit
{
    public static void UseProvider(IntegrationRig r, IRuntimeProvider provider) =>
        r.Options.Host = new VaaniHostOptions { PrimaryProviderOverride = provider };

    /// <summary>Typed sentence + planner script: the sentence produces a work turn with this goal.</summary>
    public static void PlanWork(IntegrationRig r, string sentence, string wireLang, string goal, string category = "reasoning") =>
        r.Model.Plans[sentence] = Wire.Work(wireLang, goal, category);

    public static async Task<IReadOnlyList<VAANI.Shell.ViewModels.WorkRowViewModel>> RowsAsync(IntegrationRig rig)
    {
        await rig.Vm.WorkTray.RefreshAsync();
        return rig.Vm.WorkTray.Rows.ToList();
    }

    /// <summary>Matches raw engine vocabulary that must never reach a person: enum names, ids like w1, snake_case codes, exception type names.</summary>
    public static readonly System.Text.RegularExpressions.Regex RawLeak = new(
        @"\b(Queued|Running|Failed|Cancelled|Done|WorkItemState|ModelFailed|ErrorCode|StorageFailed|InvalidArgument|NotFound|Exception|null|undefined)\b|\bw\d+\b|[a-z]+_[a-z_]+",
        System.Text.RegularExpressions.RegexOptions.Compiled);
}
