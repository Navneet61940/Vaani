// Pure resolution of the targets the person names (2026-12-14): an app name against the apps INSTALLED on this PC (fuzzy, never a closed
// list), a folder name or path against the real file system, a website against the https rule. Each returns a typed result; nothing here
// starts anything. Used by the action handlers (VAANI.Wiring.Actions.DeviceActionHandlers), the fast path (only Exact / Strong app matches and
// spoken known-folder names) and the tests.
using System.Globalization;
using System.Text;

namespace VAANI.Brain.Actions;

// ------------------------------------------------------------------------------------------------ apps

/// <summary>How sure an app match is. Exact = the name IS the app (display name or executable name); Strong = every word the person said is a
/// word of exactly ONE installed app ("chrome" -> "Google Chrome"); Weak = only similar ("crome", "vs cod"): never started without a yes;
/// None = nothing similar is installed.</summary>
public enum AppMatchKind { None, Weak, Strong, Exact }

public sealed record AppMatch(AppMatchKind Kind, AppEntry? Best, IReadOnlyList<AppEntry> Suggestions)
{
    public static AppMatch Nothing { get; } = new(AppMatchKind.None, null, Array.Empty<AppEntry>());
    /// <summary>True when the app can be started without asking (Exact / Strong).</summary>
    public bool Sure => Kind is AppMatchKind.Exact or AppMatchKind.Strong;
}

public static class AppNameMatcher
{
    /// <summary>A weak match must be at least this similar (0..1, Levenshtein on the folded name) to be offered as "did you mean".</summary>
    public const double WeakSimilarity = 0.6;
    public const double SuggestSimilarity = 0.45;
    public const int MaxSuggestions = 3;

    // words that do not name an app: "the app", "application", "program", "software" (and Hindi / Hinglish "ऐप")
    private static readonly HashSet<string> NoiseWords = new(StringComparer.Ordinal) { "app", "apps", "application", "program", "software", "the", "ऐप", "एप", "एप्लिकेशन" };

