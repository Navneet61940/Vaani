using System.Net;
using VAANI.Agents;
using VAANI.Agents.Build;
using VAANI.Core.Voe;
using VAANI.Security;
using VAANI.Storage;
using Xunit;

namespace VAANI.Tests.Wave5Security;

/// <summary>SEC-06: the generated-site self test serves files through an in-process HttpMessageHandler; no listening socket.</summary>
public sealed class AgentsSelfTestNoSocketTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-w5-st-" + Guid.NewGuid().ToString("N"));
    public AgentsSelfTestNoSocketTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private sealed class Recording(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public List<(string Method, Uri Uri, HttpStatusCode Status)> Seen { get; } = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var resp = await base.SendAsync(r, ct).ConfigureAwait(false);
            lock (Seen) Seen.Add((r.Method.Method, r.RequestUri!, resp.StatusCode));
            return resp;
        }
    }

    private static (FullStackWebSkillEngine web, Recording? rec) Make(Recording? rec = null)
    {
        var db = new VaaniDatabase(Path.Combine(Path.GetTempPath(), $"vaani-w5st-{Guid.NewGuid():N}.db"));
        db.InitializeAsync().GetAwaiter().GetResult();
        var audit = new AuditLogService(db.ConnectionString);
        var perms = new PermissionManager(new NonDestructiveGuard());
        perms.ConfigureLevel3Permission("coding-agent");
        var dev = new AutonomousDevEngine(new CodingAssistantService(perms, new VoeVerifier(), audit), perms, audit);
        return (new FullStackWebSkillEngine(dev, audit, null, d => { var h = new StaticDirHttpHandler(d); return h; }), rec);
    }

    private void Site(bool brokenAsset = false)
    {
        File.WriteAllText(Path.Combine(_dir, "index.html"),
            "<!DOCTYPE html><html><head><title>t</title><link rel=\"stylesheet\" href=\"styles.css\"><script src=\"" + (brokenAsset ? "missing.js" : "app.js") + "\"></script></head><body>hi</body></html>");
        File.WriteAllText(Path.Combine(_dir, "styles.css"), "body{margin:0}");
        File.WriteAllText(Path.Combine(_dir, "app.js"), "const a = 1;");
    }

    [Fact]
    public async Task SelfTest_Passes_ThroughHandler_BehaviourUnchanged()
    {
        Site();
        var (web, _) = Make();
        var r = await web.BuildAndTestInBrowserAsync(_dir);
        Assert.True(r.Succeeded, r.Detail);
        Assert.True(r.HtmlDomValid);
        Assert.True(r.JsSyntaxValid);
        Assert.Equal(3, r.AssetsVerifiedCount);       // index + css + js
        Assert.Equal("headless_http_dom", r.TestMode);
        Assert.False(r.LaunchedInUserBrowser);
    }

    [Fact]
    public async Task SelfTest_UsesInProcessHandler_NoSocket_RequestsRecordedOnAnUnresolvableHost()
    {
        Site();
        var rec = new List<(string, Uri, HttpStatusCode)>();
        var db = new VaaniDatabase(Path.Combine(Path.GetTempPath(), $"vaani-w5st-{Guid.NewGuid():N}.db"));
        db.InitializeAsync().GetAwaiter().GetResult();
        var audit = new AuditLogService(db.ConnectionString);
        var perms = new PermissionManager(new NonDestructiveGuard());
        perms.ConfigureLevel3Permission("coding-agent");
        var dev = new AutonomousDevEngine(new CodingAssistantService(perms, new VoeVerifier(), audit), perms, audit);
        var web = new FullStackWebSkillEngine(dev, audit, null, d =>
        {
            var r = new Recording(new StaticDirHttpHandler(d));
            // expose the recorder after the run via closure capture
            recorder = r; return r;
        });
        var res = await web.BuildAndTestInBrowserAsync(_dir);
        Assert.True(res.Succeeded, res.Detail);
        Assert.NotNull(recorder);
        Assert.Contains(recorder!.Seen, s => s.Uri.AbsolutePath == "/index.html" && s.Status == HttpStatusCode.OK);
        Assert.Contains(recorder.Seen, s => s.Uri.AbsolutePath == "/styles.css");
        // Host is the reserved, never-resolvable ".invalid" TLD: success proves nothing touched a real socket.
        Assert.All(recorder.Seen, s => Assert.EndsWith(".invalid", s.Uri.Host));
    }

    private Recording? recorder;

    [Fact]
    public async Task SelfTest_BrokenAssetLink_StillFails_404ThroughHandler()
    {
        Site(brokenAsset: true);
        var (web, _) = Make();
        var r = await web.BuildAndTestInBrowserAsync(_dir);
        Assert.False(r.Succeeded);
        Assert.False(r.HtmlDomValid);
    }

    [Fact]
    public async Task Handler_ConfinesToServeDir_TraversalIs404_AndNoSocket()
    {
        Site();
        var secret = Path.Combine(Path.GetDirectoryName(_dir)!, "vaani-w5-secret-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(secret, "top secret");
        try
        {
            using var http = new HttpClient(new StaticDirHttpHandler(_dir)) { BaseAddress = new Uri("http://selftest.invalid") };
            Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/../" + Path.GetFileName(secret))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/%2e%2e/" + Path.GetFileName(secret))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/nope.html")).StatusCode);
            var ok = await http.GetAsync("/index.html");
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            Assert.Equal("text/html", ok.Content.Headers.ContentType!.MediaType);
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/")).StatusCode);   // root serves index.html
            Assert.Equal(HttpStatusCode.MethodNotAllowed, (await http.PostAsync("/index.html", new StringContent("x"))).StatusCode);
        }
        finally { File.Delete(secret); }
    }

    [Fact]
    public async Task OpenInUserBrowser_RequiresLevel3Authorisation_AndIsRefusedWithoutIt()
    {
        Site();
        var db = new VaaniDatabase(Path.Combine(Path.GetTempPath(), $"vaani-w5st-{Guid.NewGuid():N}.db"));
        db.InitializeAsync().GetAwaiter().GetResult();
        var audit = new AuditLogService(db.ConnectionString);
        var bare = new PermissionManager(new NonDestructiveGuard());   // no Level-3 grant for coding-agent
        var dev = new AutonomousDevEngine(new CodingAssistantService(bare, new VoeVerifier(), audit), bare, audit);
        var launched = new List<string>();
        var web = new FullStackWebSkillEngine(dev, audit, null, d => new StaticDirHttpHandler(d), url => launched.Add(url));
        var r = await web.BuildAndTestInBrowserAsync(_dir, openInUserBrowser: true);
        Assert.False(r.LaunchedInUserBrowser);
        Assert.Empty(launched);
    }

    [Fact]
    public async Task OpenInUserBrowser_Authorised_LaunchesFileUrl_NotAHttpUrl()
    {
        Site();
        var db = new VaaniDatabase(Path.Combine(Path.GetTempPath(), $"vaani-w5st-{Guid.NewGuid():N}.db"));
        db.InitializeAsync().GetAwaiter().GetResult();
        var audit = new AuditLogService(db.ConnectionString);
        var perms = new PermissionManager(new NonDestructiveGuard());
        perms.ConfigureLevel3Permission("coding-agent");
        var dev = new AutonomousDevEngine(new CodingAssistantService(perms, new VoeVerifier(), audit), perms, audit);
        var launched = new List<string>();
        var web = new FullStackWebSkillEngine(dev, audit, null, d => new StaticDirHttpHandler(d), url => launched.Add(url));
        var r = await web.BuildAndTestInBrowserAsync(_dir, openInUserBrowser: true);
        Assert.True(r.LaunchedInUserBrowser);
        var url = Assert.Single(launched);
        Assert.StartsWith("file:///", url);
        Assert.EndsWith("index.html", url);
    }
}
