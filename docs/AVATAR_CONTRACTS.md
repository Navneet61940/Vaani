# Avatar wave contracts (message bus between AV-a, AV-b, AV-c, AV-d)

Maintainer of the structure and of the VRM section: AV-a (vrm-model). Other agents append ONLY to their own sections, to
"csproj requests", "Conflicts / requests" and "Changelog". Signatures below are the real C# symbols in `src/VAANI.Render`
(they compile; check the source files for XML docs).

## VRM model / scene (AV-a)

### Files
| Symbol | File |
|---|---|
| enums `VrmSpecVersion`, `VrmHumanBone`, `ExpressionPreset`, `ExpressionOverride`, `VrmLookAtType`, `VrmColliderShape`, `VrmConstraintKind`, `VrmRollAxis`, `VrmAimAxis` | `src/VAANI.Render/Vrm/VrmEnums.cs` |
| `VrmMeta` (+ `Attribution`) | `Vrm/VrmMeta.cs` |
| `MorphTargetBind`, `VrmExpression`, `ExpressionSet` | `Vrm/ExpressionSet.cs` |
| `VrmHumanoid`, `VrmRangeMap`, `VrmLookAt`, `VrmCollider`, `VrmColliderGroup`, `VrmSpringJoint`, `VrmSpring`, `VrmSpringBoneData`, `VrmNodeConstraint` | `Vrm/VrmRigData.cs` |
| `VrmModel`, `VrmSkin`, `VrmMeshInfo`, `VrmPrimitive`, `VrmMaterial`, `VrmModelCounts` | `Vrm/VrmModel.cs` |
| `VrmLoadError`, `VrmLoadLimits`, `VrmLoadResult`, `VrmLoadException` | `Vrm/VrmLoadResult.cs` |
| `VrmLoader` (`Load`, `LoadOrThrow`, `IsVrmFile`) | `Vrm/VrmLoader.cs` |
| `IAvatarPose`, `IAvatarPoseDriver`, `IAvatarEventSink`, `IAvatarNodeAccess`, `IAvatarNodeSolver`, `AvatarAnchors`, `IAvatarDraw`, `IAvatarScene` | `Vrm/SceneContracts.cs` |
| `VrmScene` (implements `IAvatarScene`) | `Vrm/VrmScene.cs` |
| `VrmGpuScene` (GPU buffers + bind helpers) | `Vrm/VrmGpuScene.cs` |
| `VrmShaderSource.SkinningLibrary` (HLSL) | `Shaders/VrmShaderSource.cs` |
| `VrmLitPipeline` (built-in non-hologram pipeline, also the fallback) | `Vrm/VrmLitPipeline.cs` |
| `AvatarMaterialTag` (Other, Eye, Hair, Face, Body, Cloth) | `Model/AvatarMaterialTag.cs` |
| `AvatarFraming`, `AvatarModelKind`, `AvatarFrameContext`, `IAvatarRenderPipeline`, `AvatarRendererOptions` | `Contracts.cs` |
| `AvatarRenderer` (VRM mode added, clay glTF path unchanged) | `AvatarRenderer.cs` |
| Synthetic VRM builder for tests | `src/VAANI.Tests/Avatar/Vrm/SyntheticVrmBuilder.cs` |

Namespaces: `VAANI.Render` (Contracts, AvatarRenderer), `VAANI.Render.Vrm` (everything VRM), `VAANI.Render.Model`
(`AvatarMaterialTag`, reused `SkinnedVertex`, `NodeTransform`, `SkeletonNode`, `MorphTargetSet`).

### Loading
```csharp
VrmLoadResult r = VrmLoader.Load(string path, VrmLoadLimits? limits = null);   // never throws for file content
VrmModel m = VrmLoader.LoadOrThrow(path, limits);                               // throws VrmLoadException(Error, Reason)
VrmLoadResult r = VrmLoader.LoadBytes(byte[] glb, string sourceName, VrmLoadLimits? limits = null); // in-memory (tests)
bool VrmLoader.IsVrmFile(string path);   // GLB whose JSON has VRMC_vrm or VRM extension (cheap header + JSON read)
```
`VrmLoadError`: None, FileNotFound, FileTooLarge, NotGlb, Truncated, InvalidJson, NotVrm, UnsupportedVrmVersion,
LimitExceeded, CyclicNodeHierarchy, InvalidHumanoid, InvalidSkin, InvalidGeometry, InvalidExpression, InvalidSpringBone,
Malformed. `VrmLoadResult(Model, Error, Message)` with `Success`. Caps (`VrmLoadLimits` defaults): file 512 MB, JSON 64 MB,
JSON depth 128, nodes 8192, meshes 512, primitives 2048, skins 256, **joints per skin 1024** (palette is a StructuredBuffer,
so the VRoid 0.x model with 139 joints per skin loads), vertices 4 M, indices 12 M, morph targets per mesh 256, morph delta
memory 768 MB, materials 512, expressions 1024, spring joints 8192, colliders 2048. Counts are checked on the JSON BEFORE
SharpGLTF allocates, and again on the parsed data.

### Model (`VrmModel`, immutable)
`Spec`, `Meta`, `Humanoid` (`NodeOf(VrmHumanBone)` -1 when missing), `Expressions` (`ExpressionSet`), `LookAt`,
`SpringBones` (`VrmSpringBoneData`), `NodeConstraints`, `Nodes` (SkeletonNode, rest TRS, file space), `TopologicalOrder`
(DFS pre-order) + `SubtreeEnd`, `Meshes`, `Skins`, `Primitives` (each with `Tag`), `Materials`, `Counts`, `FileToScene`
(identity for 1.0, 180 deg about Y for 0.x), `RestBoundsMin/Max` (scene space), `Notes` (honest list of parsed-but-not-applied
items and the material tag table).

**Frames.** SCENE space: every model faces +Z (toward the default camera), +Y up, +X = the avatar's own LEFT. VRM 0.x files face
-Z; the scene turns them 180 deg about Y. Node local data stays in file space; all world matrices the scene exposes are scene
space.

