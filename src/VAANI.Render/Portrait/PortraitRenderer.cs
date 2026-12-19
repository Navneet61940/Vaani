// PORTRAIT: draws a scanned head+bust (PortraitPack) with our own eyes, lids, teeth, long hair and earrings, offscreen on D3D11 (hardware, WARP fallback),
// and animates it: idle sway, breathing, blinks, eye saccades, jaw / lip shapes from visemes or the loudness envelope.
using System.Numerics;
using System.Runtime.CompilerServices;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using VAANI.Render.Device;
using VAANI.Render.Face;
using VAANI.Render.Shaders;
using MapFlags = Vortice.Direct3D11.MapFlags;

namespace VAANI.Render.Portrait;

public enum PortraitPresence { Idle, Listening, Thinking, Speaking, Stopped }

/// <summary>What the face is doing right now; all values are targets that the renderer smooths.</summary>
public sealed class PortraitFace
{
    public float Open, Wide, Round;        // mouth targets 0..1
    public float Smile;                    // 0..1 (expression morph + lip corners)
    public PortraitPresence Presence = PortraitPresence.Idle;
    public float LookX, LookY;             // -1..1 look-at (0 = the viewer)
}

public sealed class PortraitRenderer : IPortraitAnimator
{
    private readonly D3DDevice _device;
    private readonly PortraitPack _pack;
    private OffscreenTarget _target;
    private ID3D11VertexShader? _vs; private ID3D11PixelShader? _ps; private ID3D11InputLayout? _layout;
    private ID3D11Buffer? _frameCb, _objCb;
    private ID3D11RasterizerState? _raster; private ID3D11DepthStencilState? _depth; private ID3D11BlendState? _blend; private ID3D11SamplerState? _sampler;
    private ID3D11ShaderResourceView? _diffuse, _normal, _specular, _white;
    private readonly List<ID3D11Resource> _textures = new();
    private readonly Mesh _head, _eye, _lid, _teeth, _hair, _earL, _earR;
    private readonly Vector3 _eyeL, _eyeR, _lidColor;
    private readonly Random _rng = new(11);
    private double _t, _nextBlink = 1.5, _blinkT = -1, _nextSaccade = 1.0;
    private float _open, _wide, _round, _smile, _gx, _gy, _tgx, _tgy, _envelope;
    private float _yaw, _pitch, _roll;
    private bool _disposed;

    public int Width { get; private set; }
    public int Height { get; private set; }
    public DeviceKind DeviceKind => _device.Kind;
    public string AdapterName => _device.AdapterName;
    public PortraitFace Face { get; } = new();
    public PortraitPack Pack => _pack;
    public bool HasExpression => _pack.HasExpression;
    /// <summary>Hair locks and earrings drawn (false when the head had no scalp to grow from).</summary>
    public int HairVertexCount => _hair.IndexCount;

    private sealed class Mesh : IDisposable
    {
        public ID3D11Buffer? Vb, Ib; public int IndexCount;
        public static Mesh Create(D3DDevice dev, PortraitVertex[] v, uint[] i)
        {
            var m = new Mesh { IndexCount = i.Length };
            if (v.Length == 0 || i.Length == 0) return m;
            unsafe
            {
                fixed (PortraitVertex* pv = v)
                    m.Vb = dev.Resources.Track(dev.Device.CreateBuffer(new BufferDescription((uint)(v.Length * PortraitVertex.SizeInBytes), BindFlags.VertexBuffer, ResourceUsage.Immutable), new SubresourceData(pv)), "Portrait.VB");
                fixed (uint* pi = i)
                    m.Ib = dev.Resources.Track(dev.Device.CreateBuffer(new BufferDescription((uint)(i.Length * 4), BindFlags.IndexBuffer, ResourceUsage.Immutable), new SubresourceData(pi)), "Portrait.IB");
            }
            return m;
        }
        public void Dispose() { Vb?.Dispose(); Ib?.Dispose(); Vb = null; Ib = null; }
    }

