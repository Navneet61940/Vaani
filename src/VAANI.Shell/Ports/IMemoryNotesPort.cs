using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace VAANI.Shell.Ports;

/// <summary>One saved memory note for the Memory view.</summary>
public sealed record StoredMemoryNote(string Id, string Text, DateTimeOffset UpdatedAt);

/// <summary>Read side of the saved memory notes (EXD-06). Unavailable results carry words; the view then falls back to this session's turns and says so.</summary>
public interface IMemoryNotesPort
{
    Task<PortResult<IReadOnlyList<StoredMemoryNote>>> ListAsync(CancellationToken ct);
    /// <summary>Raised (any thread) when the runtime finished a turn that may have saved a note, or the host state changed.</summary>
    event Action? NotesMayHaveChanged;

    /// <summary>Owner 2026-12-17: edit one saved note. Value = true when it was changed.</summary>
    Task<PortResult<bool>> UpdateAsync(string id, string text, CancellationToken ct) => Task.FromResult(PortResult<bool>.Unavailable("editing notes"));
    /// <summary>Owner 2026-12-17: delete one saved note. Value = true when it was removed.</summary>
    Task<PortResult<bool>> DeleteAsync(string id, CancellationToken ct) => Task.FromResult(PortResult<bool>.Unavailable("deleting notes"));
}