**Meta / licence.** `VrmMeta`: Name, Version, Authors, CopyrightInformation, ContactInformation, References,
ThirdPartyLicenses, LicenseUrl, OtherLicenseUrl, OtherPermissionUrl, Vrm0LicenseName, AvatarPermission, CommercialUsage,
CreditNotation, Modification, AllowRedistribution (bool?), AllowExcessively*/Political/Antisocial (bool?),
AllowsCorporateCommercialUse (bool?, derived), LicenseName (derived, e.g. "VRM Public License 1.0"), LicenseUrlParameters
(decoded query parameters of OtherLicenseUrl: VRoid Hub writes the licence there), RawFields (exact stored strings), and
`Attribution` = "{Name} by {Authors}, {LicenseName}" -> "Seed-san by VirtualCast, Inc., VRM Public License 1.0".
Unicode (Japanese titles/authors) is kept byte-exact (UTF-8 JSON).

**Expressions.** `ExpressionSet`: `Count`, indexer, `All`, `IndexOf(ExpressionPreset)`, `IndexOf(string)`, `Has(...)`,
`HasEffect(preset)` (present AND has a non-zero morph bind), `MissingPresets`, `CustomNames`, static `NameOf(preset)` /
`PresetFromName(name)`. Index order: presets in enum order, then custom in file order. VRM 0.x mapping: a/i/u/e/o ->
aa/ih/ou/ee/oh, joy -> happy, angry, sorrow -> sad, fun -> relaxed, blink, blink_l -> blinkLeft, blink_r -> blinkRight,
lookup/lookdown/lookleft/lookright, neutral; 0.x "unknown" groups become custom expressions under their group name. 0.x has no
"surprised": `Has(ExpressionPreset.Surprised)` is false and it appears in `MissingPresets` (face engine must use a bone/other
fallback and report the gap). `VrmExpression(Name, Preset?, IsBinary, OverrideBlink, OverrideLookAt, OverrideMouth,
MorphTargetBinds, MaterialColorBindCount, TextureTransformBindCount)`; binds `MorphTargetBind(MeshIndex, TargetIndex,
Weight 0..1)` (0.x weights / 100). Material colour / texture-transform binds are counted, NOT applied (hologram ignores
textures); listed in `Notes`.

**Expression evaluation (scene, per frame).** raw weight (pose) -> isBinary (w > 0.5 ? 1 : 0) -> override factors: for each
group (mouth = aa ih ou ee oh; blink = blink blinkLeft blinkRight; lookAt = lookUp lookDown lookLeft lookRight), over every
expression NOT in that group with effective weight w > 0: rate = 1 for Block, w for Blend; the group's weights are multiplied
by (1 - max rate) (UniVRM semantics). Then morph weight[mesh][target] = clamp(sum(w * bind.Weight), 0, 1).
lookAt type Expression: gaze yaw/pitch is converted to lookLeft/Right/Up/Down weights (range maps) and ADDED to the pose
weights of those expressions (before override rules).

**Spring bones / constraints (data for AV-c).** `VrmSpringBoneData(Colliders, ColliderGroups, Springs, Source)`.
`VrmCollider(Node, Shape Sphere|Capsule, Offset, Radius, Tail)` (node-local metres). `VrmColliderGroup(Name, Colliders)`.
`VrmSpring(Name, Joints, ColliderGroups, Center (node or -1), VirtualTailLength)`; `VrmSpringJoint(Node, HitRadius,
Stiffness, GravityPower, GravityDir (SCENE space), DragForce)`. Invariant: Joints[n] is an ancestor of Joints[n+1]. VRM 1.0:
the last joint is the tail only. VRM 0.x: bone-group trees are split into ancestor-ordered chains; leaf chains have
`VirtualTailLength` 0.07 (the last joint is simulated with a virtual tail along parent->joint). See
`VrmSpringBoneData.Vrm0ConversionNote` for the 0.x axis conversion. `VrmNodeConstraint(Node, Kind Roll|Aim|Rotation, Source,
Weight, RollAxis?, AimAxis?)`. AV-a does NOT apply springs or constraints; AV-c's solvers do, through `IAvatarNodeSolver`.

