// WT 2026-12-14: fakes for the web form task tests. FakeSite is a FAKE UI-Automation page tree (controls with labels, values, ticks) that changes
// when a button is pressed, records every driver action (kind + label; the typed values separately so tests can check where they landed) and
// never touches Windows. All person data here is FAKE (example.test addresses, 9000000xxx numbers).
using VAANI.Brain.WebTasks;
using VAANI.Core.Models;

namespace VAANI.Tests.WebTasks;

internal sealed class FakeControl
{
    public string Ref = "";
    public WebFieldKind Kind;
    public string Label = "";
    public bool Required;
    public string? Value;
    public bool? Checked;
    public List<string> Options = new();
    public bool Enabled = true;
    public bool ReadOnly;
    public string? HtmlId;
    public string? Hint;
    /// <summary>The field refuses SetText (the value does not stick).</summary>
    public bool Refuses;
}

internal sealed class FakePage
{
    public string Url = "https://hack.example.org/register";
    public string Title = "Register";
    public List<FakeControl> Controls = new();
    public List<string> Texts = new();
    public bool AccessibilityOff;
    public string? Error;
}

internal sealed class FakeSite : IWebPageDriver
{
    public FakePage Page = new();
    public readonly List<string> Log = new();
    /// <summary>label -> value typed / selected (the test checks values landed in the right field).</summary>
    public readonly Dictionary<string, string> Typed = new(StringComparer.Ordinal);
    /// <summary>Called when a button is pressed: may replace <see cref="Page"/>. Returns the posted values (label -> value / ticked).</summary>
    public Func<FakeSite, FakeControl, FakePage?>? OnPress;
    public readonly List<Dictionary<string, string>> Posts = new();
    public bool OpenFails;
    public string? OpenUrl;
    public int Reads;
    public string? ShotRefusal;
    public readonly List<(string Path, int Blanked)> Shots = new();
    public BrowserChoice? OpenedWith;
    private long _seq;

    public Task<WebOpenResult> OpenAsync(Uri? url, BrowserChoice browser, CancellationToken ct)
    {
        OpenedWith = browser;
        Log.Add("open:" + (url?.Host ?? "current"));
        if (OpenFails) return Task.FromResult(new WebOpenResult(false, "no browser"));
        return Task.FromResult(new WebOpenResult(true, "bound", OpenUrl ?? Page.Url, "FakeChrome"));
    }

    public Task<WebPageSnapshot> ReadAsync(CancellationToken ct)
    {
        Reads++;
        if (Page.Error is { } e) return Task.FromResult(WebPageSnapshot.Failed(Page.Url, e));
        var fields = Page.Controls.Select(c => new WebField(c.Ref, c.Kind, c.Label)
        {
            Required = c.Required, Value = c.Kind == WebFieldKind.Password ? null : c.Value, Checked = c.Checked, Options = c.Kind == WebFieldKind.Radio ? c.Options.ToList() : Array.Empty<string>(),
            Enabled = c.Enabled, ReadOnly = c.ReadOnly, HtmlId = c.HtmlId, Hint = c.Hint, Rect = new WebRect(1, 2, 3, 4),
        }).ToList();
        return Task.FromResult(new WebPageSnapshot(Page.Url, Page.Title, fields, Page.Texts.ToList()) { AccessibilityOff = Page.AccessibilityOff, ReadSeq = ++_seq });
    }

    private FakeControl? Find(WebField f) => Page.Controls.FirstOrDefault(c => c.Ref == f.Ref);