    public PortraitRenderer(PortraitPack pack, DevicePreference preference, int width, int height)
    {
        _pack = pack ?? throw new ArgumentNullException(nameof(pack));
        Width = width; Height = height;
        _device = D3DDevice.Create(preference);
        try
        {
            _target = new OffscreenTarget(_device, width, height);
            var d = _device.Device; var tr = _device.Resources;
            var vsCode = ShaderCompiler.CompileOrThrow(PortraitShaderSource.Hlsl, "VSMain", "vs_5_0", PortraitShaderSource.Name);
            var psCode = ShaderCompiler.CompileOrThrow(PortraitShaderSource.Hlsl, "PSMain", "ps_5_0", PortraitShaderSource.Name);
            _vs = tr.Track(d.CreateVertexShader(vsCode), "Portrait.VS"); _ps = tr.Track(d.CreatePixelShader(psCode), "Portrait.PS");
            _layout = tr.Track(d.CreateInputLayout(new[]
            {
                new InputElementDescription("POSITION", 0, Format.R32G32B32_Float, 0, 0), new InputElementDescription("NORMAL", 0, Format.R32G32B32_Float, 12, 0),
                new InputElementDescription("TEXCOORD", 0, Format.R32G32_Float, 24, 0), new InputElementDescription("TEXCOORD", 1, Format.R32G32B32_Float, 32, 0),
                new InputElementDescription("TEXCOORD", 2, Format.R32G32B32A32_Float, 44, 0),
            }, vsCode), "Portrait.Layout");
            _frameCb = tr.Track(CreateCb(d, FrameSize), "Portrait.FrameCB"); _objCb = tr.Track(CreateCb(d, ObjSize), "Portrait.ObjCB");
            _raster = tr.Track(d.CreateRasterizerState(new RasterizerDescription { FillMode = FillMode.Solid, CullMode = CullMode.None, FrontCounterClockwise = true, DepthClipEnable = true, MultisampleEnable = true }), "Portrait.Raster");
            _depth = tr.Track(d.CreateDepthStencilState(new DepthStencilDescription(true, DepthWriteMask.All, ComparisonFunction.Less)), "Portrait.Depth");
            var bd = new BlendDescription { AlphaToCoverageEnable = true, IndependentBlendEnable = false };
            bd.RenderTarget[0] = new RenderTargetBlendDescription { BlendEnable = false, RenderTargetWriteMask = ColorWriteEnable.All };
            _blend = tr.Track(d.CreateBlendState(bd), "Portrait.Blend");
            _sampler = tr.Track(d.CreateSamplerState(new SamplerDescription { Filter = Filter.Anisotropic, AddressU = TextureAddressMode.Wrap, AddressV = TextureAddressMode.Wrap, AddressW = TextureAddressMode.Wrap, MaxAnisotropy = 8, ComparisonFunc = ComparisonFunction.Never, MinLOD = 0, MaxLOD = float.MaxValue }), "Portrait.Sampler");

            _diffuse = Texture(pack.Diffuse, srgb: true);
            _normal = pack.Normal is null ? Flat(new byte[] { 128, 128, 255, 255 }) : Texture(pack.Normal, srgb: false);
            _specular = pack.Specular is null ? Flat(new byte[] { 90, 90, 90, 255 }) : Texture(pack.Specular, srgb: false);

            var lm = pack.Landmarks;
            _head = Mesh.Create(_device, pack.Vertices, pack.Indices);
            var eye = PortraitProps.Eyeball(PortraitProps.EyeRadius); _eye = Mesh.Create(_device, eye.Vertices, eye.Indices);
            var lid = PortraitProps.UpperLid(PortraitProps.EyeRadius * 1.085f); _lid = Mesh.Create(_device, lid.Vertices, lid.Indices);
            var teeth = PortraitProps.Teeth(lm); _teeth = Mesh.Create(_device, teeth.Vertices, teeth.Indices);
            var hair = PortraitProps.Hair(pack); _hair = Mesh.Create(_device, hair.Vertices, hair.Indices);
            var el = PortraitProps.Earring(lm.EarLobeL, -1f); _earL = Mesh.Create(_device, el.Vertices, el.Indices);
            var er = PortraitProps.Earring(lm.EarLobeR, +1f); _earR = Mesh.Create(_device, er.Vertices, er.Indices);
            float ez = lm.EyeZ + 0.2f;
            _eyeL = new Vector3(-lm.EyeX, lm.EyeY, ez); _eyeR = new Vector3(lm.EyeX, lm.EyeY, ez);
            _lidColor = SkinAround(new Vector3(lm.EyeX, lm.EyeY + 1.0f, lm.EyeZ + 1f));
        }
        catch { Dispose(); throw; }
    }

