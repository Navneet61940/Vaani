using System.Numerics;
using VAANI.Avatar;
using VAANI.Render.Animation;
using VAANI.Render.Device;
using VAANI.Render.Model;
using VAANI.Render.Vrm;

namespace VAANI.Render;

/// <summary>
/// Native Direct3D 11 avatar: loads a glTF/GLB avatar, resolves its rig (<see cref="RigMap"/>), animates it procedurally
/// (<see cref="AvatarAnimator"/>) and renders it skinned into an offscreen BGRA target with a transparent background so the
/// shell can composite it. The camera frames head-and-shoulders (presence zone) from the Head joint's rest world position.
/// Capabilities are honest: on an asset without a face rig visemes do not move anything (LipSync = None).
/// Threading: IAvatarController calls are thread-safe; Initialize / Update / RenderToTexture / ReadbackBgra / Resize / Dispose
/// belong to one render thread.
/// </summary>
public sealed class AvatarRenderer : IAvatarController, IAvatarRenderer
{
    /// <summary>Vertical field of view of the presence camera (degrees).</summary>
    public const float FieldOfViewDegrees = 30f;

    private static readonly Vector4 TransparentClear = Vector4.Zero;

    private readonly DevicePreference _preference;
    private readonly AvatarRendererOptions _options;
    private readonly object _pendingGate = new();
    private AvatarEmotion _pendingEmotion = AvatarEmotion.Neutral;
    private AvatarPresenceState _pendingPresence = AvatarPresenceState.Idle;
    private float _pendingLookX, _pendingLookY;

    private D3DDevice? _device;
    private GpuResourceTracker? _tracker;
    private OffscreenTarget? _target;
    private AvatarDrawPass? _pass;
    private GpuMesh[] _meshes = Array.Empty<GpuMesh>();
    private int[][] _primitiveMorphMap = Array.Empty<int[]>();
    private float[] _primitiveMorphScratch = Array.Empty<float>();
    private AvatarModel? _model;
    private RigBinding? _binding;
    private AvatarAnimator? _animator;
    private Matrix4x4[] _world = Array.Empty<Matrix4x4>();
    private Matrix4x4[] _palette = Array.Empty<Matrix4x4>();
    private NodeTransform[] _localScratch = Array.Empty<NodeTransform>();
    private float[] _morphScratch = Array.Empty<float>();
    private Matrix4x4 _view, _projection;
    private Vector3 _cameraPosition, _cameraTarget;
    private float _framingHalfHeight, _framingHalfWidth;
    private bool _disposed;

    // VRM mode
    private VrmModel? _vrmModel;
    private VrmScene? _vrmScene;
    private VrmGpuScene? _vrmGpu;
    private IAvatarRenderPipeline? _pipeline;
    private IAvatarPoseDriver? _poseDriver;
    private IAvatarEventSink? _eventSink;
    private IReadOnlyList<IAvatarNodeSolver> _solvers = Array.Empty<IAvatarNodeSolver>();
    private AvatarCapabilities? _vrmCapabilities;
    private AvatarFraming _framing;
    private double _lastDelta;

    public AvatarRenderer(DevicePreference preference = DevicePreference.Auto)
        : this(new AvatarRendererOptions { Device = preference })
    {
    }

