using System;
using System.IO;
using System.Linq;
using VAANI.Render.Device;
using VAANI.Render.Vrm;
using VAANI.Shell.Ports;
using VAANI.Shell.Presence;
using VAANI.Shell.Theme;
using VAANI.Tests.Avatar.Face;
using VAANI.Tests.Avatar.Vrm;
using VAANI.Tests.Shell;
using Xunit;

namespace VAANI.Tests.Avatar.Shell;

/// <summary>The loaded model's facts as Settings / About show them: from synthetic VRM files (committable) and, when present, the two dev models.</summary>
public class AvatarVrmShellTests
{
    private static AvatarModelInfo Info(SyntheticVrmOptions o)
    {
        var path = SyntheticVrmBuilder.WriteTemp(SyntheticVrmBuilder.Build(o));
        try { return AvatarInfoFactory.FromVrm(VrmLoader.LoadOrThrow(path), path, Array.Empty<string>(), true, "dev"); }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Vrm1_meta_gives_name_authors_licence_url_and_the_required_attribution()
    {
        var i = Info(new SyntheticVrmOptions { Vrm1 = true });
        Assert.True(i.IsVrm); Assert.Equal("SynthVRM", i.Name); Assert.Equal("Vaani Tests", i.Authors); Assert.Equal("VRM 1.0", i.SpecLabel);
        Assert.Contains("vrm.dev", i.LicenceUrl);
        Assert.Equal("SynthVRM by Vaani Tests, " + i.Licence, i.Attribution);          // creditNotation "required"
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
        Assert.Equal("Avatar: SynthVRM (VRM) - " + i.Licence, AvatarDiagnostics.AboutLine(i));
    }

    [Fact]
    public void Vrm0_japanese_title_and_author_stay_intact_and_credit_unnecessary_means_no_attribution()
    {
        var i = Info(new SyntheticVrmOptions { Vrm1 = false });
        Assert.Equal(SyntheticVrmBuilder.Vrm0Title, i.Name); Assert.Equal(SyntheticVrmBuilder.Vrm0Author, i.Authors); Assert.Equal("VRM 0.x", i.SpecLabel);
        Assert.Equal("Other", i.Licence);
        Assert.StartsWith("https://hub.vroid.com/license?", i.LicenceUrl);            // the Hub licence URL
        Assert.Null(i.Attribution);                                                    // credit=unnecessary in that URL
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
        Assert.Equal("Avatar: 合成テスト (VRM) - Other", AvatarDiagnostics.AboutLine(i));
        Assert.Equal("", AvatarDiagnostics.Attribution(i));
    }

    [Fact]
    public void Settings_view_model_shows_unicode_author_licence_and_url()
    {
        var info = Info(new SyntheticVrmOptions { Vrm1 = false });
        var port = new AvatarMemoryPort(); var ctl = new FakeAvatarControl { Current = info };
        var vm = new VAANI.Shell.ViewModels.SettingsViewModel(port, null, _ => { });
        vm.Avatar.Attach(ctl);
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
        Assert.Equal("Loaded: 合成テスト", vm.Avatar.LoadedText);
        Assert.Equal("Author: テスト作者", vm.Avatar.AuthorText);
        Assert.StartsWith("Licence: Other - https://hub.vroid.com/license?", vm.Avatar.LicenceText);
        Assert.Equal("", vm.Avatar.AttributionText);
    }

    [Fact]
    public void Attribution_rule_covers_creditNotation_url_parameter_and_cc0()
    {
        VrmMeta M(string? credit, string? urlCredit, string? vrm0Licence) => new()
        {
            Spec = VrmSpecVersion.Vrm0, Name = "N", Authors = new[] { "A" }, LicenseName = vrm0Licence ?? "Other", CreditNotation = credit, Vrm0LicenseName = vrm0Licence,
            LicenseUrlParameters = urlCredit is null ? new System.Collections.Generic.Dictionary<string, string>() : new System.Collections.Generic.Dictionary<string, string> { ["credit"] = urlCredit },
        };
        Assert.NotNull(AvatarInfoFactory.AttributionFor(M("required", null, null)));
        Assert.Null(AvatarInfoFactory.AttributionFor(M("unnecessary", null, null)));
        Assert.Null(AvatarInfoFactory.AttributionFor(M(null, "unnecessary", null)));
        Assert.NotNull(AvatarInfoFactory.AttributionFor(M(null, "required", null)));
        Assert.Null(AvatarInfoFactory.AttributionFor(M(null, null, "CC0")));
        Assert.NotNull(AvatarInfoFactory.AttributionFor(M(null, null, "CC_BY")));
    }

    [VAANI.Tests.Avatar.Face.DevModelFact("Seed-san/Seed-san.vrm")]
    public void Dev_model_Seed_san_shows_name_licence_and_the_attribution_from_its_meta()
    {
        var info = AvatarInfoFactory.FromVrm(VrmLoader.LoadOrThrow(VAANI.Tests.Avatar.Face.DevModels.Find("Seed-san/Seed-san.vrm")!), null, Array.Empty<string>(), true, "");
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
        Assert.Equal("Avatar: Seed-san (VRM) - VRM Public License 1.0", AvatarDiagnostics.AboutLine(info));
        Assert.Equal("Seed-san by VirtualCast, Inc., VRM Public License 1.0", AvatarDiagnostics.Attribution(info));
    }

    [VAANI.Tests.Avatar.Face.DevModelFact("VRoid-pixiv/2818922592115760586.vrm")]
    public void Dev_model_VRoid_shows_the_japanese_title_author_licence_Other_and_no_attribution()
    {
        var info = AvatarInfoFactory.FromVrm(VrmLoader.LoadOrThrow(VAANI.Tests.Avatar.Face.DevModels.Find("VRoid-pixiv/2818922592115760586.vrm")!), null, Array.Empty<string>(), true, "");
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
        Assert.Equal("千駄ヶ谷渋_WSU", info.Name); Assert.Equal("VRoidプロジェクト", info.Authors);
        Assert.Equal("Avatar: 千駄ヶ谷渋_WSU (VRM) - Other", AvatarDiagnostics.AboutLine(info));
        Assert.StartsWith("https://hub.vroid.com/license", info.LicenceUrl);
        Assert.Equal("", AvatarDiagnostics.Attribution(info));
    }
}

/// <summary>The rendered presence over a synthetic VRM on WARP: real hologram pipeline + face engine, no window, no audio.</summary>
public class AvatarVrmSurfaceTests
{
    private static string Write(SyntheticVrmOptions o) => SyntheticVrmBuilder.WriteTemp(SyntheticVrmBuilder.Build(o));

