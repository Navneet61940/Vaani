// Wave 7 (EXD-06): the saved memory notes as a read-only list the shell can show after a restart. The Memory view used to be built from this
// session's turns only, so three stored notes looked like "Nothing noted yet" after a restart.
using VAANI.Memory;

namespace VAANI.App.Interact;

/// <summary>One saved memory note as the window shows it (the content is already redacted at write time).</summary>
public sealed record StoredNote(string Id, string Topic, string Text, DateTimeOffset UpdatedAtUtc);

/// <summary>Read side of the stored memory notes. Implemented by the runtime (VaaniRuntime) over <see cref="MemoryNotesSource"/>.</summary>
public interface IStoredNotesSource
{
    /// <summary>The saved notes, newest first. Throws on a store failure so the window can say so in words.</summary>
    Task<IReadOnlyList<StoredNote>> ListStoredNotesAsync(CancellationToken ct = default);

    /// <summary>Owner 2026-12-17: the person edits a note in the Memory view. False = no such note. The text is redacted again at write time.</summary>
    Task<bool> UpdateStoredNoteAsync(string id, string text, CancellationToken ct = default) => throw new NotSupportedException("this memory source is read-only");

    /// <summary>Owner 2026-12-17: the person deletes a note in the Memory view (their own click is the permission).</summary>
    Task<bool> DeleteStoredNoteAsync(string id, CancellationToken ct = default) => throw new NotSupportedException("this memory source is read-only");
}

/// <summary>Reads the notes from the memory store (vaani.db).</summary>
public sealed class MemoryNotesSource(MemoryService memory) : IStoredNotesSource
{
    public async Task<IReadOnlyList<StoredNote>> ListStoredNotesAsync(CancellationToken ct = default)
    {
        var items = await memory.ListAsync(null, ct).ConfigureAwait(false);
        return items.OrderByDescending(i => i.UpdatedAtUtc).Select(i => new StoredNote(i.Id, i.Key, i.Content, i.UpdatedAtUtc)).ToList();
    }

    public async Task<bool> UpdateStoredNoteAsync(string id, string text, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(text)) return false;
        var old = (await memory.ListAsync(null, ct).ConfigureAwait(false)).FirstOrDefault(i => i.Id == id);
        if (old is null) return false;
        return await memory.UpdateAsync(id, old.Key, text, old.Layer, ct).ConfigureAwait(false) is not null;
    }

    public async Task<bool> DeleteStoredNoteAsync(string id, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        if (!(await memory.ListAsync(null, ct).ConfigureAwait(false)).Any(i => i.Id == id)) return false;
        await memory.DeleteAsync(id, ct).ConfigureAwait(false);
        return true;
    }
}
