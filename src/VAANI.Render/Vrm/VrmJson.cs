using System.Numerics;
using System.Text.Json;

namespace VAANI.Render.Vrm;

/// <summary>Strict JSON accessors for the VRM extension parser: wrong types throw <see cref="VrmLoadException"/> with a path.</summary>
internal static class VrmJson
{
    public static bool TryObj(JsonElement e, string name, out JsonElement value)
    {
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.Object) return true;
        value = default;
        return false;
    }

    public static bool TryArr(JsonElement e, string name, out JsonElement value)
    {
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.Array) return true;
        value = default;
        return false;
    }

    public static int ArrLen(JsonElement e, string name) => TryArr(e, name, out var a) ? a.GetArrayLength() : 0;

    public static string? Str(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Null => null,
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => v.GetRawText(),
            _ => null,
        };
    }

    public static bool? Bool(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        return v.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };
    }

    public static float Num(JsonElement e, string name, float fallback, VrmLoadError error, string where)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return fallback;
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetDouble(out double d))
            throw new VrmLoadException(error, $"{where}.{name} is not a number");
        float f = (float)d;
        if (!float.IsFinite(f)) throw new VrmLoadException(error, $"{where}.{name} is not finite ({d})");
        return f;
    }

    public static int Int(JsonElement e, string name, int fallback, VrmLoadError error, string where)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return fallback;
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int i))
            throw new VrmLoadException(error, $"{where}.{name} is not an integer");
        return i;
    }

    public static Vector3 Vec3Array(JsonElement e, string name, Vector3 fallback, VrmLoadError error, string where)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return fallback;
        if (v.ValueKind != JsonValueKind.Array || v.GetArrayLength() != 3)
            throw new VrmLoadException(error, $"{where}.{name} must be an array of 3 numbers");
        return new Vector3(Elem(v[0], error, where, name), Elem(v[1], error, where, name), Elem(v[2], error, where, name));
    }

    /// <summary>VRM 0.x {x,y,z} object.</summary>
    public static Vector3 Vec3Object(JsonElement e, string name, Vector3 fallback, VrmLoadError error, string where)
    {
        if (!TryObj(e, name, out var o)) return fallback;
        string w = where + "." + name;
        return new Vector3(Num(o, "x", 0f, error, w), Num(o, "y", 0f, error, w), Num(o, "z", 0f, error, w));
    }

    private static float Elem(JsonElement v, VrmLoadError error, string where, string name)
    {
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetDouble(out double d) || !double.IsFinite(d))
            throw new VrmLoadException(error, $"{where}.{name} has a non-finite / non-number element");
        return (float)d;
    }
}
