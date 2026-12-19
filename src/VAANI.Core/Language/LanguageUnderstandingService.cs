// Reads one spoken sentence (wave 2, A3.1): ONE model call -> a strictly validated LanguagePacket (By = "model"). With no model delegate,
// a throwing / cancelled / timed-out model, or an invalid answer, the closed degraded fallback LanguageRules answers (By = "rules") and the
// result carries the typed reason (Error / Failure). Modelled on VAANI.Brain/Ears/EarsService.cs: the model gets a token cancelled at the
// timeout AND the call is raced, so a model that ignores the token still times out; an abandoned call's later exception is observed.
// The model is an injected delegate (no HTTP / web code here). Never throws.
namespace VAANI.Core.Language;

public sealed class LanguageUnderstandingService : ILanguageUnderstanding
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMilliseconds(4000);

    private readonly Func<LanguageModelRequest, CancellationToken, Task<string>>? _model;
    private readonly TimeSpan _timeout;

    public LanguageUnderstandingService(Func<LanguageModelRequest, CancellationToken, Task<string>>? model, TimeSpan? timeout = null)
    {
        _model = model;
        var t = timeout ?? DefaultTimeout;
        _timeout = t > TimeSpan.Zero ? t : DefaultTimeout;
    }

    public bool HasModel => _model is not null;
    public TimeSpan Timeout => _timeout;

    public async Task<LanguageUnderstandingResult> UnderstandAsync(string? utterance, CancellationToken ct = default)
    {
        var bounded = LanguagePrompt.Bound(utterance);
        var hit = WakeNameMatcher.Find(bounded);

        if (ct.IsCancellationRequested) return Rules(bounded, hit, LanguageUnderstandingError.Cancelled, LanguagePacketFailure.None, "cancelled");
        if (_model is null) return Rules(bounded, hit, LanguageUnderstandingError.NoModel, LanguagePacketFailure.None, "no model delegate configured");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_timeout);
        Task<string>? call;
        try { call = _model(LanguagePrompt.BuildRequest(bounded), cts.Token); }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return Rules(bounded, hit, ct.IsCancellationRequested ? LanguageUnderstandingError.Cancelled : LanguageUnderstandingError.Timeout, LanguagePacketFailure.None, "model call cancelled");
        }
        catch (Exception e) { return Rules(bounded, hit, LanguageUnderstandingError.ModelFailed, LanguagePacketFailure.None, Message(e)); }
        if (call is null) return Rules(bounded, hit, LanguageUnderstandingError.ModelFailed, LanguagePacketFailure.None, "the model returned no answer task");

        var stopped = Task.Delay(global::System.Threading.Timeout.Infinite, cts.Token);
        Task winner;
        try { winner = await Task.WhenAny(call, stopped).ConfigureAwait(false); }
        catch (Exception e) { Observe(call); return Rules(bounded, hit, LanguageUnderstandingError.ModelFailed, LanguagePacketFailure.None, Message(e)); }

        if (winner != call)
        {
            Observe(call);
            return Rules(bounded, hit, ct.IsCancellationRequested ? LanguageUnderstandingError.Cancelled : LanguageUnderstandingError.Timeout,
                LanguagePacketFailure.None, ct.IsCancellationRequested ? "cancelled" : $"no answer within {(int)_timeout.TotalMilliseconds} ms");
        }
        Observe(stopped);

        if (call.IsCanceled || (call.IsFaulted && call.Exception?.InnerException is OperationCanceledException))
        {
            var err = !cts.IsCancellationRequested ? LanguageUnderstandingError.ModelFailed
                : ct.IsCancellationRequested ? LanguageUnderstandingError.Cancelled : LanguageUnderstandingError.Timeout;
            return Rules(bounded, hit, err, LanguagePacketFailure.None, "the model call was cancelled");
        }
        if (call.IsFaulted) return Rules(bounded, hit, LanguageUnderstandingError.ModelFailed, LanguagePacketFailure.None, Message(call.Exception!));

        var v = LanguagePacketValidator.Validate(call.Result, LanguageWire.By_Model);
        if (!v.IsValid) return Rules(bounded, hit, LanguageUnderstandingError.InvalidOutput, v.Failure, v.Detail);
        return new LanguageUnderstandingResult(v.Packet!, hit, LanguageWire.By_Model, LanguageUnderstandingError.None, LanguagePacketFailure.None, null);
    }

    /// <summary>The degraded result for a sentence (no model involved).</summary>
    public static LanguageUnderstandingResult RulesOnly(string? utterance)
    {
        var bounded = LanguagePrompt.Bound(utterance);
        return Rules(bounded, WakeNameMatcher.Find(bounded), LanguageUnderstandingError.NoModel, LanguagePacketFailure.None, "no model delegate configured");
    }

    private static LanguageUnderstandingResult Rules(string text, WakeNameHit hit, LanguageUnderstandingError err, LanguagePacketFailure failure, string detail) =>
        new(LanguageRules.Read(text, hit), hit, LanguageWire.By_Rules, err, failure, detail);

    private static void Observe(Task t) => t.ContinueWith(static x => _ = x.Exception, CancellationToken.None,
        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    // the message only, never the stack, bounded
    private static string Message(Exception e)
    {
        var x = e is AggregateException { InnerExceptions.Count: 1 } a ? a.InnerExceptions[0] : e;
        var m = string.IsNullOrWhiteSpace(x.Message) ? x.GetType().Name : x.Message;
        return m.Length > 200 ? m[..200] : m;
    }
}
