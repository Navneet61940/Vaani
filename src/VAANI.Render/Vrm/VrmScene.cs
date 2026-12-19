using System.Numerics;
using VAANI.Render.Model;

namespace VAANI.Render.Vrm;

/// <summary>
/// CPU animation of a <see cref="VrmModel"/>: pose (expressions, bone offsets, gaze, root offset) -&gt; morph weights, world
/// matrices (scene space) and per-skin palettes. See <see cref="IAvatarScene"/> for the update order. Allocation-free per frame.
/// </summary>
public sealed class VrmScene : IAvatarScene, IAvatarNodeAccess
{
    public const double MaxDeltaSeconds = 0.25;

    private readonly VrmModel _model;
    private readonly PoseImpl _pose;
    private readonly NodeTransform[] _local;
    private readonly NodeTransform[] _restLocal;
    private readonly Matrix4x4[] _world;
    private readonly Matrix4x4[] _restWorld;
    private readonly int[] _posInOrder;
    private readonly Matrix4x4[][] _palettes;
    private readonly float[][] _meshMorph;
    private readonly float[] _effective;
    private readonly byte[] _group;            // 0 none, 1 mouth, 2 blink, 3 lookAt
    private readonly Quaternion[] _boneParentRest; // per VrmHumanBone: parent REST world rotation (scene)
    private readonly int[] _boneNode;
    private readonly Quaternion[] _baseOffsets;
    private readonly int[] _lookIdx;           // lookLeft, lookRight, lookUp, lookDown expression indices
    private readonly DrawImpl[] _draws;
    private readonly List<IAvatarPoseDriver> _drivers = new();
    private readonly List<IAvatarNodeSolver> _solvers = new();
    private readonly Quaternion _fileToScene;
    private Matrix4x4 _sceneRoot;

    public VrmScene(VrmModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        _model = model;
        int n = model.Nodes.Count;
        _local = new NodeTransform[n];
        _restLocal = new NodeTransform[n];
        for (int i = 0; i < n; i++) _restLocal[i] = _local[i] = model.Nodes[i].LocalRest;
        _world = new Matrix4x4[n];
        _restWorld = new Matrix4x4[n];
        _posInOrder = new int[n];
        for (int k = 0; k < model.TopologicalOrder.Length; k++) _posInOrder[model.TopologicalOrder[k]] = k;
        _fileToScene = model.FileToScene;
        _sceneRoot = Matrix4x4.CreateFromQuaternion(_fileToScene);
        ComputeAllWorld();
        Array.Copy(_world, _restWorld, n);

        _palettes = new Matrix4x4[model.Skins.Count][];
        for (int s = 0; s < _palettes.Length; s++) _palettes[s] = new Matrix4x4[model.Skins[s].JointNodes.Length];
        _meshMorph = new float[model.Meshes.Count][];
        for (int m = 0; m < _meshMorph.Length; m++) _meshMorph[m] = new float[model.Meshes[m].MorphTargetNames.Count];

        var ex = model.Expressions;
        _effective = new float[ex.Count];
        _group = new byte[ex.Count];
        for (int i = 0; i < ex.Count; i++)
        {
            _group[i] = ex[i].Preset switch
            {
                ExpressionPreset.Aa or ExpressionPreset.Ih or ExpressionPreset.Ou or ExpressionPreset.Ee or ExpressionPreset.Oh => 1,
                ExpressionPreset.Blink or ExpressionPreset.BlinkLeft or ExpressionPreset.BlinkRight => 2,
                ExpressionPreset.LookUp or ExpressionPreset.LookDown or ExpressionPreset.LookLeft or ExpressionPreset.LookRight => 3,
                _ => 0,
            };
        }
        _lookIdx = new[]
        {
            ex.IndexOf(ExpressionPreset.LookLeft), ex.IndexOf(ExpressionPreset.LookRight),
            ex.IndexOf(ExpressionPreset.LookUp), ex.IndexOf(ExpressionPreset.LookDown),
        };

        int boneCount = Enum.GetValues<VrmHumanBone>().Length;
        _boneNode = new int[boneCount];
        _boneParentRest = new Quaternion[boneCount];
        _baseOffsets = new Quaternion[boneCount];
        Array.Fill(_baseOffsets, Quaternion.Identity);
        for (int b = 0; b < boneCount; b++)
        {
            int node = model.Humanoid.NodeOf((VrmHumanBone)b);
            _boneNode[b] = node;
            if (node < 0) { _boneParentRest[b] = Quaternion.Identity; continue; }
            int p = model.Nodes[node].ParentIndex;
            _boneParentRest[b] = p < 0 ? _fileToScene : RotationOf(_restWorld[p]);
        }

        _pose = new PoseImpl(this, ex, boneCount);
        _draws = new DrawImpl[model.Primitives.Count];
        for (int i = 0; i < _draws.Length; i++) _draws[i] = new DrawImpl(this, i);
        ComputePalettes();
        Anchors = ComputeAnchors();
        EvaluateExpressions();
    }