    /// <summary>Lower case, accents off, ".lnk" / ".exe" off, punctuation to spaces, noise words dropped, single spaces.</summary>
    public static string Fold(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var s = name.Trim();
        foreach (var ext in new[] { ".lnk", ".exe", ".url" })
            if (s.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) s = s[..^ext.Length];
        var d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var ch in d)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark && ch < 'ऀ') continue;   // Latin accents off; Devanagari signs stay
            sb.Append(char.IsLetterOrDigit(ch) || cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark ? char.ToLowerInvariant(ch) : ' ');
        }
        var words = sb.ToString().Normalize(NormalizationForm.FormC).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !NoiseWords.Contains(w));
        return string.Join(' ', words);
    }

    /// <summary>The name with its symbols kept ("notepad++", "c#"): lower case, ".exe" / ".lnk" off, noise words off, every character that is not a
    /// letter, digit, '+' or '#' removed (spaces too). Two names are the SAME app name only when this key is equal as well as the folded name:
    /// Fold("Notepad++") is "notepad", but Notepad++ is not Notepad (owner acceptance run2 2026-12-14: "Notepad kholo" opened Notepad++).</summary>
    public static string StrictKey(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var s = name.Trim();
        foreach (var ext in new[] { ".lnk", ".exe", ".url" })
            if (s.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) s = s[..^ext.Length];
        var words = s.ToLowerInvariant().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).Where(w => !NoiseWords.Contains(w));
        var sb = new StringBuilder();
        foreach (var ch in string.Join(' ', words).Normalize(NormalizationForm.FormD))
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark && ch < 'ऀ') continue;
            if (char.IsLetterOrDigit(ch) || ch is '+' or '#' || cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark) sb.Append(ch);
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    private static bool SameName(string q, string strictQ, string? name) => Fold(name) == q && StrictKey(name) == strictQ;

    /// <summary>Matches <paramref name="query"/> against the installed apps. Never throws.
    /// A common Windows app said by its plain name ("notepad", "calc", "paint", "cmd", "explorer", "edge", "chrome", "word", "excel" ...) resolves to
    /// THAT app when it is installed (<see cref="WindowsCommonApps"/>), never to another app whose name only contains or resembles it; when it is not
    /// installed, a similar app is only offered (Weak: the person is asked, naming the app that would open).</summary>
    public static AppMatch Find(string? query, IReadOnlyList<AppEntry>? installed)
    {
        var q = Fold(query);
        if (q.Length == 0 || installed is null || installed.Count == 0) return AppMatch.Nothing;
        var apps = installed.Where(a => a is not null && Fold(a.DisplayName).Length > 0).ToList();
        var strictQ = StrictKey(query);
        var general = FindGeneral(q, strictQ, apps);
        if (WindowsCommonApps.Find(q, strictQ) is not { } common) return general;   // "Notepad++" is not the plain name "notepad"
        // the person named a common Windows app: the general answer stands when it IS that app; otherwise that app when installed; otherwise only a question
        if (general.Sure && general.Best is { } b && common.Is(b)) return general;
        var own = apps.Where(common.Is).ToList();
        if (own.Count > 0) return new AppMatch(AppMatchKind.Exact, Prefer(own), Array.Empty<AppEntry>());
        if (general.Sure && general.Best is { } other) return new AppMatch(AppMatchKind.Weak, other, new[] { other });
        return general;
    }

    private static AppMatch FindGeneral(string q, string strictQ, List<AppEntry> apps)
    {
        // exact: the folded display name, or the executable / shortcut file name, with the symbols equal too ("Notepad++" is not "notepad")
        var exact = apps.Where(a => SameName(q, strictQ, a.DisplayName) || SameName(q, strictQ, FileNameOf(a.Launch))).ToList();
        if (exact.Count > 0) return new AppMatch(AppMatchKind.Exact, Prefer(exact), Array.Empty<AppEntry>());
        // a name equal except for its symbols ("notepad" vs "Notepad++"): only similar, asked first, the question names the app
        var lookAlike = apps.Where(a => Fold(a.DisplayName) == q || Fold(FileNameOf(a.Launch)) == q).ToList();
        if (lookAlike.Count > 0)
        {
            var la = lookAlike.GroupBy(a => StrictKey(a.DisplayName)).Select(g => Prefer(g.ToList())).OrderBy(a => a.DisplayName.Length).Take(MaxSuggestions).ToList();
            return new AppMatch(AppMatchKind.Weak, la[0], la);
        }

        // strong: every query word is a word of the app name, and exactly one DISTINCT app (by folded name) has that
        var qWords = q.Split(' ');
        var strong = apps.Where(a => qWords.All(w => Fold(a.DisplayName).Split(' ').Contains(w))).ToList();
        var distinct = strong.GroupBy(a => Fold(a.DisplayName)).ToList();
        if (distinct.Count == 1) return new AppMatch(AppMatchKind.Strong, Prefer(distinct[0].ToList()), Array.Empty<AppEntry>());

        // weak / suggestions: similarity of the whole name or of its best single word / word run
        var scored = apps.Select(a => (App: a, Score: Similarity(q, Fold(a.DisplayName))))
            .Where(x => x.Score >= SuggestSimilarity)
            .GroupBy(x => Fold(x.App.DisplayName)).Select(g => g.OrderByDescending(x => x.Score).First())
            .OrderByDescending(x => x.Score).ThenBy(x => x.App.DisplayName.Length).ToList();
        if (distinct.Count > 1)
        {
            // several apps share the words ("microsoft" -> Edge, Word, Teams): never pick one, offer them
            var opts = distinct.Select(g => Prefer(g.ToList())).OrderBy(a => a.DisplayName.Length).Take(MaxSuggestions).ToList();
            return new AppMatch(AppMatchKind.None, null, opts);
        }
        if (scored.Count == 0) return AppMatch.Nothing;
        var top = scored[0];
        var suggestions = scored.Take(MaxSuggestions).Select(x => x.App).ToList();
        return top.Score >= WeakSimilarity ? new AppMatch(AppMatchKind.Weak, top.App, suggestions) : new AppMatch(AppMatchKind.None, null, suggestions);
    }

    /// <summary>Start Menu shortcut first (it carries the app's own arguments and icon), then App Paths, PATH, built-in.</summary>
    private static AppEntry Prefer(List<AppEntry> list) => list.OrderBy(a => a.Source).ThenBy(a => a.DisplayName.Length).First();

    private static string FileNameOf(string launch)
    {
        if (string.IsNullOrWhiteSpace(launch) || launch.Contains("://", StringComparison.Ordinal) || launch.EndsWith(':')) return "";
        try { return Path.GetFileName(launch); } catch (ArgumentException) { return ""; }
    }

    /// <summary>Best similarity of the query to the whole name or to any run of the name's words of the same word count. 0..1.</summary>
    public static double Similarity(string q, string name)
    {
        if (q.Length == 0 || name.Length == 0) return 0;
        var best = Ratio(q, name);
        var words = name.Split(' ');
        var n = Math.Max(1, q.Split(' ').Length);
        for (var i = 0; i + n <= words.Length; i++) best = Math.Max(best, Ratio(q, string.Join(' ', words, i, n)));
        return best;
    }

    private static double Ratio(string a, string b)
    {
        var d = Levenshtein(a, b);
        return 1.0 - (double)d / Math.Max(a.Length, b.Length);
    }

    public static int Levenshtein(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }
}

