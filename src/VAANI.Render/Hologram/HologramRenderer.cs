using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using VAANI.Render.Device;
using VAANI.Render.Shaders;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using MapFlags = Vortice.Direct3D11.MapFlags;

namespace VAANI.Render.Hologram;

/// <summary>
/// The hologram frame (Direct3D 11, works on hardware and WARP). Per frame:
/// <list type="number">
/// <item>background binary/hex code rain (GPU-instanced columns, 3 depth layers with parallax), into an HDR target;</item>
/// <item>mirrored avatar reflection under the floor (depth pre-pass + translucent pass, faded with depth), Medium/High only;</item>
/// <item>floor glow disk;</item>
/// <item>avatar depth pre-pass, then the translucent hologram pass (fresnel rim, height gradient fill, object-space glyph /
/// circuit pattern, scanlines, flicker/glitch band, hair violet streaks, emissive eyes), premultiplied over;</item>
/// <item>eye glow billboards (driven by eye positions + openness from the face engine);</item>
/// <item>bloom (bright pass, downsample chain, tent upsample) and composite with a filmic shoulder into BGRA8.</item>
/// </list>
/// Usage per frame: <see cref="BeginFrame"/>, any number of <see cref="SubmitAvatarDraw"/>, optional <see cref="SetEyes"/>,
/// <see cref="EndFrame"/>, then <see cref="ReadbackBgra(Span{byte})"/> or copy <see cref="OutputTexture"/>.
/// The steady-state frame path allocates nothing on the managed heap (buffers grow only when a frame needs more draws/joints
/// than any earlier frame). One render thread.
/// </summary>
public sealed class HologramRenderer : IDisposable
{
    public const int MaxMorphTargets = 128;
    public const Format HdrFormat = Format.R16G16B16A16_Float;
    public const Format OutputFormat = Format.B8G8R8A8_UNorm;
    private const Format DepthFormat = Format.D32_Float;
    private static readonly Color4 ClearBlack = new(0.0035f, 0.0045f, 0.010f, 1f);
    private static readonly Color4 ClearStage = new(0f, 0f, 0f, 0f);
    private BackgroundMode _background = BackgroundMode.Black;

    private readonly D3DDevice _device;
    private readonly GpuResourceTracker _t;
    private HologramSettings _settings;
    private bool _disposed;

    // shaders / states
    private ID3D11VertexShader? _vsAvatar, _vsRain, _vsFloor, _vsEye, _vsFull;
    private ID3D11PixelShader? _psAvatar, _psRain, _psFloor, _psEye, _psBright, _psDown, _psUp, _psComposite;
    private ID3D11InputLayout? _avatarLayout;
    private ID3D11Buffer? _frameCb, _mirrorFrameCb, _postCb;
    private ID3D11RasterizerState? _rsNoCull;
    private ID3D11DepthStencilState? _dsPrepass, _dsTestOnly, _dsOff;
    private ID3D11BlendState? _bsNoColor, _bsPremul, _bsAdd, _bsOpaque;
    private ID3D11SamplerState? _sClamp, _sWrap;
    private ID3D11Texture2D? _atlas;
    private ID3D11ShaderResourceView? _atlasSrv;

    // targets
    private int _width, _height, _samples;
    private ID3D11Texture2D? _scene, _sceneResolved, _depth, _output, _staging;
    private ID3D11RenderTargetView? _sceneRtv, _outputRtv;
    private ID3D11ShaderResourceView? _sceneSrv; // of _sceneResolved when MSAA, else of _scene
    private ID3D11DepthStencilView? _dsv;
    private ID3D11Texture2D?[] _bloom = Array.Empty<ID3D11Texture2D?>();
    private ID3D11RenderTargetView?[] _bloomRtv = Array.Empty<ID3D11RenderTargetView?>();
    private ID3D11ShaderResourceView?[] _bloomSrv = Array.Empty<ID3D11ShaderResourceView?>();
    private int[] _bloomW = Array.Empty<int>(), _bloomH = Array.Empty<int>();

    // per-frame draws
    private struct DrawSlot
    {
        public GpuMesh Mesh;
        public int PaletteOffset;
        public HologramPartTag Tag;
        public int MorphCount;
    }
    private DrawSlot[] _draws = new DrawSlot[8];
    private float[] _drawMorphs = new float[8 * MaxMorphTargets];
    private ID3D11Buffer?[] _drawCbs = new ID3D11Buffer?[8];
    private int _drawCount;
    private Matrix4x4[] _paletteCpu = new Matrix4x4[256];
    private int _paletteCount;
    private ID3D11Buffer? _paletteBuffer;
    private ID3D11ShaderResourceView? _paletteSrv;
    private int _paletteCapacity;

    private IHologramExternalGeometry? _external;

    // frame state
    private bool _inFrame;
    private double _time, _shaderTime, _rainTime, _glyphTime, _lastBeginTime = double.NaN;
    private HologramMood _mood;
    private float _envelope;
    private bool _eyesSet;
    private Vector3 _eyeL, _eyeR;
    private float _eyeSize, _eyeOpen;
    private readonly Stopwatch _cpuWatch = new();

    private HologramRenderer(D3DDevice device, HologramSettings settings)
    {
        _device = device;
        _t = device.Resources;
        _settings = settings;
    }

    /// <summary>Creates the pipeline on <paramref name="device"/> (hardware or WARP). Throws <see cref="HologramException"/> with the real cause.</summary>
    public static HologramRenderer Create(D3DDevice device, int width, int height, HologramSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(device);
        device.ThrowIfDisposed();
        HoloLayoutCheck.Touch();
        ValidateSize(width, height);
        var r = new HologramRenderer(device, settings ?? HologramSettings.Default);
        try
        {
            r.CreatePipeline();
            r.CreateTargets(width, height);
            r.Camera.SetViewport(width, height);
            r.Camera.Update(0, r._settings.ReduceMotion, false);
        }
        catch (ShaderCompileException ex)
        {
            r.Dispose();
            throw new HologramException("hologram shader failed to compile: " + ex.CompilerMessage, ex);
        }
        catch (SharpGenException ex)
        {
            r.Dispose();
            throw new HologramException($"hologram GPU resource creation failed (HRESULT 0x{ex.ResultCode.Code:X8}): {ex.Message}", ex);
        }
        catch
        {
            r.Dispose();
            throw;
        }
        return r;
    }

