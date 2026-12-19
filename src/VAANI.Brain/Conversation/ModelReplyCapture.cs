// Metadata of the model reply a caller is waiting for (finish_reason, model id, provider), carried back from the gateway delegate WITHOUT changing the
// Func<ModelRequest, CancellationToken, Task<string>> contract: the caller opens a capture (AsyncLocal) before it calls the delegate; the delegate, which
// runs in that async flow, fills it. Only metadata: never text of the reply, never a header.
namespace VAANI.Brain.Conversation;

public sealed class ModelReplyInfo
{
    private readonly object _gate = new();
    private string? _finish, _model, _provider;
    private bool _empty;

    public string? FinishReason { get { lock (_gate) return _finish; } }
    public string? Model { get { lock (_gate) return _model; } }
    public string? ProviderId { get { lock (_gate) return _provider; } }
    /// <summary>The model answered, but with empty text (the delegate then throws its typed "empty text" failure).</summary>
    public bool EmptyReply { get { lock (_gate) return _empty; } }

    internal void Set(string? finish, string? model, string? provider, bool empty)
    {
        lock (_gate) { _finish = Clip(finish); _model = Clip(model); _provider = Clip(provider); _empty = empty; }
    }

    internal void Reset() { lock (_gate) { _finish = _model = _provider = null; _empty = false; } }

    private static string? Clip(string? s) => string.IsNullOrEmpty(s) ? null : s.Length > 64 ? s[..64] : s;
}

public static class ModelReplyCapture
{
    private static readonly AsyncLocal<ModelReplyInfo?> _current = new();

    /// <summary>Opens a capture for the calls made from this async flow from now on.</summary>
    public static ModelReplyInfo Begin()
    {
        var i = new ModelReplyInfo();
        _current.Value = i;
        return i;
    }

    /// <summary>Called by the model delegate after the gateway answered. No-op without an open capture. Never throws.</summary>
    public static void Report(string? finishReason, string? model, string? providerId, bool emptyReply = false)
    {
        try { _current.Value?.Set(finishReason, model, providerId, emptyReply); } catch (Exception) { }
    }

    internal static void Reset(ModelReplyInfo info) => info.Reset();
}