    // ---------------------------------------------------------------- GPU helpers

    private const int FrameSize = 64 + 16 * 6;     // ViewProj + 6 float4
    private const int ObjSize = 64 + 16 * 4;

    private static ID3D11Buffer CreateCb(ID3D11Device d, int size) =>
        d.CreateBuffer(new BufferDescription((uint)size, BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write));

    private Vector3 SkinAround(Vector3 c)
    {
        float r = 0, g = 0, b = 0; int n = 0; var tex = _pack.Diffuse;
        foreach (var v in _pack.Vertices)
            if ((v.Pos - c).Length() < 1.4f)
            {
                int x = Math.Clamp((int)(v.UV.X * tex.Width), 0, tex.Width - 1), y = Math.Clamp((int)(v.UV.Y * tex.Height), 0, tex.Height - 1);
                int o = (y * tex.Width + x) * 4; r += tex.Rgba[o]; g += tex.Rgba[o + 1]; b += tex.Rgba[o + 2]; n++;
            }
        return n == 0 ? new Vector3(0.80f, 0.62f, 0.52f) : new Vector3(r, g, b) / (255f * n) * 0.96f;
    }

    private unsafe ID3D11ShaderResourceView Texture(PortraitImage img, bool srgb)
    {
        // CPU mip chain (box filter) so the 2048 px maps do not shimmer at the small on-screen size
        int w = img.Width, h = img.Height; var levels = new List<(int W, int H, byte[] Data)> { (w, h, img.Rgba) };
        while (w > 1 || h > 1)
        {
            var prev = levels[^1]; int nw = Math.Max(1, prev.W / 2), nh = Math.Max(1, prev.H / 2);
            var data = new byte[nw * nh * 4];
            for (int y = 0; y < nh; y++)
                for (int x = 0; x < nw; x++)
                    for (int c = 0; c < 4; c++)
                    {
                        int x0 = Math.Min(prev.W - 1, x * 2), y0 = Math.Min(prev.H - 1, y * 2), x1 = Math.Min(prev.W - 1, x0 + 1), y1 = Math.Min(prev.H - 1, y0 + 1);
                        int s = prev.Data[(y0 * prev.W + x0) * 4 + c] + prev.Data[(y0 * prev.W + x1) * 4 + c] + prev.Data[(y1 * prev.W + x0) * 4 + c] + prev.Data[(y1 * prev.W + x1) * 4 + c];
                        data[(y * nw + x) * 4 + c] = (byte)((s + 2) >> 2);
                    }
            levels.Add((nw, nh, data)); w = nw; h = nh;
        }
        var handles = new System.Runtime.InteropServices.GCHandle[levels.Count];
        var subs = new SubresourceData[levels.Count];
        try
        {
            for (int i = 0; i < levels.Count; i++)
            {
                handles[i] = System.Runtime.InteropServices.GCHandle.Alloc(levels[i].Data, System.Runtime.InteropServices.GCHandleType.Pinned);
                subs[i] = new SubresourceData((void*)handles[i].AddrOfPinnedObject(), (uint)(levels[i].W * 4), 0);
            }
            var fmt = srgb ? Format.R8G8B8A8_UNorm_SRgb : Format.R8G8B8A8_UNorm;
            var desc = new Texture2DDescription(fmt, (uint)img.Width, (uint)img.Height, 1, (uint)levels.Count, BindFlags.ShaderResource, ResourceUsage.Immutable, CpuAccessFlags.None, 1, 0, ResourceOptionFlags.None);
            var tex = _device.Resources.Track(_device.Device.CreateTexture2D(desc, subs), "Portrait.Texture");
            _textures.Add(tex);
            return _device.Resources.Track(_device.Device.CreateShaderResourceView(tex, null), "Portrait.SRV");
        }
        finally { foreach (var hnd in handles) if (hnd.IsAllocated) hnd.Free(); }
    }

