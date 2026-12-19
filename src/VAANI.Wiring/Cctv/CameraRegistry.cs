// Owner 2026-12-15 (CCTV): the cameras the person added: name, address, port, user, channel and what the camera said about itself, in
// <data>\cctv\cameras.json. The PASSWORD is stored only encrypted with Windows DPAPI for this Windows user (VAANI.Wiring.Secrets.ISecretProtector);
// it is never written in clear, never returned by a listing, never logged or spoken. Removing a camera removes its stored password with it.
using System.Text.Json;
using System.Text.Json.Serialization;
using VAANI.Wiring.Secrets;

namespace VAANI.Wiring.Cctv;

public sealed record CameraEntry
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Host { get; init; }
    public int Port { get; init; } = 80;
    public string User { get; init; } = "admin";
    public int Channel { get; init; } = 1;
    /// <summary>The password, DPAPI-protected (base64). Never the clear text.</summary>
    public string? PasswordProtected { get; init; }
    public string? Model { get; init; }
    public string? Serial { get; init; }
    public string? Firmware { get; init; }
    public DateTimeOffset AddedAt { get; init; }

    /// <summary>"Gate (192.168.1.64:80, channel 1, user admin)": what may be shown or said (no password).</summary>
    [JsonIgnore]
    public string Public => $"{Name} ({Host}:{Port}, channel {Channel}, user {User}{(Model is { Length: > 0 } m ? ", " + m : "")})";
}

public sealed class CameraRegistry
{
    private readonly string _file;
    private readonly ISecretProtector _protector;
    private readonly object _sync = new();
    private List<CameraEntry> _cams;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public event Action? Changed;

    public CameraRegistry(string dir, ISecretProtector protector)
    {
        Directory.CreateDirectory(dir);
        _file = Path.Combine(dir, "cameras.json");
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        _cams = Load();
    }

    public string FilePath => _file;

    private List<CameraEntry> Load()
    {
        if (!File.Exists(_file)) return new();
        try { return JsonSerializer.Deserialize<List<CameraEntry>>(File.ReadAllText(_file), Json) ?? new(); }
        catch (JsonException ex) { throw new InvalidDataException($"the camera list {_file} could not be read ({ex.Message})", ex); }
    }

    private void Save()
    {
        var tmp = _file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_cams, Json));
        File.Move(tmp, _file, true);
    }

    public IReadOnlyList<CameraEntry> All { get { lock (_sync) return _cams.ToList(); } }

    /// <summary>The camera the words name: its id, its number in the list ("2", "camera 2"), its exact name, or a name word ("gate" -> "Main Gate").
    /// Null when none or more than one fits (the caller says which ones).</summary>
    public CameraEntry? Find(string? words) => Matches(words) is { Count: 1 } one ? one[0] : null;

    public IReadOnlyList<CameraEntry> Matches(string? words)
    {
        var w = (words ?? "").Trim();
        if (w.Length == 0) return Array.Empty<CameraEntry>();
        var list = All;
        var exact = list.Where(c => string.Equals(c.Name, w, StringComparison.OrdinalIgnoreCase) || string.Equals(c.Id, w, StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count > 0) return exact;
        var num = System.Text.RegularExpressions.Regex.Match(w, @"^(?:camera|cam|kamera)?\s*(?:no\.?|number)?\s*(\d{1,2})$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (num.Success && int.TryParse(num.Groups[1].Value, out var k) && k >= 1 && k <= list.Count) return new[] { list[k - 1] };
        static IEnumerable<string> Words(string s) => s.ToLowerInvariant().Split(new[] { ' ', '-', '_', '.', ',', '(', ')' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(x => x.Length > 2 && x is not "camera" and not "cam" and not "kamera" and not "cctv" and not "the" and not "wala" and not "wali" and not "vala");
        var asked = Words(w).ToHashSet();
        if (asked.Count == 0) return Array.Empty<CameraEntry>();
        return list.Where(c => Words(c.Name).Any(asked.Contains)).ToList();
    }

    public string NewId()
    {
        lock (_sync)
        {
            int k = _cams.Count + 1;
            while (_cams.Any(c => c.Id == "cam" + k)) k++;
            return "cam" + k;
        }
    }

    /// <summary>Adds or replaces (same name) a camera; the password is protected here.</summary>
    public CameraEntry Upsert(CameraEntry entry, string password)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var stored = entry with { PasswordProtected = _protector.Protect(password ?? "") };
        lock (_sync)
        {
            var i = _cams.FindIndex(c => string.Equals(c.Name, entry.Name, StringComparison.OrdinalIgnoreCase) || c.Id == entry.Id);
            if (i >= 0) { stored = stored with { Id = _cams[i].Id }; _cams[i] = stored; }
            else _cams.Add(stored);
            Save();
        }
        Changed?.Invoke();
        return stored;
    }

    public bool Remove(string id)
    {
        bool removed;
        lock (_sync)
        {
            removed = _cams.RemoveAll(c => c.Id == id) > 0;
            if (removed) Save();
        }
        if (removed) Changed?.Invoke();
        return removed;
    }

    /// <summary>The clear password, for the camera client only (never shown, never logged).</summary>
    public string PasswordOf(CameraEntry c) => c.PasswordProtected is { Length: > 0 } p ? _protector.Unprotect(p) : "";

    /// <summary>A client for this camera.</summary>
    public IsapiClient ClientFor(CameraEntry c, HttpMessageHandler? handler = null) => new(c.Host, c.Port, c.User, PasswordOf(c), c.Channel, handler);
}
