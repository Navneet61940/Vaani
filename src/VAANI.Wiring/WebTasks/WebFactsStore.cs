// WT 2026-12-14: the person's FACTS for web forms (name, email, phone, organisation, role, GitHub profile link, LinkedIn, team), stored in the
// person's own profile as <profile>\facts\facts.json. The file holds ONE DPAPI-protected blob (CurrentUser scope, the same protector as the
// secret store), so the details are readable only by this Windows user on this PC. Nothing here logs a value: Describe() / diagnostics give the
// stored KEY names only. The first run imports from a JSON file the person names (WebFacts.Import maps the known keys and leaves instructions /
// notes / anything else out); changes = edit the file and import again (a Settings "My details" card is not built yet).
using System.Text.Json;
using System.Text.Json.Nodes;
using VAANI.Brain.WebTasks;
using VAANI.Wiring.Secrets;

namespace VAANI.Wiring.WebTasks;

public sealed class WebFactsStore
{
    public const string FolderName = "facts";
    public const string FileName = "facts.json";
    public const int MaxImportBytes = 64 * 1024;

    private readonly string _path;
    private readonly ISecretProtector _protector;
    private readonly object _sync = new();
    private WebFacts? _cache;

    public WebFactsStore(string profileRoot, ISecretProtector protector)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileRoot);
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        _path = Path.Combine(profileRoot, FolderName, FileName);
    }

    public string FilePath => _path;

    /// <summary>The last load / save problem in plain words (no values), or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>The stored facts (empty when none, or when the file cannot be decrypted: then <see cref="Problem"/> says why).</summary>
    public WebFacts Load()
    {
        lock (_sync)
        {
            if (_cache is not null) return Copy(_cache);
            _cache = ReadFile();
            return Copy(_cache);
        }
    }

    private static WebFacts Copy(WebFacts f) => new(f.Snapshot());

    private WebFacts ReadFile()
    {
        try
        {
            if (!File.Exists(_path)) { Problem = null; return new WebFacts(); }
            var root = JsonNode.Parse(File.ReadAllText(_path)) as JsonObject;
            var blob = root?["data"]?.GetValue<string>();
            if (string.IsNullOrEmpty(blob)) { Problem = "the details file has no data"; return new WebFacts(); }
            var plain = _protector.Unprotect(blob);
            Problem = null;
            return WebFacts.FromJson(plain);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException or InvalidOperationException or System.Security.Cryptography.CryptographicException)
        {
            Problem = "the details file could not be read (" + ex.GetType().Name + ")";
            return new WebFacts();
        }
    }

    /// <summary>Saves the facts (protected). False + <see cref="Problem"/> when it could not be written.</summary>
    public bool Save(WebFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        lock (_sync)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var doc = new JsonObject
                {
                    ["version"] = 1,
                    ["protection"] = "dpapi-currentuser",
                    ["keys"] = new JsonArray(facts.StoredKeys.OrderBy(k => k, StringComparer.Ordinal).Select(k => (JsonNode)k).ToArray()),
                    ["data"] = _protector.Protect(facts.ToJson()),
                };
                var tmp = _path + ".tmp";
                File.WriteAllText(tmp, doc.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                File.Move(tmp, _path, overwrite: true);
                _cache = Copy(facts);
                Problem = null;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.Cryptography.CryptographicException)
            {
                Problem = "the details could not be saved (" + ex.GetType().Name + ")";
                return false;
            }
        }
    }

    /// <summary>Sets / clears one fact and saves.</summary>
    public bool Set(string key, string? value)
    {
        var f = Load();
        if (!f.Set(key, value)) return false;
        return Save(f);
    }

    /// <summary>Removes every stored fact (the file is deleted).</summary>
    public bool Clear()
    {
        lock (_sync)
        {
            try { if (File.Exists(_path)) File.Delete(_path); _cache = new WebFacts(); Problem = null; return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Problem = "the details file could not be deleted (" + ex.GetType().Name + ")"; return false; }
        }
    }

    /// <summary>Imports the known keys from a JSON file the person named (merged over what is stored) and saves. The report lists key NAMES only.</summary>
    public WebFacts.ImportReport ImportFrom(string file)
    {
        try
        {
            var full = Path.GetFullPath(file.Trim().Trim('"'));
            if (!File.Exists(full)) return new(Array.Empty<string>(), Array.Empty<string>(), "the file does not exist");
            if (new FileInfo(full).Length > MaxImportBytes) return new(Array.Empty<string>(), Array.Empty<string>(), "the file is too big for a details file");
            var facts = Load();
            var report = facts.Import(File.ReadAllText(full));
            if (report.Imported.Count > 0 && !Save(facts)) return report with { Error = Problem };
            return report;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new(Array.Empty<string>(), Array.Empty<string>(), "the file could not be read (" + ex.GetType().Name + ")");
        }
    }

    /// <summary>The stored key names (for Settings / diagnostics; never values).</summary>
    public string Describe() => Load().Describe();
}
