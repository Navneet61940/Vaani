using System.Numerics;
using VAANI.Avatar;
using VAANI.Render.Device;
using VAANI.Render.Model;
using VAANI.Render.Physics;
using VAANI.Render.Shaders;
using VAANI.Render.Vrm;
using Vortice.Direct3D11;

namespace VAANI.Render.Hologram;

/// <summary>
/// The hologram as an <see cref="IAvatarRenderPipeline"/> for <see cref="AvatarRenderer"/> (VRM mode). Wiring:
/// <code>
/// var control = new HologramControl();
/// var options = new AvatarRendererOptions
/// {
///     PipelineFactory = device => new HologramPipeline(device, control),
///     NodeSolverFactory = scene => HologramPipeline.CreateNodeSolvers(scene, control),
///     PoseDriverFactory = ... (AV-b face engine)
/// };
/// </code>
/// Per frame it renders rain, reflection, floor, the avatar (every <see cref="IAvatarScene.Draws"/> entry, shaded by its
/// <see cref="AvatarMaterialTag"/>), eye glow at the humanoid eye bones (dimmed by blink), bloom, and composites opaque into
/// <see cref="AvatarFrameContext.Target"/>. Uses its own camera (<see cref="HologramCamera"/>) built from
/// <see cref="IAvatarScene.Anchors"/>, not the context's default matrices. Allocation-free per frame after the first.
/// </summary>
public sealed class HologramPipeline : IAvatarRenderPipeline
{
    private readonly D3DDevice _device;
    private readonly HologramControl _control;
    private readonly byte[] _vsCode;
    private ID3D11VertexShader? _vs;
    private HologramRenderer? _renderer;
    private Geometry? _geometry;
    private HologramSettings? _appliedSettings;
    private bool _disposed;

    public HologramPipeline(D3DDevice device, HologramControl? control = null)
    {
        ArgumentNullException.ThrowIfNull(device);
        device.ThrowIfDisposed();
        _device = device;
        _control = control ?? new HologramControl();
        try
        {
            _vsCode = HologramRenderer.CompileExternalVertexShader(VrmShaderSource.SkinningLibrary, HologramShaderSource.VrmVertexShader, "VSAvatarVrm");
        }
        catch (ShaderCompileException ex)
        {
            throw new HologramException("hologram VRM vertex shader failed to compile: " + ex.CompilerMessage, ex);
        }
        _vs = device.Resources.Track(device.Device.CreateVertexShader(_vsCode), "Hologram.VSAvatarVrm");
    }

    public string Name => "hologram (VAANI AV-c)";
    public HologramControl Control => _control;
    /// <summary>The underlying renderer (null until the first frame).</summary>
    public HologramRenderer? Renderer => _renderer;
    /// <summary>Honest description of what the last scene got: eye glow source, part tags, missing pieces.</summary>
    public string Diagnostics { get; private set; } = "no frame rendered yet";

    /// <summary>Node solvers for a scene: VRMC_node_constraint (if any) first, then spring bones (if any).</summary>
    public static IReadOnlyList<IAvatarNodeSolver> CreateNodeSolvers(IAvatarScene scene, IHologramMotionSource? motion = null)
    {
        ArgumentNullException.ThrowIfNull(scene);
        var list = new List<IAvatarNodeSolver>();
        if (scene.Model.NodeConstraints.Count > 0) list.Add(new VrmNodeConstraintNodeSolver(scene.Model, scene.Nodes));
        if (scene.Model.SpringBones.Springs.Count > 0) list.Add(new VrmSpringBoneNodeSolver(scene.Model, scene.Nodes, motion));
        return list;
    }

    public void Render(in AvatarFrameContext frame)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var target = frame.Target;
        var settings = _control.Settings;
        if (_renderer is null)
        {
            _renderer = HologramRenderer.Create(_device, target.Width, target.Height, settings);
            _appliedSettings = settings;
        }
        else
        {
            if (!ReferenceEquals(settings, _appliedSettings)) { _renderer.Settings = settings; _appliedSettings = settings; }
            if (_renderer.Width != target.Width || _renderer.Height != target.Height) _renderer.Resize(target.Width, target.Height);
        }
        if (_geometry is null || !ReferenceEquals(_geometry.Gpu, frame.Gpu)) Attach(frame.Gpu, frame.Scene);

