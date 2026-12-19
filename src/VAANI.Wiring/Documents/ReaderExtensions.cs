// Owner 2026-12-15 ("Vaani should add new functionality herself, like Jarvis"): SELF-WRITTEN FILE READERS. For a file type Vaani has no reader for,
// add_file_reader (Level 3, asked every time) has the brain WRITE a small Python reader in Vaani's own extension workspace, with the repo-fix tool loop,
// until Vaani's OWN test passes on a COPY of the person's file. Vaani then re-runs that test herself, pins the reader by its SHA-256 and uses it from
// then on for that file type (DocumentText.ExtensionReader). Rules that make this safe enough to run unattended later:
//   - the test is Vaani's, not the model's: a changed test file fails the run; only the Python standard library may be imported, and network, process,
//     native-code and dynamic-code modules / calls are refused by the test itself;
//   - a reader whose bytes changed after approval (hash mismatch) is never run;
//   - it runs as a child "python -I -B" with a scrubbed environment and writes its text to a file; the person's file is only read.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VAANI.Agents.RepoFix;

namespace VAANI.Wiring.Documents;

public sealed record ReaderManifest(int Version, string Extension, string Sha256, DateTimeOffset CreatedUtc, string Sample, string TaskId)
{
    public const string FileName = "manifest.json";
    public const int CurrentVersion = 1;
}

public sealed class ReaderExtensions
{
    public const string ReaderFile = "reader.py";
    public const string RunnerFile = "vaani_run_reader.py";
    public const string TestFile = "test_reader.py";

    private readonly IRepoProcessRunner _runner;
    private readonly Func<string, string?, string?> _locate;

    /// <summary>&lt;data&gt;\extensions\readers: one folder per approved file type (".xyz" -> "xyz").</summary>
    public string Root { get; }
    /// <summary>A hang guard for one read (not a size limit); a reader that runs longer is stopped and the file says why.</summary>
    public TimeSpan RunTimeout { get; init; } = TimeSpan.FromMinutes(30);

    public ReaderExtensions(string dataRoot, IRepoProcessRunner? runner = null, Func<string, string?, string?>? locate = null)
    {
        Root = Path.Combine(dataRoot, "extensions", "readers");
        _runner = runner ?? new SystemRepoProcessRunner();
        _locate = locate ?? ((tool, root) => RepoToolLocator.Find(tool, root, null, out _));
    }