    public Task<IReadOnlyList<string>> ReadOptionsAsync(WebField field, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<string>>(Find(field)?.Options.ToList() ?? new List<string>());

    public Task<WebInputResult> SetTextAsync(WebField field, string value, CancellationToken ct)
    {
        var c = Find(field);
        Log.Add("type:" + field.Label);
        if (c is null) return Task.FromResult(WebInputResult.Fail("gone"));
        if (c.Kind == WebFieldKind.Password) throw new InvalidOperationException("TEST FAILURE: typed into a password field");
        if (c.Refuses) return Task.FromResult(WebInputResult.Fail("refused"));
        c.Value = value; Typed[c.Label] = value;
        return Task.FromResult(WebInputResult.Done());
    }

    public Task<WebInputResult> SelectAsync(WebField field, string option, CancellationToken ct)
    {
        var c = Find(field);
        Log.Add("select:" + field.Label);
        if (c is null || !c.Options.Contains(option)) return Task.FromResult(WebInputResult.Fail("no option"));
        c.Value = option; Typed[c.Label] = option;
        return Task.FromResult(WebInputResult.Done());
    }

    public Task<WebInputResult> SetCheckedAsync(WebField field, bool value, CancellationToken ct)
    {
        var c = Find(field);
        Log.Add((value ? "tick:" : "untick:") + field.Label);
        if (c is null) return Task.FromResult(WebInputResult.Fail("gone"));
        c.Checked = value;
        return Task.FromResult(WebInputResult.Done());
    }

    public Task<WebInputResult> ClickAsync(WebField field, CancellationToken ct)
    {
        var c = Find(field);
        Log.Add("press:" + field.Label);
        if (c is null) return Task.FromResult(WebInputResult.Fail("gone"));
        Posts.Add(Page.Controls.Where(x => x.Kind is not (WebFieldKind.Button or WebFieldKind.Link)).ToDictionary(x => x.Label, x => x.Kind == WebFieldKind.Checkbox ? (x.Checked == true ? "on" : "off") : x.Value ?? ""));
        if (OnPress?.Invoke(this, c) is { } next) Page = next;
        return Task.FromResult(WebInputResult.Done());
    }

    public Task<string?> ScreenshotAsync(string path, IReadOnlyList<WebField> blank, CancellationToken ct)
    {
        Log.Add("shot:" + Path.GetFileName(path));
        if (ShotRefusal is not null) return Task.FromResult<string?>(ShotRefusal);
        Shots.Add((path, blank.Count));
        return Task.FromResult<string?>(null);
    }

    public int Count(string prefix) => Log.Count(l => l.StartsWith(prefix, StringComparison.Ordinal));
}

internal sealed class RecordingWebAudit : IWebTaskAudit
{
    public readonly List<(string Step, string Outcome, string Site, string Detail)> Rows = new();
    public Task RecordAsync(string step, string outcome, string site, string detail, CancellationToken ct)
    {
        lock (Rows) Rows.Add((step, outcome, site, detail));
        return Task.CompletedTask;
    }
    public string All => string.Join("\n", Rows.Select(r => $"{r.Step}|{r.Outcome}|{r.Site}|{r.Detail}"));
}

internal sealed class ManualClock : TimeProvider
{
    public DateTimeOffset Now = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
}

internal static class WebKit
{
    // FAKE person data only
    public const string Name = "Asha Verma";
    public const string Email = "asha.verma@example.test";
    public const string Phone = "9000000001";
    public const string Org = "Example Institute of Testing";
    public const string Role = "Professional";
    public const string GitHub = "https://github.com/asha-example";
    public const string LinkedIn = "https://www.linkedin.com/in/asha-example";
    public const string Team = "Fake Falcons";

    public static readonly string[] Pii = { Name, Email, Phone, Org, GitHub, LinkedIn };

    public static WebFacts Facts(bool ai = true, bool marketing = false)
    {
        var f = new WebFacts();
        f.Set("full_name", Name); f.Set("email", Email); f.Set("phone", Phone); f.Set("organisation", Org); f.Set("role", Role);
        f.Set("github", GitHub); f.Set("linkedin", LinkedIn); f.Set("team_name", Team); f.Set("team_members", Name);
        if (ai) f.Set("ai_assistants", "Claude (Anthropic), Vaani");
        if (marketing) f.Set("allow_marketing", "yes");
        return f;
    }

