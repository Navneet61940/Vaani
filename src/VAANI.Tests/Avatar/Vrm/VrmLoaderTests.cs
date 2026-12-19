using System.Numerics;
using VAANI.Render.Model;
using VAANI.Render.Vrm;
using Xunit;

namespace VAANI.Tests.Avatar.Vrm;

public class VrmLoaderTests
{
    private static VrmModel Load(SyntheticVrmOptions? o = null)
    {
        var r = VrmLoader.LoadBytes(SyntheticVrmBuilder.Build(o), "synthetic.vrm");
        Assert.True(r.Success, $"{r.Error}: {r.Message}");
        return r.Model!;
    }

    [Fact]
    public void Vrm1_synthetic_loads_with_meta_and_attribution()
    {
        var m = Load();
        Assert.Equal(VrmSpecVersion.Vrm1, m.Spec);
        Assert.Equal("SynthVRM", m.Meta.Name);
        Assert.Equal(new[] { "Vaani Tests" }, m.Meta.Authors);
        Assert.Equal("VRM Public License 1.0", m.Meta.LicenseName);
        Assert.Equal("SynthVRM by Vaani Tests, VRM Public License 1.0", m.Meta.Attribution);
        Assert.Equal("corporation", m.Meta.CommercialUsage);
        Assert.True(m.Meta.AllowsCorporateCommercialUse);
        Assert.True(m.Meta.AllowRedistribution);
        Assert.Equal("allowModificationRedistribution", m.Meta.Modification);
        Assert.Equal(Quaternion.Identity, m.FileToScene);
    }

    [Fact]
    public void Vrm1_expressions_presets_custom_and_overrides()
    {
        var m = Load(new SyntheticVrmOptions { HappyBlocksMouth = true });
        var ex = m.Expressions;
        foreach (var p in new[] { ExpressionPreset.Aa, ExpressionPreset.Ih, ExpressionPreset.Ou, ExpressionPreset.Ee, ExpressionPreset.Oh,
                     ExpressionPreset.Blink, ExpressionPreset.BlinkLeft, ExpressionPreset.BlinkRight, ExpressionPreset.Happy,
                     ExpressionPreset.Sad, ExpressionPreset.Surprised, ExpressionPreset.Neutral })
            Assert.True(ex.Has(p), p.ToString());
        Assert.False(ex.Has(ExpressionPreset.Relaxed));
        Assert.Contains(ExpressionPreset.Relaxed, ex.MissingPresets);
        Assert.True(ex.Has("wink"));
        Assert.Equal(new[] { "wink" }, ex.CustomNames);
        Assert.True(ex.Has("BLINKLEFT")); // case-insensitive name lookup
        Assert.False(ex.HasEffect(ExpressionPreset.Neutral)); // present but no binds
        Assert.False(ex.HasEffect(ExpressionPreset.Angry));
        var happy = ex[ex.IndexOf(ExpressionPreset.Happy)];
        Assert.Equal(ExpressionOverride.Block, happy.OverrideMouth);
        var angry = ex[ex.IndexOf(ExpressionPreset.Angry)];
        Assert.True(angry.IsBinary);
        Assert.Equal(1, angry.TextureTransformBindCount);
        Assert.Contains(m.Notes, n => n.Contains("NOT applied"));
        var aa = ex[ex.IndexOf(ExpressionPreset.Aa)];
        Assert.Equal(new MorphTargetBind(0, SyntheticVrmBuilder.AaTarget, 1f), Assert.Single(aa.MorphTargetBinds));
        // index order: presets first in enum order
        Assert.Equal(ExpressionPreset.Happy, ex[0].Preset);
        Assert.Equal("wink", ex[ex.Count - 1].Name);
    }

