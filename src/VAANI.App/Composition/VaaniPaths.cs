// Composition root: every on-disk location of the app in one place (legacy default root:
// %LOCALAPPDATA%\Vaani, see IpcDispatcher.cs ~1873-1976 and the A1/A2 service defaults).
// Tests build the whole graph under a temp directory with VaaniPaths.Under(dir).
namespace VAANI.App.Composition;

public sealed record VaaniPaths(
    string Root,
    string DatabasePath,
    string ReportsDirectory,
    string BackupsDirectory,
    string ExtensionsRoot,
    string SandboxRoot,
    string DocumentsRoot)
{
    /// <summary>Environment variable that moves the whole data root (installer proofs, tests, a second profile). Same name and rule as VAANI.Diagnostics.DiagnosticsPaths.</summary>
    public const string DataDirEnv = "VAANI_DATA_DIR";

    /// <summary>The data root: the folder in env VAANI_DATA_DIR when it is set, else the owner's real profile folder %LOCALAPPDATA%\Vaani.</summary>
    public static VaaniPaths Default() => Under(Environment.GetEnvironmentVariable(DataDirEnv) is { Length: > 0 } over && !string.IsNullOrWhiteSpace(over)
        ? over
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vaani"));

    /// <summary>All locations below one root (used by tests and portable installs).</summary>
    public static VaaniPaths Under(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) throw new ArgumentException("root is required.", nameof(root));
        var r = Path.GetFullPath(root);
        return new VaaniPaths(
            r,
            Path.Combine(r, "vaani.db"),
            Path.Combine(r, "Reports"),
            Path.Combine(r, "Backups"),
            Path.Combine(r, "Extensions"),
            Path.Combine(r, "Sandboxes"),
            Path.Combine(r, "Documents"));
    }
}