    private static int _n;
    public static FakeControl C(WebFieldKind k, string label, bool required = false, string? value = null, bool? check = null, string? id = null, params string[] options) =>
        new() { Ref = "f" + Interlocked.Increment(ref _n), Kind = k, Label = label, Required = required, Value = value, Checked = check, HtmlId = id, Options = options.ToList() };

    /// <summary>A realistic one-page hackathon registration form; pressing Register shows "Registered successfully" only when the required
    /// fields and the terms box are set.</summary>
    public static FakeSite HackForm(bool marketingPreTicked = false, string url = "https://hack.example.org/register")
    {
        var site = new FakeSite();
        site.Page = new FakePage
        {
            Url = url,
            Title = "Register - Example Hack 2027",
            Texts = new() { "Example Hack 2027", "Registration" },
            Controls = new()
            {
                C(WebFieldKind.Text, "Full name *", true, id: "name"),
                C(WebFieldKind.Email, "Email address", true, id: "email"),
                C(WebFieldKind.Phone, "Phone number", true, id: "phone"),
                C(WebFieldKind.Text, "College / Organisation", id: "org"),
                C(WebFieldKind.Select, "Your role", true, value: "Select", id: "role", options: new[] { "Select", "Student", "Professional", "Other" }),
                C(WebFieldKind.Url, "GitHub profile link", id: "github"),
                C(WebFieldKind.Url, "LinkedIn", id: "linkedin"),
                C(WebFieldKind.Text, "Team name", id: "team"),
                C(WebFieldKind.Select, "Team size", value: "Select", id: "size", options: new[] { "Select", "1", "2", "3", "4" }),
                C(WebFieldKind.TextArea, "Team members (names)", id: "members"),
                C(WebFieldKind.TextArea, "Anything else we should know? (AI use)", id: "notes"),
                C(WebFieldKind.Checkbox, "I agree to the Terms and Conditions and the Code of Conduct", true, check: false, id: "terms"),
                C(WebFieldKind.Checkbox, "Send me newsletters and partner offers", check: marketingPreTicked, id: "marketing"),
                C(WebFieldKind.Button, "Register", id: "submit"),
            },
        };
        site.OnPress = (s, c) =>
        {
            if (c.Label != "Register") return null;
            var ok = s.Page.Controls.Where(x => x.Required && x.Kind != WebFieldKind.Checkbox).All(x => !string.IsNullOrEmpty(x.Value) && x.Value != "Select")
                && s.Page.Controls.Single(x => x.HtmlId == "terms").Checked == true;
            return ok
                ? new FakePage { Url = url.Replace("/register", "/done"), Title = "Done", Texts = new() { "Registered successfully", "See you at the hack." } }
                : new FakePage { Url = s.Page.Url, Title = s.Page.Title, Texts = s.Page.Texts.Append("Please fill all required fields").ToList(), Controls = s.Page.Controls };
        };
        return site;
    }

    public static WebFormEngine Engine(FakeSite site, WebFacts? facts = null, RecordingWebAudit? audit = null, TimeProvider? time = null, Func<string, string, string?>? shots = null, bool loopback = false)
    {
        var f = facts ?? Facts();
        return new WebFormEngine(site, () => f, audit, time, new WebEngineOptions
        {
            PageWait = TimeSpan.FromMilliseconds(60),
            Poll = TimeSpan.FromMilliseconds(5),
            AllowLoopbackHttp = loopback,
            ScreenshotPath = shots,
        });
    }

    public static readonly Uri Start = new("https://hack.example.org/register");

    /// <summary>Approves every gate in turn until the task ends (or <paramref name="max"/> gates). Returns the gate kinds that were asked.</summary>
    public static async Task<(WebStep Last, List<WebGateKind> Gates)> ApproveAllAsync(WebFormEngine e, WebStep first, int max = 12, LanguageCode l = LanguageCode.English)
    {
        var gates = new List<WebGateKind>();
        var step = first;
        for (var i = 0; i < max && step.Gate is { } g; i++)
        {
            gates.Add(g.Kind);
            step = await e.ContinueAsync(g.Id, true, l, default);
        }
        return (step, gates);
    }
}
