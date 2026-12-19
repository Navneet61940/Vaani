// QA 2026-12-18: HARD-04 (organize_folder + FolderOrganizer), HARD-06 (system_status), HARD-05 (research without any source is not "done").
// The organizer tests use a real temp folder: every rule of the safety contract is proven on real files.
using VAANI.App.Interact;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Native.Device;
using VAANI.Wiring.Actions;
using Xunit;

namespace VAANI.Tests.Actions;

public sealed class FolderOrganizerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vaani-org-" + Guid.NewGuid().ToString("N")[..8]);
    private string Inbox => Path.Combine(_root, "messy_inbox");
    private string Journals => Path.Combine(_root, "journals");

    public FolderOrganizerTests() { Directory.CreateDirectory(Inbox); }
    public void Dispose() { try { Directory.Delete(_root, true); } catch (Exception) { } }

    private string Put(string name, string content = "x", string? dir = null)
    {
        var p = Path.Combine(dir ?? Inbox, name);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
        return p;
    }

    [Fact]
    public void Sorts_loose_files_by_type_and_changes_no_content()
    {
        var a = Put("holiday.jpg", "IMG"); Put("report.pdf", "PDF"); Put("sales.csv", "A,B"); Put("notes.txt", "hi"); Put("song.mp3", "S"); Put("blob.xyz", "?");
        var plan = FolderOrganizer.Plan(Inbox, out var why)!;
        Assert.Equal("", why);
        Assert.Equal(6, plan.Moves.Count);
        var o = FolderOrganizer.Apply(plan, Journals, DateTimeOffset.UtcNow);
        Assert.Equal(6, o.Moved); Assert.Empty(o.Failed);
        Assert.Equal("IMG", File.ReadAllText(Path.Combine(Inbox, "Images", "holiday.jpg")));
        Assert.True(File.Exists(Path.Combine(Inbox, "PDFs", "report.pdf")));
        Assert.True(File.Exists(Path.Combine(Inbox, "Spreadsheets", "sales.csv")));
        Assert.True(File.Exists(Path.Combine(Inbox, "Documents", "notes.txt")));
        Assert.True(File.Exists(Path.Combine(Inbox, "Audio", "song.mp3")));
        Assert.True(File.Exists(Path.Combine(Inbox, "Other", "blob.xyz")));
        Assert.False(File.Exists(a));
    }

    [Fact]
    public void Programs_shortcuts_hidden_files_and_existing_folders_are_left_alone_and_counted()
    {
        Put("setup.exe"); Put("run.bat"); Put("link.lnk"); Put("tool.ps1"); Put("ok.png");
        var hidden = Put("secret.txt"); File.SetAttributes(hidden, FileAttributes.Hidden);
        var inner = Put("deep.jpg", "D", Path.Combine(Inbox, "OldStuff"));
        var plan = FolderOrganizer.Plan(Inbox, out _)!;
        Assert.Single(plan.Moves);
        Assert.Equal(4, plan.LeftPrograms); Assert.Equal(1, plan.LeftHidden); Assert.Equal(1, plan.LeftFolders);
        FolderOrganizer.Apply(plan, Journals, DateTimeOffset.UtcNow);
        Assert.True(File.Exists(Path.Combine(Inbox, "setup.exe"))); Assert.True(File.Exists(Path.Combine(Inbox, "link.lnk")));
        Assert.True(File.Exists(hidden)); Assert.True(File.Exists(inner));
        Assert.Equal("D", File.ReadAllText(inner));
    }

    [Fact]
    public void Never_overwrites_a_taken_name()
    {
        Put("a.jpg", "NEW");
        Put("a.jpg", "OLD", Path.Combine(Inbox, "Images"));
        var plan = FolderOrganizer.Plan(Inbox, out _)!;
        FolderOrganizer.Apply(plan, Journals, DateTimeOffset.UtcNow);
        Assert.Equal("OLD", File.ReadAllText(Path.Combine(Inbox, "Images", "a.jpg")));
        Assert.Equal("NEW", File.ReadAllText(Path.Combine(Inbox, "Images", "a (2).jpg")));
    }

    [Fact]
    public void A_file_called_like_a_category_is_not_replaced_by_a_folder()
    {
        Put("Images", "I am a file"); Put("x.png");
        var plan = FolderOrganizer.Plan(Inbox, out _)!;
        Assert.Contains(plan.Moves, m => m.To.Contains("Images (sorted)"));
        FolderOrganizer.Apply(plan, Journals, DateTimeOffset.UtcNow);
        // the file "Images" is an extension-less file: it goes to Other; no folder replaced it, and the png went to the side folder
        Assert.Equal("I am a file", File.ReadAllText(Path.Combine(Inbox, "Other", "Images")));
        Assert.True(File.Exists(Path.Combine(Inbox, "Images (sorted)", "x.png")));
    }

    [Fact]
    public void A_locked_file_stays_and_the_rest_continues()
    {
        var locked = Put("locked.pdf"); Put("free.pdf");
        var plan = FolderOrganizer.Plan(Inbox, out _)!;
        using var hold = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None);
        var o = FolderOrganizer.Apply(plan, Journals, DateTimeOffset.UtcNow);
        Assert.Equal(1, o.Moved);
        Assert.Single(o.Failed);
        Assert.True(File.Exists(locked));
        Assert.True(File.Exists(Path.Combine(Inbox, "PDFs", "free.pdf")));
    }

    [Fact]
    public void Undo_puts_every_file_back_and_removes_the_empty_category_folders()
    {
        var a = Put("a.jpg", "1"); var b = Put("b.pdf", "2"); var c = Put("c.csv", "3");
        FolderOrganizer.Apply(FolderOrganizer.Plan(Inbox, out _)!, Journals, DateTimeOffset.UtcNow);
        Assert.True(FolderOrganizer.HasUndo(Inbox, Journals));
        var u = FolderOrganizer.Undo(Inbox, Journals);
        Assert.Equal(3, u.Restored);
        Assert.Equal("1", File.ReadAllText(a)); Assert.Equal("2", File.ReadAllText(b)); Assert.Equal("3", File.ReadAllText(c));
        Assert.False(Directory.Exists(Path.Combine(Inbox, "Images")));
        Assert.False(FolderOrganizer.HasUndo(Inbox, Journals));   // an undone sort cannot be undone twice
        Assert.True(FolderOrganizer.Undo(Inbox, Journals).NoJournal);
    }

        [Fact]
    public void The_newest_sort_that_can_still_be_undone_is_found_without_naming_the_folder()
    {
        var journals = Path.Combine(_root, "journals_last");
        Assert.Null(FolderOrganizer.LastSortedFolder(journals));
        File.WriteAllBytes(Path.Combine(Inbox, "a.txt"), new byte[] { 1 });
        var plan = FolderOrganizer.Plan(Inbox, out _)!;
        FolderOrganizer.Apply(plan, journals, DateTimeOffset.UtcNow);
        Assert.Equal(Inbox.TrimEnd('\\', '/'), FolderOrganizer.LastSortedFolder(journals)!.TrimEnd('\\', '/'));
        FolderOrganizer.Undo(Inbox, journals);
        Assert.Null(FolderOrganizer.LastSortedFolder(journals));   // used up: nothing left to undo
    }

