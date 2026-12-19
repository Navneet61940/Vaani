namespace VAANI.Tests.Render.Model;

/// <summary>Locates the repo (folder containing Vaani.sln, walking up from the test binaries) and the avatar asset; makes temp dirs.</summary>
internal static class ModelTestPaths
{
    public static string RepoRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Vaani.sln"))) dir = dir.Parent;
            return dir?.FullName ?? throw new InvalidOperationException($"Vaani.sln not found above {AppContext.BaseDirectory}");
        }
    }

    public static string AvatarDir => Path.Combine(RepoRoot, "src", "VAANI.Render", "Assets", "avatar");
    public static string BaseGlb => Path.Combine(AvatarDir, "base.glb");
    public static string Provenance => Path.Combine(AvatarDir, "PROVENANCE.txt");

    public static string NewTempDir()
    {
        string d = Path.Combine(Path.GetTempPath(), "vaani_w3db_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }
}