    public VrmModel Model => _model;
    public IAvatarPose Pose => _pose;
    public double TimeSeconds { get; private set; }
    public long FrameIndex { get; private set; }
    public IReadOnlyList<IAvatarDraw> Draws => _draws;
    public AvatarAnchors Anchors { get; }
    public IAvatarNodeAccess Nodes => this;
    public ReadOnlySpan<float> EffectiveExpressionWeights => _effective;
    public IReadOnlyList<IAvatarPoseDriver> PoseDrivers => _drivers;
    public IReadOnlyList<IAvatarNodeSolver> NodeSolvers => _solvers;

    /// <summary>Palette of a skin (scene space) of the last Update.</summary>
    public ReadOnlySpan<Matrix4x4> GetPalette(int skinIndex) => _palettes[skinIndex];
    /// <summary>Final morph weights of a mesh of the last Update.</summary>
    public ReadOnlySpan<float> GetMeshMorphWeights(int meshIndex) => _meshMorph[meshIndex];

    /// <summary>
    /// Base (stance) rotation of a bone in avatar axes, applied BEFORE the pose offset (final = base then pose offset). Used for a
    /// static relaxed stance (arms down from the VRM T-pose); the pose drivers never see or reset it. Returns false without the bone.
    /// </summary>
    public bool SetBaseBoneRotation(VrmHumanBone bone, Quaternion rotation)
    {
        if (!float.IsFinite(rotation.X) || !float.IsFinite(rotation.Y) || !float.IsFinite(rotation.Z) || !float.IsFinite(rotation.W) || rotation.LengthSquared() < 1e-12f)
            throw new ArgumentException($"base rotation for {bone} is not a finite non-zero quaternion", nameof(rotation));
        if (!_model.Humanoid.Has(bone)) return false;
        _baseOffsets[(int)bone] = Quaternion.Normalize(rotation);
        return true;
    }