        var cam = _renderer.Camera;
        cam.Framing = _control.Framing ?? MapFraming(frame.Framing);
        _renderer.Background = _control.Background;
        var mood = _control.ResolveMood(frame.Presence);
        _renderer.BeginFrame(frame.TimeSeconds, mood, _control.SpeechEnvelope);
        _renderer.SubmitExternal(_geometry!);
        var g = _geometry!;
        if (g.UseEyeBillboards)
        {
            var nodes = frame.Scene.Nodes;
            float open = 1f;
            var w = frame.Scene.EffectiveExpressionWeights;
            float blink = g.BlinkIndex >= 0 && g.BlinkIndex < w.Length ? w[g.BlinkIndex] : 0f;
            float bl = g.BlinkLeftIndex >= 0 && g.BlinkLeftIndex < w.Length ? w[g.BlinkLeftIndex] : 0f;
            float br = g.BlinkRightIndex >= 0 && g.BlinkRightIndex < w.Length ? w[g.BlinkRightIndex] : 0f;
            open = 1f - Math.Clamp(blink + 0.5f * (bl + br), 0f, 1f);
            _renderer.SetEyes(nodes.GetWorld(g.LeftEyeNode).Translation, nodes.GetWorld(g.RightEyeNode).Translation, g.EyeGlowSize, open);
        }
        _renderer.EndFrame(target.RenderTargetView);
    }

    private void Attach(VrmGpuScene gpu, IAvatarScene scene)
    {
        if (_geometry is not null) _device.Resources.Release(ref _geometry.Layout);
        var layout = gpu.CreateInputLayout(_vsCode);
        _geometry = new Geometry(gpu, scene, _vs!, layout);

        var a = scene.Anchors;
        var head = a.Head ?? new Vector3((a.BoundsMin.X + a.BoundsMax.X) * 0.5f, a.BoundsMax.Y - 0.1f * (a.BoundsMax.Y - a.BoundsMin.Y), 0f);
        float top = a.HeadTopY ?? a.BoundsMax.Y;
        float neckY = a.Neck?.Y ?? head.Y - 0.08f;
        float headH = MathF.Max(top - neckY, 0.05f);
        var headMin = new Vector3(head.X - 0.6f * headH, neckY, head.Z - 0.55f * headH);
        var headMax = new Vector3(head.X + 0.6f * headH, top, head.Z + 0.65f * headH);
        // Frame the figure, not props: horizontal extent around the hips / head column (robot arms, backpacks and stray
        // geometry far from the body would otherwise shrink the figure), vertical extent feet -> top of hair.
        float figH = MathF.Max(top - a.FeetY, 0.3f);
        float cx = a.Hips?.X ?? head.X;
        float cz = a.Hips?.Z ?? head.Z;
        float halfW = MathF.Min(0.25f * figH, MathF.Max(MathF.Abs(a.BoundsMax.X - cx), MathF.Abs(a.BoundsMin.X - cx)));
        var bodyMin = new Vector3(cx - halfW, a.FeetY, cz - 0.15f * figH);
        var bodyMax = new Vector3(cx + halfW, top, cz + 0.15f * figH);
        _renderer!.Camera.SetSubject(bodyMin, bodyMax, headMin, headMax);

        var counts = new int[7];
        for (int i = 0; i < _geometry.DrawCount; i++) counts[(int)_geometry.TagOf(i)]++;
        string eyes = counts[3] > 0
            ? $"eye glow on {counts[3]} Eye-tagged iris/eye meshes (lids and hair occlude it, blink hides it){(_geometry.EyeWhiteDraws > 0 ? $"; {_geometry.EyeWhiteDraws} eye-white meshes not glowing" : "")}"
            : _geometry.UseEyeBillboards
                ? $"no Eye-tagged mesh: eye glow billboards at humanoid eye bones (nodes {_geometry.LeftEyeNode}/{_geometry.RightEyeNode}), blink-dimmed"
                : "no Eye-tagged mesh and no humanoid eye bones: no eye glow";
        Diagnostics = $"hologram: {_geometry.DrawCount} draws (body {counts[0]}, face {counts[1]}, hair {counts[2]}, eye {counts[3]}, cloth/other {counts[4]}, faint {counts[5]}, face lines {counts[6]}); {eyes}"
                      + (_geometry.HiddenOverlayDraws > 0 ? $"; {_geometry.HiddenOverlayDraws} texture-shaped face overlays (lashes/eyeline/brows/highlights) not drawn: textures are not decoded" : "")
                      + (counts[3] == 0 ? "; no Eye-tagged mesh found" : "")
                      + (counts[2] == 0 ? "; no Hair-tagged mesh found (no violet streaks)" : "");
    }

    public void Resize(int width, int height)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _renderer?.Resize(width, height);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_device.IsDisposed) return;
        if (_geometry is not null) _device.Resources.Release(ref _geometry.Layout);
        _renderer?.Dispose();
        _device.Resources.Release(ref _vs);
    }

    /// <summary>Renderer framing -> hologram camera framing (unknown values keep the full body).</summary>
    public static CameraFraming MapFraming(AvatarFraming framing) => framing switch
    {
        AvatarFraming.Bust => CameraFraming.Bust,
        AvatarFraming.ThreeQuarter => CameraFraming.ThreeQuarter,
        _ => CameraFraming.FullBody,
    };

    /// <summary>AvatarMaterialTag -> hologram shading. Unrecognised parts (props, robot parts) render like clothing so the
    /// silhouette stays one translucent figure.</summary>
    public static HologramPartTag MapTag(AvatarMaterialTag tag) => tag switch
    {
        AvatarMaterialTag.Eye => HologramPartTag.Eye,
        AvatarMaterialTag.Hair => HologramPartTag.Hair,
        AvatarMaterialTag.Face => HologramPartTag.Face,
        AvatarMaterialTag.Body => HologramPartTag.Body,
        AvatarMaterialTag.Cloth => HologramPartTag.Cloth,
        _ => HologramPartTag.Cloth,
    };

    private sealed class Geometry : IHologramExternalGeometry
    {
        public readonly VrmGpuScene Gpu;
        public ID3D11InputLayout? Layout;
        private readonly ID3D11VertexShader _vs;
        private readonly HologramPartTag[] _tags;   // per VISIBLE draw
        private readonly int[] _draws;              // visible draw -> VrmGpuScene draw index
        public readonly int LeftEyeNode, RightEyeNode, BlinkIndex, BlinkLeftIndex, BlinkRightIndex;
        public readonly float EyeGlowSize;
        public readonly bool UseEyeBillboards;
        public readonly int EyeWhiteDraws, FaceLineDraws, HiddenOverlayDraws;

        private static bool Has(string? s, string part) => s is not null && s.Contains(part, StringComparison.OrdinalIgnoreCase);
        private static bool IsFaceLine(string? m) => Has(m, "brow") || Has(m, "lash") || Has(m, "eyeline");
        private static bool IsMouthInner(string? m) => Has(m, "mouth");
        private static bool IsEyeWhite(string? m) => Has(m, "white") || Has(m, "sclera");

        public Geometry(VrmGpuScene gpu, IAvatarScene scene, ID3D11VertexShader vs, ID3D11InputLayout layout)
        {
            Gpu = gpu;
            _vs = vs;
            Layout = layout;
            var tags = new List<HologramPartTag>(gpu.DrawCount);
            var visible = new List<int>(gpu.DrawCount);
            int eyeGlow = 0;
            for (int i = 0; i < gpu.DrawCount; i++)
            {
                var d = scene.Draws[i];
                string? name = d.Material?.Name;
                // Texture-shaped overlays on the face (alpha-BLEND eyelash / eyeline / highlight / sparkle planes): without decoding
                // textures their shape is unknown and they render as solid rectangles over the eyes, so they are not drawn.
                // This includes texture-drawn brows (a brow band would show as a dark/bright rectangle); brow expressions then
                // read only through the face morphs that move the skin. Counted in Diagnostics.
                if ((d.Tag == AvatarMaterialTag.Eye || d.Tag == AvatarMaterialTag.Face)
                    && string.Equals(d.Material?.AlphaMode, "BLEND", StringComparison.OrdinalIgnoreCase))
                {
                    HiddenOverlayDraws++;
                    continue;
                }
                var tag = MapTag(d.Tag);
                if (tag == HologramPartTag.Eye && IsEyeWhite(name)) { tag = HologramPartTag.Other; EyeWhiteDraws++; }  // sclera: faint
                else if (tag == HologramPartTag.Face && IsFaceLine(name)) { tag = HologramPartTag.FaceDetail; FaceLineDraws++; }
                else if (tag == HologramPartTag.Face && IsMouthInner(name)) tag = HologramPartTag.Other;           // dark cavity
                if (tag == HologramPartTag.Eye) eyeGlow++;
                visible.Add(i);
                tags.Add(tag);
            }
            _tags = tags.ToArray();
            _draws = visible.ToArray();
            var m = scene.Model;
            LeftEyeNode = m.Humanoid.NodeOf(VrmHumanBone.LeftEye);
            RightEyeNode = m.Humanoid.NodeOf(VrmHumanBone.RightEye);
            BlinkIndex = m.Expressions.IndexOf(ExpressionPreset.Blink);
            BlinkLeftIndex = m.Expressions.IndexOf(ExpressionPreset.BlinkLeft);
            BlinkRightIndex = m.Expressions.IndexOf(ExpressionPreset.BlinkRight);
            float h = MathF.Max(scene.Anchors.BoundsMax.Y - scene.Anchors.FeetY, 0.3f);
            EyeGlowSize = 0.0085f * h;
            // billboards only as a fallback: glowing eye meshes are depth-correct (lids, fringe hair) and follow the gaze
            UseEyeBillboards = eyeGlow == 0 && LeftEyeNode >= 0 && RightEyeNode >= 0;
        }

        public int DrawCount => _tags.Length;
        public HologramPartTag TagOf(int draw) => _tags[draw];
        public ID3D11VertexShader VertexShader => _vs;
        public ID3D11InputLayout InputLayout => Layout!;

        public int BindAndDraw(ID3D11DeviceContext context, int draw)
        {
            int d = _draws[draw];
            Gpu.BindDraw(d);
            Gpu.Draw(d);
            return (int)(Gpu.IndexCount(d) / 3);
        }
    }
}
