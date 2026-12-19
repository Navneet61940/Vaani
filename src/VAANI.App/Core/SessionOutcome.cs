// A1a shared result type for the core application services (new in native Vaani; legacy threw or silently ignored).
namespace VAANI.App.Core;

/// <summary>Typed error codes for expected failures of the A1a core services.</summary>
public enum A1aErrorCode
{
    None = 0,
    InvalidArgument,
    UnknownWindowAction,
    WindowControllerFailed,
    StorageFailed,
    SourceFailed,
    DataInvalid,
    Cancelled,
}

public sealed record A1aError(A1aErrorCode Code, string Message);

/// <summary>Success value or a typed error. Expected failures never throw.</summary>
public sealed record A1aOutcome<T>
{
    public bool Ok { get; }
    public T? Value { get; }
    public A1aError? Error { get; }

    private A1aOutcome(bool ok, T? value, A1aError? error) { Ok = ok; Value = value; Error = error; }

    public static A1aOutcome<T> Success(T value) => new(true, value, null);
    public static A1aOutcome<T> Fail(A1aErrorCode code, string message) => new(false, default, new A1aError(code, message));
}
