using System;
using VAANI.Shell.Ports;
using VAANI.Shell.ViewModels;

namespace VAANI.Shell.Presence;

/// <summary>
/// Links the presence-collapsed state to the renderer: collapsed = the frame loop stops (RenderedAvatarSurface.SetSuspended),
/// expanded = it resumes. Surfaces that cannot suspend (the placeholder orb) are left alone. Returns an unsubscribe handle.
/// </summary>
public static class PresenceSuspendLink
{
    public static IDisposable Attach(MainViewModel vm, IAvatarSurface surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
        return Attach(vm, collapsed => Apply(surface, collapsed));
    }

    /// <summary>Same link with the suspend action injected (the shell controller passes the surface's; tests record the calls).</summary>
    public static IDisposable Attach(MainViewModel vm, Action<bool> suspend)
    {
        ArgumentNullException.ThrowIfNull(vm); ArgumentNullException.ThrowIfNull(suspend);
        vm.PresenceCollapsedChanged += suspend;
        suspend(vm.IsPresenceCollapsed);
        return new Handle(() => vm.PresenceCollapsedChanged -= suspend);
    }

    /// <summary>True when the surface supports suspending and was told.</summary>
    public static bool Apply(IAvatarSurface surface, bool collapsed)
    {
        if (surface is RenderedAvatarSurface r) { r.SetSuspended(collapsed); return true; }
        return false;
    }

    private sealed class Handle : IDisposable
    {
        private Action? _a; public Handle(Action a) { _a = a; }
        public void Dispose() { _a?.Invoke(); _a = null; }
    }
}
