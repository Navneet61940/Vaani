// Vaani's own small brain (2026-12-14, Jarvis contract rung 2): llama.cpp llama-server + Qwen3.5-2B, bundled by the offline installer
// ({app}\selfbrain\llama\llama-server.exe and <models>\selfbrain\Qwen3.5-2B-Q4_K_M.gguf), started lazily on loopback by VAANI.Native's
// SelfBrainServer. These contracts keep the Brain project free of process code: the gateway provider and the failure ladder only see
// ISelfBrainEndpoint (where the ready server listens, or a typed reason why it cannot run).
namespace VAANI.Brain.SelfBrain;

public static class SelfBrainNames
{
    /// <summary>Gateway provider id of the self brain (registered AFTER the main brain, used only by the failure ladder).</summary>
    public const string ProviderId = "selfbrain";
    /// <summary><see cref="Conversation.ConversationPlanPacket.By"/> of a plan the ladder built from the self brain.</summary>
    public const string By = "selfbrain";
    /// <summary>The catalogue action of the internet rung.</summary>
    public const string WebSearch = "web_search";
    /// <summary>The model file the installer lays down (Vaani.iss, payload-manifest id selfbrain_model).</summary>
    public const string ModelFileName = "Qwen3.5-2B-Q4_K_M.gguf";
    public const string ModelLabel = "qwen3.5-2b-q4_k_m";
    /// <summary>Owner 2026-12-16: the fine-tuned screen brain (Qwen3.5-2B + window-work LoRA "v5", sealed holdout3 60/61 = 98.4 %). When this file is in
    /// models\selfbrain it is the self brain (window work and web-search routing only: MEASURED 2026-12-17 it is poor at chat, so small questions and triage use the generic 2B on its own server) and SCREEN FIRST is on by default.</summary>
    public const string ScreenBrainModelFileName = "Vaani-ScreenBrain-v5-Q4_K_M.gguf";
}

/// <summary>Why the self brain cannot answer right now (typed; the ladder says it in plain words and moves to the next rung).</summary>
public enum SelfBrainFaultKind
{
    /// <summary>llama-server.exe or the model file is not where the installer puts it.</summary>
    FilesMissing,
    /// <summary>Less free RAM than the guard needs (the server was NOT started).</summary>
    NotEnoughMemory,
    StartFailed,
    ExitedBeforeReady,
    ReadyTimeout,
    /// <summary>It stopped unexpectedly and the restart budget is used up.</summary>
    Crashed,
    /// <summary>It crashed recently; the next start waits for the back-off.</summary>
    BackingOff,
    Disposed,
}

public sealed record SelfBrainFault(SelfBrainFaultKind Kind, string Reason);

public sealed class SelfBrainUnavailableException : Exception
{
    public SelfBrainFaultKind Kind { get; }
    public SelfBrainUnavailableException(SelfBrainFaultKind kind, string reason) : base(reason) => Kind = kind;
}

/// <summary>Where the ready server listens (loopback only).</summary>
public sealed record SelfBrainEndpointInfo(Uri BaseUrl, int ProcessId, long? LoadMs);

/// <summary>The running self brain as the provider / ladder see it. Implemented by VAANI.Native.SelfBrain.SelfBrainServer; fakes in tests.</summary>
public interface ISelfBrainEndpoint
{
    /// <summary>Starts the server when needed and waits until it is healthy. Throws <see cref="SelfBrainUnavailableException"/> with a typed reason.</summary>
    Task<SelfBrainEndpointInfo> EnsureReadyAsync(CancellationToken ct);

    /// <summary>Cheap check without starting anything: files present, RAM enough, no sticky fault. Null = it can run.</summary>
    SelfBrainFault? Preflight();
}

/// <summary>One self-brain call of the ladder: a short system prompt, the prompt, a token cap and an optional JSON schema (grammar).</summary>
public sealed record SelfBrainRequest(string System, string Prompt, int MaxTokens, string? JsonSchema);

/// <summary>Typed failure of one self-brain call (the ladder's delegate throws it; any other exception counts as <see cref="SelfBrainCallFailure.Failed"/>).</summary>
public enum SelfBrainCallFailure { NotInstalled, NotEnoughMemory, NotRunning, Timeout, Failed }

public sealed class SelfBrainCallException : Exception
{
    public SelfBrainCallFailure Failure { get; }
    public SelfBrainCallException(SelfBrainCallFailure failure, string message) : base(message) => Failure = failure;

    public static SelfBrainCallFailure FromFault(SelfBrainFaultKind k) => k switch
    {
        SelfBrainFaultKind.FilesMissing => SelfBrainCallFailure.NotInstalled,
        SelfBrainFaultKind.NotEnoughMemory => SelfBrainCallFailure.NotEnoughMemory,
        SelfBrainFaultKind.ReadyTimeout => SelfBrainCallFailure.Timeout,
        _ => SelfBrainCallFailure.NotRunning,
    };
}