    private ID3D11ShaderResourceView Flat(byte[] rgba) => Texture(new PortraitImage(1, 1, rgba), false);

    public void Resize(int width, int height)
    {
        if (width == Width && height == Height) return;
        _target.Resize(width, height); Width = width; Height = height;
    }

    // ---------------------------------------------------------------- animation

    public void SetEnvelope(float level) => _envelope = Math.Clamp(float.IsNaN(level) ? 0 : level, 0f, 1f);

    /// <summary>A SAPI viseme (0..21) or "envelope": sets the mouth targets from the same five-channel table the face engine uses.</summary>
    public bool PushViseme(string? id, float weight)
    {
        if (string.Equals(id, "envelope", StringComparison.OrdinalIgnoreCase)) { SetEnvelope(weight); return true; }
        if (!FaceVisemes.TryParseId(id, out int v)) return false;
        float aa = FaceVisemes.Weight(v, 0, 0), ih = FaceVisemes.Weight(v, 1, 0), ou = FaceVisemes.Weight(v, 2, 0), ee = FaceVisemes.Weight(v, 3, 0), oh = FaceVisemes.Weight(v, 4, 0);
        float w = Math.Clamp(weight <= 0 ? 1f : weight, 0f, 1f);
        if (FaceVisemes.IsClosure(v)) { Face.Open = 0; Face.Wide = 0; Face.Round = 0; return true; }
        Face.Open = Math.Clamp(aa + 0.75f * oh + 0.40f * ih + 0.35f * ee + 0.30f * ou, 0f, 1f) * w;
        Face.Wide = Math.Clamp(ee + 0.5f * ih, 0f, 1f) * w;
        Face.Round = Math.Clamp(ou + 0.6f * oh, 0f, 1f) * w;
        return true;
    }

    public void HaltLipSync() { Face.Open = Face.Wide = Face.Round = 0; _envelope = 0; _open = _wide = _round = 0; }

    public void Update(double dt)
    {
        dt = Math.Clamp(dt, 0, 0.1); _t += dt; float d = (float)dt;
        float k(float rate) => 1f - MathF.Exp(-rate * d);
        float openT = MathF.Max(Face.Open, _envelope * 0.85f);
        _open += (openT - _open) * k(openT > _open ? 24f : 14f);
        _wide += (Face.Wide - _wide) * k(16f); _round += (Face.Round - _round) * k(16f);
        _smile += ((Face.Presence == PortraitPresence.Listening ? 0.25f : Face.Smile) - _smile) * k(4f);
        // blink
        if (_blinkT < 0 && _t >= _nextBlink) { _blinkT = 0; _nextBlink = _t + 2.4 + _rng.NextDouble() * 3.4; }
        if (_blinkT >= 0) { _blinkT += dt; if (_blinkT > 0.17) _blinkT = -1; }
        // eye saccades: small, mostly towards the viewer
        if (_t >= _nextSaccade) { _nextSaccade = _t + 0.9 + _rng.NextDouble() * 2.6; _tgx = (float)(_rng.NextDouble() * 2 - 1) * 0.18f; _tgy = (float)(_rng.NextDouble() * 2 - 1) * 0.12f; }
        float lx = Face.LookX, ly = Face.LookY;
        if (Face.Presence == PortraitPresence.Thinking) { lx -= 0.35f; ly += 0.30f; }
        _gx += ((_tgx + lx) - _gx) * k(14f); _gy += ((_tgy + ly) - _gy) * k(14f);
        float t = (float)_t;
        float talk = _envelope + _open * 0.4f;
        float wantYaw = Rad(3.4f * MathF.Sin(t * 0.31f) + 1.3f * MathF.Sin(t * 0.83f + 1f)) + (Face.Presence == PortraitPresence.Thinking ? Rad(5f) : 0f) + Rad(1.5f * MathF.Sin(t * 2.3f) * talk);
        float wantPitch = Rad(1.5f * MathF.Sin(t * 0.23f + 0.5f)) + (Face.Presence == PortraitPresence.Thinking ? Rad(3f) : 0f) - Rad(2.0f * talk * MathF.Max(0, MathF.Sin(t * 3.1f)));
        float wantRoll = Rad(0.9f * MathF.Sin(t * 0.17f)) + (Face.Presence == PortraitPresence.Listening ? Rad(3.5f) : 0f);
        if (Face.Presence == PortraitPresence.Stopped) { wantYaw = wantPitch = wantRoll = 0; }
        _yaw += (wantYaw - _yaw) * k(5f); _pitch += (wantPitch - _pitch) * k(5f); _roll += (wantRoll - _roll) * k(5f);
    }

