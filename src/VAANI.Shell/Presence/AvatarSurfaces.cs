using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using VAANI.Shell.Ports;

namespace VAANI.Shell.Presence;

/// <summary>A presence control plus the surface the shell drives (one object today; the D3D11 host may split them).</summary>
public sealed record AvatarSurfaceHandle(FrameworkElement Visual, IAvatarSurface Surface);

/// <summary>THE single seam for the avatar renderer.</summary>
public interface IAvatarSurfaceFactory
{
    AvatarSurfaceHandle Create();
}

/// <summary>Creates the labelled placeholder orb. IsRendererAttached = false.</summary>
public sealed class PlaceholderAvatarSurfaceFactory : IAvatarSurfaceFactory
{
    public AvatarSurfaceHandle Create() { var h = new AvatarHost(); return new(h, h); }
}

public static class AvatarSurfaces
{
    /// <summary>
    /// The rendered presence (VAANI.Render, labelled orb fallback inside the surface). Placeholder kept for tests:
    /// `new PlaceholderAvatarSurfaceFactory()`. Views take the Visual, view models use the Surface.
    /// </summary>
    public static IAvatarSurfaceFactory Default { get; set; } = new RenderedAvatarSurfaceFactory();
}
