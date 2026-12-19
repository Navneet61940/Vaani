// AVATAR CHOOSER : catalogue loading + owner override, availability on disk, licence read from the model file's own meta,
// selection + persistence through avatar.model.path, the sale-build rule, the UiText keys in three languages, and a PNG of the real Settings
// card (written only when VAANI_AVATAR_PNG_DIR is set). Every test works on temp folders and synthetic VRMs; no real model file is needed.
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VAANI.Render.Vrm;
using VAANI.Shell.Ports;
using VAANI.Shell.Presence;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using VAANI.Shell.Views;
using VAANI.Tests.Avatar.Vrm;
using VAANI.Tests.Shell;
using VAANI.Tests.Shell.Views;
using Xunit;

namespace VAANI.Tests.Avatar.Shell;

public sealed class AvatarChooserTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-avatar-chooser-" + Guid.NewGuid().ToString("N"));
    private string AvatarFolder => Path.Combine(_dir, "avatar");
    private string OverridePath => Path.Combine(_dir, AvatarCatalogue.OverrideFileName);

    public AvatarChooserTests() { Directory.CreateDirectory(_dir); Directory.CreateDirectory(AvatarFolder); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    private static string RepoFile(string relative)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "src", "VAANI.Shell"))) d = d.Parent;
        Assert.True(d is not null, "repo root not found from " + AppContext.BaseDirectory);
        return Path.Combine(d!.FullName, relative);
    }

    private AvatarCatalogueSource Src(string json, bool sale = false) => new(json, OverridePath, AvatarFolder, _dir, sale);

    private static string Json(params string[] entries) => "{\"schema\":1,\"entries\":[" + string.Join(",", entries) + "]}";
    private static string J(string s) => System.Text.Json.JsonEncodedText.Encode(s).ToString();
    private static string FileEntry(string id, string path, bool inProgress = false) =>
        "{\"id\":\"" + id + "\",\"kind\":\"file\",\"path\":\"" + J(path) + "\",\"name\":\"" + id + "\"" + (inProgress ? ",\"inProgress\":true" : "") + "}";
    private const string DefaultEntry = "{\"id\":\"hologram\",\"kind\":\"default\",\"nameKey\":\"avatar.chooser.e.hologram.name\",\"descriptionKey\":\"avatar.chooser.e.hologram.desc\"}";

    private string Vrm(bool vrm1, string name)
    {
        var p = Path.Combine(_dir, name);
        File.WriteAllBytes(p, SyntheticVrmBuilder.Build(new SyntheticVrmOptions { Vrm1 = vrm1 }));
        return p;
    }

    /// <summary>A real GLB whose VRM meta states no licence at all (only the JSON chunk matters for the meta reader).</summary>
    private string VrmWithoutLicence(string name)
    {
        var json = Encoding.UTF8.GetBytes("{\"asset\":{\"version\":\"2.0\"},\"extensions\":{\"VRM\":{\"meta\":{\"title\":\"NoLicence\"}}}}  ");
        var pad = (4 - json.Length % 4) % 4; json = json.Concat(Enumerable.Repeat((byte)' ', pad)).ToArray();
        var glb = new byte[12 + 8 + json.Length];
        BitConverter.GetBytes(0x46546C67u).CopyTo(glb, 0); BitConverter.GetBytes(2u).CopyTo(glb, 4); BitConverter.GetBytes((uint)glb.Length).CopyTo(glb, 8);
        BitConverter.GetBytes((uint)json.Length).CopyTo(glb, 12); BitConverter.GetBytes(0x4E4F534Au).CopyTo(glb, 16); json.CopyTo(glb, 20);
        var p = Path.Combine(_dir, name); File.WriteAllBytes(p, glb); return p;
    }

    // ---------------------------------------------------------------- the catalogue files

    [Fact]
    public void The_default_catalogue_names_only_the_built_in_and_no_developer_path_and_the_build_embeds_it()
    {
        var json = File.ReadAllText(RepoFile(@"src\VAANI.Shell\Assets\avatar\catalogue.default.json"));
        var e = Assert.Single(AvatarCatalogue.Parse(json)).Entry;
        Assert.Equal(AvatarEntryKind.Default, e.Kind);
        Assert.DoesNotMatch(@"[A-Za-z]:\\\\", json);                                   // no absolute path at all
        Assert.DoesNotContain("model\\\\", json, StringComparison.OrdinalIgnoreCase);
        var csproj = File.ReadAllText(RepoFile(@"src\VAANI.Shell\VAANI.Shell.csproj"));
        Assert.Matches("catalogue\\.default\\.json\" LogicalName=\"" + Regex.Escape(AvatarCatalogue.ResourceName), csproj);
        Assert.Equal(json, AvatarCatalogue.EmbeddedJson());
    }

    [Fact]
    public void No_model_path_is_written_in_the_shell_code()
    {
        var bad = Directory.EnumerateFiles(RepoFile(@"src\VAANI.Shell"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\"))
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"D:\\\\model|VaaniAvatar\\\\Vaani-avatar|4705834820915235427|alina-ip", RegexOptions.IgnoreCase)).ToList();
        Assert.True(bad.Count == 0, "model paths in code: " + string.Join(", ", bad));
    }

    [Fact]
    public void A_bad_catalogue_is_refused_with_the_reason()
    {
        Assert.Contains("entries", Assert.Throws<FormatException>(() => AvatarCatalogue.Parse("{}")).Message);
        Assert.Contains("twice", Assert.Throws<FormatException>(() => AvatarCatalogue.Parse(Json(DefaultEntry, DefaultEntry))).Message);
        Assert.Contains("kind", Assert.Throws<FormatException>(() => AvatarCatalogue.Parse(Json("{\"id\":\"x\",\"kind\":\"fbx\"}"))).Message);
        Assert.Contains("JSON", Assert.Throws<FormatException>(() => AvatarCatalogue.Parse("{not json")).Message);
    }

    // ---------------------------------------------------------------- owner override

    [Fact]
    public void The_owner_override_changes_hides_and_adds_entries_by_id()
    {
        var a = Vrm(false, "a.vrm"); var b = Vrm(true, "b.vrm");
        var baseJson = Json(DefaultEntry, FileEntry("anime_vrm", @"C:\nowhere\x.vrm"), FileEntry("alina_cc4", @"C:\nowhere\alina"));
        File.WriteAllText(OverridePath, Json(
            "{\"id\":\"anime_vrm\",\"path\":\"" + J(a) + "\"}",
            "{\"id\":\"alina_cc4\",\"hidden\":true}",
            "{\"id\":\"mine\",\"path\":\"{data}\\\\b.vrm\",\"name\":\"My model\",\"description\":\"from the override\"}"));
        var load = AvatarCatalogue.Load(Src(baseJson));
        Assert.Null(load.OverrideWarning);
        Assert.Equal(new[] { "hologram", "anime_vrm", "mine" }, load.Entries.Select(e => e.Id));
        var anime = load.Entries[1];
        Assert.Equal(a, anime.Path);
        Assert.Equal("anime_vrm", anime.Name);                                         // fields the override does not name are kept
        Assert.Equal(Path.GetFullPath(b), AvatarCatalogue.Probe(load.Entries[2], Src(baseJson)).ModelFile);   // {data} expanded
    }

    [Fact]
    public void An_unreadable_override_is_reported_and_the_default_list_is_used()
    {
        File.WriteAllText(OverridePath, "{ broken");
        var load = AvatarCatalogue.Load(Src(Json(DefaultEntry)));
        Assert.Single(load.Entries);
        Assert.Contains(AvatarCatalogue.OverrideFileName, load.OverrideWarning);
    }

    // ---------------------------------------------------------------- availability + licence

    [Fact]
    public void The_default_without_a_figure_in_the_avatar_folder_is_the_clay_bust_with_vaanis_own_licence()
    {
        var p = AvatarCatalogue.Probe(AvatarCatalogue.Parse(Json(DefaultEntry))[0].Entry, Src(Json(DefaultEntry)));
        Assert.Equal(AvatarAvailability.DefaultClay, p.Availability);
        Assert.True(p.CanSelect);
        Assert.Null(p.ModelFile);
        Assert.True(p.Licence.IsBuiltIn);
    }

    [Fact]
    public void The_default_with_the_installed_figure_reads_that_files_licence_but_still_names_no_file()
    {
        File.WriteAllBytes(Path.Combine(AvatarFolder, "installed.vrm"), SyntheticVrmBuilder.Build(new SyntheticVrmOptions { Vrm1 = false }));
        var p = AvatarCatalogue.Probe(new AvatarCatalogueEntry("hologram", AvatarEntryKind.Default), Src(Json(DefaultEntry)));
        Assert.Equal(AvatarAvailability.Ready, p.Availability);
        Assert.Null(p.ModelFile);                                                      // selecting it clears avatar.model.path
        Assert.Equal("Other", p.Licence.Name);
        Assert.Equal("合成テスト", p.ModelName);                                         // Unicode title intact
    }

    [Fact]
    public void A_vrm_0_licence_is_read_from_its_meta_with_the_vroid_hub_permissions()
    {
        var p = AvatarCatalogue.Probe(new AvatarCatalogueEntry("x", AvatarEntryKind.File) { Path = Vrm(false, "v0.vrm") }, Src(Json()));
        Assert.Equal(AvatarAvailability.Ready, p.Availability);
        Assert.True(p.Licence.Known);
        Assert.Equal("Other", p.Licence.Name);
        Assert.Equal("テスト作者", p.Licence.Authors);
        Assert.StartsWith("https://hub.vroid.com/license?", p.Licence.Url);
        Assert.Equal(new[] { ("commercial", "allow"), ("modification", "allow"), ("redistribution", "allow"), ("credit", "unnecessary") }, p.Licence.Permissions);
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
        Assert.Equal("Other · commercial use: allow · changes: allow · sharing the file: allow · credit: unnecessary · by テスト作者", AvatarChooserText.Licence(p.Licence));
    }

    [Fact]
    public void A_vrm_1_licence_is_read_from_its_meta()
    {
        var p = AvatarCatalogue.Probe(new AvatarCatalogueEntry("x", AvatarEntryKind.File) { Path = Vrm(true, "v1.vrm") }, Src(Json()));
        Assert.Equal("VRM Public License 1.0", p.Licence.Name);
        Assert.Contains(("commercial", "corporation"), p.Licence.Permissions);
        Assert.Equal("SynthVRM", p.ModelName);
    }

    [Fact]
    public void A_vrm_whose_meta_states_no_licence_is_unknown()
    {
        var path = VrmWithoutLicence("nolicence.vrm");
        Assert.True(VrmMetaReader.TryRead(path, out var readErr) is not null, readErr);
        var p = AvatarCatalogue.Probe(new AvatarCatalogueEntry("x", AvatarEntryKind.File) { Path = path }, Src(Json()));
        Assert.Equal(AvatarAvailability.Ready, p.Availability);
        Assert.False(p.Licence.Known);
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
        Assert.StartsWith("unknown", AvatarChooserText.Licence(p.Licence));
    }

    [Fact]
    public void A_model_in_progress_is_not_built_yet_until_its_file_appears_then_ready()
    {
        var target = Path.Combine(_dir, "VaaniAvatar", "Vaani-avatar.vrm");
        var e = new AvatarCatalogueEntry("vaani_blender", AvatarEntryKind.File) { Path = target, InProgress = true };
        var p = AvatarCatalogue.Probe(e, Src(Json()));
        Assert.Equal(AvatarAvailability.NotBuiltYet, p.Availability);
        Assert.False(p.CanSelect);
        Assert.False(p.Licence.Known);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllBytes(target, SyntheticVrmBuilder.Build(new SyntheticVrmOptions { Vrm1 = true }));
        p = AvatarCatalogue.Probe(e, Src(Json()));
        Assert.Equal(AvatarAvailability.Ready, p.Availability);
        Assert.Equal(target, p.ModelFile);
    }

    [Fact]
    public void A_missing_file_not_in_progress_is_file_not_found()
    {
        var p = AvatarCatalogue.Probe(new AvatarCatalogueEntry("x", AvatarEntryKind.File) { Path = Path.Combine(_dir, "gone.vrm") }, Src(Json()));
        Assert.Equal(AvatarAvailability.Missing, p.Availability);
    }

    [Fact]
    public void A_folder_or_file_of_another_format_needs_conversion_to_vrm_and_cannot_be_selected()
    {
        var folder = Path.Combine(_dir, "alina"); Directory.CreateDirectory(Path.Combine(folder, "source")); Directory.CreateDirectory(Path.Combine(folder, "textures"));
        File.WriteAllText(Path.Combine(folder, "source", "Alina Ip.fbx"), "fbx"); File.WriteAllText(Path.Combine(folder, "textures", "skin.png"), "png");
        var p = AvatarCatalogue.Probe(new AvatarCatalogueEntry("alina_cc4", AvatarEntryKind.File) { Path = folder }, Src(Json()));
        Assert.Equal(AvatarAvailability.NeedsConversion, p.Availability);
        Assert.Equal("FBX", p.Detail);
        Assert.False(p.CanSelect);
        Assert.False(p.Licence.Known);
        var glb = Path.Combine(_dir, "m.glb"); File.WriteAllText(glb, "x");
        Assert.Equal(AvatarAvailability.NeedsConversion, AvatarCatalogue.Probe(new AvatarCatalogueEntry("g", AvatarEntryKind.File) { Path = glb }, Src(Json())).Availability);
        // once a converted VRM is put in that folder, the entry becomes selectable
        File.WriteAllBytes(Path.Combine(folder, "Alina.vrm"), SyntheticVrmBuilder.Build(new SyntheticVrmOptions { Vrm1 = true }));
        Assert.Equal(AvatarAvailability.Ready, AvatarCatalogue.Probe(new AvatarCatalogueEntry("alina_cc4", AvatarEntryKind.File) { Path = folder }, Src(Json())).Availability);
    }

    [Fact]
    public void A_broken_vrm_is_unusable_with_the_typed_reason()
    {
        var f = Path.Combine(_dir, "broken.vrm"); File.WriteAllText(f, "not a glb");
        var p = AvatarCatalogue.Probe(new AvatarCatalogueEntry("x", AvatarEntryKind.File) { Path = f }, Src(Json()));
        Assert.Equal(AvatarAvailability.Unusable, p.Availability);
        Assert.Contains("GLB", p.Detail);
        var rel = AvatarCatalogue.Probe(new AvatarCatalogueEntry("y", AvatarEntryKind.File) { Path = "relative\\x.vrm" }, Src(Json()));
        Assert.Equal(AvatarAvailability.Unusable, rel.Availability);
    }

    // ---------------------------------------------------------------- sale build rule

    [Fact]
    public void A_sale_build_drops_every_entry_of_unknown_licence_and_keeps_the_built_in()
    {
        var known = Vrm(false, "known.vrm"); var unknown = VrmWithoutLicence("unknown.vrm");
        var folder = Path.Combine(_dir, "fbxonly"); Directory.CreateDirectory(folder); File.WriteAllText(Path.Combine(folder, "x.fbx"), "x");
        var json = Json(DefaultEntry, FileEntry("known", known), FileEntry("unknown", unknown), FileEntry("fbx", folder), FileEntry("missing", Path.Combine(_dir, "no.vrm"), true));
        var (sale, _, _) = Make(json, sale: true);
        Assert.Equal(new[] { "hologram", "known" }, sale.Avatar.Chooser.Cards.Select(c => c.Id));
        var (owner, _, _) = Make(json, sale: false);
        Assert.Equal(new[] { "hologram", "known", "unknown", "fbx", "missing" }, owner.Avatar.Chooser.Cards.Select(c => c.Id));
        var def = new AvatarCatalogueEntry("d", AvatarEntryKind.Default);
        Assert.True(AvatarCatalogue.Shown(def, new AvatarProbe(AvatarAvailability.DefaultClay, null, null, AvatarLicence.Unknown), saleBuild: true));
    }

    // ---------------------------------------------------------------- selection + persistence

    private (SettingsViewModel vm, AvatarMemoryPort port, FakeAvatarControl? ctl) Make(string json, bool sale = false, AvatarMemoryPort? port = null, bool control = true)
    {
        port ??= new AvatarMemoryPort();
        var ctl = control ? new FakeAvatarControl() : null;
        var vm = new SettingsViewModel(port, post: null, applyUiLanguage: _ => { });
        vm.Avatar.Attach(ctl);
        vm.Avatar.Chooser.UseSource(() => Src(json, sale));
        return (vm, port, ctl);
    }

    [Fact]
    public async Task Selecting_a_vrm_stores_its_path_applies_it_live_and_the_default_clears_it()
    {
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
        var anime = Vrm(false, "anime.vrm");
        var (vm, port, ctl) = Make(Json(DefaultEntry, FileEntry("anime_vrm", anime)));
        await vm.LoadAsync();
        var ch = vm.Avatar.Chooser;
        Assert.Equal("hologram", ch.Current!.Id);                                      // nothing stored = Vaani's default
        Assert.False(ch.Cards[0].SelectCommand.CanExecute(null));                     // already in use
        Assert.Equal("In use", ch.Cards[0].SelectText);
        Assert.True(ch.Cards[1].SelectCommand.CanExecute(null));

        await ch.SelectAsync(ch.Cards[1]);
        Assert.Equal(Path.GetFullPath(anime), port.Plain[SettingKeys.AvatarModelPath]);
        Assert.Equal(Path.GetFullPath(anime), ctl!.Paths.Last());                        // applied to the presence now (no restart)
        Assert.Equal("anime_vrm", ch.Current!.Id);
        Assert.Equal("anime_vrm selected: showing now.", ch.StatusText);

        await ch.SelectAsync(ch.Cards[0]);
        Assert.Equal("", port.Plain[SettingKeys.AvatarModelPath]);                    // the built-in = avatar.model.path cleared
        Assert.Equal("", ctl.Paths.Last());
        Assert.Equal("hologram", ch.Current!.Id);
    }

    [Fact]
    public async Task The_choice_persists_and_marks_the_card_after_a_restart()
    {
        var anime = Vrm(true, "anime.vrm");
        var json = Json(DefaultEntry, FileEntry("anime_vrm", anime));
        var (vm, port, _) = Make(json);
        await vm.LoadAsync();
        await vm.Avatar.Chooser.SelectAsync(vm.Avatar.Chooser.Cards[1]);
        vm.Dispose();
        var (again, _, ctl2) = Make(json, port: port);                                  // a new start on the same store
        await again.LoadAsync();
        Assert.Equal("anime_vrm", again.Avatar.Chooser.Current!.Id);
        Assert.Equal(Path.GetFullPath(anime), ctl2!.Paths.Single());
    }

    [Fact]
    public async Task Without_a_renderer_the_choice_is_saved_and_says_it_shows_after_restart()
    {
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.Hinglish);
        var anime = Vrm(false, "anime.vrm");
        var (vm, port, _) = Make(Json(DefaultEntry, FileEntry("anime_vrm", anime)), control: false);
        await vm.LoadAsync();
        await vm.Avatar.Chooser.SelectAsync(vm.Avatar.Chooser.Cards[1]);
        Assert.Equal(Path.GetFullPath(anime), port.Plain[SettingKeys.AvatarModelPath]);
        Assert.Contains("dobara shuru", vm.Avatar.Chooser.StatusText);
    }

    [Fact]
    public async Task A_card_that_cannot_be_used_is_never_stored_and_says_why()
    {
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
        var folder = Path.Combine(_dir, "alina"); Directory.CreateDirectory(folder); File.WriteAllText(Path.Combine(folder, "Alina Ip.fbx"), "x");
        var (vm, port, ctl) = Make(Json(DefaultEntry, FileEntry("alina_cc4", folder), FileEntry("vaani_blender", Path.Combine(_dir, "k.vrm"), inProgress: true)));
        await vm.LoadAsync();
        var ch = vm.Avatar.Chooser;
        Assert.False(ch.Cards[1].SelectCommand.CanExecute(null));
        Assert.False(ch.Cards[2].SelectCommand.CanExecute(null));
        Assert.Equal("Not loadable yet: FBX format, needs conversion to VRM (Vaani loads VRM only)", ch.Cards[1].AvailabilityText);
        Assert.Equal("Not built yet: its VRM file is not there yet", ch.Cards[2].AvailabilityText);
        await ch.SelectAsync(ch.Cards[1]);
        Assert.False(port.Plain.ContainsKey(SettingKeys.AvatarModelPath));
        Assert.DoesNotContain(ctl!.Paths, p => p.Length > 0);
        Assert.StartsWith("alina_cc4 cannot be selected", ch.StatusText);
        // the model being made appears: Check again makes it selectable, honestly
        File.WriteAllBytes(Path.Combine(_dir, "k.vrm"), SyntheticVrmBuilder.Build(new SyntheticVrmOptions { Vrm1 = true }));
        ch.RefreshCommand.Execute(null);
        Assert.True(ch.Cards[2].SelectCommand.CanExecute(null));
        Assert.Equal("Ready", ch.Cards[2].AvailabilityText);
    }

    [Fact]
    public async Task A_file_that_vanished_since_the_list_was_read_is_refused_at_select()
    {
        var anime = Vrm(false, "anime.vrm");
        var (vm, port, _) = Make(Json(DefaultEntry, FileEntry("anime_vrm", anime)));
        await vm.LoadAsync();
        File.Delete(anime);
        await vm.Avatar.Chooser.SelectAsync(vm.Avatar.Chooser.Cards[1]);
        Assert.False(port.Plain.ContainsKey(SettingKeys.AvatarModelPath));
        Assert.Equal(AvatarAvailability.Missing, vm.Avatar.Chooser.Cards[1].Probe.Availability);
    }

    // ---------------------------------------------------------------- texts

    [Fact]
    public void Every_chooser_key_exists_in_english_hindi_and_hinglish()
    {
        var table = UiText.ExtensionTables.Single(t => t.Source == "UiTextAvatarChooser.cs").Entries;
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in new[] { @"src\VAANI.Shell\ViewModels\AvatarChooserViewModel.cs", @"src\VAANI.Shell\Views\SettingsView.xaml" })
            foreach (Match m in Regex.Matches(File.ReadAllText(RepoFile(f)), @"avatar\.chooser\.[a-z_.]+[a-z_]")) used.Add(m.Value);
        foreach (var f in new[] { @"src\VAANI.Shell\Assets\avatar\catalogue.default.json" })
            foreach (var x in AvatarCatalogue.Parse(File.ReadAllText(RepoFile(f)))) { used.Add(x.Entry.NameKey!); used.Add(x.Entry.DescriptionKey!); }
        foreach (var p in new[] { "commercial", "modification", "redistribution", "credit" }) used.Add("avatar.chooser.perm." + p);
        used.RemoveWhere(k => k == "avatar.chooser.perm");                            // the prefix the code joins
        Assert.True(used.Count > 30, "scan found " + used.Count);
        foreach (var k in used)
        {
            Assert.True(UiText.Has(k), "missing key " + k);
            foreach (var l in new[] { UiLanguage.English, UiLanguage.Hindi, UiLanguage.Hinglish })
                Assert.False(string.IsNullOrWhiteSpace(UiText.Get(k, l)), k + " " + l);
        }
        foreach (var (key, en, hi, hing) in table)
        {
            Assert.Matches("[ऀ-ॿ]", hi);
            Assert.DoesNotMatch("[ऀ-ॿ]", hing);
            static string P(string s) => string.Join(",", Regex.Matches(s, @"\{\d\}").Select(m => m.Value).OrderBy(x => x));
            Assert.True(P(en) == P(hi) && P(en) == P(hing), key + ": placeholders differ");
        }
        foreach (var part in new[] { "title", "help", "tip", "kw" }) Assert.True(UiText.Has("hub.s.avatar_chooser." + part));
        Assert.Equal("look", SettingsCatalog.Find("avatar_chooser").Category);
        Assert.True(SettingsCatalog.Find("avatar_chooser").Simple);
    }

    [Theory]
    [InlineData(UiLanguage.English, "Hologram + smoke girl", "Not built yet")]
    [InlineData(UiLanguage.Hindi, "होलोग्राम + धुएँ वाली लड़की", "अभी बना नहीं")]
    [InlineData(UiLanguage.Hinglish, "Hologram + smoke wali ladki", "Abhi bana nahi")]
    public void The_cards_speak_the_screen_language(UiLanguage lang, string hologram, string notBuilt)
    {
        using var lng = UiText.OverrideForCurrentThread(lang);
        var (vm, _, _) = Make(Json(DefaultEntry, "{\"id\":\"vaani_blender\",\"path\":\"" + J(Path.Combine(_dir, "k.vrm")) + "\",\"inProgress\":true,\"nameKey\":\"avatar.chooser.e.vaani_blender.name\"}"));
        Assert.Equal(hologram, vm.Avatar.Chooser.Cards[0].NameText);
        Assert.StartsWith(notBuilt, vm.Avatar.Chooser.Cards[1].AvailabilityText);
    }

    // ---------------------------------------------------------------- the real Settings view (+ PNG when VAANI_AVATAR_PNG_DIR is set)

    [Theory]
    [InlineData(UiLanguage.English, "avatar-chooser-english.png")]
    [InlineData(UiLanguage.Hinglish, "avatar-chooser-hinglish.png")]
    [InlineData(UiLanguage.Hindi, "avatar-chooser-hindi.png")]
    public void The_chooser_card_renders_in_settings_look_with_automation_on_every_button(UiLanguage lang, string png)
    {
        // the product catalogue with its real paths when they are on this machine (D:\model, the Vaani Blender model); the installer's avatar
        // VRM (Vaani-Setup-extras) is copied into a temp avatar folder so the default card shows what an installed Vaani shows
        var extras = @"C:\Extras\model.vrm";
        if (File.Exists(extras)) File.Copy(extras, Path.Combine(AvatarFolder, Path.GetFileName(extras)));
        StaTestRunner.Run(() =>
        {
            using var _ = UiText.OverrideForCurrentThread(lang);
            var port = new AvatarMemoryPort();
            var vm = new SettingsViewModel(port, post: null, applyUiLanguage: _ => { });
            vm.LoadAsync().GetAwaiter().GetResult();
            vm.Avatar.Chooser.UseSource(() => new AvatarCatalogueSource(AvatarCatalogue.EmbeddedJson(), OverridePath, AvatarFolder, _dir, false));
            vm.Page.Navigate("look");
            vm.Page.IsSimple = true;
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm, 1280, 2400);
            view.Height = 2400; ViewTestHost.Settle(w);
            var panel = ViewTestHost.FindInTree<FrameworkElement>(view, "AvatarChooserPanel")!;
            Assert.True(panel.IsVisible);
            var buttons = ViewTestHost.Descendants<Button>(panel).ToList();
            Assert.Equal(2, buttons.Count);                                            // 1 Select (the built-in avatar) + Check again
            foreach (var b in buttons)
            {
                var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(b);
                Assert.False(string.IsNullOrWhiteSpace(peer.GetName()), "button without a name");
            }
            Assert.Equal(1, vm.Avatar.Chooser.Cards.Count);
            SavePng(CardOf(panel), png);
            w.Close();
        });
    }

    private static FrameworkElement CardOf(DependencyObject from)
    {
        for (var cur = VisualTreeHelper.GetParent(from); cur is not null; cur = VisualTreeHelper.GetParent(cur))
            if (cur is SettingCard c) return c;
        throw new InvalidOperationException("the chooser is not inside a SettingCard");
    }

    private static void SavePng(FrameworkElement el, string name)
    {
        if (Environment.GetEnvironmentVariable("VAANI_AVATAR_PNG_DIR") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        var w = (int)Math.Ceiling(el.ActualWidth); var h = (int)Math.Ceiling(el.ActualHeight);
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x0B, 0x14, 0x42)), null, new Rect(0, 0, w, h));
            dc.DrawRectangle(new VisualBrush(el) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, w, h));
        }
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(Path.Combine(dir, name));
        enc.Save(fs);
    }
}
