using VAANI.Agents;
using VAANI.Agents.Build;
using VAANI.Core.Voe;
using VAANI.Security;
using VAANI.Storage;
using Xunit;

namespace VAANI.Tests.Wave5Security;

/// <summary>SEC-07: dev-tool allowlist is an explicit user setting (devtools.allowed), default dotnet + git only.</summary>
public sealed class AgentsDevToolPolicyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-w5-dt-" + Guid.NewGuid().ToString("N"));
    public AgentsDevToolPolicyTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private sealed class FakeLocator(params string[] present) : IToolLocator
    {
        public List<string> Asked { get; } = new();
        public string? Find(string tool) { Asked.Add(tool); return present.Contains(tool) ? "C:/fake/" + tool : null; }
    }

    private sealed class FakeProc(int exit = 0) : IToolProcessRunner
    {
        public List<string> Calls { get; } = new();
        public Task<ToolProcessResult> RunAsync(string exe, string args, string dir, CancellationToken ct)
        { Calls.Add(exe + " " + args); return Task.FromResult(new ToolProcessResult(exit, "", "")); }
    }

    [Fact]
    public void SettingKey_IsDevtoolsAllowed() => Assert.Equal("devtools.allowed", DevToolPolicy.SettingKey);

    [Theory]
    [InlineData("dotnet")]
    [InlineData("git")]
    public void Default_Allows_DotnetAndGit(string tool)
    {
        var d = DevToolPolicy.Default.Check(tool);
        Assert.True(d.Allowed);
        Assert.Equal(DevToolRefusal.None, d.Refusal);
        Assert.Equal(tool, d.Canonical);
    }

    [Theory]
    [InlineData("node")]
    [InlineData("npx")]
    [InlineData("npm")]
    [InlineData("python")]
    [InlineData("pytest")]
    [InlineData("flutter")]
    [InlineData("cmake")]
    [InlineData("dart")]
    public void Default_Refuses_OtherTools_WithTypedResult(string tool)
    {
        var d = DevToolPolicy.Default.Check(tool);
        Assert.False(d.Allowed);
        Assert.Equal(DevToolRefusal.NotAllowed, d.Refusal);
        Assert.Contains("devtools.allowed", d.Reason);
    }

    [Fact]
    public void Setting_AddsATool_CommaOrSemicolon_CaseInsensitive()
    {
        var p = DevToolPolicy.FromSetting("Node; python,  ");
        Assert.True(p.Check("node").Allowed);
        Assert.True(p.Check("python").Allowed);
        Assert.True(p.Check("dotnet").Allowed);   // defaults stay
        Assert.False(p.Check("npx").Allowed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptySetting_MeansDefaults(string? v)
    {
        var p = DevToolPolicy.FromSetting(v);
        Assert.True(p.Check("git").Allowed);
        Assert.False(p.Check("node").Allowed);
    }

    [Theory]
    [InlineData(@"C:\x\node.exe")]
    [InlineData("/usr/bin/node")]
    [InlineData("..\\node")]
    [InlineData("node.exe\\..\\evil")]
    public void PathForms_AreRefusedAsNotABareToolName_EvenWhenNodeIsAllowed(string tool)
    {
        var p = DevToolPolicy.FromSetting("node");
        var d = p.Check(tool);
        Assert.False(d.Allowed);
        Assert.Equal(DevToolRefusal.NotABareToolName, d.Refusal);
    }

    [Theory]
    [InlineData("NODE")]
    [InlineData("Node.EXE")]
    public void CaseAndExeSuffix_AreNormalised_WhenAllowed(string tool)
    {
        var d = DevToolPolicy.FromSetting("node").Check(tool);
        Assert.True(d.Allowed);
        Assert.Equal("node", d.Canonical);
    }

    [Fact]
    public void DotnetExe_EqualsDotnet_ButNodeStillRefusedByDefault()
    {
        Assert.True(DevToolPolicy.Default.Check("dotnet.exe").Allowed);
        Assert.Equal("dotnet", DevToolPolicy.Default.Check("DOTNET.EXE").Canonical);
        Assert.False(DevToolPolicy.Default.Check("NODE").Allowed);
        Assert.False(DevToolPolicy.Default.Check("node.exe").Allowed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("dotnet build")]
    [InlineData("dotnet;calc")]
    [InlineData("dotnet\0")]
    public void EmptyOrNastyNames_AreRefused(string tool)
    {
        var d = DevToolPolicy.Default.Check(tool);
        Assert.False(d.Allowed);
        Assert.NotEqual(DevToolRefusal.None, d.Refusal);
    }

    [Fact]
    public void SettingEntries_ThatArePaths_AreIgnored_NotTrusted()
    {
        var p = DevToolPolicy.FromSetting(@"C:\evil\x.exe, ../y, good");
        Assert.True(p.Check("good").Allowed);
        Assert.False(p.Check("x").Allowed);
        Assert.False(p.Check("y").Allowed);
    }

    // ---- build-check runner ----

    [Theory]
    [InlineData("node")]
    [InlineData(@"C:\x\node.exe")]
    [InlineData("NODE")]
    [InlineData("python")]
    public async Task Runner_RefusesNotAllowedTool_WithoutLocatingOrLaunching(string tool)
    {
        var loc = new FakeLocator("node", "python"); var proc = new FakeProc();
        var r = await new DefaultBuildCheckRunner(loc, proc).RunToolCheckAsync(_dir, tool, "--check a.js");
        Assert.Equal(BuildCheckStatus.NotAllowed, r.Status);
        Assert.False(r.Succeeded);
        Assert.Empty(proc.Calls);
        Assert.Empty(loc.Asked);
    }

    [Fact]
    public async Task Runner_RunsDotnet_ByDefault_AndNodeOnlyWhenSettingAllowsIt()
    {
        var proc = new FakeProc(0);
        var ok = await new DefaultBuildCheckRunner(new FakeLocator("dotnet", "node"), proc).RunToolCheckAsync(_dir, "dotnet", "--version");
        Assert.Equal(BuildCheckStatus.Passed, ok.Status);
        Assert.Single(proc.Calls);

        var proc2 = new FakeProc(0);
        var allowed = await new DefaultBuildCheckRunner(new FakeLocator("node"), proc2, DevToolPolicy.FromSetting("node")).RunToolCheckAsync(_dir, "node", "--version");
        Assert.Equal(BuildCheckStatus.Passed, allowed.Status);
        Assert.Single(proc2.Calls);
    }

    [Fact]
    public async Task Runner_CheckFiles_DoesNotLaunchNode_ByDefault_AndSaysSo()
    {
        File.WriteAllText(Path.Combine(_dir, "a.js"), "const a = 1;");
        var proc = new FakeProc(0);
        var r = await new DefaultBuildCheckRunner(new FakeLocator("node"), proc).CheckFilesAsync(_dir, new[] { "a.js" });
        Assert.True(r.Succeeded);
        Assert.False(r.FullParse);
        Assert.Empty(proc.Calls);
        Assert.Contains("devtools.allowed", r.Detail);
    }

    // ---- engine ----

    private static AutonomousDevEngine Engine(DevToolPolicy? policy = null)
    {
        var db = new VaaniDatabase(Path.Combine(Path.GetTempPath(), $"vaani-w5dt-{Guid.NewGuid():N}.db"));
        db.InitializeAsync().GetAwaiter().GetResult();
        var audit = new AuditLogService(db.ConnectionString);
        var perms = new PermissionManager(new NonDestructiveGuard());
        perms.ConfigureLevel3Permission("coding-agent");
        return new AutonomousDevEngine(new CodingAssistantService(perms, new VoeVerifier(), audit), perms, audit, null, policy);
    }

    [Theory]
    [InlineData("node")]
    [InlineData("npx")]
    [InlineData("python")]
    [InlineData(@"C:\x\node.exe")]
    public async Task Engine_RunBuildOrTest_RefusesWithTypedResult_NoProcess(string tool)
    {
        var r = await Engine().RunBuildOrTestAsync(_dir, tool, "--version");
        Assert.False(r.Succeeded);
        Assert.Equal(-1, r.ExitCode);
        Assert.NotNull(r.Refusal);
        Assert.False(r.Refusal!.Allowed);
        Assert.NotEqual(DevToolRefusal.None, r.Refusal.Refusal);
        Assert.Equal(0, r.ElapsedMs);
    }

    [Fact]
    public async Task Engine_Setting_AllowsTool_ThenItGetsPastTheAllowlist()
    {
        // A tool name that is allowed by setting but not installed -> ToolMissing, i.e. it passed the policy.
        var name = "vaani-no-such-tool-" + Guid.NewGuid().ToString("N")[..8];
        var r = await Engine(DevToolPolicy.FromSetting(name)).RunBuildOrTestAsync(_dir, name, "x");
        Assert.False(r.Succeeded);
        Assert.Null(r.Refusal);
        Assert.Contains("ToolMissing", r.StdErr);
    }
}
