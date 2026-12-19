// Ported from legacy the earlier prototype's IpcDispatcher.cs lines 21-31
// (WindowStateDto, INativeWindowController), same members.
namespace VAANI.App.Core;

public sealed record WindowStateDto(
    bool IsFullscreen,
    bool IsAlwaysOnTop,
    bool KillSwitchEngaged);

public interface INativeWindowController
{
    WindowStateDto GetWindowState();
    WindowStateDto ApplyWindowAction(string action);
    string[] PickZipFiles(string title) => Array.Empty<string>();
}
