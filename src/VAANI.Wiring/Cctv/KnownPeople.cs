// Owner 2026-12-15 ("identify who came"): the people Vaani knows by face. Each entry = a name + one or more SFace features (128 numbers each, taken
// from photos the person showed her with "is photo mein Rahul hai, yaad rakho"). The whole list is ONE file, <data>\cctv\people.dat, encrypted with
// Windows DPAPI for this Windows user: no photo of the face is kept, only the features, and only on this PC. Forgetting a person removes all of his
// features at once (the file is rewritten). A face matches a person when its cosine similarity to one of his features is >= the model's threshold;
// the best match wins.
using System.Text.Json;
using VAANI.Wiring.Secrets;

namespace VAANI.Wiring.Cctv;

public sealed record KnownPerson(string Name, List<float[]> Features, DateTimeOffset AddedAt);

public sealed record FaceMatch(string Name, float Similarity);

public sealed class KnownPeople
{
    private readonly string _file;
    private readonly ISecretProtector _protector;
    private readonly object _sync = new();
    private List<KnownPerson> _people;

    public KnownPeople(string dir, ISecretProtector protector)
    {
        Directory.CreateDirectory(dir);
        _file = Path.Combine(dir, "people.dat");
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        _people = Load();
    }

    public string FilePath => _file;

    private List<KnownPerson> Load()
    {
        if (!File.Exists(_file)) return new();
        try { return JsonSerializer.Deserialize<List<KnownPerson>>(_protector.Unprotect(File.ReadAllText(_file))) ?? new(); }
        catch (Exception ex) when (ex is JsonException or FormatException or System.Security.Cryptography.CryptographicException)
        {
            throw new InvalidDataException("the known-people file could not be read (" + ex.GetType().Name + ")", ex);
        }
    }

    private void Save()
    {
        var tmp = _file + ".tmp";
        File.WriteAllText(tmp, _protector.Protect(JsonSerializer.Serialize(_people)));
        File.Move(tmp, _file, true);
    }

    public IReadOnlyList<string> Names { get { lock (_sync) return _people.Select(p => p.Name).ToList(); } }

    public int FeatureCount(string name) { lock (_sync) return _people.FirstOrDefault(p => Same(p.Name, name))?.Features.Count ?? 0; }

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Adds one face feature to a person (a new person or one more photo of a known one).</summary>
    public void Enroll(string name, float[] feature, DateTimeOffset at)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("a name is needed", nameof(name));
        lock (_sync)
        {
            var p = _people.FirstOrDefault(x => Same(x.Name, name));
            if (p is null) _people.Add(new KnownPerson(name.Trim(), new List<float[]> { feature }, at));
            else p.Features.Add(feature);
            Save();
        }
    }

    public bool Forget(string name)
    {
        lock (_sync)
        {
            var n = _people.RemoveAll(p => Same(p.Name, name));
            if (n > 0) Save();
            return n > 0;
        }
    }

    /// <summary>The known person this face is (best similarity at or above <paramref name="threshold"/>), or null = a stranger.</summary>
    public FaceMatch? Match(float[] feature, float threshold = VAANI.Native.Camera.VisionModels.SameFaceCosine)
    {
        FaceMatch? best = null;
        lock (_sync)
            foreach (var p in _people)
                foreach (var f in p.Features)
                {
                    var s = VAANI.Native.Camera.VisionModels.Cosine(feature, f);
                    if (s >= threshold && (best is null || s > best.Similarity)) best = new FaceMatch(p.Name, s);
                }
        return best;
    }
}
