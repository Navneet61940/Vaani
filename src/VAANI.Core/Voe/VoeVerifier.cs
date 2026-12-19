using System.Diagnostics;

namespace VAANI.Core.Voe;

public sealed record VoeVerificationResult(
    bool Verified,
    string CheckType,
    string Evidence,
    DateTimeOffset VerifiedAtUtc);

public interface IVoeVerifier
{
    Task<VoeVerificationResult> VerifyFileReadBackAsync(
        string filePath,
        string? expectedSubstring = null,
        CancellationToken ct = default);

    VoeVerificationResult VerifyProcessRunning(int pid, string? expectedProcessName = null);
}

/// <summary>
/// Verified Outcome Execution (VOE) engine: never claims an action succeeded without
/// independent OS/filesystem read-back verification.
/// </summary>
public sealed class VoeVerifier : IVoeVerifier
{
    public async Task<VoeVerificationResult> VerifyFileReadBackAsync(
        string filePath,
        string? expectedSubstring = null,
        CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new VoeVerificationResult(false, "file_readback", $"File not found at '{filePath}'.", now);
        }

        var content = await File.ReadAllTextAsync(filePath, ct).ConfigureAwait(false);
        if (expectedSubstring is not null && !content.Contains(expectedSubstring, StringComparison.Ordinal))
        {
            return new VoeVerificationResult(
                false,
                "file_readback",
                $"File '{filePath}' exists ({content.Length} chars) but expected content was not present.",
                now);
        }

        return new VoeVerificationResult(
            true,
            "file_readback",
            $"Verified file '{filePath}' ({content.Length} chars read back).",
            now);
    }

    public VoeVerificationResult VerifyProcessRunning(int pid, string? expectedProcessName = null)
    {
        var now = DateTimeOffset.UtcNow;
        try
        {
            using var proc = Process.GetProcessById(pid);
            if (proc.HasExited)
            {
                return new VoeVerificationResult(false, "process_pid", $"PID {pid} has exited.", now);
            }

            if (!string.IsNullOrWhiteSpace(expectedProcessName) &&
                !string.Equals(proc.ProcessName, expectedProcessName, StringComparison.OrdinalIgnoreCase))
            {
                return new VoeVerificationResult(
                    false,
                    "process_pid",
                    $"PID {pid} is '{proc.ProcessName}', expected '{expectedProcessName}'.",
                    now);
            }

            return new VoeVerificationResult(
                true,
                "process_pid",
                $"Verified live process '{proc.ProcessName}' (PID {pid}).",
                now);
        }
        catch (ArgumentException)
        {
            return new VoeVerificationResult(false, "process_pid", $"No active process with PID {pid}.", now);
        }
        catch (InvalidOperationException ex)
        {
            return new VoeVerificationResult(false, "process_pid", $"Process state error for PID {pid}: {ex.Message}", now);
        }
    }
}