    [Fact]
    public void Vrm1_humanoid_lookat_springs_constraints_and_tags()
    {
        var m = Load();
        Assert.Equal(1, m.Humanoid.NodeOf(VrmHumanBone.Hips));
        Assert.Equal(SyntheticVrmBuilder.HeadNode, m.Humanoid.NodeOf(VrmHumanBone.Head));
        Assert.Equal(-1, m.Humanoid.NodeOf(VrmHumanBone.Jaw));
        Assert.Equal(VrmLookAtType.Expression, m.LookAt.Type);
        Assert.Equal(new Vector3(0f, 0.03f, 0.09f), m.LookAt.OffsetFromHeadBone);

        var sb = m.SpringBones;
        Assert.Equal(2, sb.Colliders.Count);
        Assert.Equal(VrmColliderShape.Capsule, sb.Colliders[1].Shape);
        Assert.Equal(new Vector3(0, 0.2f, 0), sb.Colliders[1].Tail);
        var spring = Assert.Single(sb.Springs);
        Assert.Equal(new[] { SyntheticVrmBuilder.Hair1, SyntheticVrmBuilder.Hair2, SyntheticVrmBuilder.Hair3 }, spring.Joints.Select(j => j.Node));
        Assert.Equal(1, spring.Center);
        Assert.Equal(0f, spring.VirtualTailLength);
        Assert.Equal(-Vector3.UnitY, spring.Joints[0].GravityDir);
        Assert.Equal(0.4f, spring.Joints[0].DragForce);

        var c = Assert.Single(m.NodeConstraints);
        Assert.Equal((16, VrmConstraintKind.Rotation, 13, 0.5f), (c.Node, c.Kind, c.Source, c.Weight));

        Assert.Equal(4, m.Primitives.Count);
        Assert.Equal(AvatarMaterialTag.Face, m.Primitives[0].Tag);
        Assert.Equal(AvatarMaterialTag.Body, m.Primitives[1].Tag);
        Assert.Equal(AvatarMaterialTag.Cloth, m.Primitives[2].Tag);
        Assert.Equal(AvatarMaterialTag.Hair, m.Primitives[3].Tag);
        Assert.Equal(3, m.Counts.Skins);
        Assert.Equal(12, m.Counts.MaxMorphTargetsPerMesh);
        Assert.Equal(12, m.Meshes[0].MorphTargetNames.Count);
        Assert.Equal("aa", m.Meshes[0].MorphTargetNames[0]);
    }

    [Fact]
    public void Vrm0_synthetic_maps_presets_unicode_meta_and_reports_missing_surprised()
    {
        var m = Load(new SyntheticVrmOptions { Vrm1 = false });
        Assert.Equal(VrmSpecVersion.Vrm0, m.Spec);
        Assert.Equal(SyntheticVrmBuilder.Vrm0Title, m.Meta.Name); // Japanese kept byte-exact
        Assert.Equal(new[] { SyntheticVrmBuilder.Vrm0Author }, m.Meta.Authors);
        Assert.Equal("Other", m.Meta.Vrm0LicenseName);
        Assert.StartsWith("Other licence (https://hub.vroid.com/license?", m.Meta.LicenseName);
        Assert.Equal("allow", m.Meta.LicenseUrlParameters["corporate_commercial_use"]);
        Assert.Equal("unnecessary", m.Meta.LicenseUrlParameters["credit"]);
        Assert.Equal("everyone", m.Meta.AvatarPermission);
        Assert.Equal("allow", m.Meta.CommercialUsage);
        Assert.True(m.Meta.AllowsCorporateCommercialUse);
        Assert.Null(m.Meta.AllowRedistribution);
        Assert.StartsWith($"{SyntheticVrmBuilder.Vrm0Title} by {SyntheticVrmBuilder.Vrm0Author}, Other licence", m.Meta.Attribution);

        var ex = m.Expressions;
        Assert.True(ex.Has(ExpressionPreset.Aa) && ex.Has(ExpressionPreset.Oh) && ex.Has(ExpressionPreset.BlinkLeft));
        Assert.True(ex.Has(ExpressionPreset.Happy));   // joy
        Assert.True(ex.Has(ExpressionPreset.Sad));     // sorrow
        Assert.True(ex.Has(ExpressionPreset.Relaxed)); // fun
        Assert.False(ex.Has(ExpressionPreset.Surprised));
        Assert.Contains(ExpressionPreset.Surprised, ex.MissingPresets);
        Assert.Contains("Custom1", ex.CustomNames);
        var sad = ex[ex.IndexOf(ExpressionPreset.Sad)];
        Assert.Equal(0.5f, sad.MorphTargetBinds[0].Weight); // 0..100 -> 0..1
        Assert.All(ex.All, e => Assert.Equal(ExpressionOverride.None, e.OverrideMouth));

        Assert.Equal(VrmLookAtType.Bone, m.LookAt.Type);
        Assert.Equal(12f, m.LookAt.HorizontalOuter.OutputScale);
        Assert.Contains(m.Notes, n => n.Contains("degreeMap curves"));

        // 180 degrees about Y
        var v = Vector3.Transform(Vector3.UnitZ, m.FileToScene);
        Assert.True(Vector3.Distance(v, -Vector3.UnitZ) < 1e-5f);

        var spring = Assert.Single(m.SpringBones.Springs);
        Assert.Equal(new[] { SyntheticVrmBuilder.Hair1, SyntheticVrmBuilder.Hair2, SyntheticVrmBuilder.Hair3 }, spring.Joints.Select(j => j.Node));
        Assert.Equal(0.07f, spring.VirtualTailLength);
        Assert.Equal(-1, spring.Center);
        var col = Assert.Single(m.SpringBones.Colliders);
        Assert.Equal(new Vector3(0, 0.02f, -0.01f), col.Offset); // Unity z negated
        Assert.True(Vector3.Distance(spring.Joints[0].GravityDir, -Vector3.UnitY) < 1e-5f);
        Assert.Empty(m.NodeConstraints);
    }

