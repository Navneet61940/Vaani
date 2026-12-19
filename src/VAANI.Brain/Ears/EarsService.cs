// Reads one spoken turn: ONE model call (system + situation + sentence) -> a validated EarsPacket; on no model / timeout / unusable answer /
// cancellation the closed degraded fallback (RuleControl, By = "rules") is tried, otherwise By = "none" and the turn is judged as before.
// Ported from the earlier prototype core/voice-understand.mjs lines 144-157 (understandVoiceTurn).
// Changes vs the prototype (A4b, 2026-12-12):
//   - the model gets a CancellationToken that is cancelled at the timeout, AND the call is raced with Task.WhenAny, so a model that ignores
//     the token still times out (the prototype only raced; the losing call kept running with no way to stop it);
//   - caller cancellation returns a result with Error "cancelled" instead of throwing;
//   - an abandoned model task's later exception is observed, so it never surfaces as an unobserved task exception.
using System.Diagnostics;

namespace VAANI.Brain.Ears;

public sealed class EarsService
{
    public const string ErrorInvalid = "the model answer was not a valid voice packet";
    public const string ErrorTimeout = "voice understanding timed out";
    public const string ErrorNoModel = "no model route";
    public const string ErrorCancelled = "cancelled";
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMilliseconds(6500);

    private readonly Func<EarsRequest, CancellationToken, Task<string>>? _model;
    private readonly TimeSpan _timeout;

    public EarsService(Func<EarsRequest, CancellationToken, Task<string>>? model, TimeSpan? timeout = null)
    {
        _model = model;
        var t = timeout ?? DefaultTimeout;
        _timeout = t > TimeSpan.Zero ? t : DefaultTimeout;
    }

    public TimeSpan Timeout => _timeout;

    /// <summary>Never throws.</summary>
    public async Task<EarsResult> UnderstandAsync(EarsInput input, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        EarsContext ctx;
        string? error = null;
        try { ctx = EarsContext.Build(input); }
        catch (Exception e)
        {
            // the situation could not be built from this input: say so and judge an empty turn (no fallback can fire on it)
            ctx = EarsContext.Build(null);
            return new EarsResult(null, ctx, "none", sw.ElapsedMilliseconds, Message(e));
        }

        if (ct.IsCancellationRequested) error = ErrorCancelled;
        else if (_model is null) error = ErrorNoModel;
        else
        {
            var (packet, err) = await AskModelAsync(_model, ctx, ct).ConfigureAwait(false);
            if (packet is not null) return new EarsResult(packet, ctx, "model", sw.ElapsedMilliseconds, null);
            error = err;
        }

        EarsPacket? fallback = null;
        try { fallback = RuleControl.TryMatch(ctx.Sentence); }
        catch (Exception e) { error = error is null ? Message(e) : $"{error}; {Message(e)}"; }
        return new EarsResult(fallback, ctx, fallback is null ? "none" : "rules", sw.ElapsedMilliseconds, error);
    }

    private async Task<(EarsPacket? Packet, string Error)> AskModelAsync(Func<EarsRequest, CancellationToken, Task<string>> model, EarsContext ctx, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_timeout);
        Task<string>? call;
        try { call = model(EarsPrompt.BuildRequest(ctx), cts.Token); }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { return (null, ct.IsCancellationRequested ? ErrorCancelled : ErrorTimeout); }
        catch (Exception e) { return (null, Message(e)); }
        if (call is null) return (null, "the model returned no answer task");

        var stopped = Task.Delay(System.Threading.Timeout.Infinite, cts.Token);
        var winner = await Task.WhenAny(call, stopped).ConfigureAwait(false);
        if (winner != call)
        {
            Observe(call);
            return (null, ct.IsCancellationRequested ? ErrorCancelled : ErrorTimeout);
        }
        Observe(stopped);
        if (call.IsCanceled || (call.IsFaulted && call.Exception?.InnerException is OperationCanceledException))
        {
            if (cts.IsCancellationRequested) return (null, ct.IsCancellationRequested ? ErrorCancelled : ErrorTimeout);
            return (null, "the model call was cancelled by the model route");
        }
        if (call.IsFaulted) return (null, Message(call.Exception!));

        string? raw = call.Result;
        EarsPacket? packet;
        try { packet = EarsPacketValidator.Validate(raw, ctx); }
        catch (Exception e) { return (null, $"{ErrorInvalid} ({Message(e)})"); }
        return packet is null ? (null, ErrorInvalid) : (packet, string.Empty);
    }

    private static void Observe(Task t) => t.ContinueWith(static x => _ = x.Exception, CancellationToken.None,
        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    // the message only, never the stack
    private static string Message(Exception e)
    {
        var x = e is AggregateException { InnerExceptions.Count: 1 } a ? a.InnerExceptions[0] : e;
        return string.IsNullOrWhiteSpace(x.Message) ? x.GetType().Name : x.Message;
    }
}