/// <summary>One common Windows / Office app the person names by its plain name: the folded names they say, the executable file names that ARE it,
/// and the display names Windows lists it under.</summary>
public sealed record CommonApp(string Canonical, IReadOnlyList<string> Said, IReadOnlyList<string> Executables, IReadOnlyList<string> DisplayNames)
{
    /// <summary>True when the installed entry is this app: its executable / shortcut file name, or its display name (symbols included).</summary>
    public bool Is(AppEntry a)
    {
        if (a is null) return false;
        string file;
        try { file = string.IsNullOrWhiteSpace(a.Launch) || a.Launch.Contains("://", StringComparison.Ordinal) ? "" : Path.GetFileName(a.Launch); }
        catch (ArgumentException) { file = ""; }
        if (file.Length > 0 && Executables.Any(e => string.Equals(e, file, StringComparison.OrdinalIgnoreCase))) return true;
        var key = AppNameMatcher.StrictKey(a.DisplayName);
        return DisplayNames.Any(d => AppNameMatcher.StrictKey(d) == key);
    }
}

/// <summary>2026-12-14 (owner acceptance run2: "Notepad kholo" opened Notepad++): the common Windows and Office apps a person names by a plain word.
/// When one of these words is said, that app is opened when it is installed; an app that only contains or resembles the word is never picked
/// silently (it is offered with a question that names it). This is NOT a list of what may be opened (any installed app can be); it only says
/// which app a plain common name means.</summary>
public static class WindowsCommonApps
{
    public static IReadOnlyList<CommonApp> All { get; } = new[]
    {
        new CommonApp("Notepad", new[] { "notepad", "note pad", "नोटपैड" }, new[] { "notepad.exe" }, new[] { "Notepad" }),
        new CommonApp("Calculator", new[] { "calc", "calculator", "कैलकुलेटर" }, new[] { "calc.exe", "CalculatorApp.exe" }, new[] { "Calculator" }),
        new CommonApp("Paint", new[] { "paint", "mspaint", "ms paint", "पेंट" }, new[] { "mspaint.exe" }, new[] { "Paint" }),
        new CommonApp("Command Prompt", new[] { "cmd", "command prompt" }, new[] { "cmd.exe" }, new[] { "Command Prompt" }),
        new CommonApp("File Explorer", new[] { "explorer", "file explorer", "windows explorer" }, new[] { "explorer.exe" }, new[] { "File Explorer" }),
        new CommonApp("Microsoft Edge", new[] { "edge", "microsoft edge", "msedge" }, new[] { "msedge.exe" }, new[] { "Microsoft Edge" }),
        new CommonApp("Google Chrome", new[] { "chrome", "google chrome" }, new[] { "chrome.exe" }, new[] { "Google Chrome" }),
        new CommonApp("Word", new[] { "word", "ms word", "microsoft word", "winword" }, new[] { "winword.exe" }, new[] { "Word", "Microsoft Word" }),
        new CommonApp("Excel", new[] { "excel", "ms excel", "microsoft excel" }, new[] { "excel.exe" }, new[] { "Excel", "Microsoft Excel" }),
        new CommonApp("PowerPoint", new[] { "powerpoint", "ms powerpoint", "microsoft powerpoint", "powerpnt" }, new[] { "powerpnt.exe" }, new[] { "PowerPoint", "Microsoft PowerPoint" }),
        new CommonApp("Task Manager", new[] { "task manager", "taskmgr" }, new[] { "taskmgr.exe" }, new[] { "Task Manager" }),
        new CommonApp("Control Panel", new[] { "control panel" }, new[] { "control.exe" }, new[] { "Control Panel" }),
        new CommonApp("Windows PowerShell", new[] { "powershell", "windows powershell" }, new[] { "powershell.exe" }, new[] { "Windows PowerShell", "PowerShell" }),
    };

