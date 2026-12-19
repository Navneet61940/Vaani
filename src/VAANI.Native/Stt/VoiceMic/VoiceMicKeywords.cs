// The words the voicemic engine is told to favour. FIXED BY CODE: Vaani's wake name is "Vaani" ("Hi Vaani", "wake up Vaani").
// App / command names are not added: Vaani has no fixed list of app names, and every extra word biases the engine (it was measured
// with exactly these four words).
namespace VAANI.Native.Stt.VoiceMic;

public static class VoiceMicKeywords
{
    /// <summary>The only keywords Vaani ever sends to the sidecar.</summary>
    public static readonly IReadOnlyList<string> All = new[] { "Vaani", "वाणी", "Hi Vaani", "wake up Vaani" };

    /// <summary>Throws when any keyword is empty or contains a comma (the sidecar splits on commas). Returns the list.</summary>
    public static IReadOnlyList<string> Validate(IReadOnlyList<string> keywords)
    {
        ArgumentNullException.ThrowIfNull(keywords);
        foreach (var k in keywords)
        {
            if (string.IsNullOrWhiteSpace(k) || k.Contains(',')) throw new ArgumentException("a keyword must be non-empty and contain no comma", nameof(keywords));
        }
        return keywords;
    }
}