    public AvatarRenderer(AvatarRendererOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!Enum.IsDefined(options.Device)) throw new ArgumentOutOfRangeException(nameof(options), options.Device, "unknown device preference");
        if (!Enum.IsDefined(options.Framing)) throw new ArgumentOutOfRangeException(nameof(options), options.Framing, "unknown framing");
        if (!float.IsFinite(options.RelaxedArmsDegrees) || options.RelaxedArmsDegrees < 0f || options.RelaxedArmsDegrees > 90f)
            throw new ArgumentOutOfRangeException(nameof(options), options.RelaxedArmsDegrees, "RelaxedArmsDegrees must be 0..90");
        _options = options;
        _preference = options.Device;
        _framing = options.Framing;
    }

    /// <summary>Which format was loaded (None before Initialize).</summary>
    public AvatarModelKind ModelKind { get; private set; }
    /// <summary>The loaded VRM (VRM mode), else null.</summary>
    public VrmModel? VrmModel => _vrmModel;
    /// <summary>The animatable VRM scene (VRM mode), else null. Pose drivers / node solvers may be added to it.</summary>
    public IAvatarScene? Scene => _vrmScene;
    /// <summary>GPU side of the VRM scene (VRM mode), else null.</summary>
    public VrmGpuScene? GpuScene => _vrmGpu;
    /// <summary>The face/pose driver created by <see cref="AvatarRendererOptions.PoseDriverFactory"/>, or null.</summary>
    public IAvatarPoseDriver? PoseDriver => _poseDriver;
    /// <summary>The VRM frame pipeline in use (VRM mode), else null.</summary>
    public IAvatarRenderPipeline? Pipeline => _pipeline;
    /// <summary>Typed reason of the last failed VRM load (Initialize threw VrmLoadException), else None.</summary>
    public VrmLoadError VrmLoadFailure { get; private set; }

    /// <summary>Camera framing in VRM mode (FullBody presence panel / Bust chat view). The clay path keeps its head-and-shoulders camera.</summary>
    public AvatarFraming Framing
    {
        get => _framing;
        set
        {
            ThrowIfDisposed();
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            _framing = value;
            if (IsInitialized && ModelKind == AvatarModelKind.Vrm) FrameVrmCamera();
        }
    }

    public bool IsInitialized { get; private set; }

    public DeviceKind DeviceKind { get { ThrowIfNotReady(); return _device!.Kind; } }
    public string AdapterName { get { ThrowIfNotReady(); return _device!.AdapterName; } }
    /// <summary>Why the hardware device was not used (null on hardware).</summary>
    public string? DeviceFallbackReason { get { ThrowIfNotReady(); return _device!.FallbackReason; } }
    /// <summary>MSAA sample count of the offscreen target (4 or 1).</summary>
    public int SampleCount { get { ThrowIfNotReady(); return _target!.SampleCount; } }
    public AvatarCapabilities Capabilities { get { ThrowIfNotReady(); return _vrmCapabilities ?? _binding!.Capabilities; } }
    public RigBinding Binding { get { ThrowIfNotClay(); return _binding!; } }
    public AvatarModel Model { get { ThrowIfNotClay(); return _model!; } }
    public AvatarAnimator Animator { get { ThrowIfNotClay(); return _animator!; } }
    public int Width { get { ThrowIfDisposed(); return _target?.Width ?? 0; } }
    public int Height { get { ThrowIfDisposed(); return _target?.Height ?? 0; } }

    public AvatarPresenceState Presence
    {
        get
        {
            ThrowIfDisposed();
            if (_animator is { } a) return a.Presence;
            lock (_pendingGate) return _pendingPresence;
        }
    }

    public AvatarEmotion CurrentEmotion
    {
        get
        {
            ThrowIfDisposed();
            if (_animator is { } a) return a.CurrentEmotion;
            lock (_pendingGate) return _pendingEmotion;
        }
    }

    /// <summary>D3D objects alive on this renderer's device (device + context included); 0 after Dispose.</summary>
    public int LiveGpuResourceCount => _tracker?.LiveCount ?? 0;

    /// <summary>Jaw-open 0..1 driven onto the jaw bone in the last Update (0 when LipSync is not JawBone).</summary>
    public float CurrentJawOpen { get { ThrowIfNotClay(); return _animator!.CurrentJawOpen; } }
    /// <summary>Final morph weights (model morph order) of the last Update.</summary>
    public IReadOnlyList<float> CurrentMorphWeights { get { ThrowIfNotClay(); return _animator!.CurrentMorphWeights; } }
    /// <summary>Lip-sync part of the morph weights (blink / emotion excluded) of the last Update.</summary>
    public IReadOnlyList<float> CurrentVisemeMorphWeights { get { ThrowIfNotClay(); return _animator!.CurrentVisemeMorphWeights; } }
    /// <summary>Copy of the local pose of the last Update.</summary>
    public NodeTransform[] CurrentLocalPose { get { ThrowIfNotClay(); return _animator!.CurrentLocalPose; } }
    /// <summary>Copy of the skinning palette used by the last RenderToTexture (rest palette before the first render).</summary>
    public Matrix4x4[] CurrentPalette { get { ThrowIfNotClay(); return (Matrix4x4[])_palette.Clone(); } }
    public Matrix4x4 View { get { ThrowIfNotReady(); return _view; } }
    public Matrix4x4 Projection { get { ThrowIfNotReady(); return _projection; } }
    /// <summary>View * Projection (row-vector: clip = modelPos * ViewProjection).</summary>
    public Matrix4x4 ViewProjection { get { ThrowIfNotReady(); return _view * _projection; } }
    public Vector3 CameraPosition { get { ThrowIfNotReady(); return _cameraPosition; } }
    public Vector3 CameraTarget { get { ThrowIfNotReady(); return _cameraTarget; } }

    public void Initialize(string modelPath, int width, int height)
    {
        ThrowIfDisposed();
        if (IsInitialized) throw new InvalidOperationException("AvatarRenderer is already initialized; create a new renderer for another model.");
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        ValidateSize(width, height);
        if (VrmLoader.IsVrmFile(modelPath))
        {
            InitializeVrm(modelPath, width, height);
            return;
        }

        // Load first: a bad file throws AvatarModelException before any GPU object exists.
        var model = GltfAvatarLoader.Load(modelPath);
        var binding = RigMap.Resolve(model);
        var animator = new AvatarAnimator(model.Skeleton, binding, model.MorphTargetNames.Count);

        if (model.Skeleton.PaletteLength > AvatarDrawPass.MaxJoints)
            throw new AvatarModelException(AvatarModelError.TooManyJoints,
                $"model needs {model.Skeleton.PaletteLength} palette slots; the avatar pass supports {AvatarDrawPass.MaxJoints}");

        var device = D3DDevice.Create(_preference);
        var tracker = device.Resources;
        OffscreenTarget? target = null;
        AvatarDrawPass? pass = null;
        var meshes = new List<GpuMesh>();
        try
        {
            target = new OffscreenTarget(device, width, height);
            pass = AvatarDrawPass.Create(device);
            var morphMaps = new int[model.Primitives.Count][];
            int maxPrimMorphs = 0;
            for (int p = 0; p < model.Primitives.Count; p++)
            {
                var prim = model.Primitives[p];
                meshes.Add(GpuMesh.Create(device, prim.Vertices, prim.Indices, prim.Morphs));
                morphMaps[p] = BuildMorphMap(prim.Morphs, model.MorphTargetNames);
                maxPrimMorphs = Math.Max(maxPrimMorphs, morphMaps[p].Length);
            }

            _device = device;
            _tracker = tracker;
            _target = target;
            _pass = pass;
            _meshes = meshes.ToArray();
            _primitiveMorphMap = morphMaps;
            _primitiveMorphScratch = new float[maxPrimMorphs];
        }
        catch
        {
            foreach (var m in meshes) m.Dispose();
            pass?.Dispose();
            target?.Dispose();
            device.Dispose();
            throw;
        }

        _model = model;
        _binding = binding;
        _animator = animator;
        _world = new Matrix4x4[model.Skeleton.Nodes.Count];
        _palette = new Matrix4x4[model.Skeleton.PaletteLength];
        _localScratch = new NodeTransform[model.Skeleton.Nodes.Count];
        _morphScratch = new float[model.MorphTargetNames.Count];
        lock (_pendingGate)
        {
            animator.SetEmotion(_pendingEmotion);
            animator.SetPresence(_pendingPresence);
            animator.SetLookAt(_pendingLookX, _pendingLookY);
        }
        FrameCamera();
        ComputePalette();
        ModelKind = AvatarModelKind.Gltf;
        IsInitialized = true;
    }

    private void InitializeVrm(string modelPath, int width, int height)
    {
        // Load first: a bad file fails with a typed VrmLoadException before any GPU object exists.
        var result = VrmLoader.Load(modelPath, _options.Limits);
        if (!result.Success)
        {
            VrmLoadFailure = result.Error;
            throw new VrmLoadException(result.Error, result.Message);
        }
        var model = result.Model!;
        var scene = new VrmScene(model);
        if (_options.RelaxedArmsDegrees > 0f) scene.SetRelaxedArms(_options.RelaxedArmsDegrees);

        var device = D3DDevice.Create(_preference);
        OffscreenTarget? target = null;
        VrmGpuScene? gpu = null;
        IAvatarRenderPipeline? pipeline = null;
        try
        {
            target = new OffscreenTarget(device, width, height);
            gpu = VrmGpuScene.Create(device, scene);
            pipeline = _options.PipelineFactory?.Invoke(device) ?? new VrmLitPipeline(device);
            if (_options.NodeSolverFactory?.Invoke(scene) is { } solvers)
            {
                foreach (var s in solvers) scene.AddNodeSolver(s);
                _solvers = solvers;
            }
            if (_options.PoseDriverFactory?.Invoke(scene) is { } driver)
            {
                scene.AddPoseDriver(driver);
                _poseDriver = driver;
                _eventSink = driver as IAvatarEventSink;
            }
        }
        catch
        {
            pipeline?.Dispose();
            gpu?.Dispose();
            target?.Dispose();
            device.Dispose();
            throw;
        }

        _device = device;
        _tracker = device.Resources;
        _target = target;
        _vrmModel = model;
        _vrmScene = scene;
        _vrmGpu = gpu;
        _pipeline = pipeline;
        VrmLoadFailure = VrmLoadError.None;
        _vrmCapabilities = BuildVrmCapabilities(model, _poseDriver, _solvers, pipeline);
        lock (_pendingGate)
        {
            _eventSink?.OnEmotion(_pendingEmotion);
            _eventSink?.OnPresence(_pendingPresence);
            _eventSink?.OnLookAt(_pendingLookX, _pendingLookY);
        }
        scene.Update(0);
        ModelKind = AvatarModelKind.Vrm;
        IsInitialized = true;
        FrameVrmCamera();
    }

    private static AvatarCapabilities BuildVrmCapabilities(VrmModel m, IAvatarPoseDriver? driver, IReadOnlyList<IAvatarNodeSolver> solvers, IAvatarRenderPipeline pipeline)
    {
        var ex = m.Expressions;
        bool visemes = ex.HasEffect(ExpressionPreset.Aa) && ex.HasEffect(ExpressionPreset.Ih) && ex.HasEffect(ExpressionPreset.Ou)
                       && ex.HasEffect(ExpressionPreset.Ee) && ex.HasEffect(ExpressionPreset.Oh);
        bool jaw = m.Humanoid.Has(VrmHumanBone.Jaw);
        var lip = visemes ? LipSyncMode.MorphVisemes : jaw ? LipSyncMode.JawBone : LipSyncMode.None;
        int morphs = m.Meshes.Sum(x => x.MorphTargetNames.Count);
        string spec = m.Spec == VrmSpecVersion.Vrm1 ? "VRM 1.0" : "VRM 0.x";
        string missing = ex.MissingPresets.Count == 0 ? "none" : string.Join("/", ex.MissingPresets.Select(ExpressionSet.NameOf));
        string springs = m.SpringBones.Springs.Count == 0 ? "no springs"
            : solvers.Count == 0 ? $"{m.SpringBones.Springs.Count} springs NOT simulated (no solver attached)"
            : $"{m.SpringBones.Springs.Count} springs, solvers: {string.Join(", ", solvers.Select(s => s.Name))}";
        string face = driver is null ? "face not animated (no face engine attached)" : "face driver: " + driver.GetType().Name;
        string label = $"{spec} '{m.Meta.Name}': {ex.Count} expressions (visemes aa/ih/ou/ee/oh: {(visemes ? "yes" : "no")}; missing: {missing}), " +
                       $"lookAt {m.LookAt.Type.ToString().ToLowerInvariant()}, {springs}; {face}; render: {pipeline.Name}";
        return new AvatarCapabilities(morphs > 0, morphs, jaw, false, false, 0, m.Counts.MaxJointsPerSkin, lip,
            ex.HasEffect(ExpressionPreset.Blink), label);
    }

    /// <summary>VRM camera: FullBody = feet to top of hair (portrait-friendly width), Bust = top of hair to upper chest.</summary>
    private void FrameVrmCamera()
    {
        var a = _vrmScene!.Anchors;
        float height = MathF.Max(a.BoundsMax.Y - a.FeetY, 1e-3f);
        float cx = a.Hips?.X ?? (a.BoundsMin.X + a.BoundsMax.X) * 0.5f;
        float cz = a.Head?.Z ?? (a.BoundsMin.Z + a.BoundsMax.Z) * 0.5f;
        float top, bottom, halfWidth;
        float headTop = a.HeadTopY ?? a.BoundsMax.Y;
        if (_framing == AvatarFraming.Bust && a.Head is { } head)
        {
            float neckY = a.Neck?.Y ?? head.Y - 0.08f * height;
            float headSize = MathF.Max(headTop - neckY, 0.05f * height);
            top = headTop + 0.08f * headSize;
            bottom = neckY - 0.85f * headSize;
            halfWidth = 0.85f * headSize;
            cx = head.X;
        }
        else if (_framing == AvatarFraming.ThreeQuarter)
        {
            // knees up: the lowest ~27 % of the figure (shins, feet) is left out
            top = a.BoundsMax.Y + 0.03f * height;
            bottom = a.FeetY + 0.27f * height;
            halfWidth = 0.22f * height;
        }
        else
        {
            top = a.BoundsMax.Y + 0.03f * height;
            bottom = a.FeetY - 0.03f * height;
            halfWidth = 0.22f * height;
        }
        _framingHalfHeight = (top - bottom) * 0.5f;
        _framingHalfWidth = halfWidth;
        _cameraTarget = new Vector3(cx, (top + bottom) * 0.5f, cz);
        UpdateProjection();
    }

    private static int[] BuildMorphMap(MorphTargetSet? morphs, IReadOnlyList<string> modelMorphNames)
    {
        if (morphs is null || morphs.Count == 0) return Array.Empty<int>();
        var map = new int[morphs.Count];
        for (int i = 0; i < map.Length; i++)
        {
            int g = -1;
            for (int k = 0; k < modelMorphNames.Count; k++)
            {
                if (string.Equals(modelMorphNames[k], morphs.Names[i], StringComparison.Ordinal)) { g = k; break; }
            }
            if (g < 0) throw new AvatarModelException(AvatarModelError.Malformed, $"primitive morph '{morphs.Names[i]}' is missing from the model's morph name list");
            map[i] = g;
        }
        return map;
    }

    /// <summary>Head-and-shoulders framing from the Head joint rest world position (bind-bounds fallback when there is no Head role).</summary>
    private void FrameCamera()
    {
        var model = _model!;
        var skeleton = model.Skeleton;
        SkinningMath.ComputeWorld(skeleton, skeleton.CreateRestPose(), _world);
        var min = model.BindBoundsMin;
        var max = model.BindBoundsMax;
        float height = MathF.Max(max.Y - min.Y, 1e-3f);

        int headNode = _binding!.NodeOf(RigRole.Head);
        float top, bottom, halfWidth;
        Vector3 centre;
        if (headNode >= 0 && HeadVertexBounds(model, headNode) is { } hb)
        {
            // Head-and-shoulders: the whole head (vertices driven mainly by Head or its children, hair included)
            // down to the shoulder line, plus a third of a head of upper chest. Proportion-independent: works for a
            // stylised big-head asset (base.glb: head ~0.8 m of 1.65 m) and for a realistic 1.7 m human alike.
            var (hMin, hMax) = hb;
            float headHeight = MathF.Max(hMax.Y - hMin.Y, 1e-3f);
            float shoulderY = ShoulderLineY(hMin.Y);
            top = hMax.Y + 0.06f * headHeight;
            bottom = MathF.Min(hMin.Y, shoulderY) - 0.35f * headHeight;
            halfWidth = MathF.Max(hMax.X - hMin.X, hMax.Y - hMin.Y) * 0.8f;
            centre = new Vector3((hMin.X + hMax.X) * 0.5f, 0f, (hMin.Z + hMax.Z) * 0.5f);
        }
        else
        {
            // No Head role (Capabilities.Label says so): frame the top 30 % of the bind bounds.
            top = max.Y + 0.02f * height;
            bottom = max.Y - 0.30f * height;
            halfWidth = 0.18f * height;
            centre = new Vector3((min.X + max.X) * 0.5f, 0f, (min.Z + max.Z) * 0.5f);
        }
        _framingHalfHeight = (top - bottom) * 0.5f;
        _framingHalfWidth = halfWidth;
        _cameraTarget = new Vector3(centre.X, (top + bottom) * 0.5f, centre.Z);
        UpdateProjection();
    }

    /// <summary>Bind-space bounds of the vertices whose largest skin weight belongs to the Head node or one of its descendants.</summary>
    private static (Vector3 Min, Vector3 Max)? HeadVertexBounds(AvatarModel model, int headNode)
    {
        var s = model.Skeleton;
        var inHead = new bool[s.Nodes.Count];
        foreach (int i in s.TopologicalOrder)
        {
            int p = s.Nodes[i].ParentIndex;
            inHead[i] = i == headNode || (p >= 0 && inHead[p]);
        }
        Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        int count = 0;
        foreach (var prim in model.Primitives)
        {
            foreach (ref readonly var v in prim.Vertices.AsSpan())
            {
                uint slot = v.Joint0; float w = v.Weights.X;
                if (v.Weights.Y > w) { w = v.Weights.Y; slot = v.Joint1; }
                if (v.Weights.Z > w) { w = v.Weights.Z; slot = v.Joint2; }
                if (v.Weights.W > w) { slot = v.Joint3; }
                if (slot >= s.JointNodeIndices.Length || !inHead[s.JointNodeIndices[slot]]) continue;
                min = Vector3.Min(min, v.Position);
                max = Vector3.Max(max, v.Position);
                count++;
            }
        }
        return count > 0 ? (min, max) : null;
    }

    /// <summary>Mean rest height of the shoulder joints, else the Neck joint, else <paramref name="fallback"/>.</summary>
    private float ShoulderLineY(float fallback)
    {
        float sum = 0f; int n = 0;
        foreach (var role in new[] { RigRole.LeftShoulder, RigRole.RightShoulder })
        {
            int node = _binding!.NodeOf(role);
            if (node >= 0) { sum += _world[node].Translation.Y; n++; }
        }
        if (n > 0) return sum / n;
        int neck = _binding!.NodeOf(RigRole.Neck);
        return neck >= 0 ? _world[neck].Translation.Y : fallback;
    }

    private void UpdateProjection()
    {
        float fov = FieldOfViewDegrees * MathF.PI / 180f;
        float aspect = (float)_target!.Width / _target.Height;
        // Fit the framing height; on narrow (portrait) targets also keep the head width inside.
        float distance = MathF.Max(_framingHalfHeight / MathF.Tan(fov * 0.5f), _framingHalfWidth / (MathF.Tan(fov * 0.5f) * aspect));
        _cameraPosition = _cameraTarget + new Vector3(0f, 0f, distance);
        _view = Matrix4x4.CreateLookAt(_cameraPosition, _cameraTarget, Vector3.UnitY);
        _projection = Matrix4x4.CreatePerspectiveFieldOfView(fov, aspect, MathF.Max(0.01f, distance * 0.05f), distance + 10f);
    }

    public void SetPresence(AvatarPresenceState presence)
    {
        ThrowIfDisposed();
        if (!Enum.IsDefined(presence)) throw new ArgumentOutOfRangeException(nameof(presence));
        lock (_pendingGate) _pendingPresence = presence;
        _animator?.SetPresence(presence);
        _eventSink?.OnPresence(presence);
    }

    public void SetEmotion(AvatarEmotion emotion)
    {
        ThrowIfDisposed();
        if (!Enum.IsDefined(emotion)) throw new ArgumentOutOfRangeException(nameof(emotion));
        lock (_pendingGate) _pendingEmotion = emotion;
        _animator?.SetEmotion(emotion);
        _eventSink?.OnEmotion(emotion);
    }

    public void SetLookAt(float x, float y)
    {
        ThrowIfDisposed();
        if (float.IsNaN(x) || float.IsNaN(y)) throw new ArgumentException("look-at target is NaN");
        lock (_pendingGate) { _pendingLookX = Math.Clamp(x, -1f, 1f); _pendingLookY = Math.Clamp(y, -1f, 1f); }
        _animator?.SetLookAt(x, y);
        _eventSink?.OnLookAt(Math.Clamp(x, -1f, 1f), Math.Clamp(y, -1f, 1f));
    }

    public void PushViseme(AvatarVisemeFrame frame)
    {
        ThrowIfNotReady();
        if (ModelKind == AvatarModelKind.Vrm) { _eventSink?.OnViseme(frame); return; }
        _animator!.PushViseme(frame);
    }

    public void HaltLipSyncImmediate()
    {
        ThrowIfDisposed();
        lock (_pendingGate) _pendingPresence = AvatarPresenceState.Interrupted;
        _animator?.HaltLipSyncImmediate();
        _eventSink?.OnHaltLipSync();
    }

    public void Update(double deltaSeconds)
    {
        ThrowIfNotReady();
        if (ModelKind == AvatarModelKind.Vrm)
        {
            _lastDelta = Math.Min(Math.Max(deltaSeconds, 0), VrmScene.MaxDeltaSeconds);
            _vrmScene!.Update(deltaSeconds);
            return;
        }
        _animator!.Update(deltaSeconds);
    }

    public void RenderToTexture()
    {
        ThrowIfNotReady();
        if (ModelKind == AvatarModelKind.Vrm)
        {
            _vrmGpu!.UploadFrame();
            AvatarPresenceState presence;
            lock (_pendingGate) presence = _pendingPresence;
            var ctx = new AvatarFrameContext
            {
                Device = _device!, Target = _target!, Scene = _vrmScene!, Gpu = _vrmGpu, View = _view, Projection = _projection,
                CameraPosition = _cameraPosition, Framing = _framing, Presence = presence,
                TimeSeconds = _vrmScene!.TimeSeconds, DeltaSeconds = _lastDelta,
            };
            _pipeline!.Render(in ctx);
            return;
        }
        ComputePalette();
        var target = _target!;
        target.Bind();
        target.Clear(TransparentClear);
        var frame = FrameConstants.Default(_view, _projection, _cameraPosition);
        frame.TimeSeconds = (float)_animator!.TimeSeconds;
        var model = _model!;
        float[] morphs = _morphScratch;
        for (int p = 0; p < _meshes.Length; p++)
        {
            var prim = model.Primitives[p];
            var map = _primitiveMorphMap[p];
            var local = _primitiveMorphScratch.AsSpan(0, map.Length);
            for (int i = 0; i < map.Length; i++) local[i] = morphs[map[i]];
            var materialIndex = prim.MaterialIndex;
            var baseColor = materialIndex >= 0 && materialIndex < model.Materials.Count
                ? model.Materials[materialIndex].BaseColorFactor
                : Vector4.One;
            var material = MaterialConstants.FromBaseColor(baseColor);
            _pass!.Draw(_meshes[p], frame, _palette, local, material, null);
        }
    }

    private void ComputePalette()
    {
        var skeleton = _model!.Skeleton;
        _animator!.CopyPoseTo(_localScratch, _morphScratch);
        SkinningMath.ComputeWorld(skeleton, _localScratch, _world);
        SkinningMath.ComputePalette(skeleton, _world, _palette);
    }

    public byte[] ReadbackBgra()
    {
        ThrowIfNotReady();
        return _target!.ReadbackBgra();
    }

    public void Resize(int width, int height)
    {
        ThrowIfNotReady();
        ValidateSize(width, height);
        _target!.Resize(width, height);
        UpdateProjection();
        _pipeline?.Resize(width, height);
    }

    private static void ValidateSize(int width, int height)
    {
        if (width <= 0 || width > 16384) throw new ArgumentOutOfRangeException(nameof(width), width, "width must be 1..16384");
        if (height <= 0 || height > 16384) throw new ArgumentOutOfRangeException(nameof(height), height, "height must be 1..16384");
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private void ThrowIfNotClay()
    {
        ThrowIfNotReady();
        if (ModelKind != AvatarModelKind.Gltf)
            throw new InvalidOperationException("A VRM model is loaded: this clay-path member is not available; use Scene / VrmModel / Capabilities.");
    }

    private void ThrowIfNotReady()
    {
        ThrowIfDisposed();
        if (!IsInitialized) throw new InvalidOperationException("AvatarRenderer is not initialized; call Initialize(modelPath, width, height) first.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var m in _meshes) m.Dispose();
        _meshes = Array.Empty<GpuMesh>();
        _pipeline?.Dispose();
        _pipeline = null;
        foreach (var s in _solvers) (s as IDisposable)?.Dispose();
        (_poseDriver as IDisposable)?.Dispose();
        _vrmGpu?.Dispose();
        _vrmGpu = null;
        _pass?.Dispose();
        _pass = null;
        _target?.Dispose();
        _target = null;
        _device?.Dispose();
        _device = null;
        IsInitialized = false;
    }
}
