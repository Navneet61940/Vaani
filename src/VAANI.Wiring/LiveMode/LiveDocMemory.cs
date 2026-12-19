// Owner 2026-12-19 (classroom / teaching in Live Mode): everything Vaani understood of a document while teaching it is kept as ONE JSON file, a temporary memory:
// what each explained part said (spoken text + easy notes), so "go back", "again" and "next" on a part already taught answer at once, without a model call.
// The file is erased when the Live session ends, unless the setting live.docs.keep is on (default OFF: the memory never grows by itself).
using System.Text.Json;

namespace VAANI.Wiring.LiveMode;

public sealed class LiveDocMemory(string folder, Func<bool>? keep)
{
    public const string SettingKey = "live.docs.keep";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public sealed record PartDto(int FromIdx, int ToIdx, DocStep Step);
    public sealed record DocDto(string File, string Unit, int Pages, string Summary, string Saved, List<PartDto> Parts);

    public string FileFor(string docFile)
    {
        var h = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(docFile.ToLowerInvariant())))[..12].ToLowerInvariant();
        return Path.Combine(folder, h + ".json");
    }

    public bool Keep { get { try { return keep?.Invoke() == true; } catch (Exception) { return false; } } }

    public void Save(DocDto d)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var p = FileFor(d.File); var tmp = p + ".part";
            File.WriteAllText(tmp, JsonSerializer.Serialize(d, Json));
            File.Move(tmp, p, true);
        }
        catch (Exception) { /* the memory is a help: a disk problem never stops the teaching */ }
    }

    public DocDto? Load(string docFile)
    {
        try { var p = FileFor(docFile); return File.Exists(p) ? JsonSerializer.Deserialize<DocDto>(File.ReadAllText(p)) : null; }
        catch (Exception) { return null; }
    }

    /// <summary>The session ended (or a new one starts): the files are erased unless the person turned "keep" on.</summary>
    public void Cleanup()
    {
        if (Keep) return;
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch (Exception) { /* a locked file stays for the next cleanup */ }
    }
}