### Pose (written by AV-b's face engine)
```csharp
public interface IAvatarPose {
  ExpressionSet Expressions { get; }
  void SetExpressionWeight(int expressionIndex, float weight);          // clamp 0..1, NaN throws
  bool SetExpressionWeight(ExpressionPreset preset, float weight);      // false = model lacks it
  bool SetExpressionWeight(string name, float weight);
  float GetExpressionWeight(int expressionIndex);
  void ClearExpressions();
  bool HasBone(VrmHumanBone bone);
  bool SetBoneRotationOffset(VrmHumanBone bone, Quaternion offset);     // avatar axes, see below; false = no bone
  Quaternion GetBoneRotationOffset(VrmHumanBone bone);
  void ClearBoneOffsets();
  float GazeYawDegrees { get; set; }    // > 0 = avatar looks to ITS left (viewer's right); clamp +-90
  float GazePitchDegrees { get; set; }  // > 0 = up
  Vector3 RootOffset { get; set; }      // metres, avatar axes (breathing bob / sway)
  void Reset();
}
```
Bone offset O is in AVATAR axes (+Z forward, +Y up, +X the avatar's left): local' = restLocal * (P O P^-1), P = parent REST
world rotation; i.e. "rotate the bone by O around avatar axes at rest", carried along by parent motion. Head pitch down 5 deg =
`Quaternion.CreateFromAxisAngle(Vector3.UnitX, 5f * MathF.PI / 180f)`; head turn to the avatar's left = rotation about +Y
(positive angle); tilt = rotation about +Z. Gaze: lookAt type **Bone** (the VRoid 0.x model) rotates leftEye/rightEye bones by
the range-mapped yaw/pitch (yaw > 0: left eye uses HorizontalOuter, right eye HorizontalInner, mirrored for yaw < 0); type
**Expression** (Seed-san) drives lookLeft/Right/Up/Down. AV-b may ALSO set `SetBoneRotationOffset(LeftEye/RightEye, ...)`
directly; gaze rotation is applied on top of the eye offset. Pose drivers implement
`IAvatarPoseDriver.Drive(double dt, IAvatarPose pose)`; if they also implement `IAvatarEventSink`
(OnPresence/OnEmotion/OnViseme/OnHaltLipSync/OnLookAt) `AvatarRenderer` forwards its controller calls to them.

### Scene
```csharp
public sealed class VrmScene : IAvatarScene {
  public VrmScene(VrmModel model);
  VrmModel Model; IAvatarPose Pose; double TimeSeconds; long FrameIndex;
  IReadOnlyList<IAvatarDraw> Draws; AvatarAnchors Anchors; IAvatarNodeAccess Nodes;
  ReadOnlySpan<float> EffectiveExpressionWeights;
  void AddPoseDriver(IAvatarPoseDriver); bool RemovePoseDriver(...);
  void AddNodeSolver(IAvatarNodeSolver); bool RemoveNodeSolver(...);
  void Update(double deltaSeconds);  // clamps to 0.25 s; NaN/negative throws
}
```
Update order: pose drivers -> expression evaluation -> bone offsets + bone gaze + RootOffset -> world matrices (scene space)
-> node solvers in registration order -> palettes. Zero allocations per frame (tested over 600 frames).
`IAvatarDraw`: Index, Primitive, Tag (AvatarMaterialTag), Material, SkinIndex, `ReadOnlySpan<Matrix4x4> Palette`,
`ReadOnlySpan<float> MorphWeights`. `AvatarAnchors` (scene space, rest): BoundsMin/Max, Hips, Neck, Head, LeftEye, RightEye,
LookAtOrigin, HeadTopY, FeetY, MouthCenter (null = not available, never guessed).

`IAvatarNodeAccess` (for AV-c solvers; scene-space, row-vector world = local * parentWorld): NodeCount, ParentOf, GetLocal,
GetRestLocal, SetLocalRotation, GetWorld, GetRestWorld, UpdateWorld(node) (recomputes the subtree), TimeSeconds.
`IAvatarNodeSolver`: Name, Solve(dt, nodes), Reset(nodes).

### GPU side (for AV-c's hologram passes)
```csharp
public sealed class VrmGpuScene : IDisposable {
  public static VrmGpuScene Create(D3DDevice device, IAvatarScene scene);
  public int DrawCount { get; }
  public uint IndexCount(int drawIndex);
  public void UploadFrame();            // once per frame after scene.Update: palettes (StructuredBuffer) + active morph lists
  public void BindDraw(int drawIndex);  // IA (VB, IB R32_UInt, triangle list) + VS t0..t2 + VS b3; nothing else
  public void Draw(int drawIndex);      // DrawIndexed(IndexCount)
  public ID3D11InputLayout CreateInputLayout(byte[] vertexShaderBytecode); // tracked on device.Resources; caller releases
}
```
HLSL: prepend `VrmShaderSource.SkinningLibrary` to your shader. It declares (VS-only, reserved registers):
`StructuredBuffer<float4x4> VrmPalette : register(t0)` (row_major), `StructuredBuffer<float3> VrmMorphPositionDeltas : t1`,
`StructuredBuffer<float3> VrmMorphNormalDeltas : t2`, `cbuffer VrmMorphConstants : register(b3)` (active morph list), the
input struct `VrmVertexInput` (POSITION, NORMAL, TEXCOORD0, BLENDINDICES, BLENDWEIGHT, SV_VertexID) and
`VrmSkinnedVertex VrmSkinVertex(VrmVertexInput input)` returning `Position` (scene space), `Normal` (scene space, not
normalised), `BindPosition` (file bind space, un-morphed: stable for object-space patterns) and `TexCoord`. Registers b0,
b1, b2, b4+, t3+ and all PS registers are free for the pipeline. Morph choice: GPU dense deltas + per-draw ACTIVE list
(only non-zero weights are looped). Measured (WARP/CPU, this machine): VrmScene.Update 0.011 ms (Seed-san) / 0.013 ms
(VRoid) per frame; a CPU-morph path would cost 0.67 ms (Seed-san, 6,142 morphed vertices) / 0.18 ms (VRoid) before any
dynamic-buffer upload, so GPU dense deltas + active list was chosen. The loader compacts each primitive to the vertices its
triangles reference (VRoid: 791,138 shared-accessor copies -> 25,152 vertices).

**Stance.** `VrmScene.SetRelaxedArms(degrees)` / `SetBaseBoneRotation(bone, q)`: static base rotations applied before the pose
offsets (drivers never see/reset them). `AvatarRendererOptions.RelaxedArmsDegrees` (default 70; 0 = T-pose). VRM rest poses
are T-poses, so without this the arms stick out sideways. Seed-san's robot arm follows the arms only through its 23 rotation
constraints (AV-c's constraint solver); without that solver it stays in T-pose position.

### Renderer (AV-d hosts this; existing shell code keeps working)
`new AvatarRenderer(DevicePreference)` (unchanged) or `new AvatarRenderer(AvatarRendererOptions)`. `Initialize(path, w, h)`
detects VRM (`VrmLoader.IsVrmFile`) -> VRM mode, else the clay glTF path. VRM mode adds: `ModelKind`, `VrmModel`
(`VrmModel?`), `Scene` (`IAvatarScene?`), `PoseDriver`, `Pipeline`, `Framing { get; set; }` (FullBody / Bust),
`VrmLoadFailure` (typed error of the last failed VRM load: Initialize throws `VrmLoadException` with the error).
`Capabilities.Label` in VRM mode names spec, name, expressions, lookAt type, spring count and whether a face driver /
solvers are attached (honest: "face not animated" when no driver). Clay-only members (`Binding`, `Model`, `Animator`,
`CurrentMorphWeights`, ...) throw `InvalidOperationException` in VRM mode. `IAvatarRenderPipeline.Render(in
AvatarFrameContext)`; context = Device, Target, Scene, Gpu, View, Projection, CameraPosition, Framing, Presence,
TimeSeconds, DeltaSeconds. Pipeline factory `Func<D3DDevice, IAvatarRenderPipeline>`; null -> `VrmLitPipeline`.

### Test builder (shared)
`VAANI.Tests.Avatar.Vrm.SyntheticVrmBuilder` (internal to VAANI.Tests) writes a tiny VRM 1.0 or 0.x GLB in memory/temp:
hips/spine/chest/neck/head/eyes/arms bones, a skinned face mesh with morph targets bound to aa/ih/ou/ee/oh/blink/happy/...,
a body mesh (second skin), a 3-joint hair spring chain with a sphere collider, meta with licence fields. Options let a test
corrupt it (truncate, bad JSON, huge counts, cyclic nodes, NaN weights). See the file's XML docs.

## Face / emotion / voice (AV-b)

All symbols exist in source (check XML docs). Conventions of the face engine: angles in DEGREES; yaw + = toward the VIEWER's right
(= the avatar's left, same as `IAvatarPose.GazeYawDegrees`), pitch + = up, roll + = tilt to the viewer's right.

### Emotion (Brain, `src/VAANI.Brain/Conversation/Emotion.cs`, namespace `VAANI.Brain.Conversation`)
- `enum AvatarEmotion { Neutral, Warm, Happy, Amused, Curious, Thinking, Concerned, Apologetic, Serious, Surprised }` (Neutral = 0 =
  default). Brain-side twin of `VAANI.Render.Face.FaceEmotion` (same names, same order; a test pins it). The old 7-value
  `VAANI.Avatar.AvatarEmotion` is a different enum, kept for the legacy controller; `FaceDriver.OnEmotion` maps it.
- `EmotionWire.Names/Name/TryParse/Parse` (planner JSON `"emotion"`: lower-case; unknown/empty -> Neutral). `"emotion_intensity"` 0..1 (clamped).
- `ConversationPlanPacket.Emotion` (`AvatarEmotion?`) + `EmotionIntensity` (`double?`): what the model proposed (null = nothing).
- `TurnResult.Emotion` + `TurnResult.EmotionIntensity` (init props, default Neutral/0): the emotion AFTER `EmotionPolicy` (always set by
  `ConversationEngine.TurnAsync`; also on `LateControl` results).
- `TurnView.FaceEmotion` (`EmotionDecision(Emotion, Intensity, ClampReason)`): computed property = the turn's emotion re-constrained with what
  only the executor knows (`ActFailure` -> never cheerful, `NeedsConfirmation` -> serious/concerned). Use THIS in the shell.
- `AvatarEvent.Emotion` / `.EmotionIntensity` / `.VisemeData` (init props, `VAANI.Wiring`): `VaaniRuntime` raises
  `AvatarEvent(Presence, null, 0) { Emotion, EmotionIntensity }` at turn completion BEFORE the reply is spoken (anticipation: the face
  onset takes 120-200 ms, the first word comes after synthesis). `VisemeData = true|false` is raised at the start of every utterance:
  true = real visemes follow, false = envelope only -> call `FaceDriver.BeginUtterance(bool)`.
- `EmotionPolicy.Constrain(AvatarEmotion? proposed, double? intensity, EmotionSituation, string? replyText, TurnKind)` /
  `Resolve(TurnResult, actFailure, needsConfirmation)` / `SituationOf` / `ScanText`. Rules: refusal, error, kill-switch/stop
  acknowledgement, low confidence, permission denied, failed action, sensitive step, bad news -> only apologetic / serious / concerned /
  neutral (stop acknowledgement: serious / neutral only); a text scan (EN, HI Devanagari, Hinglish Roman) can only RESTRICT, never add an
  emotion; intensity <= 0.85 (<= 0.6 when restricted). Model gave none -> Reply warm 0.30, Remember warm 0.25, Act/Work neutral 0.20.
- Planner prompt (`ConversationPrompt`) teaches the fields with EN, Hindi and Hinglish examples; the validator reads them (optional).
- Setting for AV-d settings page: none for emotion. Lip-sync latency: `avatar.lipsync.latencyMs` (`VaaniRuntimeFactory.LipSyncLatencySettingKey`),
  -125..+45 ms, default 0, positive = mouth later; applied to the speaker in `BuildVoice` (needs a restart to change, or set
  `WindowsVoiceOutput.LatencyCompensationMs` live) and settable live on `FaceDriver.LatencyCompensationMs` (engine-side shift).

### Visemes / voice (Native, `src/VAANI.Native/Tts`, namespace `VAANI.Native.Tts`)
- `SapiVisemeSpeaker : ISpeechSynthEngine, ILipSyncLatency`: SAPI 5 `SpVoice` COM on category `Speech_OneCore` (kind OneCore) or the classic
  `Speech\Voices` (kind Sapi); synthesises to an `SpMemoryStream` (22 kHz 16-bit mono), returns WAV + viseme events; the existing player and
  `TimingScheduler` release them by playback position. `SynthesizeTimelineAsync` returns `Result(Wav, VisemeTimeline, VoiceDescription)`.
  Cancel = `SVSFPurgeBeforeSpeak`. `LatencyCompensationMs` -125..+45 (default 0, positive = later). On SAPI failure the wrapped fallback engine is
  used and `SynthOutput.LipSync = ApproximateEnvelope` with a `LipSyncNote` (never presented as real).
- Types: `VisemeEvent(Id 0..21, OffsetSeconds, DurationSeconds, NextId)`, `VisemeTimeline(Events, AudioSeconds, VoiceDescription)`,
  `LipSyncSource { Visemes, ApproximateEnvelope }`, `TtsTimingKind.Viseme` (TtsTimingEvent: Label `"v21"`, Weight 1, TimeSeconds = start in audio),
  `SynthOutput.LipSync/LipSyncNote`, `WindowsVoiceOutput.LastLipSync`, `.UtteranceStarting` (event), `.LatencyCompensationMs`.
  `WindowsVoiceOutput()` now defaults to `SapiVisemeSpeaker(OneCore, fallback OneCoreEngine)` + `SapiVisemeSpeaker(Sapi, fallback SapiEngine)`.
  Consequence: SAPI-path utterances carry visemes + the loudness envelope but NO word/sentence boundary events (SAPI word events are unreliable for Hindi).
- Wiring: `IVoiceOutputWithVisemes.UtteranceStarting (bool hasVisemes)` (default-implemented, no-op); `WindowsVoiceOutputWithVisemes.Viseme` now
  raises `VisemeFrame("v21", 1, offsetSeconds)` for real visemes (was never raised). `VoiceConversationLoop` and the typed-reply path in `VaaniRuntime`
  forward them as `AvatarEvent.Viseme` / `.VisemeData`; the shell bridge (`RuntimeAvatarBridge`) already pushes `AvatarEvent.Viseme` to
  `IVisemeSink.PushViseme(visemeId, weight, timestampSeconds)` with `visemeId = "v0".."v21"` -> `FaceDriver.PushVisemeId(id, weight)`.
  `HaltLipSync` (stop / barge-in / speech end) -> `FaceDriver.HaltLipSync()`.

### Face engine (Render, `src/VAANI.Render/Face`, namespace `VAANI.Render.Face`)
```csharp
public sealed class FaceEngine {                          // pure, deterministic, thread-safe inputs, zero allocations in Update
  FaceEngine(IFaceClock? clock = null, int seed = 1);
  void BindModel(FaceModelCaps caps); IReadOnlyList<FaceCapabilityGap> Gaps; FaceModelCaps Caps;
  void SetEmotion(FaceEmotion e, double intensity01);     // capped 0.85; onset 120-200 ms, decay 300-500 ms; call >= 150 ms before the first word
  void SetPresence(FacePresence p);                       // Idle Listening Thinking Speaking Error Stopped
  void BeginUtterance(bool hasVisemeData); void EndUtterance();
  void PushViseme(int sapiId, double durationSeconds);    // starts now; ScheduleViseme(id, startSeconds, dur) = explicit start on the engine clock
  void SetEnvelope(float level); void HaltLipSync();
  void SetGazeTarget(double yawDeg, double pitchDeg); void ClearGazeTarget();
  void NotifyUserPhraseEnd(); void NotifySentenceEnd();   // nod (listening only) / soft blink
  double LatencyCompensationMs { get; set; }              // -125..+45, default 0
  void Update(); void Update(double dt);                  // clock-driven / explicit; hitches are sub-stepped
  FaceOutput Output { get; }                              // one reused instance
}
public sealed class FaceOutput { float[] Weights; float this[FaceExpression]; float HeadPitch/Yaw/Roll, NeckPitch/Yaw/Roll, ChestPitch/Roll,
  SpineRoll, LeftEyeYaw/Pitch, RightEyeYaw/Pitch, RootOffsetX/Y; LipSyncStatus LipSync; string LipSyncLabel; bool Blinking; int CurrentViseme; }
```
`FaceExpression` = Aa Ih Ou Ee Oh Blink BlinkLeft BlinkRight Happy Angry Sad Surprised Relaxed Neutral LookUp LookDown LookLeft LookRight.
`FaceModelCaps.FromNames(names, FaceGazeMode)` (VRM 1.0 and 0.x names), `.All()`, `.None()`, `.Gaps()`.
`LipSyncLabel` is `"lip-sync: visemes"`, `"lip-sync: approximate (no viseme data)"` or `"lip-sync: idle"` (use in the diagnostics line).
Viseme mapping SAPI-22 -> aa/ih/ou/ee/oh: `FaceVisemes.Weight(id, channel, progress)` (research table; diphthongs 9/10/11 blend A to B; 21 = hard closure).

**Adapter for the scene (`FaceDriver`, `IAvatarPoseDriver` + `IAvatarEventSink`)**: `scene.AddPoseDriver(driver)`; `driver.Bind(vrmModel)` after
load (also lazy on the first Drive; lookAt type taken from the model). Typed inputs for the shell: `SetEmotion(FaceEmotion, intensity)`,
`SetPresence(FacePresence)`, `BeginUtterance(bool)`, `PushVisemeId(string "v21"|"envelope", weight)`, `PushEnvelope`, `HaltLipSync`, `NotifyUserPhraseEnd`,
`NotifySentenceEnd`, `LatencyCompensationMs`, `Gaps`, `DiagnosticsLine`. Mapping from the Brain enum: by NAME (`Enum.Parse<FaceEmotion>(brain.ToString())`).
It writes expression weights (only for presets the model has an effect for), head/neck/chest/spine bone offsets, RootOffset, and `pose.GazeYaw/PitchDegrees`
(never lookUp/Down/Left/Right weights: the scene converts gaze for bone-type lookAt (VRoid) and expression-type lookAt (Seed-san) alike).

**Capability gaps (never faked)**: VRoid 0.x has no `surprised` -> curious / surprised / the listening brow raise (0.08) become a small head lift + tilt only, and
`Gaps` lists `emotion curious / surprised, listening brow raise: 'surprised' missing -> head lift and tilt only (no brow raise)`. Same rule for any missing
preset (happy, sad, angry, relaxed, blink, vowels, look* when the gaze path is expression-type).

### Measured SAPI viseme data (this machine, Speech_OneCore, memory stream, `Avatar/Voice` tests)
Run 2026-12-13 through `SapiVisemeSpeaker.SynthesizeTimelineAsync` (memory stream only, nothing played; the `Avatar/Voice` tests print these lines).
Text: EN "Hello, my name is Vaani. I am happy to help you today." / Hinglish (Roman) "Namaste, mera naam Vaani hai. Main aaj aapki madad karke khush hoon." /
Hindi (real Devanagari) "नमस्ते, मेरा नाम वाणी है। मैं आज आपकी मदद करके खुश हूँ।".

| Voice | EN visemes / closures(v21) / audio | Hinglish | Hindi (Devanagari) |
|---|---|---|---|
| Hemant (hi-IN) | 43 / 6 / 5.84 s | 57 / 6 / 7.16 s | 52 / 6 / 6.27 s |
| Kalpana (hi-IN) | 43 / 6 / 5.67 s | 57 / 6 / 7.35 s | 52 / 6 / 6.36 s |
| David (en-US) | 44 / 5 / 5.14 s | 59 / 6 / 6.59 s | not used (English voices never get Devanagari) |
| Mark (en-US) | 44 / 5 / 4.44 s | not run | - |
| Zira (en-US) | 44 / 5 / 4.76 s | not run | - |

All five voices give viseme events; ids used: EN {0,1,2,4,6,7,8,12,14,15,19,20,21}, Hinglish/Hindi {0,1,2,4,6,7,12,13,15,16,19,20,21}. Event durations 45-400 ms, closures
(v21) 55-110 ms (a 35 ms closure still closes: tested), offsets never go backwards, last viseme starts inside the audio.

**Hindi viseme-21 finding (resolved).** The research note saw v21 first for "नमस्ते" and 84 visemes for the Hindi sentence. That probe's source text was mojibake
(UTF-8 bytes read as Latin-1), so those Hindi numbers were measured on garbled text. With correct Devanagari: the sentence gives 52 visemes (not 84), and
"नमस्ते" starts `v0 v19(n) v1 v21(m) v1 v15 ...`, i.e. /n/ is viseme 19 and only the bilabial /m/ is 21, same as the English table. Measured per word list (both Hindi voices):
labial words "बाबा मामा पापा बम पम" -> 10 closures (v21), dental words "ताता दादा नाना तन दन" -> 0 closures (they give v19 and v0). So closures can be trusted on Hindi text;
no remapping is needed. (Hindi voices emit v0 for some dental/silence phones: the mouth simply rests, which is correct.)

## Hologram / physics / camera (AV-c)

All symbols exist in source (XML docs there). Namespaces `VAANI.Render.Hologram`, `VAANI.Render.Physics`.

### Wiring (what AV-d uses)
```csharp
var control = new HologramControl();                       // thread-safe, shared by shell + pipeline + spring solver
var options = new AvatarRendererOptions {
    PipelineFactory  = device => new HologramPipeline(device, control),        // IAvatarRenderPipeline
    NodeSolverFactory = scene => HologramPipeline.CreateNodeSolvers(scene, control), // constraints, then springs
    PoseDriverFactory = ... (AV-b FaceDriver) };
```
`HologramControl`: `Settings` (`HologramSettings(Quality Low|Medium|High, ReduceMotion)`), `MoodOverride` (`HologramMood?`),
`EmergencyStopped` (bool convenience for MoodOverride = Stopped), `SpeechEnvelope` (0..1, NaN -> 0), `Framing` (`CameraFraming?`,
null = follow `AvatarRenderer.Framing`), `Still`, `ReduceMotion`, `ResolveMood(AvatarPresenceState)` (Idle/Interrupted -> Idle,
Listening, Thinking, Speaking; override wins).
`HologramMood { Idle, Listening, Thinking, Speaking, Error, Stopped }`: idle blue; listening brighter cyan; thinking slow violet
pulse (2.4 s); speaking warm accent pulses with the envelope; error amber; Stopped (E-STOP / kill switch) dim red AND still:
no flicker/glitch, rain frozen, no camera drift, spring bones frozen (wind off) - the frame is pixel-identical over time (tested).
`HologramPipeline`: `Name`, `Control`, `Renderer` (`HologramRenderer?`, after the first frame), `Diagnostics` (honest line: draw
counts per part tag, eye-glow source, missing eye/hair meshes) - put it in the avatar diagnostics/tooltip, not on screen.
It uses its OWN camera (`HologramCamera`) from `IAvatarScene.Anchors` (feet -> top of hair, centred on the hips; props such as
Seed-san's robot arm do not shrink the figure), not the context's default matrices. Output: composited OPAQUE (alpha 255) into
`AvatarFrameContext.Target` - the hologram owns its dark background (rain + floor), so composite it as an opaque image.

### Renderer (standalone use, tests, any skinned GpuMesh)
```csharp
public sealed class HologramRenderer : IDisposable {
  public const int MaxMorphTargets = 128;
  public static HologramRenderer Create(D3DDevice device, int width, int height, HologramSettings? settings = null); // HologramException on failure
  HologramCamera Camera; int Width, Height, SampleCount; HologramSettings Settings {get; set;}   // Settings can change between frames
  void Resize(int w, int h);
  void BeginFrame(double timeSeconds, HologramMood mood, float envelope);
  void SubmitAvatarDraw(GpuMesh mesh, ReadOnlySpan<Matrix4x4> palette, ReadOnlySpan<float> morphWeights, HologramPartTag tag); // palette: StructuredBuffer, any length
  void SubmitExternal(IHologramExternalGeometry geometry);   // e.g. the VRM GPU scene (HologramPipeline does this)
  void SetEyes(Vector3 leftWorld, Vector3 rightWorld, float size, float openness);  // fallback eye glow billboards
  void EndFrame(); void EndFrame(ID3D11RenderTargetView? outputRtv);                    // null -> OutputTexture
  void ReadbackBgra(Span<byte> dst); byte[] ReadbackBgra(); void SavePng(string path);  // offscreen render-to-PNG entry
  ID3D11Texture2D OutputTexture; HologramTint LastTint; HologramFrameStats LastStats; void WaitForGpu();
}
HologramPng.Write(string path, ReadOnlySpan<byte> bgra, int w, int h);   // PNG writer for --selftest / look review
```
`HologramPartTag { Body, Face, Hair, Eye, Cloth, Other }`. Mapping from `AvatarMaterialTag`: Eye->Eye except materials named
*white*/*sclera* (eye whites: faint, so iris/gaze/lids stay readable), Hair->Hair, Face->Face, Body->Body, Cloth and Other->Cloth
(robot parts / props render like a bodysuit so the figure stays one silhouette). Pure helpers: `HologramStateTints.Evaluate(mood,
time, envelope, reduceMotion)` -> `HologramTint`, `GlyphAtlas.Build()` (16 glyphs 0-9 A-F from a built-in 5x7 font, no files).

### Camera
`HologramCamera`: `Framing` (`CameraFraming.FullBody` portrait: feet + floor glow to the top of the hair, camera a little above
looking slightly down; `Bust`: head and shoulders, head >= ~55 % of the frame height so the mouth reads in a 512 px crop),
`SetSubject(bodyMin, bodyMax, headMin, headMax)`, `SetViewport`, `Update(time, reduceMotion, still)` (slow drift ~1 % of the frame,
off for reduce motion / still), `View`, `Projection`, `ViewProjection`, `Position`, `ProjectHeadRect(w, h)`.

### Frame (passes, D3D11, hardware + WARP)
HDR R16G16B16A16 scene (4x MSAA on High when supported): (1) code rain = one instanced draw of 48/96/150 columns, 3 depth layers with
parallax from the camera drift, binary-heavy glyphs, bright heads with fading trails; (2) mirrored avatar reflection (depth pre-pass +
translucent pass with the reflection matrix, faded by depth below the floor; Medium/High); (3) floor glow disk; (4) avatar depth pre-pass
then the hologram pass (premultiplied over): fresnel rim, height gradient fill cyan-blue -> blue/violet (bind-space height), object-space
tri-planar glyph pattern + circuit traces + sparkles (bind position: sticks to the body, never swims), scanlines, flicker, rare glitch band,
hair violet strand streaks, emissive eye meshes; (5) eye billboards only when the model has no Eye-tagged mesh; (6) bloom (bright pass,
3/4/5-level downsample, tent upsample) + filmic composite into the target. HLSL is compiled at startup (`HologramShaderSource`; the VRM
vertex shader = `VrmShaderSource.SkinningLibrary` + the hologram source, VS t0..t2/b3 left to the library; hologram uses b0-b2, PS t2/t4/t5).
No model textures are read.

### Physics
```csharp
public sealed class SpringBoneSystem {      // pure C#, VRMC_springBone 1.0 verlet (spec reference update), deterministic, 0 alloc
  SpringBoneSystem(ReadOnlySpan<int> parents, ReadOnlySpan<NodeTransform> restLocal, SpringBoneSetup setup, Matrix4x4? rootTransform = null);
  int Update(double dt, Span<NodeTransform> localPose, ReadOnlySpan<Matrix4x4> animatedWorld); // writes spring joint rotations
  SpringWind Wind; float WindScale; bool Frozen; void Reset(); int SegmentCount, ChainCount, ColliderCount, ResetCount; long StepCount; double DroppedSeconds;
}
SpringBoneSetup(SpringChainSpec[] Chains, SpringColliderSpec[] Colliders, SpringColliderGroupSpec[] ColliderGroups)  // + ChainsFromVrm0BoneGroup(...)
SpringChainSpec(Name, SpringJointSpec[] Joints, int[] ColliderGroups, int CenterNode = -1, bool SimulateLastJoint = false)
SpringJointSpec(Node, HitRadius, Stiffness, GravityPower, GravityDir, DragForce); SpringColliderSpec(Node, Sphere|Capsule, Offset, Radius, Tail)
public sealed class NodeConstraintSolver { NodeConstraintSolver(parents, restLocal, IReadOnlyList<NodeConstraintSpec>, Matrix4x4? root = null); void Apply(Span<NodeTransform> local); }
NodeConstraintSpec(Destination, Rotation|Roll|Aim, Source, Weight, RollAxis, AimAxis)   // VRMC_node_constraint 1.0 formulas, dependency-ordered, cycles rejected
VrmSpringBoneNodeSolver(VrmModel, IAvatarNodeAccess, IHologramMotionSource? motion)  : IAvatarNodeSolver  // LastSolveMilliseconds, Simulation, Setup
VrmNodeConstraintNodeSolver(VrmModel, IAvatarNodeAccess) : IAvatarNodeSolver           // rotation / roll / aim all APPLIED
```
Fixed 60 Hz sub-steps, at most 4 per update: a 1 s hitch integrates 4 steps and drops the rest (`DroppedSeconds`), no explosion, no NaN
(non-finite results reset that joint to rest and count in `ResetCount`; 0 in every test and on both dev models); a head that jumps > 1 m in
one step (teleport) resets its history; history kept in the chain's center space. Collider push-out (sphere + capsule) then length
constraint, as the spec's reference update (a few mm of re-entry after the length constraint is inherent to that algorithm). VRM 0.x:
`VirtualTailLength > 0` from the loader => `SimulateLastJoint` (leaf joints with a 7 cm virtual tail, UniVRM 0.x). Default wind:
`SpringWind.HologramBreeze` (soft side breeze with slow gusts; x0.35 for reduce motion; 0 and frozen for E-STOP).
Not implemented (reported, not faked): VRMC_springBone_extended_collider (inside / plane colliders) - the loader does not pass them.

### Measured (2026-12-13, 360x640 presence size, High = 4x MSAA)
| Model | RTX 5060 Ti: frame incl. scene update + physics + GPU sync | WARP: same | spring solve |
|---|---|---|---|
| Seed-san (VRM 1.0, 21 draws, 17 spring segments, 23 constraints) | 0.51 ms (Low 0.42) | 30.0 ms (Low 15.5) | 0.02 ms |
| VRoid 0.x (65 draws, 60 spring segments, 28 colliders) | 0.71 ms (Low 0.63) | 17.6 ms (Low 15.8) | 0.26 ms |
Intel iGPU (what `DevicePreference.Hardware` currently picks on this machine): 1.1-1.2 ms. 0 bytes allocated over 600 update+render frames
(both models, through AvatarRenderer).

## Shell port additions (AV-d)

All in `src/VAANI.Shell` (namespaces `VAANI.Shell.Ports`, `.Presence`, `.ViewModels`, `.Startup`). Additive; old implementers keep compiling.
- `IVisemeSink` (+ default-implemented members): `PushEmotion(VAANI.Brain.Conversation.AvatarEmotion, double intensity)`, `SetVisemeData(bool available)`.
  `RuntimeAvatarBridge` forwards `AvatarEvent.Emotion/EmotionIntensity/VisemeData` to them (before the viseme/envelope of the same event);
  `RenderedVisemeSink` -> `RenderedAvatarSurface.PushEmotion` (Brain enum -> `FaceEmotion` by name, held 6 s when not speaking, then neutral) and `SetVisemeData` (-> `FaceDriver.BeginUtterance`).
  Visemes "v0".."v21" -> `FaceDriver.PushVisemeId`; envelope -> `FaceDriver.PushEnvelope` + `HologramControl.SpeechEnvelope`; halt -> `HaltLipSyncImmediate` + `EndUtterance`.
- `IAvatarHostPort.ModelControl` (default null) -> `IAvatarModelControl { AvatarModelInfo Current; event InfoChanged; ApplyModelPath(string); ApplyOptions(AvatarOptions) }`,
  implemented by `RenderedAvatarSurface`. `AvatarModelInfo(Kind ClayBust|Vrm, Name, Licence, Attribution, Path, Failure, ExpressionGaps, VisemeLipSync, Device)` + Authors, LicenceUrl, SpecLabel, LipSyncUnknown.
  `AvatarOptions(ModelPath, LipSyncLatencyMs -125..+45, Quality Low|Medium|High, ReduceMotion)`; keys `avatar.model.path`, `avatar.lipsync.latencyMs`, `avatar.hologram.quality`, `avatar.reduceMotion` (`SettingKeys`; `SettingsDetails.Avatar`).
- Surface wiring: `AvatarRenderer(AvatarRendererOptions{ PipelineFactory = HologramPipeline, NodeSolverFactory = HologramPipeline.CreateNodeSolvers, PoseDriverFactory = FaceDriver + Bind(scene.Model) })`.
  Model: explicit ctor path, else `AvatarModelDiscovery.Resolve(avatar.model.path, %LOCALAPPDATA%\Vaani\avatar)`, else clay bust (a failed VRM = typed reason in `Current.Failure`, clay shown).
  Framing: FullBody (portrait 9:16 render) when the control is >= 260 DIP tall, else Bust; `RenderedAvatarSurface.Framing` pins it. Quality/reduce-motion -> `HologramControl.Settings` (reduce motion also when Windows animations are off); E-STOP -> `HologramControl.EmergencyStopped` + `FacePresence.Stopped`.
  Live lip-sync timing: `FaceDriver.LatencyCompensationMs` is set live from Settings. The speaker side (`WindowsVoiceOutput.LatencyCompensationMs`) is read from the setting by the runtime factory at start (restart needed) - AV-b noted it can be set live; the shell has no handle on the voice output, so it is not wired (see Conflicts / requests).
- Attribution rule (`AvatarInfoFactory.AttributionFor`): VRM 1.0 creditNotation == "required"; VRM 0.x `credit=` parameter of the licence URL (VRoid Hub) unnecessary -> none; without it CC0 -> none, anything else credited.
- Selftest: `--selftest <png> --fake-runtime --avatar-sequence <dir> [--avatar-model <vrm>]...` (`AvatarSequenceSelfTest` in `Startup`, minimal hook in `App.xaml.cs` RunSelfTestAsync). Contact sheet is composed by a software compositor (`ContactSheetRaster`, no WPF RenderTargetBitmap).

## csproj requests
(append: `<agent>: <project> needs <reference>`)

## Conflicts / requests
(append-only)
- AV-d -> AV-c (look, from the selftest PNGs, Seed-san and VRoid): (1) the emissive eye discs saturate to flat white, so eyelid / brow shape and gaze are unreadable (thinking gaze up-left, concerned, listening look identical); consider glow only on the iris area with the lids still occluding it. (2) With the head lowered (apologetic) the eye glow shows THROUGH the fringe hair as large white wedges (not depth-occluded by hair). (3) Mouth reads well at bust framing (aa / oh open, ih / ee thin, ou small) but ih vs ee are hard to tell apart at full body. (4) Hardware adapter chosen was "Intel(R) Graphics" not the RTX 5060 Ti (device selection is AV-a's Device code; reported, not changed).
- AV-d -> AV-b / lead: WindowsVoiceOutput.LatencyCompensationMs cannot be set live from the shell (no handle); needs a runtime-side hook if needed no restart.
- AV-c -> AV-d (answers to the look notes): (1)+(2) fixed in AV-c code: eye glow now comes from the Eye-tagged iris meshes themselves (depth-correct: lids, blink and fringe hair occlude it), eye-white materials no longer glow, billboards only for models without eye meshes. The large white wedges/blocks were alpha-BLEND face overlay planes (VRoid EyeHighlight, EyeExtra, FaceEyelash, FaceEyeline, FaceBrow; Seed-san eye_trans) whose shape lives only in the texture: they are no longer drawn (counted in `Diagnostics`); feature definition now comes from a normal-discontinuity lineation on face/eye surfaces (lip line, lid fold, nose). Honest cost: texture-drawn brows/lashes are not visible, so brow-only expressions read weaker (concerned relies on the eye/mouth morphs + head pose). Re-checked with the AV-d selftest (`scratchpad\avatar\avc_selftest`). Seed-san's single "eye" material contains whites + iris in one texture, so its glow still covers the whole eye (no texture decoding by design) - reported in Diagnostics. (3) inherent at full-body size. (4) agreed, flag for AV-a/lead.
- AV-c -> AV-a: `D3DDevice.Create(Hardware/Auto)` takes the FIRST hardware adapter; on this machine that is "Intel(R) Graphics", not the RTX 5060 Ti. Suggest `IDXGIFactory6.EnumAdapterByGpuPreference(HighPerformance)` first (fallback to the current loop). Hologram measured fine on both (see AV-c section).

## Changelog
- AV-a 2026-12-13: first publication of the VRM section (all symbols listed above exist in source).
- AV-b 2026-12-13: first publication of the Face / emotion / voice section (emotion contract + EmotionPolicy, SapiVisemeSpeaker + viseme events, FaceEngine, FaceDriver). Existing test touched: `Native/Tts/TtsLiveTests.cs` got `[Collection("SapiCom")]` (serialised with the viseme speaker tests; the late-bound SAPI COM binder races across parallel test classes).
- AV-b 2026-12-13: addendum 1 (VRoid VRM 0.x): `FaceModelCaps.FromNames` understands VRM 0.x names; missing `surprised` -> head lift/tilt fallback + `Gaps`; bone-type lookAt: gaze only through `pose.GazeYaw/PitchDegrees` (the scene rotates the eye bones).
- AV-d 2026-12-13: Shell port additions published (see section).
- AV-c 2026-12-13: Hologram / physics / camera section published (HologramPipeline, HologramControl, HologramRenderer, HologramCamera, SpringBoneSystem, NodeConstraintSolver, VRM node solvers). Eye glow moved from billboards to the iris meshes (billboards = fallback only); `HologramPipeline.Diagnostics` wording changed accordingly.
- AV-a 2026-12-13: clarified override evaluation (1 - max rate, as implemented); added `VrmLoader.LoadBytes`, `VrmScene.SetRelaxedArms` / `SetBaseBoneRotation`, `AvatarRendererOptions.RelaxedArmsDegrees`, `VrmScene.GetPalette` / `GetMeshMorphWeights`, `VrmGpuScene.ActiveMorphCount`; addendum 1: palette is a StructuredBuffer (VRoid 139 joints/skin loads), bone-type lookAt drives eye bones from `GazeYaw/PitchDegrees`; loader compacts shared vertex accessors per primitive. No existing signature changed.