    private static int Lit(System.Windows.Media.Imaging.WriteableBitmap b)
    {
        var px = new byte[b.PixelWidth * b.PixelHeight * 4]; b.CopyPixels(px, b.PixelWidth * 4, 0);
        var n = 0; for (var i = 0; i < px.Length; i += 4) if (px[i] + px[i + 1] + px[i + 2] > 60) n++;
        return n;
    }

    [Fact]
    public void A_vrm_loads_through_the_hologram_with_a_face_engine_and_reports_its_facts()
    {
        StaTestRunner.Run(() =>
        {
            var p = Write(new SyntheticVrmOptions { Vrm1 = true });
            try
            {
                using var s = new RenderedAvatarSurface(p, DevicePreference.Warp, 256);
                int infoEvents = 0; s.InfoChanged += () => infoEvents++;
                s.Initialize();
                Assert.True(s.IsRendererAttached, s.InitializationError);
                Assert.NotNull(s.Vrm); Assert.NotNull(s.Face); Assert.True(s.Current.IsVrm); Assert.Equal("SynthVRM", s.Current.Name);
                Assert.True(s.Current.LipSyncUnknown);                                       // nothing spoken yet: not claimed either way
                s.SetVisemeData(false);
                Assert.False(s.Current.LipSyncUnknown); Assert.False(s.Current.VisemeLipSync);
                Assert.Contains("lip-sync: approximate (no viseme data)", s.CaptionText);   // honest label, never presented as real
                s.SetVisemeData(true);
                Assert.Contains("lip-sync: viseme timeline", s.CaptionText);
                Assert.True(infoEvents >= 2);
                s.RenderFrame(1.0 / 30);
                Assert.True(Lit(s.Bitmap!) > 500, "hologram frame is blank");
                Assert.Equal(144, s.Bitmap!.PixelWidth);                                     // full body = portrait 9:16 of 256
            }
            finally { File.Delete(p); }
        });
    }

    [Fact]
    public void Emotion_and_state_reach_the_face_and_stop_all_engages_the_estop_tint()
    {
        StaTestRunner.Run(() =>
        {
            var p = Write(new SyntheticVrmOptions { Vrm1 = true });
            try
            {
                using var s = new RenderedAvatarSurface(p, DevicePreference.Warp, 192);
                s.Initialize(); Assert.True(s.IsRendererAttached, s.InitializationError);
                s.PushEmotion(VAANI.Brain.Conversation.AvatarEmotion.Happy, 0.8);
                for (var i = 0; i < 20; i++) s.Advance(1.0 / 30);
                Assert.True(s.Face!.Engine.Output[VAANI.Render.Face.FaceExpression.Happy] > 0.2f, "happy never showed");
                s.State = AvatarState.Speaking; Assert.Equal(VAANI.Avatar.AvatarPresenceState.Speaking, s.RendererPresence);
                s.Stopped = true; Assert.True(s.Hologram.EmergencyStopped);
                s.Stopped = false; Assert.False(s.Hologram.EmergencyStopped);
                s.InterruptSpeech();
            }
            finally { File.Delete(p); }
        });
    }