    private static float Rad(float deg) => deg * MathF.PI / 180f;

    // ---------------------------------------------------------------- render

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct FrameData
    {
        public Matrix4x4 ViewProj; public Vector3 Cam; public float Time; public Vector3 Key; public float Jaw; public Vector3 Fill; public float Wide;
        public Vector3 Rim; public float Round; public Vector3 Hinge; public float Expr; public Vector4 Misc;
    }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct ObjData { public Matrix4x4 World; public Vector4 P0, P1, P2, P3; }

    public void Render()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var lm = _pack.Landmarks; var ctx = _device.Context;
        _target.Bind(); _target.Clear(new Vector4(0.04f, 0.05f, 0.10f, 0f));

        // camera: a bust, long lens, fitted to the frame
        float aspect = Width / (float)Height; float fov = Rad(20f);
        float halfH = 17.5f, halfW = 14.5f, cy = -0.8f;
        float dist = MathF.Max(halfH / MathF.Tan(fov / 2), halfW / (aspect * MathF.Tan(fov / 2)));
        var cam = new Vector3(0, cy, lm.AxisZ + dist);
        var view = Matrix4x4.CreateLookAt(cam, new Vector3(0, cy, lm.AxisZ), Vector3.UnitY);
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(fov, aspect, dist * 0.3f, dist * 2.2f);

        float breath = MathF.Sin((float)_t * 1.35f) * 0.5f + 0.5f;
        var pivot = new Vector3(0, lm.ChinY - 1.5f, lm.AxisZ);
        var headM = Matrix4x4.CreateTranslation(-pivot) * Matrix4x4.CreateRotationZ(_roll) * Matrix4x4.CreateRotationX(_pitch) * Matrix4x4.CreateRotationY(_yaw) * Matrix4x4.CreateTranslation(pivot + new Vector3(0, 0.07f * breath, 0));

        var f = new FrameData
        {
            ViewProj = view * proj, Cam = cam, Time = (float)_t,
            Key = Vector3.Normalize(new Vector3(-0.50f, 0.55f, 0.72f)), Fill = Vector3.Normalize(new Vector3(0.75f, 0.10f, 0.55f)), Rim = Vector3.Normalize(new Vector3(0.35f, 0.45f, -0.85f)),
            Jaw = _open * 0.095f, Wide = _wide * 2f - 0.2f * _round + _smile * 0.6f, Round = _round, Hinge = lm.JawHinge,
            Expr = _pack.HasExpression ? 1f + _smile * 2f : 0f,
            Misc = new Vector4(0.9f + _envelope * 0.5f, 1f, breath, _open),
        };
        Write(_frameCb!, f);
        ctx.IASetInputLayout(_layout!); ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.VSSetShader(_vs!); ctx.PSSetShader(_ps!);
        ctx.VSSetConstantBuffer(0, _frameCb!); ctx.VSSetConstantBuffer(1, _objCb!); ctx.PSSetConstantBuffer(0, _frameCb!); ctx.PSSetConstantBuffer(1, _objCb!);
        ctx.PSSetSampler(0, _sampler!);
        ctx.PSSetShaderResource(0, _diffuse!); ctx.PSSetShaderResource(1, _normal!); ctx.PSSetShaderResource(2, _specular!);
        ctx.RSSetState(_raster!); ctx.OMSetDepthStencilState(_depth!, 0); ctx.OMSetBlendState(_blend!);

