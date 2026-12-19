using VAANI.Render.Model;

namespace VAANI.Render.Vrm;

/// <summary>
/// Assigns an <see cref="AvatarMaterialTag"/> to a primitive. Rules, first match wins (case-insensitive substring on the
/// material name, then the mesh name):
/// <list type="number">
/// <item>face detail words (eyeline, eyelash, eyebrow, brow, lash, mouth, tooth, teeth, tongue, cheek) -&gt; Face;</item>
/// <item>eye words (eye, iris, pupil, hitomi, sclera, highlight) -&gt; Eye;</item>
/// <item>hair words (hair, bangs, ahoge, ponytail, kami) -&gt; Hair;</item>
/// <item>face words (face, head) -&gt; Face;</item>
/// <item>cloth words (cloth, wear, tops, bottoms, shoe, boot, huku, dress, skirt, shirt, jacket, coat, glove, sock, pants,
/// uniform, ribbon, hat, cap, accessory) -&gt; Cloth;</item>
/// <item>body words (body, skin) -&gt; Body, EXCEPT when at least 60 % of the vertices are skinned mainly to the head subtree and
/// the mesh carries blink/aa morph binds (Seed-san's face uses material "body_bake") -&gt; Face;</item>
/// <item>otherwise: a mesh bound by blink/aa expressions with mostly head-skinned vertices -&gt; Face, else Other.</item>
/// </list>
/// The loader writes the resulting table into <see cref="VrmModel.Notes"/>.
/// </summary>
public static class VrmMaterialTagger
{
    private static readonly string[] FaceDetail = { "eyeline", "eyelash", "eyebrow", "brow", "lash", "mouth", "tooth", "teeth", "tongue", "cheek" };
    private static readonly string[] Eye = { "eye", "iris", "pupil", "hitomi", "sclera", "highlight" };
    private static readonly string[] Hair = { "hair", "bangs", "ahoge", "ponytail", "kami" };
    private static readonly string[] Face = { "face", "head" };
    private static readonly string[] Cloth =
    {
        "cloth", "wear", "tops", "bottoms", "shoe", "boot", "huku", "dress", "skirt", "shirt", "jacket", "coat", "glove", "sock",
        "pants", "uniform", "ribbon", "hat", "cap", "accessory",
    };
    private static readonly string[] Body = { "body", "skin" };

    public static AvatarMaterialTag Tag(string? materialName, string? meshName, float headSkinnedFraction, bool meshHasFaceExpressions)
    {
        bool faceGeometry = meshHasFaceExpressions && headSkinnedFraction >= 0.6f;
        foreach (var name in new[] { materialName, meshName })
        {
            if (string.IsNullOrEmpty(name)) continue;
            string n = name.ToLowerInvariant();
            if (Any(n, FaceDetail)) return AvatarMaterialTag.Face;
            if (Any(n, Eye)) return AvatarMaterialTag.Eye;
            if (Any(n, Hair)) return AvatarMaterialTag.Hair;
            if (Any(n, Face)) return AvatarMaterialTag.Face;
            if (Any(n, Cloth)) return AvatarMaterialTag.Cloth;
            if (Any(n, Body)) return faceGeometry ? AvatarMaterialTag.Face : AvatarMaterialTag.Body;
        }
        return faceGeometry ? AvatarMaterialTag.Face : AvatarMaterialTag.Other;
    }

    private static bool Any(string n, string[] words)
    {
        foreach (var w in words) if (n.Contains(w, StringComparison.Ordinal)) return true;
        return false;
    }
}