    [Fact]
    public void Options_reach_the_hologram_and_the_face_and_the_emotion_returns_to_neutral()
    {
        StaTestRunner.Run(() =>
        {
            var p = Write(new SyntheticVrmOptions { Vrm1 = true });
            try
            {
                using var s = new RenderedAvatarSurface(p, DevicePreference.Warp, 128);
                s.Initialize(); Assert.True(s.IsRendererAttached, s.InitializationError);
                s.ApplyOptions(new AvatarOptions("", -40, AvatarQuality.Low, true));
                Assert.Equal(VAANI.Render.Hologram.HologramQuality.Low, s.Hologram.Settings.Quality); Assert.True(s.Hologram.Settings.ReduceMotion);
                Assert.Equal(-40, s.Face!.LatencyCompensationMs);
                s.ApplyOptions(new AvatarOptions("", 999, AvatarQuality.High, false));          // out of range is clamped
                Assert.Equal(45, s.Face!.LatencyCompensationMs);
                s.PushEmotion(VAANI.Brain.Conversation.AvatarEmotion.Concerned, 0.8);
                for (var i = 0; i < 30 * 8; i++) s.Advance(1.0 / 30);                          // held 6 s, then neutral
                Assert.True(s.Face.Engine.Output[VAANI.Render.Face.FaceExpression.Sad] < 0.05f);
            }
            finally { File.Delete(p); }
        });
    }

    [Fact]
    public void A_bad_vrm_in_the_setting_gives_a_typed_failure_and_the_clay_bust_stays_honest()
    {
        StaTestRunner.Run(() =>
        {
            var bad = Path.Combine(Path.GetTempPath(), "vaani-avd-bad-" + Guid.NewGuid().ToString("N") + ".vrm");
            File.WriteAllText(bad, "this is not a glb");
            var empty = Path.Combine(Path.GetTempPath(), "vaani-avd-empty-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(empty);
            try
            {
                using var s = new RenderedAvatarSurface(null, DevicePreference.Warp, 128, new AvatarOptions(bad, 0, AvatarQuality.Medium, false), empty);
                s.Initialize();
                Assert.False(s.Current.IsVrm);
                Assert.NotNull(s.Current.Failure); Assert.Contains("NotGltf", s.Current.Failure!);   // typed reason from the loader (a non-VRM file goes to the glTF loader), not a crash
                Assert.True(s.IsRendererAttached, "the clay bust should be shown: " + s.InitializationError);
                using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
                Assert.Contains("clay bust", AvatarDiagnostics.AboutLine(s.Current));
                Assert.Contains("model not used: ", AvatarDiagnostics.Line(s.Current));
                s.PushEmotion(VAANI.Brain.Conversation.AvatarEmotion.Happy, 0.5);               // clay has no face: nothing faked, nothing thrown
                // setting it back to nothing: discovery finds nothing -> clay, no failure
                s.ApplyModelPath("");
                Assert.Null(s.Current.Failure); Assert.False(s.Current.IsVrm);
            }
            finally { File.Delete(bad); Directory.Delete(empty, true); }
        });
    }

    [Fact]
    public void The_avatar_folder_model_is_discovered_and_loaded()
    {
        StaTestRunner.Run(() =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "vaani-avd-folder-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
            var model = Path.Combine(dir, "mine.vrm"); File.WriteAllBytes(model, SyntheticVrmBuilder.Build(new SyntheticVrmOptions { Vrm1 = false }));
            try
            {
                using var s = new RenderedAvatarSurface(null, DevicePreference.Warp, 128, null, dir);
                s.Initialize(); Assert.True(s.IsRendererAttached, s.InitializationError);
                Assert.True(s.Current.IsVrm); Assert.Equal(SyntheticVrmBuilder.Vrm0Title, s.Current.Name);
                Assert.Null(s.Current.Failure);
            }
            finally { Directory.Delete(dir, true); }
        });
    }

    [Fact]
    public void Reloading_through_the_setting_path_twelve_times_keeps_working_and_leaves_no_failure()
    {
        StaTestRunner.Run(() =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "vaani-avd-cyc-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
            var p = Path.Combine(dir, "m.vrm"); File.WriteAllBytes(p, SyntheticVrmBuilder.Build(new SyntheticVrmOptions { Vrm1 = true }));
            try
            {
                using var s = new RenderedAvatarSurface(null, DevicePreference.Warp, 96, null, dir);
                s.Initialize(); Assert.True(s.Current.IsVrm, s.InitializationError);
                for (var i = 0; i < 12; i++)
                {
                    s.ApplyModelPath(i % 2 == 0 ? p : "");           // explicit path <-> discovery: each is a full dispose + load
                    Assert.True(s.IsRendererAttached, s.InitializationError); Assert.True(s.Current.IsVrm); Assert.Null(s.Current.Failure);
                }
            }
            finally { Directory.Delete(dir, true); }
        });
    }
}
