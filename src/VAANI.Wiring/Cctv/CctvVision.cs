// Owner 2026-12-15 (CCTV): Vaani's own eyes on a camera picture: PERSONS (YOLOX-Nano) and, for each face (YuNet), WHO it is (SFace against the known
// people). Loaded lazily from the first folder that holds the three pinned models (<data>\models\vision, then <app>\models\vision, or the folder
// named by VAANI_VISION_MODELS). Without the models Vaani still watches (camera events + the picture-change check) and says that she cannot tell who
// it is. CPU only; one picture is looked at by one caller at a time per model (ONNX sessions are shared).
using System.Diagnostics;
using VAANI.Native.Camera;

namespace VAANI.Wiring.Cctv;

/// <summary>What Vaani saw in one picture.</summary>
public sealed record Sight(int Persons, IReadOnlyList<string> Known, int Strangers, int Faces, double Milliseconds)
{
    public bool AnyPerson => Persons > 0 || Faces > 0;
}

public sealed class CctvVision
{
    private readonly Func<IReadOnlyList<string?>> _folders;
    private readonly object _sync = new();
    private VisionModels? _models;
    private string? _problem;
    private bool _tried;

    public KnownPeople People { get; }

    public CctvVision(KnownPeople people, Func<IReadOnlyList<string?>> folders)
    {
        People = people ?? throw new ArgumentNullException(nameof(people));
        _folders = folders ?? throw new ArgumentNullException(nameof(folders));
    }

    /// <summary>The loaded models, or null (and <see cref="Problem"/> says why).</summary>
    public VisionModels? Models
    {
        get
        {
            lock (_sync)
            {
                if (_tried) return _models;
                _tried = true;
                var folder = VisionModels.FindFolder(_folders());
                if (folder is null) { _problem = "the person / face models are not installed (models\\vision: " + string.Join(", ", VisionModels.Pinned.Keys) + ")"; return null; }
                _models = VisionModels.TryLoad(folder, out _problem);
                return _models;
            }
        }
    }

    public string? Problem { get { _ = Models; lock (_sync) return _problem; } }

    /// <summary>Persons + faces + names in a picture; null when the models are not there.</summary>
    public async Task<Sight?> LookAsync(byte[] jpeg, CancellationToken ct)
    {
        var m = Models;
        if (m is null) return null;
        var img = await ImageCodec.DecodeBgraAsync(jpeg, 1920, ct).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            var sw = Stopwatch.StartNew();
            var persons = m.Persons(img);
            var faces = m.Faces(img);
            var known = new List<string>();
            int strangers = 0;
            foreach (var f in faces)
            {
                ct.ThrowIfCancellationRequested();
                var match = People.Match(m.Feature(img, f));
                if (match is null) strangers++;
                else if (!known.Contains(match.Name)) known.Add(match.Name);
            }
            return new Sight(persons.Count, known, strangers, faces.Count, sw.Elapsed.TotalMilliseconds);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>The ONE face in a picture as a feature, or why not (no face / several faces / no models).</summary>
    public async Task<(float[]? Feature, int Faces, string? Problem)> OneFaceAsync(byte[] picture, CancellationToken ct)
    {
        var m = Models;
        if (m is null) return (null, 0, Problem);
        var img = await ImageCodec.DecodeBgraAsync(picture, 1920, ct).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            var faces = m.Faces(img);
            if (faces.Count != 1) return ((float[]?)null, faces.Count, (string?)null);
            return (m.Feature(img, faces[0]), 1, (string?)null);
        }, ct).ConfigureAwait(false);
    }
}