    public static string KeyOf(string extension) => new string(extension.TrimStart('.').ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    public string FolderFor(string extension) => Path.Combine(Root, KeyOf(extension));

    public static string Sha256Of(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant();

    /// <summary>The approved manifest for this type, only when reader.py still has the approved hash.</summary>
    public ReaderManifest? Approved(string extension)
    {
        try
        {
            var dir = FolderFor(extension);
            var m = JsonSerializer.Deserialize<ReaderManifest>(File.ReadAllText(Path.Combine(dir, ReaderManifest.FileName)));
            if (m is null || m.Version != ReaderManifest.CurrentVersion || KeyOf(m.Extension) != KeyOf(extension)) return null;
            var reader = Path.Combine(dir, ReaderFile);
            return File.Exists(reader) && string.Equals(Sha256Of(reader), m.Sha256, StringComparison.OrdinalIgnoreCase) ? m : null;
        }
        catch (Exception) { return null; }
    }

    public IReadOnlyList<string> ApprovedTypes()
    {
        if (!Directory.Exists(Root)) return Array.Empty<string>();
        return Directory.EnumerateDirectories(Root).Select(Path.GetFileName).Where(n => n is not null && !n.Contains('-') && Approved("." + n) is not null).Select(n => "." + n).ToList()!;
    }

    public const string RunnerSource = """
        import sys, os, importlib.util
        here, path, out = sys.argv[1], sys.argv[2], sys.argv[3]
        spec = importlib.util.spec_from_file_location("vaani_reader", os.path.join(here, "reader.py"))
        mod = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(mod)
        text = mod.read_text(path)
        if not isinstance(text, str):
            raise SystemExit("read_text did not return text")
        with open(out, "w", encoding="utf-8") as f:
            f.write(text)
        """;

    /// <summary>Vaani's OWN test (never the model's): the reader reads every sample to readable text, using only the standard library and nothing that
    /// reaches the network, starts processes, loads native code or runs dynamic code.</summary>
    public const string TestSource = """
        import ast, glob, os, sys, unittest
        HERE = os.path.dirname(os.path.abspath(__file__))
        BANNED_MODULES = {"socket", "urllib", "http", "ftplib", "smtplib", "poplib", "imaplib", "telnetlib", "ssl", "subprocess", "ctypes",
                          "multiprocessing", "asyncio", "webbrowser", "requests", "shutil", "winreg", "_winapi", "msvcrt", "importlib", "pickle", "marshal"}
        BANNED_CALLS = {"system", "popen", "startfile", "exec", "eval", "__import__", "execv", "execve", "execl", "spawnl", "spawnv", "unlink",
                        "rmdir", "removedirs", "kill", "rmtree"}

        class ReaderTest(unittest.TestCase):
            def test_reads_every_sample_to_readable_text(self):
                sys.path.insert(0, HERE)
                import reader
                samples = sorted(glob.glob(os.path.join(HERE, "sample", "*")))
                self.assertTrue(samples, "no sample file")
                for s in samples:
                    text = reader.read_text(s)
                    self.assertIsInstance(text, str)
                    self.assertGreaterEqual(len(text.strip()), 20, "too little text from " + s)
                    good = sum(1 for c in text if c.isprintable() or c in "\n\r\t")
                    self.assertGreaterEqual(good / len(text), 0.95, "the text is not readable")

            def test_safe_code_only(self):
                tree = ast.parse(open(os.path.join(HERE, "reader.py"), encoding="utf-8").read())
                mods = set()
                for n in ast.walk(tree):
                    if isinstance(n, ast.Import):
                        mods |= {a.name.split(".")[0] for a in n.names}
                    elif isinstance(n, ast.ImportFrom):
                        self.assertEqual(n.level, 0, "relative imports are not allowed")
                        mods.add((n.module or "").split(".")[0])
                    elif isinstance(n, ast.Call):
                        f = n.func
                        name = f.attr if isinstance(f, ast.Attribute) else f.id if isinstance(f, ast.Name) else ""
                        self.assertNotIn(name, BANNED_CALLS, "not allowed: " + name)
                self.assertFalse(mods & BANNED_MODULES, "not allowed: %s" % sorted(mods & BANNED_MODULES))
                self.assertTrue(mods <= set(sys.stdlib_module_names), "not in the standard library: %s" % sorted(mods - set(sys.stdlib_module_names)))

        if __name__ == "__main__":
            unittest.main()
        """;

    /// <summary>The text of <paramref name="path"/> through the approved reader for its type, or null (none approved, the hash changed, python missing,
    /// the reader failed). Never throws except for cancellation.</summary>
    public async Task<string?> ReadAsync(string path, CancellationToken ct)
    {
        var ext = Path.GetExtension(path);
        if (ext.Length < 2 || Approved(ext) is null) return null;
        var dir = FolderFor(ext);
        var python = _locate("python", null);
        if (python is null) return null;
        var scratch = Path.Combine(Path.GetTempPath(), "vaani-reader-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            File.WriteAllText(Path.Combine(dir, RunnerFile), RunnerSource);
            var outFile = Path.Combine(scratch, "out.txt");
            var env = RepoProcessEnv.Build(Path.Combine(scratch, "env"));
            var r = await _runner.RunAsync(python, new[] { "-I", "-B", Path.Combine(dir, RunnerFile), dir, Path.GetFullPath(path), outFile }, scratch, env, RunTimeout, ct).ConfigureAwait(false);
            if (r.Cancelled) ct.ThrowIfCancellationRequested();
            if (!r.Passed || !File.Exists(outFile)) return null;
            var text = await File.ReadAllTextAsync(outFile, Encoding.UTF8, ct).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return null; }
        finally { try { Directory.Delete(scratch, true); } catch (Exception) { } }
    }

    /// <summary>The synchronous form DocumentText.ExtensionReader needs (text extraction is synchronous and always runs off the UI thread: the reader's
    /// work item / the indexing task). The child process is awaited on the thread pool, so no captured context can deadlock.</summary>
    public string? Read(string path, CancellationToken ct) => Task.Run(() => ReadAsync(path, ct), ct).GetAwaiter().GetResult();

    /// <summary>Runs Vaani's own test in a workspace (after the model's loop). True only when it passes AND the test file is still Vaani's.</summary>
    public async Task<(bool Ok, string Detail)> VerifyAsync(string workspace, string expectedTestSha, CancellationToken ct)
    {
        var test = Path.Combine(workspace, TestFile);
        if (!File.Exists(test) || !string.Equals(Sha256Of(test), expectedTestSha, StringComparison.OrdinalIgnoreCase)) return (false, "the test file was changed; only Vaani's own test counts");
        if (!File.Exists(Path.Combine(workspace, ReaderFile))) return (false, "no reader.py was written");
        var python = _locate("python", null);
        if (python is null) return (false, "python was not found on this PC");
        var scratch = Path.Combine(Path.GetTempPath(), "vaani-verify-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var env = RepoProcessEnv.Build(Path.Combine(scratch, "env"));
            var r = await _runner.RunAsync(python, new[] { "-I", "-B", test, "-v" }, workspace, env, RunTimeout, ct).ConfigureAwait(false);
            if (r.Cancelled) ct.ThrowIfCancellationRequested();
            var lines = string.Join("\n", (r.Output ?? "").Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).TakeLast(8));
            return (r.Passed, lines);
        }
        finally { try { Directory.Delete(scratch, true); } catch (Exception) { } }
    }

    /// <summary>Approves a verified reader: copies reader.py into the type's folder and pins its hash.</summary>
    public ReaderManifest Approve(string workspace, string extension, string sampleName, string taskId, DateTimeOffset now)
    {
        var dir = FolderFor(extension);
        Directory.CreateDirectory(dir);
        File.Copy(Path.Combine(workspace, ReaderFile), Path.Combine(dir, ReaderFile), overwrite: true);
        File.WriteAllText(Path.Combine(dir, RunnerFile), RunnerSource);
        var m = new ReaderManifest(ReaderManifest.CurrentVersion, "." + KeyOf(extension), Sha256Of(Path.Combine(dir, ReaderFile)), now, sampleName, taskId);
        File.WriteAllText(Path.Combine(dir, ReaderManifest.FileName), JsonSerializer.Serialize(m, new JsonSerializerOptions { WriteIndented = true }));
        return m;
    }
}
