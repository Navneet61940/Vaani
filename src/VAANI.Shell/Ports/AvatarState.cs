namespace VAANI.Shell.Ports;

/// <summary>What the presence (avatar) is doing.</summary>
public enum AvatarState { Idle, Listening, Thinking, Speaking, Working }

/// <summary>The surface the presence control exposes to the shell (implemented by the renderer host).</summary>
public interface IAvatarSurface
{
    AvatarState State { get; set; }
    string Notice { get; set; }
    bool IsRendererAttached { get; }
}