    /// <summary>
    /// Relaxed stance: upper arms lowered by <paramref name="degrees"/> from the VRM T-pose (left arm about -Z, right arm about +Z
    /// in avatar axes) and forearms bent 8 degrees forward. 0 restores the T-pose. Static stance, not an animation.
    /// </summary>
    public void SetRelaxedArms(float degrees)
    {
        if (!float.IsFinite(degrees) || degrees < 0f || degrees > 90f) throw new ArgumentOutOfRangeException(nameof(degrees), degrees, "0..90");
        float r = degrees * MathF.PI / 180f;
        float bend = degrees > 0f ? 8f * MathF.PI / 180f : 0f;
        SetBaseBoneRotation(VrmHumanBone.LeftUpperArm, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -r));
        SetBaseBoneRotation(VrmHumanBone.RightUpperArm, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, r));
        SetBaseBoneRotation(VrmHumanBone.LeftLowerArm, Quaternion.CreateFromAxisAngle(Vector3.UnitY, -bend));
        SetBaseBoneRotation(VrmHumanBone.RightLowerArm, Quaternion.CreateFromAxisAngle(Vector3.UnitY, bend));
    }

    public void AddPoseDriver(IAvatarPoseDriver driver) { ArgumentNullException.ThrowIfNull(driver); _drivers.Add(driver); }
    public bool RemovePoseDriver(IAvatarPoseDriver driver) => _drivers.Remove(driver);

    public void AddNodeSolver(IAvatarNodeSolver solver)
    {
        ArgumentNullException.ThrowIfNull(solver);
        _solvers.Add(solver);
        solver.Reset(this);
    }

    public bool RemoveNodeSolver(IAvatarNodeSolver solver) => _solvers.Remove(solver);

    public void Update(double deltaSeconds)
    {
        if (double.IsNaN(deltaSeconds) || deltaSeconds < 0) throw new ArgumentOutOfRangeException(nameof(deltaSeconds), deltaSeconds, "delta must be >= 0");
        double dt = Math.Min(deltaSeconds, MaxDeltaSeconds);
        TimeSeconds += dt;
        FrameIndex++;
        for (int i = 0; i < _drivers.Count; i++) _drivers[i].Drive(dt, _pose);
        EvaluateExpressions();
        ApplyBones();
        ComputeAllWorld();
        for (int i = 0; i < _solvers.Count; i++) _solvers[i].Solve(dt, this);
        ComputePalettes();
    }

    // ---------------------------------------------------------------------------------------------------------------------
    private void EvaluateExpressions()
    {
        var ex = _model.Expressions;
        var raw = _pose.Weights;
        // lookAt type expression: gaze -> look* weights added to the pose weights.
        Span<float> look = stackalloc float[4];
        if (_model.LookAt.Type == VrmLookAtType.Expression)
        {
            var la = _model.LookAt;
            float yaw = _pose.GazeYawDegrees, pitch = _pose.GazePitchDegrees;
            look[0] = yaw > 0 ? la.HorizontalOuter.Map(yaw) : 0f;
            look[1] = yaw < 0 ? la.HorizontalOuter.Map(yaw) : 0f;
            look[2] = pitch > 0 ? la.VerticalUp.Map(pitch) : 0f;
            look[3] = pitch < 0 ? la.VerticalDown.Map(pitch) : 0f;
        }
        for (int i = 0; i < ex.Count; i++)
        {
            float w = raw[i];
            for (int k = 0; k < 4; k++) if (_lookIdx[k] == i) w += look[k];
            w = Math.Clamp(w, 0f, 1f);
            if (ex[i].IsBinary) w = w > 0.5f ? 1f : 0f;
            _effective[i] = w;
        }
        float mouthRate = 0f, blinkRate = 0f, lookRate = 0f;
        for (int i = 0; i < ex.Count; i++)
        {
            float w = _effective[i];
            if (w <= 0f) continue;
            var e = ex[i];
            byte g = _group[i];
            if (g != 1) mouthRate = MathF.Max(mouthRate, Rate(e.OverrideMouth, w));
            if (g != 2) blinkRate = MathF.Max(blinkRate, Rate(e.OverrideBlink, w));
            if (g != 3) lookRate = MathF.Max(lookRate, Rate(e.OverrideLookAt, w));
        }
        for (int i = 0; i < ex.Count; i++)
        {
            switch (_group[i])
            {
                case 1: _effective[i] *= 1f - mouthRate; break;
                case 2: _effective[i] *= 1f - blinkRate; break;
                case 3: _effective[i] *= 1f - lookRate; break;
            }
        }
        for (int m = 0; m < _meshMorph.Length; m++) Array.Clear(_meshMorph[m]);
        for (int i = 0; i < ex.Count; i++)
        {
            float w = _effective[i];
            if (w <= 0f) continue;
            var binds = ex[i].MorphTargetBinds;
            for (int b = 0; b < binds.Count; b++)
            {
                var bind = binds[b];
                _meshMorph[bind.MeshIndex][bind.TargetIndex] += w * bind.Weight;
            }
        }
        for (int m = 0; m < _meshMorph.Length; m++)
        {
            var a = _meshMorph[m];
            for (int t = 0; t < a.Length; t++) if (a[t] > 1f) a[t] = 1f;
        }
    }

    private static float Rate(ExpressionOverride o, float w) => o switch
    {
        ExpressionOverride.Block => 1f,
        ExpressionOverride.Blend => w,
        _ => 0f,
    };

    private void ApplyBones()
    {
        Array.Copy(_restLocal, _local, _local.Length);
        var offsets = _pose.BoneOffsets;
        var la = _model.LookAt;
        float yaw = _pose.GazeYawDegrees, pitch = _pose.GazePitchDegrees;
        bool boneGaze = la.Type == VrmLookAtType.Bone && (yaw != 0f || pitch != 0f);
        for (int b = 0; b < _boneNode.Length; b++)
        {
            int node = _boneNode[b];
            if (node < 0) continue;
            Quaternion o = offsets[b];
            if (!_baseOffsets[b].IsIdentity) o = Quaternion.Concatenate(_baseOffsets[b], o);
            if (boneGaze && (b == (int)VrmHumanBone.LeftEye || b == (int)VrmHumanBone.RightEye))
            {
                bool left = b == (int)VrmHumanBone.LeftEye;
                // yaw > 0 (toward the avatar's left): the left eye turns outward, the right eye inward.
                var horiz = (yaw > 0) == left ? la.HorizontalOuter : la.HorizontalInner;
                float yawDeg = MathF.CopySign(horiz.Map(yaw), yaw);
                float pitchDeg = pitch > 0 ? la.VerticalUp.Map(pitch) : -la.VerticalDown.Map(pitch);
                var gaze = Quaternion.Concatenate(
                    Quaternion.CreateFromAxisAngle(Vector3.UnitX, -pitchDeg * (MathF.PI / 180f)),
                    Quaternion.CreateFromAxisAngle(Vector3.UnitY, yawDeg * (MathF.PI / 180f)));
                o = Quaternion.Concatenate(o, gaze);
            }
            if (o.IsIdentity) continue;
            var p = _boneParentRest[b];
            var conj = Quaternion.Concatenate(Quaternion.Concatenate(p, o), Quaternion.Inverse(p));
            var l = _local[node];
            _local[node] = l with { Rotation = Quaternion.Normalize(Quaternion.Concatenate(l.Rotation, conj)) };
        }
        _sceneRoot = Matrix4x4.CreateFromQuaternion(_fileToScene) * Matrix4x4.CreateTranslation(_pose.RootOffset);
    }

    private void ComputeAllWorld()
    {
        var order = _model.TopologicalOrder;
        var nodes = _model.Nodes;
        for (int k = 0; k < order.Length; k++)
        {
            int i = order[k];
            int p = nodes[i].ParentIndex;
            _world[i] = _local[i].ToMatrix() * (p < 0 ? _sceneRoot : _world[p]);
        }
    }

    private void ComputePalettes()
    {
        var skins = _model.Skins;
        for (int s = 0; s < skins.Count; s++)
        {
            var skin = skins[s];
            var pal = _palettes[s];
            for (int j = 0; j < pal.Length; j++) pal[j] = skin.InverseBindMatrices[j] * _world[skin.JointNodes[j]];
        }
    }

    private static Quaternion RotationOf(Matrix4x4 m) =>
        Matrix4x4.Decompose(m, out _, out var r, out _) ? Quaternion.Normalize(r) : Quaternion.Identity;

    private AvatarAnchors ComputeAnchors()
    {
        Vector3? NodePos(VrmHumanBone b) => _model.Humanoid.NodeOf(b) is int n && n >= 0 ? _restWorld[n].Translation : null;
        var head = NodePos(VrmHumanBone.Head);
        Vector3? lookOrigin = head.HasValue ? head.Value + Vector3.Transform(_model.LookAt.OffsetFromHeadBone, _fileToScene) : null;

        // head subtree mask
        int headNode = _model.Humanoid.NodeOf(VrmHumanBone.Head);
        var inHead = new bool[_model.Nodes.Count];
        if (headNode >= 0)
        {
            int pos = _posInOrder[headNode];
            for (int k = pos; k < _model.SubtreeEnd[pos]; k++) inHead[_model.TopologicalOrder[k]] = true;
        }
        var mouthTargets = new HashSet<(int Mesh, int Target)>();
        foreach (var p in new[] { ExpressionPreset.Aa, ExpressionPreset.Ih, ExpressionPreset.Ou, ExpressionPreset.Ee, ExpressionPreset.Oh })
        {
            int i = _model.Expressions.IndexOf(p);
            if (i < 0) continue;
            foreach (var b in _model.Expressions[i].MorphTargetBinds) mouthTargets.Add((b.MeshIndex, b.TargetIndex));
        }
        float? headTop = null;
        Vector3 mouthSum = Vector3.Zero; int mouthN = 0;
        foreach (var prim in _model.Primitives)
        {
            var skin = _model.Skins[prim.SkinIndex];
            var pal = _palettes[prim.SkinIndex];
            int vc = prim.Vertices.Length;
            for (int v = 0; v < vc; v++)
            {
                ref readonly var vx = ref prim.Vertices[v];
                var pos = SkinningMath.SkinPosition(vx, pal);
                uint slot = vx.Joint0; float w = vx.Weights.X;
                if (vx.Weights.Y > w) { w = vx.Weights.Y; slot = vx.Joint1; }
                if (vx.Weights.Z > w) { w = vx.Weights.Z; slot = vx.Joint2; }
                if (vx.Weights.W > w) slot = vx.Joint3;
                if (inHead[skin.JointNodes[slot]]) headTop = headTop.HasValue ? MathF.Max(headTop.Value, pos.Y) : pos.Y;
                if (prim.Morphs != null && mouthTargets.Count > 0)
                {
                    bool moved = false;
                    foreach (var (mesh, t) in mouthTargets)
                        if (mesh == prim.MeshIndex && prim.Morphs.PositionDeltas[t * vc + v].LengthSquared() > 1e-10f) { moved = true; break; }
                    if (moved) { mouthSum += pos; mouthN++; }
                }
            }
        }
        return new AvatarAnchors(_model.RestBoundsMin, _model.RestBoundsMax, NodePos(VrmHumanBone.Hips), NodePos(VrmHumanBone.Neck), head,
            NodePos(VrmHumanBone.LeftEye), NodePos(VrmHumanBone.RightEye), lookOrigin, headTop, _model.RestBoundsMin.Y,
            mouthN > 0 ? mouthSum / mouthN : null);
    }

    // ---- IAvatarNodeAccess ---------------------------------------------------------------------------------------------
    int IAvatarNodeAccess.NodeCount => _local.Length;
    int IAvatarNodeAccess.ParentOf(int node) => _model.Nodes[node].ParentIndex;
    NodeTransform IAvatarNodeAccess.GetLocal(int node) => _local[node];
    NodeTransform IAvatarNodeAccess.GetRestLocal(int node) => _restLocal[node];

    void IAvatarNodeAccess.SetLocalRotation(int node, Quaternion rotation)
    {
        if (!float.IsFinite(rotation.X) || !float.IsFinite(rotation.Y) || !float.IsFinite(rotation.Z) || !float.IsFinite(rotation.W))
            throw new ArgumentException($"rotation for node {node} is not finite", nameof(rotation));
        _local[node] = _local[node] with { Rotation = rotation };
    }

    Matrix4x4 IAvatarNodeAccess.GetWorld(int node) => _world[node];
    Matrix4x4 IAvatarNodeAccess.GetRestWorld(int node) => _restWorld[node];

    void IAvatarNodeAccess.UpdateWorld(int node)
    {
        var order = _model.TopologicalOrder;
        var nodes = _model.Nodes;
        int start = _posInOrder[node], end = _model.SubtreeEnd[start];
        for (int k = start; k < end; k++)
        {
            int i = order[k];
            int p = nodes[i].ParentIndex;
            _world[i] = _local[i].ToMatrix() * (p < 0 ? _sceneRoot : _world[p]);
        }
    }

    double IAvatarNodeAccess.TimeSeconds => TimeSeconds;

    // ---- pose ------------------------------------------------------------------------------------------------------------
    private sealed class PoseImpl : IAvatarPose
    {
        private readonly VrmScene _scene;
        private float _yaw, _pitch;
        private Vector3 _root;

        public PoseImpl(VrmScene scene, ExpressionSet set, int boneCount)
        {
            _scene = scene;
            Expressions = set;
            Weights = new float[set.Count];
            BoneOffsets = new Quaternion[boneCount];
            Array.Fill(BoneOffsets, Quaternion.Identity);
        }

        public readonly float[] Weights;
        public readonly Quaternion[] BoneOffsets;
        public ExpressionSet Expressions { get; }

        private static float Check(float w, string what)
        {
            if (!float.IsFinite(w)) throw new ArgumentException($"{what} is not finite ({w})");
            return w;
        }

        public void SetExpressionWeight(int expressionIndex, float weight)
        {
            if ((uint)expressionIndex >= (uint)Weights.Length) throw new ArgumentOutOfRangeException(nameof(expressionIndex));
            Weights[expressionIndex] = Math.Clamp(Check(weight, "expression weight"), 0f, 1f);
        }

        public bool SetExpressionWeight(ExpressionPreset preset, float weight)
        {
            Check(weight, "expression weight");
            int i = Expressions.IndexOf(preset);
            if (i < 0) return false;
            Weights[i] = Math.Clamp(weight, 0f, 1f);
            return true;
        }

        public bool SetExpressionWeight(string name, float weight)
        {
            Check(weight, "expression weight");
            int i = Expressions.IndexOf(name);
            if (i < 0) return false;
            Weights[i] = Math.Clamp(weight, 0f, 1f);
            return true;
        }

        public float GetExpressionWeight(int expressionIndex) => Weights[expressionIndex];
        public void ClearExpressions() => Array.Clear(Weights);
        public bool HasBone(VrmHumanBone bone) => _scene._model.Humanoid.Has(bone);

        public bool SetBoneRotationOffset(VrmHumanBone bone, Quaternion offset)
        {
            if (!float.IsFinite(offset.X) || !float.IsFinite(offset.Y) || !float.IsFinite(offset.Z) || !float.IsFinite(offset.W) || offset.LengthSquared() < 1e-12f)
                throw new ArgumentException($"offset for {bone} is not a finite non-zero quaternion", nameof(offset));
            if (!HasBone(bone)) return false;
            BoneOffsets[(int)bone] = Quaternion.Normalize(offset);
            return true;
        }

        public Quaternion GetBoneRotationOffset(VrmHumanBone bone) => BoneOffsets[(int)bone];
        public void ClearBoneOffsets() => Array.Fill(BoneOffsets, Quaternion.Identity);

        public float GazeYawDegrees { get => _yaw; set => _yaw = Math.Clamp(Check(value, "gaze yaw"), -90f, 90f); }
        public float GazePitchDegrees { get => _pitch; set => _pitch = Math.Clamp(Check(value, "gaze pitch"), -90f, 90f); }

        public Vector3 RootOffset
        {
            get => _root;
            set
            {
                if (!VrmLoader.Finite(value)) throw new ArgumentException("root offset is not finite");
                _root = value;
            }
        }

        public void Reset()
        {
            ClearExpressions();
            ClearBoneOffsets();
            _yaw = _pitch = 0f;
            _root = Vector3.Zero;
        }
    }

    private sealed class DrawImpl : IAvatarDraw
    {
        private readonly VrmScene _scene;
        public DrawImpl(VrmScene scene, int index)
        {
            _scene = scene;
            Index = index;
            Primitive = scene._model.Primitives[index];
            int mi = Primitive.MaterialIndex;
            Material = mi >= 0 && mi < scene._model.Materials.Count ? scene._model.Materials[mi] : null;
        }

        public int Index { get; }
        public VrmPrimitive Primitive { get; }
        public AvatarMaterialTag Tag => Primitive.Tag;
        public VrmMaterial? Material { get; }
        public int SkinIndex => Primitive.SkinIndex;
        public ReadOnlySpan<Matrix4x4> Palette => _scene._palettes[Primitive.SkinIndex];
        public ReadOnlySpan<float> MorphWeights => _scene._meshMorph[Primitive.MeshIndex];
    }
}
