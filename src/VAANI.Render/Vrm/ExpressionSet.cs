namespace VAANI.Render.Vrm;

/// <summary>One morph target driven by an expression: mesh (glTF mesh index), target index in that mesh, weight 0..1
/// (VRM 0.x weights 0..100 are divided by 100 on load).</summary>
public readonly record struct MorphTargetBind(int MeshIndex, int TargetIndex, float Weight);

/// <summary>
/// One VRM expression (VRM 1.0 preset or custom; VRM 0.x blendShapeGroup).
/// <para><see cref="MaterialColorBindCount"/> / <see cref="TextureTransformBindCount"/> are counted only: material binds are not
/// applied (the hologram ignores model textures/colours). Diagnostics report the count so this is never hidden.</para>
/// </summary>
public sealed record VrmExpression(
    string Name,
    ExpressionPreset? Preset,
    bool IsBinary,
    ExpressionOverride OverrideBlink,
    ExpressionOverride OverrideLookAt,
    ExpressionOverride OverrideMouth,
    IReadOnlyList<MorphTargetBind> MorphTargetBinds,
    int MaterialColorBindCount,
    int TextureTransformBindCount)
{
    /// <summary>True when the expression moves geometry (at least one morph bind with a non-zero weight).</summary>
    public bool HasMorphEffect => MorphTargetBinds.Any(b => b.Weight != 0f);
}

/// <summary>
/// The model's expressions. Index order: presets first in <see cref="ExpressionPreset"/> order (only those present), then custom
/// expressions in file order. Names are VRM 1.0 canonical (aa, ih, ou, ee, oh, blinkLeft, happy, ...); custom names as stored.
/// Lookups by preset are O(1) array reads; by name a dictionary lookup (ordinal ignore-case). Neither allocates.
/// </summary>
public sealed class ExpressionSet
{
    private static readonly string[] PresetNames =
    {
        "happy", "angry", "sad", "relaxed", "surprised",
        "aa", "ih", "ou", "ee", "oh",
        "blink", "blinkLeft", "blinkRight",
        "lookUp", "lookDown", "lookLeft", "lookRight",
        "neutral",
    };

    private readonly VrmExpression[] _all;
    private readonly int[] _presetIndex;
    private readonly Dictionary<string, int> _byName;

    public ExpressionSet(IEnumerable<VrmExpression> expressions)
    {
        ArgumentNullException.ThrowIfNull(expressions);
        var list = expressions.ToList();
        var presets = list.Where(e => e.Preset.HasValue).OrderBy(e => (int)e.Preset!.Value).ToList();
        var custom = list.Where(e => !e.Preset.HasValue).ToList();
        _all = presets.Concat(custom).ToArray();
        _presetIndex = new int[PresetNames.Length];
        Array.Fill(_presetIndex, -1);
        _byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _all.Length; i++)
        {
            var e = _all[i];
            if (e.Preset is { } p)
            {
                if (_presetIndex[(int)p] >= 0) throw new ArgumentException($"preset {p} defined twice", nameof(expressions));
                _presetIndex[(int)p] = i;
            }
            if (!_byName.TryAdd(e.Name, i)) throw new ArgumentException($"expression name '{e.Name}' defined twice", nameof(expressions));
        }
        PresetCount = presets.Count;
        CustomNames = custom.Select(c => c.Name).ToArray();
        MissingPresets = Enum.GetValues<ExpressionPreset>().Where(p => _presetIndex[(int)p] < 0).ToArray();
    }

    public static ExpressionSet Empty { get; } = new(Array.Empty<VrmExpression>());

    /// <summary>VRM 1.0 canonical name of a preset ("aa", "blinkLeft", "lookUp", ...).</summary>
    public static string NameOf(ExpressionPreset preset) => PresetNames[(int)preset];

    /// <summary>Preset with this canonical VRM 1.0 name (case-insensitive), or null.</summary>
    public static ExpressionPreset? PresetFromName(string name)
    {
        for (int i = 0; i < PresetNames.Length; i++)
            if (string.Equals(PresetNames[i], name, StringComparison.OrdinalIgnoreCase)) return (ExpressionPreset)i;
        return null;
    }

    public int Count => _all.Length;
    public int PresetCount { get; }
    public VrmExpression this[int index] => _all[index];
    public IReadOnlyList<VrmExpression> All => _all;
    public IReadOnlyList<string> CustomNames { get; }
    /// <summary>Presets the model does not define (e.g. Surprised on VRM 0.x models). The face engine must report these, not fake them.</summary>
    public IReadOnlyList<ExpressionPreset> MissingPresets { get; }

    public int IndexOf(ExpressionPreset preset) => (uint)preset < (uint)_presetIndex.Length ? _presetIndex[(int)preset] : -1;
    public int IndexOf(string name) => name is not null && _byName.TryGetValue(name, out int i) ? i : -1;
    public bool Has(ExpressionPreset preset) => IndexOf(preset) >= 0;
    public bool Has(string name) => IndexOf(name) >= 0;
    /// <summary>Present AND moves geometry (a preset with zero morph binds, e.g. an empty "neutral", has no visible effect).</summary>
    public bool HasEffect(ExpressionPreset preset) => IndexOf(preset) is int i && i >= 0 && _all[i].HasMorphEffect;
}
