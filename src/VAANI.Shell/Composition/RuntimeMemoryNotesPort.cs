using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VAANI.App.Interact;
using VAANI.Shell.Ports;
using VAANI.Shell.ViewModels;
using VAANI.Wiring;

namespace VAANI.Shell.Composition;

/// <summary>
/// IMemoryNotesPort over the runtime's <see cref="IStoredNotesSource"/> (EXD-06). A runtime without a notes source (a test runtime) answers
/// "not available" in words; the Memory view then keeps showing this session's turns and does not pretend to show the store.
/// </summary>
public sealed class RuntimeMemoryNotesPort : RuntimePortBase, IMemoryNotesPort
{
    public const string NoSource = "the saved notes are not connected in this runtime";

    public RuntimeMemoryNotesPort(RuntimeHost host, IUiDispatcher ui) : base(host, ui) => Start();

    public event Action? NotesMayHaveChanged;

    protected override void Subscribe(IVaaniRuntime rt) => rt.TurnCompleted += OnTurn;
    protected override void Unsubscribe(IVaaniRuntime rt) => rt.TurnCompleted -= OnTurn;
    protected override void HostStateChanged() => NotesMayHaveChanged?.Invoke();
    private void OnTurn(TurnView _) => Ui.Post(() => NotesMayHaveChanged?.Invoke());

    public async Task<PortResult<bool>> UpdateAsync(string id, string text, CancellationToken ct)
    {
        if (NotReady<bool>() is { } nr) return nr;
        if (Host.Runtime is not IStoredNotesSource src) return new PortResult<bool>(false, NoSource, default);
        try { var ok = await src.UpdateStoredNoteAsync(id, text, ct).ConfigureAwait(false); Ui.Post(() => NotesMayHaveChanged?.Invoke()); return PortResult<bool>.Ok(ok); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return new PortResult<bool>(false, RuntimeText.Describe(ex), default); }
    }

    public async Task<PortResult<bool>> DeleteAsync(string id, CancellationToken ct)
    {
        if (NotReady<bool>() is { } nr) return nr;
        if (Host.Runtime is not IStoredNotesSource src) return new PortResult<bool>(false, NoSource, default);
        try { var ok = await src.DeleteStoredNoteAsync(id, ct).ConfigureAwait(false); Ui.Post(() => NotesMayHaveChanged?.Invoke()); return PortResult<bool>.Ok(ok); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return new PortResult<bool>(false, RuntimeText.Describe(ex), default); }
    }

    public async Task<PortResult<IReadOnlyList<StoredMemoryNote>>> ListAsync(CancellationToken ct)
    {
        if (NotReady<IReadOnlyList<StoredMemoryNote>>() is { } nr) return nr;
        if (Host.Runtime is not IStoredNotesSource src) return new PortResult<IReadOnlyList<StoredMemoryNote>>(false, NoSource, default);
        try
        {
            var notes = await src.ListStoredNotesAsync(ct).ConfigureAwait(false);
            IReadOnlyList<StoredMemoryNote> list = notes.Select(n => new StoredMemoryNote(n.Id, n.Text, n.UpdatedAtUtc)).ToList();
            return PortResult<IReadOnlyList<StoredMemoryNote>>.Ok(list);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return new PortResult<IReadOnlyList<StoredMemoryNote>>(false, RuntimeText.Describe(ex), default); }
    }
}
