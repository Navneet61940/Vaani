// WT 2026-12-14: READ-ONLY dry run against the REAL hackindia.org pages of the four events (opt-in: VAANI_WEBFORM_DRYRUN=1). A SEPARATE Chrome with a
// throw-away profile (never the person's signed-in one) opens https://hackindia.org/hackathons, finds each event's link, opens the event page and,
// when the page links a registration page, opens that address too (an address, never a click). Only READS happen (UI Automation tree): no typing,
// no ticking, no clicking, no submit. The report lists each page's form controls (kind, label, required), the register-like buttons / links, what
// Vaani's classifier makes of them (fact / consent / marketing / blocker / question) and whether the page is a login wall. Output:
// VAANI_WEBFORM_DRYRUN_OUT (default %TEMP%\vaani-hackindia-dryrun.md). Chrome is closed by its PID at the end.
using System.Text;
using VAANI.Brain.WebTasks;
using VAANI.Native.Web;
using Xunit;

namespace VAANI.Tests.WebTasks.E2E;

public sealed class HackIndiaDryRunFactAttribute : FactAttribute
{
    public const string Variable = "VAANI_WEBFORM_DRYRUN";
    public HackIndiaDryRunFactAttribute()
    {
        if (Environment.GetEnvironmentVariable(Variable) != "1")
            Skip = $"LIVE (opt-in, network): set {Variable}=1 to read the real hackindia.org event pages in a temp-profile Chrome (read only).";
    }
}

public sealed class HackIndiaDryRunTests
{
    private static readonly (string Name, string[] Slug)[] Events =
    {
        ("Aether' 27", new[] { "aether" }),
        ("HackIndia Originals FIN//NEXT 2027", new[] { "fin", "next" }),
        ("PROMPT TIME 2027", new[] { "prompt" }),
        ("HackIndia Originals Web3 Hack '27", new[] { "web3" }),
    };