[Fact]
    public void Undo_never_overwrites_a_file_that_took_the_old_place()
    {
        var a = Put("a.jpg", "ORIGINAL");
        FolderOrganizer.Apply(FolderOrganizer.Plan(Inbox, out _)!, Journals, DateTimeOffset.UtcNow);
        File.WriteAllText(a, "SOMEONE ELSE");
        var u = FolderOrganizer.Undo(Inbox, Journals);
        Assert.Equal(0, u.Restored); Assert.Equal(1, u.Blocked);
        Assert.Equal("SOMEONE ELSE", File.ReadAllText(a));
        Assert.Equal("ORIGINAL", File.ReadAllText(Path.Combine(Inbox, "Images", "a.jpg")));
    }

    [Fact]
    public void Too_many_files_is_refused_not_half_done()
    {
        for (int i = 0; i <= FolderOrganizer.MaxFiles; i++) File.WriteAllText(Path.Combine(Inbox, $"f{i}.txt"), "");
        Assert.Null(FolderOrganizer.Plan(Inbox, out var why));
        Assert.Contains("more than", why);
        Assert.False(Directory.Exists(Path.Combine(Inbox, "Documents")));
    }

    [Fact]
    public void Plan_changes_nothing()
    {
        Put("a.jpg"); Put("b.pdf");
        var before = Directory.GetFileSystemEntries(Inbox).OrderBy(x => x).ToList();
        FolderOrganizer.Plan(Inbox, out _);
        Assert.Equal(before, Directory.GetFileSystemEntries(Inbox).OrderBy(x => x).ToList());
        Assert.False(Directory.Exists(Journals));
    }
}

