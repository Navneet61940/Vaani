using VAANI.Render.Model;

namespace VAANI.Render.Animation;

/// <summary>What a layer may read while writing into the pose.</summary>
public sealed class AnimationContext
{
    public AnimationContext(RigSpace space, RigBinding binding)
    {
        Space = space ?? throw new ArgumentNullException(nameof(space));
        Binding = binding ?? throw new ArgumentNullException(nameof(binding));
    }

    public RigSpace Space { get; }
    public RigBinding Binding { get; }
    /// <summary>Animation clock in seconds (sum of Update deltas).</summary>
    public double TimeSeconds { get; internal set; }
}

/// <summary>One procedural (or, for a future model, clip) layer. Advance moves its own state; Apply writes into the pose.</summary>
public interface IPoseLayer
{
    string Name { get; }
    void Advance(double deltaSeconds, AnimationContext context);
    void Apply(PoseBuffer pose, AnimationContext context, float weight);
}

/// <summary>
/// Ordered weighted layers evaluated on top of the rest pose. Each Evaluate starts from the rest pose (morph weights 0),
/// applies the layers in order, then clamps every morph weight to 0..1.
/// Clip sampling is NOT implemented: the loader exposes only animation names, not keyframes, so a model's clips are
/// counted (AvatarCapabilities.AnimationClipCount) and reported as not sampled.
/// </summary>
public sealed class AnimationMixer
{
    private readonly NodeTransform[] _rest;
    private readonly List<(IPoseLayer Layer, float Weight)> _layers = new();

    public AnimationMixer(ReadOnlySpan<NodeTransform> restPose)
    {
        _rest = restPose.ToArray();
    }

    public int NodeCount => _rest.Length;
    /// <summary>Snapshot of the layers and their weights (safe to iterate while calling <see cref="SetWeight"/>).</summary>
    public IReadOnlyList<(IPoseLayer Layer, float Weight)> Layers => _layers.ToArray();

    public void AddLayer(IPoseLayer layer, float weight = 1f)
    {
        ArgumentNullException.ThrowIfNull(layer);
        _layers.Add((layer, Math.Clamp(weight, 0f, 1f)));
    }

    public void SetWeight(string layerName, float weight)
    {
        for (int i = 0; i < _layers.Count; i++)
        {
            if (string.Equals(_layers[i].Layer.Name, layerName, StringComparison.Ordinal))
            {
                _layers[i] = (_layers[i].Layer, Math.Clamp(weight, 0f, 1f));
                return;
            }
        }
        throw new KeyNotFoundException($"no layer named '{layerName}'");
    }

    public float GetWeight(string layerName)
    {
        foreach (var (layer, weight) in _layers)
            if (string.Equals(layer.Name, layerName, StringComparison.Ordinal)) return weight;
        throw new KeyNotFoundException($"no layer named '{layerName}'");
    }

    public void Advance(double deltaSeconds, AnimationContext context)
    {
        foreach (var (layer, _) in _layers) layer.Advance(deltaSeconds, context);
    }

    public void Evaluate(PoseBuffer output, AnimationContext context)
    {
        ArgumentNullException.ThrowIfNull(output);
        output.SetRest(_rest);
        foreach (var (layer, weight) in _layers)
        {
            if (weight > 0f) layer.Apply(output, context, weight);
        }
        var m = output.MorphWeights;
        for (int i = 0; i < m.Length; i++) m[i] = Math.Clamp(m[i], 0f, 1f);
    }
}