    [HackIndiaDryRunFact]
    public async Task Read_the_four_event_pages_without_acting()
    {
        var report = new StringBuilder();
        report.AppendLine("# hackindia.org read-only dry run (temp Chrome profile, no sign-in, no typing / clicking / submit)");
        report.AppendLine($"- run (UTC): {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss}");
        using var chrome = new IsolatedChromeLauncher { ExtraArgs = "--window-size=1200,1000 --window-position=80,40" };
        var driver = new ChromeUiaPageDriver(chrome, new ChromeUiaDriverOptions { KeystrokeFallback = false });
        try
        {
            var list = await OpenRead(driver, "https://hackindia.org/hackathons");
            report.AppendLine($"- list page: {list.Url} \"{WebPageGuard.Clean(list.Title, 80)}\": {list.Fields.Count} controls, {list.Texts.Count} texts{(list.Error is null ? "" : ", error " + list.Error)}");
            var hrefs = await Hrefs(driver, list);
            var eventLinks = hrefs.Where(h => Uri.TryCreate(h.Href, UriKind.Absolute, out var u) && u.Host.EndsWith("hackindia.org", StringComparison.OrdinalIgnoreCase)
                && System.Text.RegularExpressions.Regex.IsMatch(u.AbsolutePath, @"^/20\d\d/")).GroupBy(h => h.Href).Select(g => g.First()).ToList();
            report.AppendLine($"- event addresses on the list page: {string.Join(" | ", eventLinks.Select(e => e.Href))}");
            foreach (var (name, slug) in Events)
            {
                report.AppendLine();
                report.AppendLine($"## {name}");
                var hit = eventLinks.FirstOrDefault(e => slug.All(w => new Uri(e.Href).AbsolutePath.Contains(w, StringComparison.OrdinalIgnoreCase)));
                if (hit.Href is null) { report.AppendLine("- no event address with that name on the list page"); continue; }
                report.AppendLine($"- event page: {hit.Href}");
                var page = await OpenRead(driver, hit.Href);
                Describe(report, page);
                foreach (var head in new[] { "Team size", "Dates", "Registration", "Eligibility" })
                {
                    var i = page.Texts.ToList().FindIndex(t => string.Equals(t.Trim(), head, StringComparison.OrdinalIgnoreCase));
                    if (i >= 0 && i + 1 < page.Texts.Count) report.AppendLine($"  - \"{head}\" says: {string.Join(" / ", page.Texts.Skip(i + 1).Take(2).Select(t => WebPageGuard.Clean(t, 100)))}");
                }
                var buttons = page.Fields.Where(f => f.Kind == WebFieldKind.Button && System.Text.RegularExpressions.Regex.IsMatch(f.Label, @"^regist|register|apply|join|rsvp", System.Text.RegularExpressions.RegexOptions.IgnoreCase)).Select(f => WebPageGuard.Clean(f.Label, 60)).Distinct().ToList();
                if (buttons.Count > 0) report.AppendLine($"  - register buttons on the event page (NOT clicked): {string.Join(" | ", buttons)}");
                var pageLinks = await Hrefs(driver, page);
                var regLinks = pageLinks.Where(h => System.Text.RegularExpressions.Regex.IsMatch(h.Href + " " + h.Label, @"regist|apply|sign-?in|log-?in|dashboard|auth|team", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    .GroupBy(h => h.Href).Select(g => g.First()).Take(8).ToList();
                report.AppendLine($"  - registration / sign-in addresses linked from the page: {(regLinks.Count == 0 ? "none" : string.Join(" | ", regLinks.Select(h => WebPageGuard.Clean(h.Label, 40) + " -> " + h.Href)))}");
                foreach (var r in regLinks.Where(h => h.Href.StartsWith("https://", StringComparison.Ordinal) && System.Text.RegularExpressions.Regex.IsMatch(h.Href, "regist|apply", System.Text.RegularExpressions.RegexOptions.IgnoreCase)).Take(2))
                {
                    report.AppendLine($"  - opened by address (read only): {r.Href}");
                    Describe(report, await OpenRead(driver, r.Href), "    ");
                }
            }
            // the sign-in page every event links to (opened by its address, read only: nothing is typed)
            report.AppendLine();
            report.AppendLine("## Sign-in page (linked from every event page)");
            var signin = await OpenRead(driver, "https://hackindia.org/signin");
            Describe(report, signin);
            var signButtons = signin.Fields.Where(f => f.IsClickable).Select(f => WebPageGuard.Clean(f.Label, 50)).Where(l => l.Length > 0).Distinct().Take(15).ToList();
            report.AppendLine($"  - buttons / links on the sign-in page (NOT pressed): {string.Join(" | ", signButtons)}");
        }
        finally
        {
            var outPath = Environment.GetEnvironmentVariable("VAANI_WEBFORM_DRYRUN_OUT") is { Length: > 0 } o ? o : Path.Combine(Path.GetTempPath(), "vaani-hackindia-dryrun.md");
            File.WriteAllText(outPath, report.ToString());
        }
    }

    private static async Task<List<(string Label, string Href)>> Hrefs(ChromeUiaPageDriver d, WebPageSnapshot page)
    {
        var list = new List<(string, string)>();
        foreach (var l in page.Fields.Where(f => f.Kind == WebFieldKind.Link).Take(300))
            if (await d.LinkAddressAsync(l, default) is { Length: > 0 } h) list.Add((l.Label, h));
        return list;
    }

    private static async Task<WebPageSnapshot> OpenRead(ChromeUiaPageDriver d, string url)
    {
        var target = new Uri(url);
        await d.OpenAsync(target, BrowserChoice.Default, default);
        // wait until the bound window really shows that address (a new tab loads in steps), then let the single-page app render
        WebPageSnapshot p = await d.ReadAsync(default);
        for (var i = 0; i < 40 && !(Uri.TryCreate(p.Url, UriKind.Absolute, out var u) && u.Host == target.Host && u.AbsolutePath.TrimEnd('/') == target.AbsolutePath.TrimEnd('/') && p.Fields.Count > 2); i++)
        {
            await Task.Delay(500); p = await d.ReadAsync(default);
        }
        await Task.Delay(2000);
        return await d.ReadAsync(default);
    }

    private static void Describe(StringBuilder sb, WebPageSnapshot p, string ind = "  ")
    {
        sb.AppendLine($"{ind}- read: {p.Url} \"{WebPageGuard.Clean(p.Title, 80)}\" - {p.Fields.Count} controls, {p.Texts.Count} texts{(p.Error is null ? "" : ", error: " + p.Error)}{(p.AccessibilityOff ? ", ACCESSIBILITY OFF" : "")}");
        sb.AppendLine($"{ind}- login wall: {WebFieldClassifier.LooksLikeLoginWall(p)}; CAPTCHA: {WebFieldClassifier.HasCaptcha(p)}; injection-like texts: {WebPageGuard.FindInstructions(p).Count}");
        var inputs = p.Fields.Where(f => f.IsInput || f.IsChoice || f.Kind is WebFieldKind.Checkbox or WebFieldKind.Password or WebFieldKind.Frame).ToList();
        if (inputs.Count == 0) sb.AppendLine(ind + "- form fields visible without sign-in: none");
        foreach (var f in inputs.Take(40))
        {
            var c = WebFieldClassifier.Classify(f);
            sb.AppendLine($"{ind}- field: {f.Kind} \"{WebPageGuard.Clean(f.Label, 70)}\"{(f.Required ? " (required)" : "")} -> {c.Role}{(c.FactKey is null ? "" : ":" + c.FactKey)}");
        }
        var actions = p.Fields.Where(WebFieldClassifier.IsPrimaryAction).Select(f => $"{f.Kind} \"{WebPageGuard.Clean(f.Label, 50)}\"").Distinct().Take(12).ToList();
        if (actions.Count > 0) sb.AppendLine($"{ind}- buttons / links Vaani would ask before pressing: {string.Join(" | ", actions)}");
        var facts = p.Texts.Where(t => System.Text.RegularExpressions.Regex.IsMatch(t, @"regist|team|eligib|deadline|online|sign in|log in|login|apply|member|participant|prize|date", System.Text.RegularExpressions.RegexOptions.IgnoreCase) && t.Length <= 160).Distinct().Take(12).ToList();
        if (facts.Count > 0) sb.AppendLine($"{ind}- page texts about registration: {string.Join(" | ", facts.Select(t => WebPageGuard.Clean(t, 120)))}");
    }
}