public sealed class OrganizeFolderHandlerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vaani-orgh-" + Guid.NewGuid().ToString("N")[..8]);
    private string Inbox => Path.Combine(_root, "messy_inbox");
    private OrganizeFolderHandler H() => new(null, Path.Combine(_root, "journals"), Path.Combine(_root, "data"));
    private static ActionRequest Req(string target, string? mode = null) =>
        new("organize_folder", target, mode is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["mode"] = mode });

    public OrganizeFolderHandlerTests() { Directory.CreateDirectory(Inbox); }
    public void Dispose() { try { Directory.Delete(_root, true); } catch (Exception) { } }
    private void Put(string n) => File.WriteAllText(Path.Combine(Inbox, n), "x");

    [Fact]
    public void Catalogue_entry_is_level3_and_asks_every_time_and_handler_agrees()
    {
        var spec = ActionCatalog.Find("organize_folder")!;
        Assert.Equal(PermissionTier.Level3Execute, spec.Tier);
        Assert.True(spec.ConfirmsFirst);
        Assert.True(spec.AsksEachTime);
        Assert.Equal(spec.Tier, H().Tier);
        Assert.True(H().AsksEachTime);
        Assert.True(ActionCatalog.Check(Req(@"D:\x", "undo")).Ok);
    }

    [Fact]
    public async Task The_card_shows_the_exact_plan()
    {
        Put("a.jpg"); Put("b.jpg"); Put("c.pdf"); Put("d.exe");
        Assert.Null(await H().PrepareAsync(Req(Inbox), LanguageCode.English, default));
        var risk = H().RiskOf(Req(Inbox), LanguageCode.English);
        Assert.Equal(PermissionTier.Level3Execute, risk.Tier);
        Assert.True(risk.AsksEachTime);
        Assert.Contains("3 loose files", risk.ConfirmLine);
        Assert.Contains("Images 2", risk.ConfirmLine); Assert.Contains("PDFs 1", risk.ConfirmLine);
        Assert.Contains("nothing is deleted or overwritten", risk.ConfirmLine);
        Assert.Contains("1 programs or shortcuts stay", risk.ConfirmLine);
        Assert.True(Directory.GetFiles(Inbox).Length == 4);   // asking moved nothing
    }

    [Fact]
    public async Task Nothing_runs_without_the_yes_and_the_yes_moves_the_files()
    {
        Put("a.jpg"); Put("b.pdf");
        var refused = await H().RunAsync(Req(Inbox), userApproved: false, LanguageCode.English, default);
        Assert.False(refused.Succeeded);
        Assert.True(File.Exists(Path.Combine(Inbox, "a.jpg")));
        var done = await H().RunAsync(Req(Inbox), userApproved: true, LanguageCode.English, default);
        Assert.True(done.Succeeded);
        Assert.Contains("Sorted 2 files", done.Spoken);
        Assert.True(File.Exists(Path.Combine(Inbox, "Images", "a.jpg")));
        var back = await H().RunAsync(Req(Inbox, "undo"), true, LanguageCode.English, default);
        Assert.True(back.Succeeded);
        Assert.True(File.Exists(Path.Combine(Inbox, "a.jpg")));
    }

    [Fact]
    public async Task Refuses_before_asking_when_it_cannot_or_need_not_act()
    {
        Assert.Contains("does not", (await H().PrepareAsync(Req(Path.Combine(_root, "nope")), LanguageCode.English, default))!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("nothing to sort", (await H().PrepareAsync(Req(Inbox), LanguageCode.English, default))!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("no earlier sort", (await H().PrepareAsync(Req(Inbox, "undo"), LanguageCode.English, default))!, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(await H().PrepareAsync(Req(Inbox, "delete_all"), LanguageCode.English, default));
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Assert.Contains("system folders", (await H().PrepareAsync(Req(win), LanguageCode.English, default))!);
        Assert.NotNull(await H().PrepareAsync(Req(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), LanguageCode.English, default));
        Assert.NotNull(await H().PrepareAsync(Req(@"C:\"), LanguageCode.English, default));
    }

    [Fact]
    public async Task Vaani_own_data_folder_is_never_sorted()
    {
        var data = Path.Combine(_root, "data"); Directory.CreateDirectory(data); File.WriteAllText(Path.Combine(data, "x.json"), "{}");
        Assert.NotNull(await H().PrepareAsync(Req(data), LanguageCode.English, default));
        var r = await H().RunAsync(Req(data), true, LanguageCode.English, default);
        Assert.False(r.Succeeded);
        Assert.True(File.Exists(Path.Combine(data, "x.json")));
    }

    [Fact]
    public void Description_has_no_word_the_destructive_guard_reacts_to()
    {
        var d = H().Describe(Req(Inbox)).ToLowerInvariant();
        foreach (var w in new[] { "delete", "remove", "erase", "wipe", "format", "overwrite" }) Assert.DoesNotContain(w, d);
    }
}

public sealed class SystemStatusHandlerTests
{
    private sealed class Fake(SystemMetrics? m) : ISystemMetrics { public SystemMetrics? Read() => m; }

    private static readonly SystemMetrics Sample = new(37, 32L * 1073741824, 11L * 1073741824,
        new[] { new DiskUsage("C:", 476L * 1073741824, 120L * 1073741824), new DiskUsage("D:", 931L * 1073741824, 277L * 1073741824) },
        new[] { new ProcessUsage("chrome", 14, 2254857830, 4.2), new ProcessUsage("Vaani", 1, 400L * 1048576, 1.0) },
        new[] { new ProcessUsage("chrome", 14, 2254857830, 4.2) }, TimeSpan.FromHours(51));

    [Fact]
    public async Task Reads_real_numbers_in_three_languages_and_is_level1()
    {
        Assert.Equal(PermissionTier.Level1Read, ActionCatalog.Find("system_status")!.Tier);
        var h = new SystemStatusHandler(new Fake(Sample));
        Assert.Equal(PermissionTier.Level1Read, h.Tier);
        var en = await h.RunAsync(new("system_status", "", new Dictionary<string, string>()), false, LanguageCode.English, default);
        Assert.True(en.Succeeded);
        Assert.Contains("CPU is 37% busy", en.Spoken); Assert.Contains("11.0 of 32.0 GB", en.Spoken);
        Assert.Contains("C: 120 GB free of 476 GB", en.Spoken); Assert.Contains("chrome (14) 2.1 GB", en.Spoken); Assert.Contains("on for 2 d 3 h", en.Spoken);
        var hg = await h.RunAsync(new("system_status", "", new Dictionary<string, string>()), false, LanguageCode.Hinglish, default);
        Assert.Contains("CPU 37% busy hai", hg.Spoken);
        var hi = await h.RunAsync(new("system_status", "", new Dictionary<string, string>()), false, LanguageCode.Hindi, default);
        Assert.Contains("व्यस्त", hi.Spoken);
    }

    [Fact]
    public async Task Never_invents_a_number_when_windows_gives_none()
    {
        var none = await new SystemStatusHandler(new Fake(null)).RunAsync(new("system_status", "", new Dictionary<string, string>()), false, LanguageCode.English, default);
        Assert.False(none.Succeeded);
        var off = await new SystemStatusHandler(null).RunAsync(new("system_status", "", new Dictionary<string, string>()), false, LanguageCode.English, default);
        Assert.False(off.Succeeded);
        var partial = await new SystemStatusHandler(new Fake(new SystemMetrics(null, null, null, Array.Empty<DiskUsage>(), Array.Empty<ProcessUsage>(), Array.Empty<ProcessUsage>(), null)))
            .RunAsync(new("system_status", "", new Dictionary<string, string>()), false, LanguageCode.English, default);
        Assert.DoesNotContain("CPU", partial.Spoken ?? "");
    }

    [Fact]
    public void The_real_windows_reader_returns_measured_numbers()
    {
        if (!OperatingSystem.IsWindows()) return;
        var m = new WindowsSystemMetrics().Read();
        Assert.NotNull(m);
        Assert.InRange(m!.CpuPercent!.Value, 0, 100);
        Assert.True(m.RamTotalBytes > 1L << 30);
        Assert.InRange(m.RamUsedBytes!.Value, 1, m.RamTotalBytes!.Value);
        Assert.NotEmpty(m.Disks);
        Assert.All(m.Disks, d => Assert.InRange(d.FreeBytes, 0, d.TotalBytes));
        Assert.NotEmpty(m.TopByMemory);
        Assert.All(m.TopByMemory, p => Assert.DoesNotContain("\\", p.Name));   // names only, never a path
        Assert.True(m.Uptime > TimeSpan.Zero);
    }
}

public sealed class ResearchNoEvidenceTests
{
    private static ResearchRunResult R(int local, WebResearchStatus web) =>
        new(ResearchStatus.Ok, null, @"C:\r\topic.md", "ok", local, null) { Web = web };

    [Theory]
    [InlineData(0, WebResearchStatus.Disabled, true)]
    [InlineData(0, WebResearchStatus.NotConfigured, true)]
    [InlineData(0, WebResearchStatus.NoResults, true)]
    [InlineData(0, WebResearchStatus.Failed, true)]
    [InlineData(0, WebResearchStatus.Used, false)]
    [InlineData(3, WebResearchStatus.Disabled, false)]
    [InlineData(2, WebResearchStatus.Used, false)]
    public void Only_a_run_with_no_source_at_all_is_not_a_result(int local, WebResearchStatus web, bool noEvidence) =>
        Assert.Equal(noEvidence, ResearchWorkRunner.NoEvidence(R(local, web)));

    [Fact]
    public void The_honest_note_says_why_names_the_fix_and_never_calls_the_outline_a_report()
    {
        var off = ResearchWorkRunner.NoEvidenceNote(LanguageCode.English, R(0, WebResearchStatus.Disabled));
        Assert.Contains("internet search is switched off", off); Assert.Contains("web search on karo", off); Assert.Contains("not a research report", off);
        var failed = ResearchWorkRunner.NoEvidenceNote(LanguageCode.Hinglish, R(0, WebResearchStatus.Failed));
        Assert.Contains("research nahi kar payi", failed);
        Assert.DoesNotContain("web search on karo", failed);
        Assert.Contains("research report nahi hai", failed);
    }
}
