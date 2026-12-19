// SU 2026-12-14: Settings > Skills & Plugins against a fake ISkillLibraryPort - multi-zip import with progress and per-item failures, folders,
// cancel, the skill pack picker, enable / disable, remove with confirmation, filters, the not-connected state, and large libraries.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Core.Skills;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using Xunit;

namespace VAANI.Tests.Shell.SettingsHub;

public sealed class SkillsPageViewModelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-skills-test-" + Guid.NewGuid().ToString("N"));

    public SkillsPageViewModelTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private string Touch(string relative)
    {
        var p = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, "zip");
        return p;
    }

    private static async Task<SkillsPageViewModel> Page(ISkillLibraryPort lib)
    {
        var vm = new SkillsPageViewModel(() => lib);
        await vm.RebindAsync();
        return vm;
    }

    // ---------------- reading ----------------

    [Fact]
    public async Task The_library_is_read_off_the_calling_thread_and_counted()
    {
        var lib = FakeSkillLibrary.Big(12, 10);
        var caller = Environment.CurrentManagedThreadId;
        var vm = await Page(lib);
        Assert.NotEqual(caller, lib.ManagedThreadOfLastRead);
        Assert.Equal(12, vm.PackCount);
        Assert.Equal(120, vm.SkillCount);
        Assert.Equal(lib.PackList.Count(p => p.Enabled), vm.EnabledCount);
        Assert.True(vm.HasPacks);
        Assert.False(vm.IsEmpty);
        Assert.Contains("12", vm.HeaderText);
        Assert.Equal(vm.Visible.Select(p => p.Name).OrderBy(n => n, NaturalNameComparer.Instance), vm.Visible.Select(p => p.Name));
    }

    [Fact]
    public async Task No_engine_means_a_plain_not_connected_state_and_no_actions()
    {
        var vm = new SkillsPageViewModel();
        await vm.RebindAsync();
        Assert.False(vm.IsAvailable);
        Assert.False(vm.IsEmpty);
        Assert.False(string.IsNullOrWhiteSpace(vm.UnavailableText));
        Assert.False(vm.ChooseZipsCommand.CanExecute(null));
        Assert.False(vm.HasSkillPack);
        await vm.ImportPathsAsync(new[] { Touch("a.zip") });
        Assert.Empty(vm.Results);
    }

    [Fact]
    public async Task An_empty_library_shows_the_friendly_empty_state()
    {
        var vm = await Page(new FakeSkillLibrary());
        Assert.True(vm.IsEmpty);
        Assert.False(vm.HasPacks);
        Assert.False(vm.NoMatches);
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.Hinglish);
        Assert.Contains("Vaani", UiText.Get("skills.empty.text"));
    }

    [Fact]
    public async Task Attach_later_picks_up_the_engine()
    {
        var vm = new SkillsPageViewModel();
        await vm.RebindAsync();
        var lib = FakeSkillLibrary.Big(3, 2);
        vm.Attach(() => lib);
        for (var i = 0; i < 100 && vm.PackCount != 3; i++) await Task.Delay(10);
        Assert.True(vm.IsAvailable);
        Assert.Equal(3, vm.PackCount);
    }

    [Fact]
    public async Task The_engine_Changed_event_refreshes_the_list()
    {
        var lib = FakeSkillLibrary.Big(2, 2);
        var vm = await Page(lib);
        lib.RemovePack(lib.PackList[0].Id);
        for (var i = 0; i < 100 && vm.PackCount != 1; i++) await Task.Delay(10);
        Assert.Equal(1, vm.PackCount);
    }

    // ---------------- filters ----------------

    [Fact]
    public async Task Search_and_filter_chips_narrow_the_list()
    {
        var lib = FakeSkillLibrary.Big(24, 3);
        var vm = await Page(lib);
        vm.SearchText = "figma";
        Assert.All(vm.Visible, p => Assert.Contains("figma", p.Id));
        Assert.NotEmpty(vm.Visible);
        vm.SearchText = "";
        vm.FilterDisabled = true;
        Assert.All(vm.Visible, p => Assert.False(p.Enabled));
        vm.FilterEnabled = true;                                   // both = every pack
        Assert.Equal(24, vm.Visible.Count);
        vm.FilterDisabled = false;
        Assert.All(vm.Visible, p => Assert.True(p.Enabled));
        vm.FilterEnabled = false;
        vm.FilterHasScripts = true;
        Assert.All(vm.Visible, p => Assert.True(p.Info.Scripts + p.Info.Hooks + p.Info.McpServers > 0));
        vm.FilterHasScripts = false;
        vm.FilterImportedByMe = true;
        Assert.All(vm.Visible, p => Assert.False(SkillText.IsFromSkillPack(p.Info.Source)));
        vm.SearchText = "no-such-pack-zz";
        Assert.True(vm.NoMatches);
        vm.ClearSearchCommand.Execute(null);
        Assert.False(vm.NoMatches);
    }

    [Fact]
    public async Task Filtering_a_big_library_stays_fast()
    {
        var vm = await Page(FakeSkillLibrary.Big(400, 4));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        foreach (var q in new[] { "a", "ad", "ado", "adob", "adobe", "", "git", "" }) vm.SearchText = q;
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds < 1500, "search took " + sw.ElapsedMilliseconds + " ms");
    }

    // ---------------- dropped / picked paths ----------------

    [Fact]
    public void Dropped_zips_and_folders_expand_to_zip_files_and_everything_else_gets_a_plain_reason()
    {
        var a = Touch("a.zip");
        var b = Touch(@"folder\b.zip");
        var c = Touch(@"folder\inner\c.zip");
        Touch(@"folder\inner\deep\d.zip");                         // two levels down: not taken
        var txt = Touch("notes.txt");
        Directory.CreateDirectory(Path.Combine(_dir, "empty"));
        var (zips, refused) = SkillsPageViewModel.ExpandDropped(new[] { a, a, Path.Combine(_dir, "folder"), txt, Path.Combine(_dir, "empty"), Path.Combine(_dir, "gone.zip") });
        Assert.Equal(new[] { a, b, c }.OrderBy(x => x), zips.OrderBy(x => x));
        Assert.Equal(3, refused.Count);
        Assert.All(refused, r => { Assert.False(r.Ok); Assert.False(string.IsNullOrWhiteSpace(r.Message)); });
        Assert.Contains(refused, r => r.Source == txt);
    }

    [Fact]
    public async Task Several_zips_import_in_one_go_with_progress_and_a_result_per_item()
    {
        var lib = new FakeSkillLibrary();
        var vm = await Page(lib);
        var progress = new List<string>();
        var busySeen = false;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SkillsPageViewModel.ProgressText) && vm.ProgressText.Length > 0) progress.Add(vm.ProgressText);
            if (e.PropertyName == nameof(SkillsPageViewModel.IsBusy) && vm.IsBusy) busySeen = true;
        };
        await vm.ImportPathsAsync(new[] { Touch("writer.zip"), Touch("bad-one.zip"), Touch("excel.zip"), Touch("readme.md") });
        Assert.True(busySeen);
        Assert.False(vm.IsBusy);
        Assert.Equal(4, vm.Results.Count);
        Assert.Equal(2, vm.Results.Count(r => r.Ok));
        Assert.Contains(vm.Results, r => !r.Ok && r.Name == "bad-one.zip" && r.Message.Contains("SKILL.md"));
        Assert.Contains(vm.Results, r => !r.Ok && r.Name == "readme.md");
        Assert.True(progress.Count >= 2, "progress: " + string.Join(" | ", progress));
        Assert.Equal(1.0, vm.ProgressValue);
        Assert.Equal(2, vm.PackCount);
        Assert.Single(lib.Calls, c => c.StartsWith("zips:", StringComparison.Ordinal));
        Assert.Contains("2", vm.StatusText);
        Assert.True(vm.HasResults);
        vm.ClearResultsCommand.Execute(null);
        Assert.False(vm.HasResults);
    }

    [Fact]
    public async Task The_picker_imports_what_was_picked_and_a_cancelled_picker_does_nothing()
    {
        var lib = new FakeSkillLibrary();
        var vm = await Page(lib);
        vm.PickZips = () => null;
        vm.ChooseZipsCommand.Execute(null);
        Assert.Empty(lib.Calls);
        var z = Touch("one.zip");
        vm.PickZips = () => new[] { z };
        vm.ChooseZipsCommand.Execute(null);
        for (var i = 0; i < 200 && vm.PackCount == 0; i++) await Task.Delay(10);
        Assert.Equal(1, vm.PackCount);
    }

    [Fact]
    public async Task Cancel_stops_the_import_and_says_so()
    {
        var lib = new FakeSkillLibrary { PerItemDelay = TimeSpan.FromMilliseconds(300) };
        var vm = await Page(lib);
        var t = vm.ImportPathsAsync(Enumerable.Range(0, 10).Select(i => Touch("p" + i + ".zip")).ToList());
        for (var i = 0; i < 100 && !vm.IsBusy; i++) await Task.Delay(10);
        Assert.True(vm.CancelCommand.CanExecute(null));
        vm.CancelCommand.Execute(null);
        await t;
        Assert.False(vm.IsBusy);
        Assert.Equal(UiText.Get("skills.import.cancelled"), vm.StatusText);
        Assert.True(lib.PackList.Count < 10);
    }

    [Fact]
    public async Task An_engine_failure_during_import_is_reported_in_words()
    {
        var vm = await Page(new ThrowingLibrary());
        await vm.ImportPathsAsync(new[] { Touch("x.zip") });
        Assert.Contains("disk is full", vm.StatusText);
        Assert.False(vm.IsBusy);
    }

    private sealed class ThrowingLibrary : ISkillLibraryPort
    {
        public event EventHandler? Changed { add { } remove { } }
        public IReadOnlyList<SkillPackInfo> Packs() => Array.Empty<SkillPackInfo>();
        public IReadOnlyList<SkillInfo> Skills(string packId) => throw new IOException("the pack folder is gone");
        public Task<ImportReport> ImportZipsAsync(IReadOnlyList<string> zipPaths, IProgress<ImportProgress>? progress, CancellationToken ct) => throw new IOException("the disk is full");
        public Task<ImportReport> ImportFromSkillPackAsync(string f, IReadOnlyList<string>? ids, IProgress<ImportProgress>? progress, CancellationToken ct) => throw new IOException("the disk is full");
        public string? FindSkillPackSkillsFolder() => null;
        public void SetPackEnabled(string packId, bool enabled) { }
        public void SetSkillEnabled(string skillId, bool enabled) { }
        public void RemovePack(string packId) { }
    }

    // ---------------- skill pack ----------------

    [Fact]
    public async Task The_SkillPack_button_shows_only_when_a_SkillPack_skills_folder_exists()
    {
        Assert.False((await Page(new FakeSkillLibrary())).HasSkillPack);
        var vm = await Page(new FakeSkillLibrary { SkillPackFolder = @"D:\SkillPacks\skills" });
        Assert.True(vm.HasSkillPack);
        Assert.True(vm.OpenSkillPackCommand.CanExecute(null));
    }

    [Fact]
    public async Task The_SkillPack_picker_lists_packs_marks_the_ones_already_imported_and_preselects_the_new_ones()
    {
        var lib = new FakeSkillLibrary { SkillPackFolder = @"D:\SkillPacks\skills" };
        lib.PackList.Add(FakeSkillLibrary.Pack("adobe", source: "skill pack"));
        lib.SkillPackPacks = new() { FakeSkillLibrary.Pack("adobe", 26), FakeSkillLibrary.Pack("canva", 5), FakeSkillLibrary.Pack("docx", 3) };
        var vm = await Page(lib);
        await vm.OpenSkillPackPickerAsync();
        Assert.True(vm.SkillPackPickerOpen);
        var n = vm.SkillPack;
        Assert.Equal(3, n.All.Count);
        Assert.True(n.All.Single(c => c.Info.Id == "adobe").AlreadyImported);
        Assert.False(n.All.Single(c => c.Info.Id == "adobe").IsSelected);
        Assert.Equal(new[] { "canva", "docx" }, n.SelectedIds.OrderBy(x => x));
        Assert.Equal("adobe", n.All.Last().Info.Id);               // new packs first
        Assert.Contains("2", n.SelectedText);
    }

    [Fact]
    public async Task SkillPack_picker_search_and_select_all_none_work_on_what_is_shown()
    {
        var lib = new FakeSkillLibrary { SkillPackFolder = @"D:\N\skills", SkillPackPacks = Enumerable.Range(0, 20).Select(i => FakeSkillLibrary.Pack((i % 2 == 0 ? "design-" : "code-") + i)).ToList() };
        var vm = await Page(lib);
        await vm.OpenSkillPackPickerAsync();
        vm.SkillPack.SelectNoneCommand.Execute(null);
        Assert.Equal(0, vm.SkillPack.SelectedCount);
        Assert.False(vm.ImportSkillPackSelectedCommand.CanExecute(null));
        vm.SkillPack.SearchText = "design";
        Assert.Equal(10, vm.SkillPack.Visible.Count);
        vm.SkillPack.SelectAllCommand.Execute(null);
        Assert.Equal(10, vm.SkillPack.SelectedCount);
        Assert.All(vm.SkillPack.SelectedIds, id => Assert.StartsWith("design-", id));
        Assert.True(vm.ImportSkillPackSelectedCommand.CanExecute(null));
    }

    [Fact]
    public async Task Copying_from_SkillPack_passes_the_folder_and_the_chosen_packs_and_closes_the_picker()
    {
        var lib = new FakeSkillLibrary { SkillPackFolder = @"D:\SkillPacks\skills", SkillPackPacks = new() { FakeSkillLibrary.Pack("canva"), FakeSkillLibrary.Pack("docx") } };
        var vm = await Page(lib);
        await vm.OpenSkillPackPickerAsync();
        vm.SkillPack.All.Single(c => c.Info.Id == "docx").IsSelected = false;
        await vm.ImportFromSkillPackAsync(vm.SkillPack.SelectedIds);
        Assert.False(vm.SkillPackPickerOpen);
        Assert.Contains(@"skillpack:D:\SkillPacks\skills:canva", lib.Calls);
        Assert.Equal(1, vm.PackCount);
        Assert.Single(vm.Results);
        Assert.True(vm.Results[0].Ok);
    }

    [Fact]
    public async Task A_SkillPack_folder_that_cannot_be_read_says_so_in_the_picker()
    {
        var lib = new FakeSkillLibrary { SkillPackFolder = @"D:\Broken\skills", SkillPackPacks = null };
        var vm = await Page(lib);
        await vm.OpenSkillPackPickerAsync();
        Assert.True(vm.SkillPackPickerOpen);
        Assert.False(vm.SkillPack.HasList);
        Assert.Contains(@"D:\Broken\skills", vm.SkillPack.StatusText);
        vm.CloseSkillPackCommand.Execute(null);
        Assert.False(vm.SkillPackPickerOpen);
    }

    [Fact]
    public async Task The_default_SkillPack_reader_parses_index_json_and_sums_the_pack_sizes()
    {
        File.WriteAllText(Path.Combine(_dir, "index.json"), "{\"version\":1,\"packs\":[{\"pack\":\"adobe\",\"skills\":26,\"commands\":0,\"agents\":0,\"hooks\":0,\"mcp\":1,\"scripts\":2},{\"pack\":\"docx\",\"skills\":3}]}");
        Directory.CreateDirectory(Path.Combine(_dir, "packs", "adobe", "skills"));
        File.WriteAllBytes(Path.Combine(_dir, "packs", "adobe", "skills", "SKILL.md"), new byte[2048]);
        File.WriteAllBytes(Path.Combine(_dir, "packs", "adobe", "README.md"), new byte[1000]);
        var list = await SkillPackIndexReader.ReadAsync(_dir, CancellationToken.None);
        Assert.NotNull(list);
        Assert.Equal(2, list!.Count);
        var adobe = list.Single(p => p.Id == "adobe");
        Assert.Equal(26, adobe.Skills); Assert.Equal(1, adobe.McpServers); Assert.Equal(2, adobe.Scripts); Assert.Equal(3048, adobe.SizeBytes);
        Assert.Equal(0, list.Single(p => p.Id == "docx").SizeBytes);
        Assert.Null(await SkillPackIndexReader.ReadAsync(Path.Combine(_dir, "nope"), CancellationToken.None));
        File.WriteAllText(Path.Combine(_dir, "index.json"), "{ not json");
        Assert.Null(await SkillPackIndexReader.ReadAsync(_dir, CancellationToken.None));
    }

    [Fact]
    public async Task An_engine_without_its_own_lister_gets_the_default_reader_through_the_interface()
    {
        File.WriteAllText(Path.Combine(_dir, "index.json"), "{\"packs\":[{\"pack\":\"one\",\"skills\":1}]}");
        ISkillLibraryPort port = new ThrowingLibrary();               // does not override ListSkillPackPacksAsync
        var list = await port.ListSkillPackPacksAsync(_dir, CancellationToken.None);
        Assert.Equal("one", Assert.Single(list!).Id);
    }

    // ---------------- enable / disable / remove ----------------

    [Fact]
    public async Task A_pack_switch_writes_through_the_engine_and_a_refusal_goes_back_with_a_reason()
    {
        var lib = FakeSkillLibrary.Big(3, 2);
        var vm = await Page(lib);
        var p = vm.Visible.First(x => x.Enabled);
        p.Enabled = false;
        for (var i = 0; i < 100 && !lib.Calls.Contains("pack:" + p.Id + "=False"); i++) await Task.Delay(10);
        Assert.Contains("pack:" + p.Id + "=False", lib.Calls);
        lib.ThrowOnEnable = true;
        p.Enabled = true;
        for (var i = 0; i < 100 && vm.StatusText.Length == 0 || i < 100 && !vm.StatusText.Contains("read-only"); i++) await Task.Delay(10);
        Assert.False(p.Enabled);
        Assert.Contains("read-only", vm.StatusText);
    }

    [Fact]
    public async Task Skills_are_read_only_when_the_expander_opens_and_their_switches_write_through()
    {
        var lib = FakeSkillLibrary.Big(2, 5);
        var vm = await Page(lib);
        Assert.Equal(0, lib.SkillReads);
        var p = vm.Visible[0];
        p.IsExpanded = true;
        for (var i = 0; i < 100 && !p.SkillsLoaded; i++) await Task.Delay(10);
        Assert.Equal(1, lib.SkillReads);
        Assert.Equal(5, p.SkillItems.Count);
        p.IsExpanded = false; p.IsExpanded = true;                 // opening again does not read again
        Assert.Equal(1, lib.SkillReads);
        p.SkillItems[2].Enabled = false;
        for (var i = 0; i < 100 && !lib.Calls.Any(c => c.StartsWith("skill:", StringComparison.Ordinal)); i++) await Task.Delay(10);
        Assert.Contains("skill:" + p.SkillItems[2].Info.Id + "=False", lib.Calls);
    }

    [Fact]
    public async Task A_pack_whose_skills_cannot_be_read_says_so()
    {
        var vm = new SkillsPageViewModel(() => new PackOnlyLibrary());
        await vm.RebindAsync();
        var p = vm.Visible.Single();
        p.IsExpanded = true;
        for (var i = 0; i < 100 && p.SkillsNote.Length == 0; i++) await Task.Delay(10);
        Assert.Contains("gone", p.SkillsNote);
    }

    private sealed class PackOnlyLibrary : ISkillLibraryPort
    {
        public event EventHandler? Changed { add { } remove { } }
        public IReadOnlyList<SkillPackInfo> Packs() => new[] { FakeSkillLibrary.Pack("solo") };
        public IReadOnlyList<SkillInfo> Skills(string packId) => throw new IOException("the pack folder is gone");
        public Task<ImportReport> ImportZipsAsync(IReadOnlyList<string> zipPaths, IProgress<ImportProgress>? progress, CancellationToken ct) => Task.FromResult(new ImportReport(Array.Empty<ImportItemResult>()));
        public Task<ImportReport> ImportFromSkillPackAsync(string f, IReadOnlyList<string>? ids, IProgress<ImportProgress>? progress, CancellationToken ct) => Task.FromResult(new ImportReport(Array.Empty<ImportItemResult>()));
        public string? FindSkillPackSkillsFolder() => null;
        public void SetPackEnabled(string packId, bool enabled) { }
        public void SetSkillEnabled(string skillId, bool enabled) { }
        public void RemovePack(string packId) { }
    }

    [Fact]
    public async Task Remove_asks_first_keep_it_changes_nothing_and_yes_removes()
    {
        var lib = FakeSkillLibrary.Big(3, 2);
        var vm = await Page(lib);
        var p = vm.Visible[1];
        p.AskRemoveCommand.Execute(null);
        Assert.True(p.ConfirmingRemove);
        Assert.Contains(p.Name, p.ConfirmText);
        p.CancelRemoveCommand.Execute(null);
        Assert.False(p.ConfirmingRemove);
        Assert.DoesNotContain(lib.Calls, c => c.StartsWith("remove:", StringComparison.Ordinal));
        p.AskRemoveCommand.Execute(null);
        await vm.RemoveAsync(p);
        Assert.Contains("remove:" + p.Id, lib.Calls);
        Assert.Equal(2, vm.PackCount);
        Assert.DoesNotContain(vm.Visible, x => x.Id == p.Id);
        Assert.Contains(p.Name, vm.StatusText);
    }

    // ---------------- texts ----------------

    [Fact]
    public void Pack_texts_are_plain_and_name_scripts_as_asking_first()
    {
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
        var info = FakeSkillLibrary.Pack("pdf-tools", 12, scripts: 1, hooks: 2, mcp: 1, commands: 1, size: 2_500_000);
        Assert.Equal("12 skills · 1 command", SkillText.Counts(info));
        Assert.Equal("Has 1 script, 2 hooks, 1 tool server - asks before running", SkillText.RunnableParts(info));
        Assert.Equal("2.4 MB", SkillText.Size(2_500_000));
        Assert.Equal("1.9 KB", SkillText.Size(1950));
        Assert.Equal("-", SkillText.Size(0));
        Assert.Equal("", SkillText.RunnableParts(FakeSkillLibrary.Pack("safe")));
    }

    [Theory]
    [InlineData("pack 2", "pack 10")]
    [InlineData("Adobe", "canva")]
    [InlineData("pack 02", "pack 3")]
    [InlineData("a", "a1")]
    public void Names_sort_the_way_people_read_them(string first, string second)
    {
        Assert.True(NaturalNameComparer.Instance.Compare(first, second) < 0);
        Assert.True(NaturalNameComparer.Instance.Compare(second, first) > 0);
        Assert.Equal(0, NaturalNameComparer.Instance.Compare(first, first));
    }

    [Theory]
    [InlineData(SkillTrust.Reviewed, "ok")]
    [InlineData(SkillTrust.Imported, "info")]
    [InlineData(SkillTrust.Unknown, "warn")]
    [InlineData(SkillTrust.Blocked, "bad")]
    public async Task Trust_badges_have_a_tone_and_a_word(SkillTrust trust, string tone)
    {
        var lib = new FakeSkillLibrary(); lib.PackList.Add(FakeSkillLibrary.Pack("p", trust: trust));
        var vm = await Page(lib);
        Assert.Equal(tone, vm.Visible[0].TrustTone);
        Assert.False(vm.Visible[0].TrustText.StartsWith('['));
        Assert.Equal(trust == SkillTrust.Blocked, vm.Visible[0].IsBlocked);
    }

    [Fact]
    public async Task A_pack_that_reports_a_problem_shows_it()
    {
        var lib = new FakeSkillLibrary(); lib.PackList.Add(FakeSkillLibrary.Pack("broken") with { Health = "SKILL.md is missing", Enabled = false });
        var vm = await Page(lib);
        Assert.Contains("SKILL.md is missing", vm.Visible[0].HealthText);
    }
}