    public D3DDevice Device => _device;
    public HologramCamera Camera { get; } = new();
    public int Width => _width;
    public int Height => _height;
    /// <summary>MSAA samples of the scene target (4 on High when supported, else 1).</summary>
    public int SampleCount => _samples;
    public HologramTint LastTint { get; private set; }
    public HologramFrameStats LastStats { get; private set; }
    /// <summary>The final BGRA8 frame (valid after <see cref="EndFrame"/>); for a GPU copy into a swap chain / shared surface.</summary>
    public ID3D11Texture2D OutputTexture { get { ThrowIfDisposed(); return _output!; } }

    public HologramSettings Settings
    {
        get => _settings;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            ThrowIfDisposed();
            if (_inFrame) throw new InvalidOperationException("settings cannot change inside a frame");
            bool rebuild = value.WantsMsaa != _settings.WantsMsaa || value.BloomLevels != _settings.BloomLevels;
            _settings = value;
            if (rebuild) { ReleaseTargets(); CreateTargets(_width, _height); }
        }
    }

    /// <summary>
    /// What is composited behind the figure (default <see cref="BackgroundMode.Black"/>, the original output). The stage modes clear the
    /// scene to zero and fade the light out at the frame edge; <see cref="BackgroundMode.PremultipliedAlpha"/> writes premultiplied
    /// colour with alpha = the brightest channel (corners are exactly transparent), <see cref="BackgroundMode.NightGradient"/> writes an
    /// opaque frame over <see cref="HologramBackdrop"/>.
    /// </summary>
    public BackgroundMode Background
    {
        get => _background;
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (_inFrame) throw new InvalidOperationException("the background cannot change inside a frame");
            _background = value;
        }
    }

    public void Resize(int width, int height)
    {
        ThrowIfDisposed();
        ValidateSize(width, height);
        if (_inFrame) throw new InvalidOperationException("cannot resize inside a frame");
        if (width == _width && height == _height) return;
        ReleaseTargets();
        CreateTargets(width, height);
        Camera.SetViewport(width, height);
    }

    /// <summary>Starts a frame at absolute <paramref name="timeSeconds"/> with the presence <paramref name="mood"/> and speech envelope 0..1.</summary>
    public void BeginFrame(double timeSeconds, HologramMood mood, float envelope)
    {
        ThrowIfDisposed();
        if (_inFrame) throw new InvalidOperationException("BeginFrame called twice without EndFrame");
        if (!Enum.IsDefined(mood)) throw new ArgumentOutOfRangeException(nameof(mood));
        if (!double.IsFinite(timeSeconds)) throw new ArgumentException("time must be finite", nameof(timeSeconds));
        _cpuWatch.Restart();
        double dt = double.IsNaN(_lastBeginTime) ? 0 : Math.Clamp(timeSeconds - _lastBeginTime, 0, 0.25);
        _lastBeginTime = timeSeconds;
        _time = timeSeconds;
        _mood = mood;
        _envelope = float.IsFinite(envelope) ? Math.Clamp(envelope, 0f, 1f) : 0f;
        var tint = HologramStateTints.Evaluate(mood, timeSeconds, _envelope, _settings.ReduceMotion);
        LastTint = tint;
        if (!tint.Still)
        {
            float motion = _settings.ReduceMotion ? 0.35f : 1f;
            _shaderTime += dt * motion;
            _glyphTime += dt * motion;
            _rainTime += dt * tint.RainSpeed;
        }
        _drawCount = 0;
        _paletteCount = 0;
        _external = null;
        _eyesSet = false;
        _inFrame = true;
    }

    /// <summary>
    /// Queues one skinned (optionally morphed) primitive. <paramref name="palette"/> = this draw's skinning matrices (any
    /// length &gt; mesh.MaxJointIndex; no 128-joint cbuffer limit), <paramref name="morphWeights"/> = this primitive's morph
    /// weights (≤ <see cref="MaxMorphTargets"/>).
    /// </summary>
    public void SubmitAvatarDraw(GpuMesh mesh, ReadOnlySpan<Matrix4x4> palette, ReadOnlySpan<float> morphWeights, HologramPartTag tag)
    {
        ThrowIfDisposed();
        if (!_inFrame) throw new InvalidOperationException("SubmitAvatarDraw outside BeginFrame/EndFrame");
        ArgumentNullException.ThrowIfNull(mesh);
        if (palette.Length <= mesh.MaxJointIndex)
            throw new ArgumentException($"mesh references joint {mesh.MaxJointIndex} but the palette has {palette.Length} matrices", nameof(palette));
        if (morphWeights.Length > mesh.MorphTargetCount)
            throw new ArgumentException($"{morphWeights.Length} morph weights for a mesh with {mesh.MorphTargetCount} targets (max {MaxMorphTargets})", nameof(morphWeights));
        if (mesh.MorphTargetCount > MaxMorphTargets)
            throw new ArgumentException($"mesh has {mesh.MorphTargetCount} morph targets; the hologram pass supports {MaxMorphTargets}", nameof(mesh));

        if (_drawCount == _draws.Length) GrowDraws();
        int need = _paletteCount + Math.Max(palette.Length, 1);
        if (need > _paletteCpu.Length) Array.Resize(ref _paletteCpu, Math.Max(need, _paletteCpu.Length * 2));
        int offset = _paletteCount;
        if (palette.Length == 0) _paletteCpu[offset] = Matrix4x4.Identity;
        else palette.CopyTo(_paletteCpu.AsSpan(offset));
        _paletteCount = need;

        ref var slot = ref _draws[_drawCount];
        slot.Mesh = mesh;
        slot.PaletteOffset = offset;
        slot.Tag = tag;
        slot.MorphCount = mesh.MorphTargetCount;
        var dst = _drawMorphs.AsSpan(_drawCount * MaxMorphTargets, MaxMorphTargets);
        dst.Clear();
        for (int i = 0; i < morphWeights.Length; i++)
        {
            float w = morphWeights[i];
            dst[i] = float.IsFinite(w) ? w : 0f;
        }
        _drawCount++;
    }

    /// <summary>
    /// Queues an externally skinned avatar (e.g. a VRM scene drawn by <c>VrmGpuScene</c>) for this frame. Its draws are rendered
    /// with its own vertex shader / input layout in every avatar pass, after the <see cref="SubmitAvatarDraw"/> draws.
    /// </summary>
    public void SubmitExternal(IHologramExternalGeometry geometry)
    {
        ThrowIfDisposed();
        if (!_inFrame) throw new InvalidOperationException("SubmitExternal outside BeginFrame/EndFrame");
        ArgumentNullException.ThrowIfNull(geometry);
        if (_external is not null) throw new InvalidOperationException("only one external geometry per frame");
        _external = geometry;
    }

    /// <summary>Compiles a vertex shader from the hologram source (with <paramref name="prefix"/> prepended and <paramref name="suffix"/>
    /// appended) for external geometry; the caller owns the returned bytecode.</summary>
    public static byte[] CompileExternalVertexShader(string prefix, string suffix, string entryPoint) =>
        ShaderCompiler.CompileOrThrow(prefix + "\n" + HologramShaderSource.Hlsl + "\n" + suffix, entryPoint, HologramShaderSource.VertexProfile, HologramShaderSource.SourceName);

    /// <summary>World positions of the eye centres (e.g. VRM leftEye/rightEye bones), glow size in metres and openness 0..1 (1 - blink).</summary>
    public void SetEyes(Vector3 leftWorld, Vector3 rightWorld, float size, float openness)
    {
        ThrowIfDisposed();
        if (!_inFrame) throw new InvalidOperationException("SetEyes outside BeginFrame/EndFrame");
        if (!float.IsFinite(leftWorld.X + leftWorld.Y + leftWorld.Z + rightWorld.X + rightWorld.Y + rightWorld.Z + size + openness)) return;
        _eyeL = leftWorld; _eyeR = rightWorld;
        _eyeSize = Math.Clamp(size, 0.001f, 0.2f);
        _eyeOpen = Math.Clamp(openness, 0f, 1f);
        _eyesSet = true;
    }

    /// <summary>Renders every pass into the output texture.</summary>
    public void EndFrame() => EndFrame(null);

    /// <summary>
    /// Renders every pass; the final composite goes into <paramref name="outputRtv"/> (any BGRA8/RGBA8 target of exactly
    /// <see cref="Width"/> x <see cref="Height"/>, MSAA allowed) or, when null, into <see cref="OutputTexture"/>.
    /// The composite writes alpha = 1 (the hologram owns its dark background, rain included), except in
    /// <see cref="BackgroundMode.PremultipliedAlpha"/> (premultiplied colour, alpha from the light).
    /// </summary>
    public void EndFrame(ID3D11RenderTargetView? outputRtv)
    {
        ThrowIfDisposed();
        if (!_inFrame) throw new InvalidOperationException("EndFrame without BeginFrame");
        _inFrame = false;
        var ctx = _device.Context;
        var tint = LastTint;

        Camera.Update(_time, _settings.ReduceMotion, tint.Still);
        UploadPalette(ctx);
        UploadDrawConstants(ctx);
        WriteFrameConstants(ctx, tint, mirror: false);
        int ext = _external?.DrawCount ?? 0;
        EnsureDrawCbs(_drawCount + ext);
        for (int e = 0; e < ext; e++) WriteTagCb(ctx, _drawCount + e, _external!.TagOf(e));
        bool reflection = _settings.Reflection && _drawCount + ext > 0;
        if (reflection) WriteFrameConstants(ctx, tint, mirror: true);

        ctx.ClearState();
        ctx.OMSetRenderTargets(_sceneRtv!, _dsv);
        ctx.RSSetViewport(new Viewport(0, 0, _width, _height, 0f, 1f));
        ctx.ClearRenderTargetView(_sceneRtv!, _background == BackgroundMode.Black ? ClearBlack : ClearStage);
        ctx.ClearDepthStencilView(_dsv!, DepthStencilClearFlags.Depth, 1f, 0);
        ctx.RSSetState(_rsNoCull!);
        ctx.PSSetSampler(0, _sClamp!);
        ctx.PSSetSampler(1, _sWrap!);
        ctx.PSSetShaderResource(2, _atlasSrv!);

        // 1. rain
        ctx.IASetInputLayout(null);
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        SetFrameCb(ctx, _frameCb!);
        ctx.OMSetDepthStencilState(_dsOff!, 0);
        ctx.OMSetBlendState(_bsAdd!);
        ctx.VSSetShader(_vsRain!);
        ctx.PSSetShader(_psRain!);
        ctx.DrawInstanced(6, (uint)_settings.RainColumns, 0, 0);

        // 2. reflection
        if (reflection)
        {
            SetFrameCb(ctx, _mirrorFrameCb!);
            DrawAvatar(ctx);
            ctx.ClearDepthStencilView(_dsv!, DepthStencilClearFlags.Depth, 1f, 0);
            ctx.IASetInputLayout(null);
            SetFrameCb(ctx, _frameCb!);
        }

        // 3. floor
        ctx.OMSetDepthStencilState(_dsOff!, 0);
        ctx.OMSetBlendState(_bsAdd!);
        ctx.VSSetShader(_vsFloor!);
        ctx.PSSetShader(_psFloor!);
        ctx.Draw(6, 0);

        // 4. avatar
        int triangles = 0;
        if (_drawCount + ext > 0)
        {
            SetFrameCb(ctx, _frameCb!);
            triangles = DrawAvatar(ctx);
        }

        // 5. eyes
        if (_eyesSet && _eyeOpen > 0.01f)
        {
            ctx.IASetInputLayout(null);
            ctx.OMSetDepthStencilState(_dsTestOnly!, 0);
            ctx.OMSetBlendState(_bsAdd!);
            ctx.VSSetShader(_vsEye!);
            ctx.PSSetShader(_psEye!);
            ctx.DrawInstanced(6, 2, 0, 0);
        }

        // 6. post
        ctx.OMSetRenderTargets((ID3D11RenderTargetView)null!, null);
        if (_samples > 1) ctx.ResolveSubresource(_sceneResolved!, 0, _scene!, 0, HdrFormat);
        RunPost(ctx, outputRtv);

        _cpuWatch.Stop();
        LastStats = new HologramFrameStats(_drawCount, triangles, _cpuWatch.Elapsed.TotalMilliseconds);
    }

    private int DrawAvatar(ID3D11DeviceContext ctx)
    {
        int triangles = 0;
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        // depth pre-pass (no colour), then the translucent hologram pass over the pre-pass depth
        for (int pass = 0; pass < 2; pass++)
        {
            if (pass == 0)
            {
                ctx.OMSetDepthStencilState(_dsPrepass!, 0);
                ctx.OMSetBlendState(_bsNoColor!);
                ctx.PSSetShader(null);
            }
            else
            {
                ctx.OMSetDepthStencilState(_dsTestOnly!, 0);
                ctx.OMSetBlendState(_bsPremul!);
                ctx.PSSetShader(_psAvatar!);
            }
            if (_drawCount > 0)
            {
                ctx.IASetInputLayout(_avatarLayout!);
                ctx.VSSetShader(_vsAvatar!);
                ctx.VSSetShaderResource(3, _paletteSrv!);
                for (int i = 0; i < _drawCount; i++)
                {
                    int tri = IssueDraw(ctx, i);
                    if (pass == 1) triangles += tri;
                }
                ctx.VSUnsetShaderResources(0, 4);
            }
            if (_external is { } ext && ext.DrawCount > 0)
            {
                ctx.IASetInputLayout(ext.InputLayout);
                ctx.VSSetShader(ext.VertexShader);
                for (int e = 0; e < ext.DrawCount; e++)
                {
                    var cb = _drawCbs[_drawCount + e]!;
                    ctx.VSSetConstantBuffer(1, cb);
                    ctx.PSSetConstantBuffer(1, cb);
                    int tri = ext.BindAndDraw(ctx, e);
                    if (pass == 1) triangles += tri;
                }
                ctx.VSUnsetShaderResources(0, 4);
            }
        }
        return triangles;
    }

    private int IssueDraw(ID3D11DeviceContext ctx, int i)
    {
        ref readonly var d = ref _draws[i];
        var mesh = d.Mesh;
        ctx.VSSetConstantBuffer(1, _drawCbs[i]!);
        ctx.PSSetConstantBuffer(1, _drawCbs[i]!);
        if (mesh.MorphTargetCount > 0)
        {
            ctx.VSSetShaderResource(0, mesh.MorphPositionSrv!);
            ctx.VSSetShaderResource(1, mesh.MorphNormalSrv!);
        }
        ctx.IASetVertexBuffer(0, mesh.VertexBuffer, Model.SkinnedVertex.SizeInBytes, 0);
        ctx.IASetIndexBuffer(mesh.IndexBuffer, Format.R32_UInt, 0);
        ctx.DrawIndexed((uint)mesh.IndexCount, 0, 0);
        return mesh.IndexCount / 3;
    }

    private static void SetFrameCb(ID3D11DeviceContext ctx, ID3D11Buffer cb)
    {
        ctx.VSSetConstantBuffer(0, cb);
        ctx.PSSetConstantBuffer(0, cb);
    }

    private void RunPost(ID3D11DeviceContext ctx, ID3D11RenderTargetView? outputRtv)
    {
        ctx.IASetInputLayout(null);
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.OMSetDepthStencilState(_dsOff!, 0);
        ctx.VSSetShader(_vsFull!);
        ctx.VSSetConstantBuffer(2, _postCb!);
        ctx.PSSetConstantBuffer(2, _postCb!);
        ctx.PSSetSampler(0, _sClamp!);
        int levels = _bloom.Length;

        // bright pass: scene (full) -> bloom0 (half)
        ctx.OMSetBlendState(_bsOpaque!);
        WritePost(ctx, 1f / _width, 1f / _height, threshold: 0.55f, knee: 0.35f);
        BindTarget(ctx, _bloomRtv[0]!, _bloomW[0], _bloomH[0]);
        ctx.PSSetShader(_psBright!);
        ctx.PSSetShaderResource(4, _sceneSrv!);
        ctx.Draw(3, 0);
        ctx.PSUnsetShaderResource(4);

        // downsample chain
        ctx.PSSetShader(_psDown!);
        for (int i = 1; i < levels; i++)
        {
            WritePost(ctx, 1f / _bloomW[i - 1], 1f / _bloomH[i - 1], 0f, 0f);
            BindTarget(ctx, _bloomRtv[i]!, _bloomW[i], _bloomH[i]);
            ctx.PSSetShaderResource(4, _bloomSrv[i - 1]!);
            ctx.Draw(3, 0);
            ctx.PSUnsetShaderResource(4);
        }
        // upsample, additive into the next larger level
        ctx.OMSetBlendState(_bsAdd!);
        ctx.PSSetShader(_psUp!);
        for (int i = levels - 1; i >= 1; i--)
        {
            WritePost(ctx, 1f / _bloomW[i], 1f / _bloomH[i], 0f, 0f);
            BindTarget(ctx, _bloomRtv[i - 1]!, _bloomW[i - 1], _bloomH[i - 1]);
            ctx.PSSetShaderResource(4, _bloomSrv[i]!);
            ctx.Draw(3, 0);
            ctx.PSUnsetShaderResource(4);
        }

        // composite
        ctx.OMSetBlendState(_bsOpaque!);
        float bloomIntensity = _mood == HologramMood.Stopped ? 0.45f : 0.85f;
        WritePost(ctx, 1f / _width, 1f / _height, 0f, 0f, bloomIntensity, exposure: 1.35f, vignette: 0.55f, mode: (float)(int)_background);
        BindTarget(ctx, outputRtv ?? _outputRtv!, _width, _height);
        ctx.PSSetShader(_psComposite!);
        ctx.PSSetShaderResource(4, _sceneSrv!);
        ctx.PSSetShaderResource(5, _bloomSrv[0]!);
        ctx.Draw(3, 0);
        ctx.PSUnsetShaderResource(4);
        ctx.PSUnsetShaderResource(5);
        ctx.OMSetRenderTargets((ID3D11RenderTargetView)null!, null);
    }

    private static void BindTarget(ID3D11DeviceContext ctx, ID3D11RenderTargetView rtv, int w, int h)
    {
        ctx.OMSetRenderTargets(rtv, null);
        ctx.RSSetViewport(new Viewport(0, 0, w, h, 0f, 1f));
    }

    private void WritePost(ID3D11DeviceContext ctx, float tx, float ty, float threshold, float knee, float intensity = 0f, float exposure = 1f, float vignette = 0f, float mode = 0f)
    {
        var p = new HoloPostConstants { Texel = new Vector4(tx, ty, threshold, knee), Params = new Vector4(intensity, exposure, vignette, mode) };
        WriteStruct(ctx, _postCb!, p);
    }

    private void WriteFrameConstants(ID3D11DeviceContext ctx, in HologramTint tint, bool mirror)
    {
        float t = (float)(_shaderTime % 3600.0);
        // flicker: low-amplitude noise; glitch: rare deterministic band
        float flick = 1f - tint.Flicker * (0.5f + 0.5f * MathF.Sin(t * 37.0f) * MathF.Sin(t * 13.3f + 1.7f));
        float glitch = 0f, glitchY = -1f;
        if (tint.Glitch > 0f)
        {
            int epoch = (int)Math.Floor(_shaderTime * 2.5);
            if (Hash01(epoch, 3) > 0.94f) { glitch = 0.35f * tint.Glitch; glitchY = Hash01(epoch, 9); }
        }
        float floorY = Camera.FloorY;
        var bodyMin = Camera.BodyMin;
        var bodyMax = Camera.BodyMax;
        float headX = (Camera.HeadMin.X + Camera.HeadMax.X) * 0.5f;
        float bright = tint.Brightness * flick;
        var f = new HoloFrameConstants
        {
            View = Camera.View,
            Projection = Camera.Projection,
            Mirror = mirror ? Matrix4x4.CreateReflection(new Plane(Vector3.UnitY, -floorY)) : Matrix4x4.Identity,
            CameraPosition = Camera.Position,
            Time = t,
            RimColor = new Vector4(tint.Rim, 1.15f),
            FillLow = new Vector4(tint.FillLow, 1.25f),
            FillHigh = new Vector4(tint.FillHigh, 1.0f),
            GlyphColor = new Vector4(tint.Glyph, _settings.ReduceMotion ? 0.04f : 0.09f),
            HairStreak = new Vector4(tint.HairStreak, bright),
            EyeColor = new Vector4(tint.Eye, tint.EyeGlow),
            RainColor = new Vector4(tint.Rain, (float)(_rainTime % 100000.0)),
            FloorColor = new Vector4(tint.Floor, MathF.Max(0.18f, (bodyMax.Y - bodyMin.Y) * 0.17f)),
            Body = new Vector4(bodyMin.Y, bodyMax.Y, floorY, 0.38f),
            Fx = new Vector4(glitch, glitchY, mirror ? 1f : 0f, (float)(_glyphTime % 3600.0)),
            Viewport = new Vector4(_width, _height, 1f / _width, 1f / _height),
            RainParams = new Vector4(_settings.RainColumns, Camera.DriftX / MathF.Max(bodyMax.Y - bodyMin.Y, 0.1f) * _height * 0.6f, MathF.Max(5f, _height / 64f), headX),
            FloorCentre = new Vector4((bodyMin.X + bodyMax.X) * 0.5f, floorY + 0.001f, (bodyMin.Z + bodyMax.Z) * 0.5f, 0.5f + 0.5f * MathF.Sin(t * 1.3f)),
            EyeL = new Vector4(_eyeL, _eyeSize),
            EyeR = new Vector4(_eyeR, _eyeOpen),
        };
        WriteStruct(ctx, mirror ? _mirrorFrameCb! : _frameCb!, f);
    }

    private static float Hash01(int i, int seed)
    {
        unchecked
        {
            uint h = (uint)i * 0x9E3779B1u ^ (uint)seed * 0x85EBCA77u;
            h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; h ^= h >> 15;
            return (h & 0xFFFFFF) / (float)0xFFFFFF;
        }
    }

    private unsafe void UploadPalette(ID3D11DeviceContext ctx)
    {
        int count = Math.Max(_paletteCount, 1);
        if (count > _paletteCapacity)
        {
            _t.Release(ref _paletteSrv);
            _t.Release(ref _paletteBuffer);
            int cap = Math.Max(256, _paletteCapacity);
            while (cap < count) cap *= 2;
            var d = _device.Device;
            _paletteBuffer = _t.Track(d.CreateBuffer(new BufferDescription((uint)(cap * 64), BindFlags.ShaderResource, ResourceUsage.Dynamic,
                CpuAccessFlags.Write, ResourceOptionFlags.BufferStructured, 64)), "Hologram.Palette");
            _paletteSrv = _t.Track(d.CreateShaderResourceView(_paletteBuffer,
                new ShaderResourceViewDescription(_paletteBuffer, Format.Unknown, 0, (uint)cap, BufferExtendedShaderResourceViewFlags.None)), "Hologram.Palette.SRV");
            _paletteCapacity = cap;
        }
        if (_paletteCount == 0) return;
        var mapped = ctx.Map(_paletteBuffer!, MapMode.WriteDiscard, MapFlags.None);
        try
        {
            fixed (Matrix4x4* src = _paletteCpu)
                Buffer.MemoryCopy(src, (void*)mapped.DataPointer, (long)_paletteCapacity * 64, (long)_paletteCount * 64);
        }
        finally { ctx.Unmap(_paletteBuffer!, 0); }
    }

    private unsafe void UploadDrawConstants(ID3D11DeviceContext ctx)
    {
        EnsureDrawCbs(_drawCount);
        for (int i = 0; i < _drawCount; i++)
        {
            ref readonly var d = ref _draws[i];
            var mapped = ctx.Map(_drawCbs[i]!, MapMode.WriteDiscard, MapFlags.None);
            try
            {
                var p = (HoloDrawConstants*)mapped.DataPointer;
                p->Tag = (int)d.Tag;
                p->MorphTargetCount = d.MorphCount;
                p->MorphVertexCount = (uint)d.Mesh.VertexCount;
                p->PaletteOffset = (uint)d.PaletteOffset;
                fixed (float* src = &_drawMorphs[i * MaxMorphTargets])
                    Buffer.MemoryCopy(src, p->MorphWeights, MaxMorphTargets * 4, MaxMorphTargets * 4);
            }
            finally { ctx.Unmap(_drawCbs[i]!, 0); }
        }
    }

    private void EnsureDrawCbs(int count)
    {
        if (count > _drawCbs.Length) Array.Resize(ref _drawCbs, Math.Max(count, _drawCbs.Length * 2));
        for (int i = 0; i < count; i++)
            _drawCbs[i] ??= _t.Track(CreateDynamicCb(_device.Device, HoloDrawConstants.SizeInBytes), "Hologram.DrawCB");
    }

    private unsafe void WriteTagCb(ID3D11DeviceContext ctx, int slot, HologramPartTag tag)
    {
        var mapped = ctx.Map(_drawCbs[slot]!, MapMode.WriteDiscard, MapFlags.None);
        try
        {
            var p = (HoloDrawConstants*)mapped.DataPointer;
            p->Tag = (int)tag;
            p->MorphTargetCount = 0;
            p->MorphVertexCount = 0;
            p->PaletteOffset = 0;
        }
        finally { ctx.Unmap(_drawCbs[slot]!, 0); }
    }

    private void GrowDraws()
    {
        int n = _draws.Length * 2;
        Array.Resize(ref _draws, n);
        Array.Resize(ref _drawMorphs, n * MaxMorphTargets);
        if (_drawCbs.Length < n) Array.Resize(ref _drawCbs, n);
    }

    // ------------------------------------------------------------------ readback

    /// <summary>Allocation-free readback of the last frame: <paramref name="destination"/> = Width*Height*4 bytes, BGRA, top row first, alpha 255.</summary>
    public unsafe void ReadbackBgra(Span<byte> destination)
    {
        ThrowIfDisposed();
        int rowBytes = _width * 4;
        if (destination.Length != rowBytes * _height)
            throw new ArgumentException($"destination must be {rowBytes * _height} bytes", nameof(destination));
        var ctx = _device.Context;
        ctx.CopyResource(_staging!, _output!);
        var mapped = ctx.Map(_staging!, 0, MapMode.Read, MapFlags.None);
        try
        {
            byte* src = (byte*)mapped.DataPointer;
            for (int y = 0; y < _height; y++)
                new ReadOnlySpan<byte>(src + (long)y * mapped.RowPitch, rowBytes).CopyTo(destination.Slice(y * rowBytes, rowBytes));
        }
        finally { ctx.Unmap(_staging!, 0); }
    }

    public byte[] ReadbackBgra()
    {
        var r = new byte[_width * _height * 4];
        ReadbackBgra(r);
        return r;
    }

    /// <summary>Reads back the last frame and writes it as PNG (self-test / look review entry).</summary>
    public void SavePng(string path) => HologramPng.Write(path, ReadbackBgra(), _width, _height);

    /// <summary>Blocks until the GPU finished the submitted work (for frame-time measurement; not for the frame loop).</summary>
    public void WaitForGpu()
    {
        ThrowIfDisposed();
        var d = _device.Device;
        using var q = d.CreateQuery(new QueryDescription(QueryType.Event, QueryFlags.None));
        var ctx = _device.Context;
        ctx.End(q);
        ctx.Flush();
        while (ctx.GetData(q, IntPtr.Zero, 0, AsyncGetDataFlags.None) == Result.False) Thread.SpinWait(64);
    }

    // ------------------------------------------------------------------ creation

    private void CreatePipeline()
    {
        var d = _device.Device;
        byte[] Vs(string e) => ShaderCompiler.CompileOrThrow(HologramShaderSource.Hlsl, e, HologramShaderSource.VertexProfile, HologramShaderSource.SourceName);
        byte[] Ps(string e) => ShaderCompiler.CompileOrThrow(HologramShaderSource.Hlsl, e, HologramShaderSource.PixelProfile, HologramShaderSource.SourceName);

        var vsAvatar = ShaderCompiler.CompileOrThrow(HologramShaderSource.Hlsl + "\n" + HologramShaderSource.GpuMeshVertexShader,
            "VSAvatar", HologramShaderSource.VertexProfile, HologramShaderSource.SourceName);
        _vsAvatar = _t.Track(d.CreateVertexShader(vsAvatar), "Hologram.VSAvatar");
        _avatarLayout = _t.Track(d.CreateInputLayout(AvatarDrawPass.InputElements, vsAvatar), "Hologram.AvatarLayout");
        _vsRain = _t.Track(d.CreateVertexShader(Vs("VSRain")), "Hologram.VSRain");
        _vsFloor = _t.Track(d.CreateVertexShader(Vs("VSFloor")), "Hologram.VSFloor");
        _vsEye = _t.Track(d.CreateVertexShader(Vs("VSEye")), "Hologram.VSEye");
        _vsFull = _t.Track(d.CreateVertexShader(Vs("VSFullscreen")), "Hologram.VSFull");
        _psAvatar = _t.Track(d.CreatePixelShader(Ps("PSAvatar")), "Hologram.PSAvatar");
        _psRain = _t.Track(d.CreatePixelShader(Ps("PSRain")), "Hologram.PSRain");
        _psFloor = _t.Track(d.CreatePixelShader(Ps("PSFloor")), "Hologram.PSFloor");
        _psEye = _t.Track(d.CreatePixelShader(Ps("PSEye")), "Hologram.PSEye");
        _psBright = _t.Track(d.CreatePixelShader(Ps("PSBright")), "Hologram.PSBright");
        _psDown = _t.Track(d.CreatePixelShader(Ps("PSDown")), "Hologram.PSDown");
        _psUp = _t.Track(d.CreatePixelShader(Ps("PSUp")), "Hologram.PSUp");
        _psComposite = _t.Track(d.CreatePixelShader(Ps("PSComposite")), "Hologram.PSComposite");

        _frameCb = _t.Track(CreateDynamicCb(d, HoloFrameConstants.SizeInBytes), "Hologram.FrameCB");
        _mirrorFrameCb = _t.Track(CreateDynamicCb(d, HoloFrameConstants.SizeInBytes), "Hologram.MirrorFrameCB");
        _postCb = _t.Track(CreateDynamicCb(d, HoloPostConstants.SizeInBytes), "Hologram.PostCB");

        _rsNoCull = _t.Track(d.CreateRasterizerState(new RasterizerDescription
        {
            FillMode = FillMode.Solid,
            CullMode = CullMode.None,
            FrontCounterClockwise = true,
            DepthClipEnable = true,
            MultisampleEnable = true,
        }), "Hologram.RS");
        _dsPrepass = _t.Track(d.CreateDepthStencilState(new DepthStencilDescription(true, DepthWriteMask.All, ComparisonFunction.Less)), "Hologram.DSPrepass");
        _dsTestOnly = _t.Track(d.CreateDepthStencilState(new DepthStencilDescription(true, DepthWriteMask.Zero, ComparisonFunction.LessEqual)), "Hologram.DSTest");
        _dsOff = _t.Track(d.CreateDepthStencilState(new DepthStencilDescription(false, DepthWriteMask.Zero, ComparisonFunction.Always)), "Hologram.DSOff");
        _bsNoColor = _t.Track(d.CreateBlendState(Blend1(false, Blend.One, Blend.Zero, ColorWriteEnable.None)), "Hologram.BSNoColor");
        _bsPremul = _t.Track(d.CreateBlendState(Blend1(true, Blend.One, Blend.InverseSourceAlpha, ColorWriteEnable.All)), "Hologram.BSPremul");
        _bsAdd = _t.Track(d.CreateBlendState(Blend1(true, Blend.One, Blend.One, ColorWriteEnable.All)), "Hologram.BSAdd");
        _bsOpaque = _t.Track(d.CreateBlendState(Blend1(false, Blend.One, Blend.Zero, ColorWriteEnable.All)), "Hologram.BSOpaque");
        _sClamp = _t.Track(d.CreateSamplerState(SamplerDescription.LinearClamp), "Hologram.SClamp");
        _sWrap = _t.Track(d.CreateSamplerState(SamplerDescription.LinearWrap), "Hologram.SWrap");
        CreateAtlas(d);
    }

    private static BlendDescription Blend1(bool enable, Blend src, Blend dst, ColorWriteEnable mask)
    {
        var b = new BlendDescription { AlphaToCoverageEnable = false, IndependentBlendEnable = false };
        b.RenderTarget[0] = new RenderTargetBlendDescription
        {
            BlendEnable = enable,
            SourceBlend = src,
            DestinationBlend = dst,
            BlendOperation = BlendOperation.Add,
            SourceBlendAlpha = Blend.One,
            DestinationBlendAlpha = dst == Blend.InverseSourceAlpha ? Blend.InverseSourceAlpha : Blend.One,
            BlendOperationAlpha = BlendOperation.Add,
            RenderTargetWriteMask = mask,
        };
        return b;
    }

    private unsafe void CreateAtlas(ID3D11Device d)
    {
        var level0 = GlyphAtlas.Build();
        // CPU mip chain (box filter inside each 16 px cell row): 256x16, 128x8, 64x4, 32x2, 16x1
        const int mips = 5;
        var levels = new byte[mips][];
        levels[0] = level0;
        int w = GlyphAtlas.Width, h = GlyphAtlas.Height;
        for (int m = 1; m < mips; m++)
        {
            int nw = w / 2, nh = h / 2;
            var prev = levels[m - 1];
            var next = new byte[nw * nh];
            for (int y = 0; y < nh; y++)
            for (int x = 0; x < nw; x++)
            {
                int s = prev[(2 * y) * w + 2 * x] + prev[(2 * y) * w + 2 * x + 1] + prev[(2 * y + 1) * w + 2 * x] + prev[(2 * y + 1) * w + 2 * x + 1];
                next[y * nw + x] = (byte)((s + 2) / 4);
            }
            levels[m] = next;
            w = nw; h = nh;
        }
        var handles = new GCHandle[mips];
        try
        {
            var data = new SubresourceData[mips];
            for (int m = 0; m < mips; m++)
            {
                handles[m] = GCHandle.Alloc(levels[m], GCHandleType.Pinned);
                data[m] = new SubresourceData(handles[m].AddrOfPinnedObject(), (uint)(GlyphAtlas.Width >> m));
            }
            _atlas = _t.Track(d.CreateTexture2D(new Texture2DDescription(Format.R8_UNorm, GlyphAtlas.Width, GlyphAtlas.Height, 1, mips,
                BindFlags.ShaderResource, ResourceUsage.Immutable, CpuAccessFlags.None, 1, 0, ResourceOptionFlags.None), data), "Hologram.GlyphAtlas");
            _atlasSrv = _t.Track(d.CreateShaderResourceView(_atlas), "Hologram.GlyphAtlas.SRV");
        }
        finally
        {
            foreach (var hnd in handles) if (hnd.IsAllocated) hnd.Free();
        }
    }

    private void CreateTargets(int width, int height)
    {
        var d = _device.Device;
        _samples = _settings.WantsMsaa
                   && d.CheckMultisampleQualityLevels(HdrFormat, 4) > 0
                   && d.CheckMultisampleQualityLevels(DepthFormat, 4) > 0 ? 4 : 1;
        uint w = (uint)width, h = (uint)height;
        try
        {
            _scene = _t.Track(d.CreateTexture2D(new Texture2DDescription(HdrFormat, w, h, 1, 1,
                _samples > 1 ? BindFlags.RenderTarget : BindFlags.RenderTarget | BindFlags.ShaderResource,
                ResourceUsage.Default, CpuAccessFlags.None, (uint)_samples, 0, ResourceOptionFlags.None)), "Hologram.Scene");
            _sceneRtv = _t.Track(d.CreateRenderTargetView(_scene, null), "Hologram.Scene.RTV");
            if (_samples > 1)
            {
                _sceneResolved = _t.Track(d.CreateTexture2D(new Texture2DDescription(HdrFormat, w, h, 1, 1, BindFlags.ShaderResource,
                    ResourceUsage.Default, CpuAccessFlags.None, 1, 0, ResourceOptionFlags.None)), "Hologram.SceneResolved");
                _sceneSrv = _t.Track(d.CreateShaderResourceView(_sceneResolved), "Hologram.Scene.SRV");
            }
            else
            {
                _sceneSrv = _t.Track(d.CreateShaderResourceView(_scene), "Hologram.Scene.SRV");
            }
            _depth = _t.Track(d.CreateTexture2D(new Texture2DDescription(DepthFormat, w, h, 1, 1, BindFlags.DepthStencil,
                ResourceUsage.Default, CpuAccessFlags.None, (uint)_samples, 0, ResourceOptionFlags.None)), "Hologram.Depth");
            _dsv = _t.Track(d.CreateDepthStencilView(_depth, null), "Hologram.DSV");
            _output = _t.Track(d.CreateTexture2D(new Texture2DDescription(OutputFormat, w, h, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource,
                ResourceUsage.Default, CpuAccessFlags.None, 1, 0, ResourceOptionFlags.None)), "Hologram.Output");
            _outputRtv = _t.Track(d.CreateRenderTargetView(_output, null), "Hologram.Output.RTV");
            _staging = _t.Track(d.CreateTexture2D(new Texture2DDescription(OutputFormat, w, h, 1, 1, BindFlags.None,
                ResourceUsage.Staging, CpuAccessFlags.Read, 1, 0, ResourceOptionFlags.None)), "Hologram.Staging");

            int levels = _settings.BloomLevels;
            _bloom = new ID3D11Texture2D?[levels];
            _bloomRtv = new ID3D11RenderTargetView?[levels];
            _bloomSrv = new ID3D11ShaderResourceView?[levels];
            _bloomW = new int[levels];
            _bloomH = new int[levels];
            int bw = width, bh = height;
            for (int i = 0; i < levels; i++)
            {
                bw = Math.Max(1, bw / 2); bh = Math.Max(1, bh / 2);
                _bloomW[i] = bw; _bloomH[i] = bh;
                _bloom[i] = _t.Track(d.CreateTexture2D(new Texture2DDescription(HdrFormat, (uint)bw, (uint)bh, 1, 1,
                    BindFlags.RenderTarget | BindFlags.ShaderResource, ResourceUsage.Default, CpuAccessFlags.None, 1, 0, ResourceOptionFlags.None)), $"Hologram.Bloom{i}");
                _bloomRtv[i] = _t.Track(d.CreateRenderTargetView(_bloom[i]!, null), $"Hologram.Bloom{i}.RTV");
                _bloomSrv[i] = _t.Track(d.CreateShaderResourceView(_bloom[i]!), $"Hologram.Bloom{i}.SRV");
            }
        }
        catch
        {
            ReleaseTargets();
            throw;
        }
        _width = width;
        _height = height;
    }

    private void ReleaseTargets()
    {
        if (!_device.IsDisposed) _device.Context.OMSetRenderTargets((ID3D11RenderTargetView)null!, null);
        _t.Release(ref _sceneRtv); _t.Release(ref _sceneSrv); _t.Release(ref _scene); _t.Release(ref _sceneResolved);
        _t.Release(ref _dsv); _t.Release(ref _depth);
        _t.Release(ref _outputRtv); _t.Release(ref _output); _t.Release(ref _staging);
        for (int i = 0; i < _bloom.Length; i++)
        {
            _t.Release(ref _bloomRtv[i]); _t.Release(ref _bloomSrv[i]); _t.Release(ref _bloom[i]);
        }
        _bloom = Array.Empty<ID3D11Texture2D?>();
        _bloomRtv = Array.Empty<ID3D11RenderTargetView?>();
        _bloomSrv = Array.Empty<ID3D11ShaderResourceView?>();
    }

    private static ID3D11Buffer CreateDynamicCb(ID3D11Device d, int size) =>
        d.CreateBuffer(new BufferDescription((uint)size, BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write, ResourceOptionFlags.None, 0));

    private static unsafe void WriteStruct<T>(ID3D11DeviceContext ctx, ID3D11Buffer buffer, in T value) where T : unmanaged
    {
        var mapped = ctx.Map(buffer, MapMode.WriteDiscard, MapFlags.None);
        try { Unsafe.WriteUnaligned((void*)mapped.DataPointer, value); }
        finally { ctx.Unmap(buffer, 0); }
    }

    private static void ValidateSize(int width, int height)
    {
        if (width < 8 || width > 8192 || height < 8 || height > 8192)
            throw new ArgumentOutOfRangeException(nameof(width), $"hologram target {width}x{height} must be within 8..8192");
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _device.ThrowIfDisposed();
    }

    /// <summary>Releases every GPU object this renderer created (the device stays with its owner).</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_device.IsDisposed) return; // the device force-released everything already
        try { _device.Context.ClearState(); } catch (SharpGenException) { }
        ReleaseTargets();
        for (int i = 0; i < _drawCbs.Length; i++) _t.Release(ref _drawCbs[i]);
        _t.Release(ref _paletteSrv); _t.Release(ref _paletteBuffer);
        _t.Release(ref _atlasSrv); _t.Release(ref _atlas);
        _t.Release(ref _sClamp); _t.Release(ref _sWrap);
        _t.Release(ref _bsNoColor); _t.Release(ref _bsPremul); _t.Release(ref _bsAdd); _t.Release(ref _bsOpaque);
        _t.Release(ref _dsPrepass); _t.Release(ref _dsTestOnly); _t.Release(ref _dsOff);
        _t.Release(ref _rsNoCull);
        _t.Release(ref _frameCb); _t.Release(ref _mirrorFrameCb); _t.Release(ref _postCb);
        _t.Release(ref _avatarLayout);
        _t.Release(ref _vsAvatar); _t.Release(ref _vsRain); _t.Release(ref _vsFloor); _t.Release(ref _vsEye); _t.Release(ref _vsFull);
        _t.Release(ref _psAvatar); _t.Release(ref _psRain); _t.Release(ref _psFloor); _t.Release(ref _psEye);
        _t.Release(ref _psBright); _t.Release(ref _psDown); _t.Release(ref _psUp); _t.Release(ref _psComposite);
        for (int i = 0; i < _draws.Length; i++) _draws[i].Mesh = null!;
    }
}
