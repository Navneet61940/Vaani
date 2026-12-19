// EXAMINER (EX-d-work-ui): helpers for the UI / view-model examinations. Test-only.
using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using VAANI.Shell.Theme;
using VAANI.Wiring.Secrets;

namespace VAANI.Tests.Examiner.Ui;

/// <summary>Sets the process-wide UI language for the duration of a using block and puts English back afterwards.</summary>
internal sealed class UiLangScope : IDisposable
{
    private readonly UiLanguage _before;
    public UiLangScope(UiLanguage l) { _before = UiText.Language; UiText.Language = l; }
    public void Dispose() => UiText.Language = _before;
}

/// <summary>A secret protector that is opaque (hash only), so any sentinel found on disk was written by the PRODUCT, not by a reversible test fake.</summary>
internal sealed class ExamOpaqueProtector : ISecretProtector
{
    private readonly Dictionary<string, string> _vault = new();
    public string Protect(string plain)
    {
        var id = "SEALED:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("salt" + plain)));
        lock (_vault) _vault[id] = plain;
        return id;
    }
    public string Unprotect(string cipher) { lock (_vault) return _vault.TryGetValue(cipher, out var p) ? p : throw new FormatException("unknown blob"); }
}

internal static class UiKit
{
    public static string RepoRoot([CallerFilePath] string here = "")
    {
        var d = new DirectoryInfo(Path.GetDirectoryName(here)!);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Vaani.sln"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("repo root not found from " + here);
    }

    /// <summary>Every string a view-model shows (public string properties, recursively through child view-models and collections) plus ToString().</summary>
    public static List<(string Path, string Value)> Strings(object root, string path = "", int depth = 0, HashSet<object>? seen = null)
    {
        seen ??= new HashSet<object>(ReferenceEqualityComparer.Instance);
        var list = new List<(string, string)>();
        if (root is null || depth > 4 || !seen.Add(root)) return list;
        list.Add((path + ".ToString()", root.ToString() ?? ""));
        foreach (var p in root.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (p.GetIndexParameters().Length > 0) continue;
            object? v;
            try { v = p.GetValue(root); } catch (Exception) { continue; }
            if (v is null) continue;
            if (v is string s) { list.Add((path + "." + p.Name, s)); continue; }
            if (v is IEnumerable en && v is not string)
            {
                var i = 0;
                foreach (var item in en.Cast<object?>().Take(200))
                {
                    if (item is string si) list.Add(($"{path}.{p.Name}[{i}]", si));
                    else if (item is not null && item.GetType().Namespace?.StartsWith("VAANI") == true) list.AddRange(Strings(item, $"{path}.{p.Name}[{i}]", depth + 1, seen));
                    i++;
                }
                continue;
            }
            if (v.GetType().Namespace?.StartsWith("VAANI.Shell.ViewModels") == true) list.AddRange(Strings(v, path + "." + p.Name, depth + 1, seen));
        }
        return list;
    }

    public static bool HasLoneSurrogate(string s)
    {
        for (var i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i])) { if (i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1])) return true; i++; }
            else if (char.IsLowSurrogate(s[i])) return true;
        }
        return false;
    }
}
