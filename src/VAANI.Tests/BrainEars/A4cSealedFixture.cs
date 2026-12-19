// Shared helpers for the A4c sealed-set / evaluator tests: locate the sealed file, read the sentence back out of a request, scripted models.
// The scripted models prove the EVALUATOR (scoring, counting, safety number); they say nothing about how well a real model understands.
using System.Text.Encodings.Web;
using System.Text.Json;
using VAANI.Brain.Ears;
using VAANI.Brain.Ears.Evaluation;

namespace VAANI.Tests.BrainEars;

internal static class A4cSealedFixture
{
    public const string RelativePath = "src/VAANI.Tests/BrainEars/Sealed/ears_sealed_v1.json";

    private static readonly Lazy<SealedSet> Cached = new(() => SealedSet.Load(SealedPath()));

    public static SealedSet Set => Cached.Value;

    /// <summary>Walks up from the test binaries to the folder holding Vaani.sln, then to the sealed file.</summary>
    public static string SealedPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Vaani.sln"))) dir = dir.Parent;
        if (dir is null)
            throw new InvalidOperationException($"A4c: could not find Vaani.sln above '{AppContext.BaseDirectory}', so the sealed set '{RelativePath}' cannot be located");
        var path = Path.Combine(dir.FullName, RelativePath.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path)) throw new InvalidOperationException($"A4c: the sealed set is missing at '{path}'");
        return path;
    }

    /// <summary>The sentence inside an EarsPrompt user prompt ("...\nSentence: \"...\"\nAnswer:").</summary>
    public static string SentenceOf(EarsRequest req)
    {
        const string head = "\nSentence: ", tail = "\nAnswer:";
        var a = req.Prompt.LastIndexOf(head, StringComparison.Ordinal);
        var b = req.Prompt.LastIndexOf(tail, StringComparison.Ordinal);
        if (a < 0 || b < a) throw new InvalidOperationException("A4c: the request prompt has no 'Sentence:' line (EarsPrompt format changed?)");
        var json = req.Prompt[(a + head.Length)..b];
        return JsonSerializer.Deserialize<string>(json) ?? throw new InvalidOperationException("A4c: the sentence is null");
    }

    public static string Answer(EarsAddressed addressed, EarsAct act, string? target, double confidence = 0.95, string reason = "scripted")
    {
        var o = new Dictionary<string, object?>
        {
            ["addressed"] = EarsWire.Addressed(addressed),
            ["act"] = EarsWire.Act(act),
            ["target"] = target,
            ["confidence"] = confidence,
            ["reason"] = reason,
        };
        return JsonSerializer.Serialize(o, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    /// <summary>A model that answers each sentence with a function of its sealed item (looked up by the sentence in the prompt).</summary>
    public static Func<EarsRequest, CancellationToken, Task<string>> ScriptedBy(SealedSet set, Func<SealedItem, string> answer)
    {
        var byText = set.Items.ToDictionary(i => i.Text, StringComparer.Ordinal);
        return (req, _) =>
        {
            var sentence = SentenceOf(req);
            if (!byText.TryGetValue(sentence, out var item)) throw new InvalidOperationException($"A4c: sentence not in the set: {sentence}");
            return Task.FromResult(answer(item));
        };
    }

    /// <summary>Answers exactly the expected labels.</summary>
    public static Func<EarsRequest, CancellationToken, Task<string>> Perfect(SealedSet set) =>
        ScriptedBy(set, i => Answer(i.ExpectedAddressed, i.ExpectedAct, i.ExpectedTarget));
}
