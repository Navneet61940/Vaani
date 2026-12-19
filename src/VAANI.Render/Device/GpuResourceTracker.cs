using SharpGen.Runtime;

namespace VAANI.Render.Device;

/// <summary>
/// Counts every D3D / DXGI COM object created by the VAANI.Render.Device layer (device and immediate context included).
/// Objects register through <see cref="Track{T}"/> and unregister through <see cref="Release{T}(ref T)"/>;
/// <see cref="LiveCount"/> is the leak check used by the renderer and tests. Thread-safe.
/// </summary>
public sealed class GpuResourceTracker
{
    private readonly object _gate = new();
    private readonly Dictionary<ComObject, string> _live = new(ReferenceEqualityComparer.Instance);
    private int _totalCreated;

    /// <summary>Tracked objects that have not been released yet.</summary>
    public int LiveCount
    {
        get { lock (_gate) return _live.Count; }
    }

    /// <summary>Every object ever registered with this tracker.</summary>
    public int TotalCreated
    {
        get { lock (_gate) return _totalCreated; }
    }

    /// <summary>Labels of the live objects (diagnostics for leak reports).</summary>
    public IReadOnlyList<string> LiveLabels()
    {
        lock (_gate) return _live.Values.ToArray();
    }

    /// <summary>Registers a freshly created COM object and returns it.</summary>
    public T Track<T>(T comObject, string label) where T : ComObject
    {
        ArgumentNullException.ThrowIfNull(comObject);
        lock (_gate)
        {
            if (_live.ContainsKey(comObject))
                throw new InvalidOperationException($"GPU object '{label}' is already tracked.");
            _live.Add(comObject, label);
            _totalCreated++;
        }
        return comObject;
    }

    /// <summary>Disposes the object (if any), unregisters it and nulls the reference. Safe on null and on repeated calls.</summary>
    public void Release<T>(ref T? comObject) where T : ComObject
    {
        var obj = comObject;
        comObject = null;
        if (obj is null) return;
        lock (_gate) _live.Remove(obj);
        obj.Dispose();
    }

    /// <summary>Disposes and unregisters every object still live except the ones in <paramref name="keep"/>; returns how many were released.</summary>
    internal int ReleaseAllExcept(params ComObject[] keep)
    {
        List<ComObject> victims;
        lock (_gate)
        {
            victims = _live.Keys.Where(k => Array.IndexOf(keep, k) < 0).ToList();
            foreach (var v in victims) _live.Remove(v);
        }
        foreach (var v in victims) v.Dispose();
        return victims.Count;
    }
}
