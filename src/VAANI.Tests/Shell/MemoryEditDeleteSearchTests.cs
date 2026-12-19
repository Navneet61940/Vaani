// Owner 2026-12-17 (open list item 2): the Memory (Yaaddaasht) tab can search, edit and delete saved notes. Real store (sqlite in a temp folder) + the view-model.
using VAANI.App.Interact;
using VAANI.Core.Models;
using VAANI.Memory;
using VAANI.Storage;
using VAANI.Shell.Ports;
using VAANI.Shell.ViewModels;
using Xunit;

namespace VAANI.Tests.Shell;

public sealed class MemoryEditDeleteSearchTests : IDisposable
{
    private readonly string _dir; private readonly VaaniDatabase _db; private readonly MemoryService _svc; private readonly MemoryNotesSource _src;

    public MemoryEditDeleteSearchTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "vaani-memedit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _db = new VaaniDatabase(Path.Combine(_dir, "m.db")); _db.InitializeAsync().GetAwaiter().GetResult();
        _svc = new MemoryService(_db); _src = new MemoryNotesSource(_svc);
    }
    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); try { Directory.Delete(_dir, true); } catch { } }

    private sealed class Port(MemoryNotesSource src) : IMemoryNotesPort
    {
        public event Action? NotesMayHaveChanged;
        public async Task<PortResult<IReadOnlyList<StoredMemoryNote>>> ListAsync(CancellationToken ct)
            => PortResult<IReadOnlyList<StoredMemoryNote>>.Ok((await src.ListStoredNotesAsync(ct)).Select(n => new StoredMemoryNote(n.Id, n.Text, n.UpdatedAtUtc)).ToList());
        public async Task<PortResult<bool>> UpdateAsync(string id, string text, CancellationToken ct) { var r = await src.UpdateStoredNoteAsync(id, text, ct); NotesMayHaveChanged?.Invoke(); return PortResult<bool>.Ok(r); }
        public async Task<PortResult<bool>> DeleteAsync(string id, CancellationToken ct) { var r = await src.DeleteStoredNoteAsync(id, ct); NotesMayHaveChanged?.Invoke(); return PortResult<bool>.Ok(r); }
    }

    private async Task<(MemoryViewModel Vm, string IdA)> Rig()
    {
        var a = await _svc.AddAsync("trip", "Goa ka trip 5 January ko hai", "user_preference", MemorySource.UserExplicit);
        await _svc.AddAsync("doctor", "Doctor ka appointment Monday subah", "user_preference", MemorySource.UserExplicit);
        var conv = new ConversationViewModel(new VAANI.Shell.UnavailableConversationPort(), new VAANI.Shell.UnavailableVoicePort(), new MicViewModel(), new LanguageChipViewModel(), x => x());
        var vm = new MemoryViewModel(conv, new Port(_src), x => x());
        await vm.RefreshAsync();
        return (vm, a.Id);
    }

    [Fact] public async Task Saved_notes_carry_their_id_and_can_be_changed()
    {
        var (vm, _) = await Rig();
        Assert.Equal(2, vm.Items.Count); Assert.All(vm.Items, i => Assert.True(i.CanChange));
    }

    [Fact] public async Task Search_filters_case_insensitively_and_clearing_it_brings_everything_back()
    {
        var (vm, _) = await Rig();
        vm.SearchText = "GOA"; Assert.Single(vm.Items); Assert.Contains("Goa", vm.Items[0].Text);
        vm.SearchText = ""; Assert.Equal(2, vm.Items.Count);
    }

    [Fact] public async Task A_search_with_no_match_says_so_and_does_not_look_like_an_empty_memory()
    {
        var (vm, _) = await Rig();
        vm.SearchText = "zzzz-nothing";
        Assert.Empty(vm.Items); Assert.True(vm.NoMatch); Assert.True(vm.HasNotes);
    }

    [Fact] public async Task Edit_changes_the_note_in_the_store_and_the_list()
    {
        var (vm, _) = await Rig();
        var item = vm.Items.First(i => i.Text.Contains("Goa"));
        Assert.Equal("", await vm.EditAsync(item, "Goa ka trip 9 January ko hai"));
        Assert.Contains(vm.Items, i => i.Text == "Goa ka trip 9 January ko hai");
        Assert.DoesNotContain(vm.Items, i => i.Text.Contains("5 January"));
        Assert.Contains(await _src.ListStoredNotesAsync(), n => n.Text == "Goa ka trip 9 January ko hai" && n.Topic == "trip");   // the topic (key) stays
    }

    [Fact] public async Task Delete_removes_only_that_note()
    {
        var (vm, _) = await Rig();
        Assert.Equal("", await vm.DeleteAsync(vm.Items.First(i => i.Text.Contains("Goa"))));
        Assert.Single(vm.Items); Assert.Contains("Doctor", vm.Items[0].Text);
        Assert.Single(await _src.ListStoredNotesAsync());
    }

    [Fact] public async Task An_empty_edit_is_refused_and_the_note_is_kept()
    {
        var (vm, _) = await Rig();
        var item = vm.Items.First();
        Assert.NotEqual("", await vm.EditAsync(item, "   "));
        Assert.Equal(2, (await _src.ListStoredNotesAsync()).Count);
    }

    [Fact] public async Task A_note_that_is_already_gone_is_reported_not_faked()
    {
        var (vm, _) = await Rig();
        var item = vm.Items.First(i => i.Text.Contains("Goa"));
        await _src.DeleteStoredNoteAsync(item.Id!);
        Assert.NotEqual("", await vm.DeleteAsync(item));
        Assert.NotEqual("", await vm.EditAsync(item, "new text"));
    }

    [Fact] public async Task A_line_from_this_session_only_cannot_be_edited_or_deleted()
    {
        var (vm, _) = await Rig();
        var turnLine = new MemoryItemViewModel("kuch yaad rakho", "10:00", null);
        Assert.False(turnLine.CanChange);
        Assert.NotEqual("", await vm.DeleteAsync(turnLine));
        Assert.NotEqual("", await vm.EditAsync(turnLine, "x"));
    }

    [Fact] public async Task The_source_refuses_unknown_ids_and_blank_text()
    {
        Assert.False(await _src.UpdateStoredNoteAsync("no-such-id", "text"));
        Assert.False(await _src.DeleteStoredNoteAsync("no-such-id"));
        var a = await _svc.AddAsync("k", "keep me", "user_preference", MemorySource.UserExplicit);
        Assert.False(await _src.UpdateStoredNoteAsync(a.Id, " "));
    }
}
