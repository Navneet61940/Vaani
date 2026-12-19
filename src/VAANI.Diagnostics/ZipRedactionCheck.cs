// Reads every text entry of a finished diagnostics zip back and scans it with LogRedaction.Scan. A hit blocks the export.
// Binary entries (.wav) are not scanned; their names are. A finding carries the entry, the rule and the line number, never the matched text.
using System.IO.Compression;
using System.Text;

namespace VAANI.Diagnostics;

public static class ZipRedactionCheck
{
    private static readonly string[] BinaryExtensions = { ".wav" };

    public static IReadOnlyList<RedactionFinding> Check(string zipPath)
    {
        using var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Check(fs);
    }

    public static IReadOnlyList<RedactionFinding> Check(Stream zip)
    {
        var findings = new List<RedactionFinding>();
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        foreach (var entry in archive.Entries)
        {
            foreach (var rule in LogRedaction.Scan(entry.FullName)) findings.Add(new RedactionFinding(entry.FullName, rule, 0));
            if (BinaryExtensions.Any(e => entry.FullName.EndsWith(e, StringComparison.OrdinalIgnoreCase))) continue;
            using var s = entry.Open();
            using var reader = new StreamReader(s, new UTF8Encoding(false), true, 64 * 1024);
            var n = 0;
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                n++;
                foreach (var rule in LogRedaction.Scan(line)) findings.Add(new RedactionFinding(entry.FullName, rule, n));
            }
        }
        return findings;
    }
}