    [Fact]
    public void Eighty_morph_targets_and_200_joints_per_skin_load()
    {
        var m = Load(new SyntheticVrmOptions { FaceMorphTargets = 80, ExtraBodyJoints = 200 });
        Assert.Equal(80, m.Meshes[0].MorphTargetNames.Count);
        Assert.Equal(80, m.Primitives[0].MorphTargetCount);
        Assert.Equal(216, m.Counts.MaxJointsPerSkin);
        Assert.Equal("extra_79", m.Meshes[0].MorphTargetNames[79]);
    }

    [Fact]
    public void Rest_bounds_are_in_scene_space_and_face_front_is_positive_z_for_both_specs()
    {
        foreach (bool v1 in new[] { true, false })
        {
            var m = Load(new SyntheticVrmOptions { Vrm1 = v1 });
            Assert.InRange(m.RestBoundsMax.Y, 1.59f, 1.61f);
            Assert.InRange(m.RestBoundsMin.Y, 0.0f, 0.06f);
            var scene = new VrmScene(m);
            // eyes are in front of the head centre in scene space for both specs
            Assert.True(scene.Anchors.LeftEye!.Value.Z > scene.Anchors.Head!.Value.Z + 0.05f, $"vrm1={v1}");
            // the avatar's LEFT eye is on +X in scene space
            Assert.True(scene.Anchors.LeftEye!.Value.X > 0f, $"vrm1={v1}");
        }
    }

    [Fact]
    public void IsVrmFile_detects_vrm_and_rejects_plain_glb_and_garbage()
    {
        string vrm = SyntheticVrmBuilder.WriteTemp(SyntheticVrmBuilder.Build());
        string plain = SyntheticVrmBuilder.WriteTemp(SyntheticVrmBuilder.Build(new SyntheticVrmOptions { OmitVrmExtension = true }), ".glb");
        string junk = SyntheticVrmBuilder.WriteTemp(new byte[] { 1, 2, 3 });
        try
        {
            Assert.True(VrmLoader.IsVrmFile(vrm));
            Assert.False(VrmLoader.IsVrmFile(plain));
            Assert.False(VrmLoader.IsVrmFile(junk));
            Assert.False(VrmLoader.IsVrmFile(Path.Combine(Path.GetTempPath(), "does-not-exist-" + Guid.NewGuid() + ".vrm")));
            var r = VrmLoader.Load(vrm);
            Assert.True(r.Success, r.Message);
            Assert.Equal(64, r.Model!.Sha256.Length);
        }
        finally { File.Delete(vrm); File.Delete(plain); File.Delete(junk); }
    }

    [Fact]
    public void Material_tagger_rules()
    {
        Assert.Equal(AvatarMaterialTag.Eye, VrmMaterialTagger.Tag("F00_000_00_EyeIris_00_EYE", "Face", 1f, true));
        Assert.Equal(AvatarMaterialTag.Face, VrmMaterialTagger.Tag("F00_000_00_FaceEyeline_00_FACE", "Face", 1f, true));
        Assert.Equal(AvatarMaterialTag.Face, VrmMaterialTagger.Tag("body_bake", "head", 1f, true));   // Seed-san face
        Assert.Equal(AvatarMaterialTag.Body, VrmMaterialTagger.Tag("body_bake", "wear", 0.05f, false));
        Assert.Equal(AvatarMaterialTag.Hair, VrmMaterialTagger.Tag("F00_000_Hair_00_HAIR", "Hair001", 1f, false));
        Assert.Equal(AvatarMaterialTag.Cloth, VrmMaterialTagger.Tag("huku_bake", "hair", 0.9f, false));
        Assert.Equal(AvatarMaterialTag.Other, VrmMaterialTagger.Tag("arm_plastic", "robo_arm", 0f, false));
        Assert.Equal(AvatarMaterialTag.Other, VrmMaterialTagger.Tag(null, null, 0f, false));
    }
}
