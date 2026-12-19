// Default window controller of the composition root when no native shell is attached yet.
// It does not pretend: WindowService turns the exception into a typed WindowControllerFailed error.
using VAANI.App.Core;

namespace VAANI.App.Composition;

public sealed class UnavailableWindowController : INativeWindowController
{
    private const string Why = "No native window shell is attached to the composition root.";
    public WindowStateDto GetWindowState() => throw new InvalidOperationException(Why);
    public WindowStateDto ApplyWindowAction(string action) => throw new InvalidOperationException(Why);
}
