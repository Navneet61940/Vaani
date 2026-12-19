namespace VAANI.Shell.Ports;

/// <summary>Shell -> presence. Implemented by the App layer over an IAvatarSurface.</summary>
public interface IAvatarHostPort
{
    void Push(AvatarState state);
    void SetNotice(string notice);
    bool IsRendererAttached { get; }

    /// <summary>Settings / About seam to the loaded avatar model (null when the presence is only the placeholder orb).</summary>
    IAvatarModelControl? ModelControl => null;
}

/// <summary>Adapts a surface to the host port.</summary>
public sealed class AvatarSurfaceHost : IAvatarHostPort
{
    private readonly IAvatarSurface _surface;
    public AvatarSurfaceHost(IAvatarSurface surface) => _surface = surface;
    public void Push(AvatarState state) => _surface.State = state;
    public void SetNotice(string notice) => _surface.Notice = notice;
    public bool IsRendererAttached => _surface.IsRendererAttached;
    public IAvatarModelControl? ModelControl => _surface as IAvatarModelControl;
}