        Draw(_head, headM, 0, default, default, new Vector4(0, lm.NoseZ - 2.0f, 0, 0));
        // mouth interior: teeth follow the jaw
        Draw(_teeth, headM, 5);
        // eyes: gaze = head-relative; the eyes partly counter-rotate against the head so she keeps looking at the viewer
        float eyeYaw = Rad(_gx * 14f) - _yaw * 0.55f, eyePitch = Rad(_gy * 10f) + _pitch * 0.5f;
        float blink = _blinkT < 0 ? 0 : MathF.Sin(Math.Clamp((float)(_blinkT / 0.17), 0f, 1f) * MathF.PI);
        float lidAngle = Rad(34f) + (Rad(-17f) - Rad(34f)) * Math.Clamp(blink * 1.08f, 0f, 1f);
        // thinking / listening: lids a touch lower; stop: eyes soft
        if (Face.Presence == PortraitPresence.Stopped) lidAngle = Rad(6f);
        foreach (var c in new[] { _eyeL, _eyeR })
        {
            var eyeLocal = Matrix4x4.CreateRotationX(-eyePitch) * Matrix4x4.CreateRotationY(eyeYaw) * Matrix4x4.CreateTranslation(c);
            Draw(_eye, eyeLocal * headM, 1, new Vector4(1, 0, 0, 0), default, default, new Vector4(1f, 0, 0, 0));
            var lidM = Matrix4x4.CreateRotationX(-lidAngle) * Matrix4x4.CreateTranslation(c);
            Draw(_lid, lidM * headM, 2, new Vector4(_lidColor, 1));
        }
        Draw(_hair, headM, 3);
        Draw(_earL, headM, 4); Draw(_earR, headM, 4);
    }

    private void Draw(Mesh m, Matrix4x4 world, int mode, Vector4 p1 = default, Vector4 p2 = default, Vector4 p3 = default, Vector4? p3b = null)
    {
        if (m.Vb is null || m.IndexCount == 0) return;
        var o = new ObjData { World = world, P0 = new Vector4(mode, 0, 0, 0), P1 = p1, P2 = p2, P3 = p3b ?? p3 };
        Write(_objCb!, o);
        var ctx = _device.Context;
        ctx.IASetVertexBuffer(0, m.Vb, PortraitVertex.SizeInBytes, 0);
        ctx.IASetIndexBuffer(m.Ib!, Format.R32_UInt, 0);
        ctx.DrawIndexed((uint)m.IndexCount, 0, 0);
    }

    private unsafe void Write<T>(ID3D11Buffer buffer, in T value) where T : unmanaged
    {
        var mapped = _device.Context.Map(buffer, MapMode.WriteDiscard, MapFlags.None);
        try { Unsafe.WriteUnaligned((void*)mapped.DataPointer, value); }
        finally { _device.Context.Unmap(buffer, 0); }
    }

    /// <summary>Straight-alpha BGRA of the last frame (Width*Height*4, top row first).</summary>
    public byte[] ReadbackBgra() => _target.ReadbackBgra();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _head?.Dispose(); _eye?.Dispose(); _lid?.Dispose(); _teeth?.Dispose(); _hair?.Dispose(); _earL?.Dispose(); _earR?.Dispose();
        foreach (var s in new[] { _diffuse, _normal, _specular, _white }) s?.Dispose();
        foreach (var t in _textures) t.Dispose();
        _device.Resources.Release(ref _sampler); _device.Resources.Release(ref _blend); _device.Resources.Release(ref _depth); _device.Resources.Release(ref _raster);
        _device.Resources.Release(ref _objCb); _device.Resources.Release(ref _frameCb); _device.Resources.Release(ref _layout); _device.Resources.Release(ref _ps); _device.Resources.Release(ref _vs);
        _target?.Dispose();
        _device.Dispose();
    }
}
