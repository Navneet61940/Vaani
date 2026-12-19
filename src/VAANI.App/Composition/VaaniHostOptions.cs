// Composition root inputs. Everything that touches the machine (windows, screen, microphone, speakers,
// network, telemetry) is replaceable so tests run on temp dirs and fakes. A null engine means
// "not available": the service reports it honestly (no silent substitute).
using VAANI.AI;
using VAANI.App.Core;
using VAANI.App.Interact;
using VAANI.Core.Language;
using VAANI.Core.Voe;
using VAANI.Vision;

namespace VAANI.App.Composition;

public sealed class VaaniHostOptions
{
    /// <summary>On-disk locations. Default = the person's real profile folder.</summary>
    public VaaniPaths Paths { get; set; } = VaaniPaths.Default();

    /// <summary>Overrides Paths.DatabasePath (optional).</summary>
    public string? DatabasePathOverride { get; set; }

    /// <summary>HttpClient for the providers. Null = a new client (no call is made at build time).</summary>
    public HttpClient? Http { get; set; }

    /// <summary>Base URL of a local OpenAI-compatible model server (llama-server default port) used as the first provider of the legacy agent / vision services.</summary>
    public string LocalModelEndpoint { get; set; } = "http://127.0.0.1:8080";
    public string LocalModelId { get; set; } = "default";

    /// <summary>Replaces the first provider (tests).</summary>
    public IRuntimeProvider? PrimaryProviderOverride { get; set; }

    /// <summary>Further providers, placed after the first one.</summary>
    public IList<IRuntimeProvider> ExtraProviders { get; } = new List<IRuntimeProvider>();

    public IVoeVerifier? Voe { get; set; }
    public INativeWindowController? WindowController { get; set; }
    public ISystemSnapshotSource? SystemSnapshotSource { get; set; }
    public IScreenAwarenessEngine? ScreenEngine { get; set; }
    public IVoiceOutput? VoiceOutput { get; set; }
    public IMicrophoneInput? Microphone { get; set; }

    /// <summary>Model call for language understanding. Null = taken from the first provider; failures fall back to the labelled rules path.</summary>
    public Func<LanguageModelRequest, CancellationToken, Task<string>>? LanguageModel { get; set; }

    /// <summary>Model call for agent routing. Null = taken from the first provider; unavailable => labelled rules router.</summary>
    public Func<string, CancellationToken, Task<string?>>? AgentRouterModel { get; set; }
}
