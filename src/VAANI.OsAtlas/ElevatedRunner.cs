// OA decision B (owner 2026-12-14): the ONLY place where Vaani starts a process through the Windows consent prompt (UAC). The normal atlas runner
// (SystemProcessRunner in AtlasExecutor.cs) never elevates; this runner is used only for an ADMIN atlas command after the person's yes in Vaani, and
// Windows then draws its own permission window where the PERSON clicks Yes. Vaani never answers that window and never types a credential.
using System.ComponentModel;
using System.Diagnostics;

namespace VAANI.OsAtlas;

/// <summary>OA decision B (owner 2026-12-14): starts an elevated plan through the OPERATING SYSTEM's consent mechanism (UAC, verb "runas"): Windows
/// shows its own permission window and the PERSON clicks Yes. The runner never answers that window, never types a credential and never elevates
/// silently. <see cref="ProcessOutcome.Error"/> = "declined" when the person said No in the Windows window.</summary>
public interface IElevatedRunner
{
    /// <summary>True when this process already runs as administrator (then Windows may show no window; Vaani still asks first).</summary>
    bool AlreadyElevated { get; }
    Task<ProcessOutcome> RunElevatedAsync(CommandPlan plan, CancellationToken ct);
}

/// <summary>The real UAC runner: ShellExecute with the "runas" verb (Windows draws the consent prompt), hidden window, timeout. Output comes back only
/// through the temp file the elevated script writes (<see cref="CommandBuilder.BuildElevated"/>); stdout cannot be redirected from an elevated child.</summary>
public sealed class ElevatedProcessRunner : IElevatedRunner
{
    /// <summary>ERROR_CANCELLED: the person chose No in the Windows permission window.</summary>
    public const int DeclinedError = 1223;

    public bool AlreadyElevated
    {
        get { try { return Environment.IsPrivilegedProcess; } catch (Exception) { return false; } }
    }

    public async Task<ProcessOutcome> RunElevatedAsync(CommandPlan plan, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return new ProcessOutcome(-1, "", "", false, false, false, 0, "not_windows");
        var psi = new ProcessStartInfo
        {
            FileName = plan.FileName,
            UseShellExecute = true,           // required for the runas verb: Windows itself shows the consent prompt
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetTempPath(),
            // every argument is a fixed switch or base64 (no spaces, no quotes), so joining with spaces is exact
            Arguments = string.Join(' ', plan.Arguments),
        };
        var sw = Stopwatch.StartNew();
        Process? p;
        try { p = Process.Start(psi); }
        catch (Win32Exception ex) when (ex.NativeErrorCode == DeclinedError) { return new ProcessOutcome(-1, "", "", false, false, false, sw.ElapsedMilliseconds, "declined"); }
        catch (Win32Exception ex) { return new ProcessOutcome(-1, "", "", false, ex.NativeErrorCode is 2 or 3, false, sw.ElapsedMilliseconds, ex.Message); }
        if (p is null) return new ProcessOutcome(-1, "", "", false, false, false, sw.ElapsedMilliseconds, "the process did not start");
        using (p)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(plan.TimeoutSeconds, 1, 300)));
            try { await p.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (Win32Exception) { /* an elevated child may refuse */ }
                if (ct.IsCancellationRequested) throw;
                return new ProcessOutcome(-1, "", "", true, false, false, sw.ElapsedMilliseconds);
            }
            int exit;
            try { exit = p.ExitCode; } catch (Exception) { exit = -1; }
            return new ProcessOutcome(exit, "", "", false, false, false, sw.ElapsedMilliseconds);
        }
    }
}