    /// <summary>The common app a FOLDED name means ("notepad", "ms word"), or null. With <paramref name="strict"/> (the said name's
    /// <see cref="AppNameMatcher.StrictKey"/>) the symbols must match too, so "notepad++" never means Notepad.</summary>
    public static CommonApp? Find(string folded, string? strict = null) =>
        string.IsNullOrEmpty(folded) ? null
            : All.FirstOrDefault(c => c.Said.Any(s => AppNameMatcher.Fold(s) == folded && (strict is null || AppNameMatcher.StrictKey(s) == strict)));

    /// <summary>The Windows built-ins of this list that live in the Windows folder (System32 / the Windows folder): the app index adds them when the
    /// file exists, so "notepad" finds Windows' own Notepad even when PATH scanning stopped early. (display name, path relative to the Windows folder)</summary>
    public static IReadOnlyList<(string Display, string RelativePath)> WindowsFolderApps { get; } = new[]
    {
        ("Notepad", @"System32\notepad.exe"), ("Calculator", @"System32\calc.exe"), ("Paint", @"System32\mspaint.exe"),
        ("Command Prompt", @"System32\cmd.exe"), ("Task Manager", @"System32\taskmgr.exe"), ("Control Panel", @"System32\control.exe"),
        ("Windows PowerShell", @"System32\WindowsPowerShell\v1.0\powershell.exe"),
    };
}

// ------------------------------------------------------------------------------------------------ folders

public enum FolderStatus { Ok, NotFound, Invalid }

/// <summary><see cref="InsideProfile"/>: the REAL path is the person's profile folder or inside it (links resolved). A folder outside it
/// (another drive, Program Files, another user) is opened only after the person's yes.</summary>
public sealed record FolderResolution(FolderStatus Status, string? FullPath, bool InsideProfile, KnownFolderId? Known, string Display, string Reason)
{
    public bool Ok => Status == FolderStatus.Ok;
}

public static class FolderTargets
{
    public const int MaxTargetChars = 260;

    // words the person may SAY for a known folder (English / Hinglish Roman / Hindi Devanagari); the folder itself is read from Windows
    private static readonly (string Word, KnownFolderId Id)[] Spoken =
    {
        ("downloads", KnownFolderId.Downloads), ("download", KnownFolderId.Downloads), ("डाउनलोड्स", KnownFolderId.Downloads), ("डाउनलोड", KnownFolderId.Downloads),
        ("documents", KnownFolderId.Documents), ("document", KnownFolderId.Documents), ("my documents", KnownFolderId.Documents), ("docs", KnownFolderId.Documents),
        ("डॉक्यूमेंट्स", KnownFolderId.Documents), ("दस्तावेज", KnownFolderId.Documents), ("दस्तावेज़", KnownFolderId.Documents),
        ("desktop", KnownFolderId.Desktop), ("डेस्कटॉप", KnownFolderId.Desktop),
        ("pictures", KnownFolderId.Pictures), ("picture", KnownFolderId.Pictures), ("photos", KnownFolderId.Pictures), ("पिक्चर्स", KnownFolderId.Pictures), ("तस्वीरें", KnownFolderId.Pictures),
        ("music", KnownFolderId.Music), ("म्यूजिक", KnownFolderId.Music), ("म्यूज़िक", KnownFolderId.Music), ("संगीत", KnownFolderId.Music),
        ("videos", KnownFolderId.Videos), ("video", KnownFolderId.Videos), ("वीडियो", KnownFolderId.Videos), ("वीडियोज", KnownFolderId.Videos),
    };

