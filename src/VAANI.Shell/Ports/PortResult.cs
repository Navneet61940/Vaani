namespace VAANI.Shell.Ports;

/// <summary>Result of a port call that can be unavailable. Never thrown; the reason is UI-facing words.</summary>
public record PortResult(bool IsAvailable, string UnavailableReason)
{
    public static PortResult Ok() => new(true, "");
    public static PortResult Unavailable(string missing) => new(false, "not available yet: " + missing);
}

public sealed record PortResult<T>(bool IsAvailable, string UnavailableReason, T? Value) : PortResult(IsAvailable, UnavailableReason)
{
    public static PortResult<T> Ok(T value) => new(true, "", value);
    public new static PortResult<T> Unavailable(string missing) => new(false, "not available yet: " + missing, default);
}
