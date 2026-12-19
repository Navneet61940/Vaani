using System.Buffers.Binary;
using System.Text.Json;

namespace VAANI.Render.Vrm;

/// <summary>
/// Reads ONLY the licence / identity meta of a VRM file (VRM 1.0 VRMC_vrm.meta or VRM 0.x VRM.meta) from the GLB header and the
/// JSON chunk, with the same parsers <see cref="VrmLoader"/> uses: no geometry, textures or GPU work, so the avatar chooser can show
/// the licence of a model before it is loaded. Never throws for file content: a file that cannot be read gives a typed reason.
/// </summary>
public static class VrmMetaReader
{
    private const uint GlbMagic = 0x46546C67;   // "glTF"
    private const uint ChunkJson = 0x4E4F534A;  // "JSON"

    /// <summary>The meta of <paramref name="path"/>, or null with <paramref name="error"/> set (file not found, not a GLB, not a VRM, ...).</summary>
    public static VrmMeta? TryRead(string path, out string? error, VrmLoadLimits? limits = null)
    {
        limits ??= VrmLoadLimits.Default;
        error = null;
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) { error = "file not found"; return null; }
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (fs.Length == 0) { error = "file is empty"; return null; }
            Span<byte> head = stackalloc byte[20];
            if (fs.Read(head) != 20) { error = "file is truncated (no GLB header)"; return null; }
            if (BinaryPrimitives.ReadUInt32LittleEndian(head) != GlbMagic) { error = "not a GLB container (magic 'glTF' missing)"; return null; }
            uint version = BinaryPrimitives.ReadUInt32LittleEndian(head[4..]);
            if (version != 2) { error = $"GLB version {version}, only 2 is supported"; return null; }
            uint jsonLen = BinaryPrimitives.ReadUInt32LittleEndian(head[12..]);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(head[16..]);
            if (type != ChunkJson) { error = "GLB first chunk is not JSON"; return null; }
            if (jsonLen > limits.MaxJsonBytes) { error = $"JSON chunk {jsonLen} bytes, limit {limits.MaxJsonBytes}"; return null; }
            if (jsonLen > fs.Length - 20) { error = "file is truncated (JSON chunk past the end)"; return null; }
            var json = new byte[jsonLen];
            fs.ReadExactly(json);
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = limits.MaxJsonDepth });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !VrmJson.TryObj(root, "extensions", out var ext)) { error = "not a VRM (no VRM extension)"; return null; }
            if (VrmJson.TryObj(ext, "VRMC_vrm", out var v1))
            {
                var sv = VrmJson.Str(v1, "specVersion");
                if (sv != "1.0") { error = $"VRMC_vrm specVersion '{sv ?? "(missing)"}', only 1.0 is supported"; return null; }
                return Vrm1Parser.ReadMeta(v1);
            }
            if (VrmJson.TryObj(ext, "VRM", out var v0)) return Vrm0Parser.ReadMeta(v0);
            error = "not a VRM (no VRMC_vrm or VRM extension)";
            return null;
        }
        catch (JsonException ex) { error = "invalid JSON: " + ex.Message; return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            error = "file cannot be read (" + ex.GetType().Name + ")";
            return null;
        }
        catch (VrmLoadException ex) { error = ex.Error + ": " + ex.Reason; return null; }
    }
}
