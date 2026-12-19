using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using VAANI.Shell.Ports;

namespace VAANI.Shell.Presence;

/// <summary>IAvatarHostPort over an IAvatarSurface; every call is marshalled to the surface's UI thread.</summary>
public sealed class AvatarHostPortAdapter : IAvatarHostPort
{
    private readonly IAvatarSurface _surface;
    private readonly Dispatcher _dispatcher;

    public AvatarHostPortAdapter(IAvatarSurface surface, Dispatcher dispatcher)
    {
        _surface = surface ?? throw new ArgumentNullException(nameof(surface));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public bool IsRendererAttached => _surface.IsRendererAttached;
    public IAvatarModelControl? ModelControl => _surface as IAvatarModelControl;

    public void Push(AvatarState state) => Run(() => _surface.State = state);
    public void SetNotice(string notice) => Run(() => _surface.Notice = notice);

    private void Run(Action a)
    {
        if (_dispatcher.CheckAccess()) a(); else _dispatcher.Invoke(a);
    }
}
