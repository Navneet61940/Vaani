// Vaani Mic Lab - the reference sentence set (Hindi in Devanagari, Hinglish in Roman letters, English).
// Load() reads the embedded resource first, else reference_sentences.json next to the exe. A missing or corrupt file throws: never an empty set.
using System.IO;
using System.Reflection;
using System.Text.Json;
using VAANI.MicLab.Core;

namespace VAANI.MicLab.Content;

public sealed class ReferenceSet : IReferenceSet
{
    public const string ResourceName = "VAANI.MicLab.reference_sentences.json";
    public const string FileName = "reference_sentences.json";

    public IReadOnlyList<ReferenceSentence> All { get; }

    private ReferenceSet(IReadOnlyList<ReferenceSentence> all) => All = all;

    /// <summary>Embedded resource first, else the file next to the exe. Throws <see cref="InvalidDataException"/> / <see cref="FileNotFoundException"/> with a clear message.</summary>
    public static ReferenceSet Load()
    {
        var asm = typeof(ReferenceSet).Assembly;
        using (var s = asm.GetManifestResourceStream(ResourceName))
        {
            if (s is not null)
            {
                using var r = new StreamReader(s, System.Text.Encoding.UTF8);
                return Parse(r.ReadToEnd());
            }
        }
        string path = Path.Combine(AppContext.BaseDirectory, FileName);
        if (!File.Exists(path))
            throw new FileNotFoundException($"Reference sentences not found: no embedded resource '{ResourceName}' and no file '{path}'.", path);
        return Parse(File.ReadAllText(path, System.Text.Encoding.UTF8));
    }

    /// <summary>Parses and validates: ids unique and non-empty, language Hindi/Hinglish/English, text non-empty, at least one item.</summary>
    public static ReferenceSet Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new InvalidDataException("Reference sentences: the JSON is empty.");
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
        catch (JsonException ex) { throw new InvalidDataException("Reference sentences: the JSON is corrupt: " + ex.Message, ex); }
        using (doc)
        {
            JsonElement items;
            if (doc.RootElement.ValueKind == JsonValueKind.Array) items = doc.RootElement;
            else if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("items", out items) && items.ValueKind == JsonValueKind.Array) { }
            else throw new InvalidDataException("Reference sentences: expected an array or an object with an \"items\" array.");

            var list = new List<ReferenceSentence>();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int n = 0;
            foreach (var e in items.EnumerateArray())
            {
                n++;
                if (e.ValueKind != JsonValueKind.Object) throw new InvalidDataException($"Reference sentences: item #{n} is not an object.");
                string id = Str(e, "id");
                if (string.IsNullOrWhiteSpace(id)) throw new InvalidDataException($"Reference sentences: item #{n} has no id.");
                if (!ids.Add(id)) throw new InvalidDataException($"Reference sentences: duplicate id '{id}'.");
                string lang = Str(e, "language");
                if (!Enum.TryParse<LabLanguage>(lang, true, out var language) || language == LabLanguage.Auto || !Enum.IsDefined(language) || int.TryParse(lang, out _))
                    throw new InvalidDataException($"Reference sentences: item '{id}' has unknown language '{lang}' (use Hindi, Hinglish or English).");
                string text = Str(e, "text");
                if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException($"Reference sentences: item '{id}' has empty text.");
                bool hard = e.TryGetProperty("hard", out var h) && h.ValueKind == JsonValueKind.True;
                list.Add(new ReferenceSentence(id, language, text.Trim(), Str(e, "category"), hard));
            }
            if (list.Count == 0) throw new InvalidDataException("Reference sentences: the set is empty.");
            return new ReferenceSet(list);
        }
    }

    private static string Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