    /// <summary>The known folder a spoken name stands for ("Downloads", "downloads folder", "डाउनलोड्स"), or null.</summary>
    public static KnownFolderId? KnownByName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var n = name.Trim().ToLowerInvariant().Replace("़", "");
        foreach (var suffix in new[] { " folder", " फ़ोल्डर", " फोल्डर" })
            if (n.EndsWith(suffix, StringComparison.Ordinal)) n = n[..^suffix.Length].Trim();
        foreach (var (w, id) in Spoken)
            if (string.Equals(n, w.Replace("़", ""), StringComparison.Ordinal)) return id;
        return Enum.TryParse<KnownFolderId>(n, ignoreCase: true, out var k) && Enum.IsDefined(k) && !n.Any(char.IsDigit) ? k : null;
    }

    /// <summary>Resolves a folder target: a known-folder name, an absolute local path (environment variables expanded), or a bare folder
    /// name looked up directly under the profile, Desktop, Documents and Downloads. UNC / device paths, alternate data streams and ".." are
    /// refused. Never throws.</summary>
    public static FolderResolution Resolve(string? target, IFolderSystem? fs)
    {
        try { return ResolveCore(target, fs); }
        catch (Exception) { return new(FolderStatus.Invalid, null, false, null, target ?? "", "the folder name could not be read"); }
    }

    private static FolderResolution ResolveCore(string? target, IFolderSystem? fs)
    {
        var t = (target ?? "").Trim().Trim('"');
        if (t.Length == 0) return new(FolderStatus.Invalid, null, false, null, "", "no folder was named");
        if (t.Length > MaxTargetChars || t.Any(char.IsControl)) return new(FolderStatus.Invalid, null, false, null, Clip(t), "the folder name is not valid");
        if (fs is null) return new(FolderStatus.NotFound, null, false, null, Clip(t), "no folder access is connected");

        if (KnownByName(t) is { } known)
        {
            var kp = fs.KnownFolderPath(known);
            return string.IsNullOrWhiteSpace(kp) || !fs.DirectoryExists(kp)
                ? new(FolderStatus.NotFound, null, false, known, known.ToString(), $"the {known} folder does not exist")
                : Finish(kp, fs, known, known.ToString());
        }

        var expanded = Environment.ExpandEnvironmentVariables(t).Replace('/', '\\');
        if (expanded.StartsWith(@"\\", StringComparison.Ordinal) || expanded.StartsWith(@"\??\", StringComparison.Ordinal))
            return new(FolderStatus.Invalid, null, false, null, Clip(t), "network and device paths are not opened");
        if (expanded.Split('\\').Any(s => s == ".."))
            return new(FolderStatus.Invalid, null, false, null, Clip(t), "a path with '..' is not opened");
        if (expanded.IndexOf(':', 2) >= 0 || (expanded.Contains(':') && !(expanded.Length >= 2 && expanded[1] == ':' && char.IsAsciiLetter(expanded[0]))))
            return new(FolderStatus.Invalid, null, false, null, Clip(t), "the folder name is not valid");

        if (expanded.Length >= 2 && expanded[1] == ':')
        {
            var full = Path.GetFullPath(expanded.Length == 2 ? expanded + "\\" : expanded);
            return fs.DirectoryExists(full) ? Finish(full, fs, null, Clip(t)) : new(FolderStatus.NotFound, null, false, null, Clip(t), "no such folder");
        }

        // a bare name ("Projects", "Vaani\notes"): directly under the profile, Desktop, Documents, Downloads (first existing wins, in that order)
        var roots = new List<string?> { fs.UserProfile, fs.KnownFolderPath(KnownFolderId.Desktop), fs.KnownFolderPath(KnownFolderId.Documents), fs.KnownFolderPath(KnownFolderId.Downloads) };
        foreach (var root in roots.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var candidate = Path.GetFullPath(Path.Combine(root!, expanded));
            if (IsInside(root!, candidate) && fs.DirectoryExists(candidate)) return Finish(candidate, fs, null, Clip(t));
        }
        return new(FolderStatus.NotFound, null, false, null, Clip(t), "no such folder");
    }

    private static FolderResolution Finish(string full, IFolderSystem fs, KnownFolderId? known, string display)
    {
        var real = fs.RealPath(full) ?? full;
        var profile = fs.UserProfile is { Length: > 0 } p ? fs.RealPath(p) ?? p : null;
        var inside = profile is not null && (string.Equals(Trim(real), Trim(profile), StringComparison.OrdinalIgnoreCase) || IsInside(profile, real));
        return new(FolderStatus.Ok, full, inside, known, display, "");
    }

    private static string Trim(string p) => p.TrimEnd('\\', '/');

    public static bool IsInside(string root, string candidate)
    {
        var r = Trim(root) + "\\";
        return candidate.StartsWith(r, StringComparison.OrdinalIgnoreCase) && candidate.Length > r.Length;
    }

    private static string Clip(string s) => s.Length <= 80 ? s : s[..80];
}

// ------------------------------------------------------------------------------------------------ websites

public enum WebStatus { Ok, NotHttps, Invalid }

/// <summary><see cref="CommonSite"/>: the host is one of the widely used sites below (or a subdomain of one): opened at once. Any other https
/// site is opened after the person's yes, naming the site (a link the model built could carry private words in its address).</summary>
public sealed record WebResolution(WebStatus Status, Uri? Uri, string Host, bool CommonSite, string Reason)
{
    public bool Ok => Status == WebStatus.Ok;
}

public static class WebTargets
{
    public const int MaxUrlChars = 300;

    /// <summary>Widely used sites that open without a question. This is a RISK list (which sites need a yes), not a list of what can be opened.</summary>
    public static IReadOnlyList<string> CommonSites { get; } = new[]
    {
        "google.com", "google.co.in", "youtube.com", "wikipedia.org", "gmail.com", "bing.com", "microsoft.com", "office.com", "live.com",
        "github.com", "amazon.in", "amazon.com", "flipkart.com", "irctc.co.in", "gov.in", "nic.in", "whatsapp.com", "linkedin.com",
        "timesofindia.indiatimes.com", "ndtv.com", "bbc.com", "weather.com", "maps.google.com",
    };

    /// <summary>https URL, or a bare domain ("youtube.com", "www.irctc.co.in/nget") that is read as https. Any other scheme (http, file,
    /// javascript, ms-*, data) is refused. No user name / password in the address. Never throws.</summary>
    public static WebResolution Resolve(string? target)
    {
        try
        {
            var t = (target ?? "").Trim();
            if (t.Length == 0 || t.Length > MaxUrlChars || t.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))) return new(WebStatus.Invalid, null, "", false, "the web address is not valid");
            var schemeAt = t.IndexOf("://", StringComparison.Ordinal);
            var colon = t.IndexOf(':');
            if (schemeAt < 0 && colon >= 0 && (colon < t.IndexOf('.') || t.IndexOf('.') < 0)) return new(WebStatus.NotHttps, null, "", false, "only https web addresses are opened");
            var candidate = schemeAt < 0 ? "https://" + t : t;
            if (!Uri.TryCreate(candidate, UriKind.Absolute, out var u)) return new(WebStatus.Invalid, null, "", false, "the web address is not valid");
            if (u.Scheme != Uri.UriSchemeHttps) return new(WebStatus.NotHttps, null, u.Host, false, "only https web addresses are opened");
            if (!string.IsNullOrEmpty(u.UserInfo)) return new(WebStatus.Invalid, null, u.Host, false, "a web address with a user name or password is not opened");
            if (u.HostNameType != UriHostNameType.Dns || !u.Host.Contains('.') || u.IsLoopback) return new(WebStatus.Invalid, null, u.Host, false, "the web address has no real site name");
            var host = u.IdnHost.ToLowerInvariant();
            var common = CommonSites.Any(s => host == s || host.EndsWith("." + s, StringComparison.Ordinal));
            return new(WebStatus.Ok, u, host, common, "");
        }
        catch (Exception) { return new(WebStatus.Invalid, null, "", false, "the web address is not valid"); }
    }
}
