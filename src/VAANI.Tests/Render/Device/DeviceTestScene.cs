using System.Numerics;
using VAANI.Render.Device;
using VAANI.Render.Model;

namespace VAANI.Tests.Render.Device;

/// <summary>Shared helpers for the W3Da device tests: a camera-facing skinned quad and pixel statistics on BGRA readbacks.</summary>
internal static class DeviceTestScene
{
    public const int Size = 128;
    public const float HalfExtent = 0.6f;
    public static readonly Vector3 CameraPosition = new(0f, 0f, 3f);

    /// <summary>
    /// A 4-vertex quad in the z=0 plane facing +Z (CCW from the camera). Normals tilt outward at the corners
    /// (normalize(+-1, +-1, 0.35)) so the interpolated normal faces the camera in the centre and grazes at the edges:
    /// the fresnel rim must show at the edges. Every vertex is skinned to joint0/joint1 with the given weights.
    /// </summary>
    public static SkinnedVertex[] QuadVertices(uint joint0 = 0, uint joint1 = 0, float weight0 = 1f, float weight1 = 0f)
    {
        var corners = new[] { new Vector2(-1, -1), new Vector2(1, -1), new Vector2(1, 1), new Vector2(-1, 1) };
        var v = new SkinnedVertex[4];
        for (int i = 0; i < 4; i++)
        {
            var c = corners[i];
            v[i] = new SkinnedVertex
            {
                Position = new Vector3(c.X * HalfExtent, c.Y * HalfExtent, 0f),
                Normal = Vector3.Normalize(new Vector3(c.X, c.Y, 0.35f)),
                TexCoord = new Vector2((c.X + 1) / 2, (1 - c.Y) / 2),
                Joint0 = joint0,
                Joint1 = joint1,
                Joint2 = 0,
                Joint3 = 0,
                Weights = new Vector4(weight0, weight1, 0f, 0f),
            };
        }
        return v;
    }

    public static readonly uint[] QuadIndices = { 0, 1, 2, 0, 2, 3 };

    public static FrameConstants Frame()
    {
        var view = Matrix4x4.CreateLookAt(CameraPosition, Vector3.Zero, Vector3.UnitY);
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 4f, 1f, 0.1f, 100f);
        return FrameConstants.Default(view, proj, CameraPosition);
    }

    public static MaterialConstants GreyMaterial() => MaterialConstants.FromBaseColor(new Vector4(0.5f, 0.5f, 0.5f, 1f));

    public static readonly Vector4 Transparent = Vector4.Zero;

    /// <summary>Renders one draw into a fresh clear of <paramref name="target"/> and returns the BGRA readback.</summary>
    public static byte[] RenderOnce(D3DDevice device, OffscreenTarget target, AvatarDrawPass pass, GpuMesh mesh,
        ReadOnlySpan<Matrix4x4> palette, ReadOnlySpan<float> morphWeights, MaterialConstants? material = null, GpuTexture? texture = null)
    {
        target.Bind();
        target.Clear(Transparent);
        var frame = Frame();
        var mat = material ?? GreyMaterial();
        pass.Draw(mesh, frame, palette, morphWeights, mat, texture);
        return target.ReadbackBgra();
    }

    public readonly record struct Coverage(int Count, int MinX, int MinY, int MaxX, int MaxY);

    public static Coverage Measure(byte[] bgra, int width, int height)
    {
        int count = 0, minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            if (bgra[(y * width + x) * 4 + 3] == 0) continue;
            count++;
            minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
        }
        return new Coverage(count, minX, minY, maxX, maxY);
    }

    /// <summary>Mean B, G, R over covered pixels selected by <paramref name="select"/>.</summary>
    public static (double B, double G, double R, int N) MeanBgr(byte[] bgra, int width, int height, Func<int, int, bool> select)
    {
        double b = 0, g = 0, r = 0;
        int n = 0;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int i = (y * width + x) * 4;
            if (bgra[i + 3] == 0 || !select(x, y)) continue;
            b += bgra[i]; g += bgra[i + 1]; r += bgra[i + 2]; n++;
        }
        return n == 0 ? (0, 0, 0, 0) : (b / n, g / n, r / n, n);
    }

    public static Matrix4x4[] Identity(int count)
    {
        var p = new Matrix4x4[count];
        Array.Fill(p, Matrix4x4.Identity);
        return p;
    }
}
