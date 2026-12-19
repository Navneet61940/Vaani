// RF 2026-12-14: small, GENERIC buggy projects for the repo-fix tests and the live tuning (never the SWE-bench instances). Each sandbox lives in its own
// temp folder; Vaani's work area is a sibling folder (backups / scratch must be outside the granted folder).
using System.Diagnostics;
using System.Text;

namespace VAANI.Tests.RepoFix;

public sealed class RepoSandbox : IDisposable
{
    public string Base { get; }
    public string Repo { get; }
    public string Work { get; }

    private RepoSandbox(string name)
    {
        Base = Path.Combine(Path.GetTempPath(), "vaani-rf-" + name + "-" + Guid.NewGuid().ToString("N")[..8]);
        Repo = Path.Combine(Base, "repo");
        Work = Path.Combine(Base, "vaani-work");
        Directory.CreateDirectory(Repo);
        Directory.CreateDirectory(Work);
    }

    public static RepoSandbox Empty(string name = "empty") => new(name);

    public string Write(string rel, string text)
    {
        var full = Path.Combine(Repo, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text, new UTF8Encoding(false));
        return full;
    }

    public string Read(string rel) => File.ReadAllText(Path.Combine(Repo, rel.Replace('/', Path.DirectorySeparatorChar)));

    public const string StatsIssue = "median() gives the wrong answer for an even number of values: median([1, 2, 3, 4]) returns 3, but it should return 2.5 (the average of the two middle values). Odd counts work.";

    /// <summary>A Python package with a median bug (even-length lists) and passing tests for the rest.</summary>
    public static RepoSandbox Stats()
    {
        var s = new RepoSandbox("stats");
        s.Write("README.md", "# stats_utils\nSmall statistics helpers.\n");
        s.Write("stats_utils/__init__.py", "from .core import mean, median, mode\n");
        s.Write("stats_utils/core.py",
            "\"\"\"Basic statistics.\"\"\"\n\n\ndef mean(values):\n    values = list(values)\n    if not values:\n        raise ValueError(\"mean of empty data\")\n    return sum(values) / len(values)\n\n\n"
            + "def median(values):\n    s = sorted(values)\n    n = len(s)\n    if n == 0:\n        raise ValueError(\"median of empty data\")\n    return s[n // 2]\n\n\n"
            + "def mode(values):\n    counts = {}\n    for v in values:\n        counts[v] = counts.get(v, 0) + 1\n    return max(counts, key=counts.get)\n");
        s.Write("tests/test_core.py",
            "from stats_utils import mean, median, mode\n\n\ndef test_mean():\n    assert mean([1, 2, 3]) == 2\n\n\ndef test_median_odd():\n    assert median([3, 1, 2]) == 2\n\n\ndef test_mode():\n    assert mode([1, 2, 2, 3]) == 2\n");
        return s;
    }

    public const string PagesIssue = "The pagination is off by one: with 25 items and 10 per page the page bar shows only 2 pages, so the last 5 items can never be reached. It should show 3 pages.";

    /// <summary>A small multi-file Python app; the bug (floor instead of ceiling division) is in shop/paging.py.</summary>
    public static RepoSandbox Pages()
    {
        var s = new RepoSandbox("pages");
        s.Write("README.md", "# shop\nA tiny shop catalogue.\n");
        s.Write("shop/__init__.py", "");
        s.Write("shop/models.py", "class Item:\n    def __init__(self, name, price):\n        self.name = name\n        self.price = price\n\n    def __repr__(self):\n        return f\"Item({self.name!r}, {self.price})\"\n");
        s.Write("shop/catalogue.py", "from .models import Item\nfrom .paging import page_count, page_items\n\n\nclass Catalogue:\n    def __init__(self, items=None, per_page=10):\n        self.items = list(items or [])\n        self.per_page = per_page\n\n    def pages(self):\n        return page_count(len(self.items), self.per_page)\n\n    def page(self, number):\n        return page_items(self.items, number, self.per_page)\n");
        s.Write("shop/paging.py", "def page_count(total, per_page):\n    \"\"\"How many pages are needed to show `total` items.\"\"\"\n    if per_page <= 0:\n        raise ValueError(\"per_page must be positive\")\n    return total // per_page\n\n\ndef page_items(items, number, per_page):\n    start = (number - 1) * per_page\n    return items[start:start + per_page]\n");
        s.Write("shop/pricing.py", "def total(items):\n    return round(sum(i.price for i in items), 2)\n");
        s.Write("tests/test_paging.py", "from shop.paging import page_items\n\n\ndef test_page_items():\n    assert page_items(list(range(25)), 3, 10) == [20, 21, 22, 23, 24]\n");
        return s;
    }

    /// <summary>git init + one commit (needs git on PATH; returns false when git is missing).</summary>
    public bool GitInit()
    {
        return Git("init", "-q") && Git("-c", "user.name=t", "-c", "user.email=t@t", "add", "-A") && Git("-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "base");
    }

    private bool Git(params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo("git") { WorkingDirectory = Repo, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            psi.ArgumentList.Add("-c"); psi.ArgumentList.Add("safe.directory=*");
            psi.ArgumentList.Add("-c"); psi.ArgumentList.Add("core.autocrlf=false");
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd();
            p.WaitForExit(30_000);
            return p.ExitCode == 0;
        }
        catch (Exception) { return false; }
    }

    /// <summary>Every file below the repo (relative, '/'), with its bytes: a snapshot to prove "nothing changed".</summary>
    public Dictionary<string, string> Snapshot()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.EnumerateFiles(Repo, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(Repo, f).Replace('\\', '/');
            if (rel.StartsWith(".git/", StringComparison.Ordinal)) continue;
            d[rel] = Convert.ToBase64String(File.ReadAllBytes(f));
        }
        return d;
    }

    public void Dispose() => SafeDelete(new DirectoryInfo(Base));

    /// <summary>Deletes a test folder WITHOUT ever entering a junction / symbolic link (a link is removed as a link; its target is never touched).</summary>
    public static void SafeDelete(DirectoryInfo dir)
    {
        try
        {
            if (!dir.Exists) return;
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) { dir.Delete(); return; }
            foreach (var e in dir.EnumerateFileSystemInfos())
            {
                if (e is DirectoryInfo d) SafeDelete(d);
                else { try { e.Attributes = FileAttributes.Normal; e.Delete(); } catch (Exception) { } }
            }
            dir.Delete();
        }
        catch (Exception) { }
    }
}
