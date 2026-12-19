// Typed result shared by the A1b services (focus, memory, providers, embedding).
// Replaces the legacy "silently do nothing when input is blank" behaviour of
// the earlier prototype's IpcDispatcher.cs (lines ~197-401) with explicit error codes.
namespace VAANI.App.Core;

/// <summary>Expected failure kinds of the A1b services.</summary>
public enum A1bError
{
    None = 0,
    EmptyText,
    MissingId,
    NotFound,
    NoProviders,
    ProviderNotFound,
    ProviderFailed,
    CorruptedImport,
    ExportFailed
}

/// <summary>Success value or a typed expected failure. Unexpected faults still throw.</summary>
public sealed record A1bOutcome<T>(bool IsOk, T? Value, A1bError Error, string? Message)
{
    public static A1bOutcome<T> Ok(T value) => new(true, value, A1bError.None, null);
    public static A1bOutcome<T> Fail(A1bError error, string message) => new(false, default, error, message);
    /// <summary>Failure that still carries a measured value (e.g. a failed benchmark).</summary>
    public static A1bOutcome<T> Fail(A1bError error, string message, T value) => new(false, value, error, message);
}
