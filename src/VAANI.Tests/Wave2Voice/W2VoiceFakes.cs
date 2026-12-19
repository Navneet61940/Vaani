using System.Text.Json;
using VAANI.Core.Language;

namespace VAANI.Tests.Wave2Voice;

/// <summary>Scripted model delegates (no network, no GPU). The fake reads the utterance back out of the real prompt.</summary>
internal static class W2Fakes
{
    public static string Ans(string language, string sw, string addressed, double c) =>
        "{\"language\":\"" + language + "\",\"switchRequest\":\"" + sw + "\",\"addressed\":\"" + addressed + "\",\"confidence\":"
        + c.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}";

    /// <summary>The utterance as the model sees it: the JSON string on the line after the label.</summary>
    public static string UtteranceFromPrompt(string prompt)
    {
        var lines = prompt.Split('\n');
        var i = Array.IndexOf(lines, LanguagePrompt.UtteranceLabel);
        if (i < 0 || i + 1 >= lines.Length) throw new InvalidOperationException("label missing");
        return JsonSerializer.Deserialize<string>(lines[i + 1])!;
    }

    /// <summary>A model that answers from a script keyed by utterance; unknown utterances throw (a test bug, not a fallback).</summary>
    public static Func<LanguageModelRequest, CancellationToken, Task<string>> Scripted(IReadOnlyDictionary<string, string> script, List<LanguageModelRequest>? seen = null) =>
        (req, _) =>
        {
            seen?.Add(req);
            var u = UtteranceFromPrompt(req.Prompt);
            return script.TryGetValue(u, out var a) ? Task.FromResult(a) : throw new KeyNotFoundException("unscripted utterance: " + u);
        };

    public static Func<LanguageModelRequest, CancellationToken, Task<string>> Always(string answer) => (_, _) => Task.FromResult(answer);

    public static LanguageUnderstandingService Service(string answer) => new(Always(answer));
}
