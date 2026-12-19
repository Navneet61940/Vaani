// Builds the right wire adapter from a provider config (Local / OpenAiCompatible -> OpenAI wire, Anthropic, Gemini).
namespace VAANI.Brain.Gateway.Http;

public static class BrainProviderFactory
{
    public static HttpBrainProvider Create(BrainProviderConfig config, IHttpTransport transport, ISecretProvider? secrets, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config.Kind switch
        {
            BrainProviderKind.Local or BrainProviderKind.OpenAiCompatible => new OpenAiCompatibleProvider(config, transport, secrets, time),
            BrainProviderKind.Anthropic => new AnthropicProvider(config, transport, secrets, time),
            BrainProviderKind.Gemini => new GeminiProvider(config, transport, secrets, time),
            _ => throw new ArgumentOutOfRangeException(nameof(config), config.Kind, "Unknown provider kind.")
        };
    }
}
