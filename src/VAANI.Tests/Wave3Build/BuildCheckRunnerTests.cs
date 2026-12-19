using VAANI.Agents;
using VAANI.Agents.Build;
using Xunit;

namespace VAANI.Tests.Wave3Build;

public sealed class BuildCheckRunnerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-w3b-" + Guid.NewGuid().ToString("N"));
    public BuildCheckRunnerTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private sealed class FakeLocator(params string[] present) : IToolLocator
    {
        public string? Find(string tool) => present.Contains(tool) ? "C:/fake/" + tool : null;
    }

    private sealed class FakeProc(int exit, string err = "") : IToolProcessRunner
    {
        public List<string> Calls { get; } = new();
        public Task<ToolProcessResult> RunAsync(string exe, string args, string dir, CancellationToken ct)
        { Calls.Add(exe + " " + args); return Task.FromResult(new ToolProcessResult(exit, "", err)); }
    }

    private string Write(string name, string content) { File.WriteAllText(Path.Combine(_dir, name), content); return name; }

    [Fact]
    public void DetectTools_ReportsOnlyWhatLocatorFinds()
    {
        var t = new DefaultBuildCheckRunner(new FakeLocator("dotnet", "npm")).DetectTools();
        Assert.True(t.Has("dotnet")); Assert.True(t.Has("npm"));
        Assert.False(t.Has("node")); Assert.False(t.Has("python"));
    }

    [Fact]
    public async Task RunToolCheck_MissingTool_IsToolMissing_NotAPass()
    {
        var proc = new FakeProc(0);
        var r = await new DefaultBuildCheckRunner(new FakeLocator(), proc, DevToolPolicy.FromSetting("node")).RunToolCheckAsync(_dir, "node", "--check a.js");
        Assert.Equal(BuildCheckStatus.ToolMissing, r.Status);
        Assert.False(r.Succeeded);
        Assert.Empty(proc.Calls);
    }

    [Theory]
    [InlineData(0, BuildCheckStatus.Passed)]
    [InlineData(1, BuildCheckStatus.Failed)]
    public async Task RunToolCheck_UsesToolExitCode(int exit, BuildCheckStatus expected)
    {
        var r = await new DefaultBuildCheckRunner(new FakeLocator("node"), new FakeProc(exit, "SyntaxError"), DevToolPolicy.FromSetting("node")).RunToolCheckAsync(_dir, "node", "--check a.js");
        Assert.Equal(expected, r.Status);
        Assert.True(r.FullParse);
    }

    [Fact]
    public async Task CheckFiles_NoNode_StructuralPassIsLabelledNotFullParse()
    {
        var f = Write("a.js", "function f(a){ return [1,2].map(x => `v${x}`); }");
        var r = await new DefaultBuildCheckRunner(new FakeLocator(), new FakeProc(0)).CheckFilesAsync(_dir, new[] { f });
        Assert.True(r.Succeeded);
        Assert.False(r.FullParse);
        Assert.Contains("structural", r.Method);
        Assert.Contains("not a full parse", r.Method);
        Assert.Contains("ToolMissing: node", r.Detail);
    }

    [Fact]
    public async Task CheckFiles_WithNode_AddsFullParse_AndNodeFailureFails()
    {
        var f = Write("a.js", "const a = 1;");
        var ok = await new DefaultBuildCheckRunner(new FakeLocator("node"), new FakeProc(0), DevToolPolicy.FromSetting("node")).CheckFilesAsync(_dir, new[] { f });
        Assert.True(ok.Succeeded); Assert.True(ok.FullParse);
        var bad = await new DefaultBuildCheckRunner(new FakeLocator("node"), new FakeProc(1, "SyntaxError: x"), DevToolPolicy.FromSetting("node")).CheckFilesAsync(_dir, new[] { f });
        Assert.False(bad.Succeeded);
        Assert.Contains(bad.Issues, i => i.Contains("node --check failed"));
    }

    [Fact]
    public async Task CheckFiles_StructuralFailure_FailsWithoutCallingNode()
    {
        var f = Write("bad.js", "function f( { return 1; ");
        var proc = new FakeProc(0);
        var r = await new DefaultBuildCheckRunner(new FakeLocator("node"), proc).CheckFilesAsync(_dir, new[] { f });
        Assert.Equal(BuildCheckStatus.Failed, r.Status);
        Assert.Empty(proc.Calls);
    }

    [Fact]
    public async Task CheckFiles_NothingCheckable_IsFailureNotPass()
    {
        var r = await new DefaultBuildCheckRunner(new FakeLocator(), new FakeProc(0)).CheckFilesAsync(_dir, new[] { "x.bin" });
        Assert.False(r.Succeeded);
    }

    [Fact]
    public async Task Engine_TakesRunnerThroughConstructor_AndExposesIt()
    {
        var runner = new DefaultBuildCheckRunner(new FakeLocator(), new FakeProc(0));
        var env = Stage.Make(runner);
        Assert.Same(runner, env.Checks);
        Assert.NotNull(Stage.Make(null).Checks);
        await Task.CompletedTask;
    }

    [Theory]
    [InlineData("const s = 'a(';\nconst t = \"}\";\nfunction f(){ if (x) { return [1]; } }")]
    [InlineData("const r = /[(]+\\/(\\d)/g.test(x); // ( comment\n/* { */ let a = {b:1};")]
    [InlineData("const t = `a ${ fn({k: `in ${y}`}) } b`;")]
    [InlineData("")]
    public void Js_GoodCases_Pass(string src) => Assert.Empty(StructuralSyntaxChecker.CheckJs(src));

    [Theory]
    [InlineData("function f( { return 1; }")]
    [InlineData("const a = [1, 2;")]
    [InlineData("if (x) { y(); ")]
    [InlineData("foo());")]
    [InlineData("const s = 'abc;\nlet z = 1;")]
    [InlineData("/* never closed")]
    [InlineData("const t = `abc ${x ")]
    [InlineData("const t = `abc")]
    public void Js_BadCases_Fail(string src) => Assert.NotEmpty(StructuralSyntaxChecker.CheckJs(src));

    [Fact]
    public void Css_GoodAndBad()
    {
        Assert.Empty(StructuralSyntaxChecker.CheckCss("/* } */ a { color: red; content: '}'; } @media (x) { b { margin: 0 } }"));
        Assert.NotEmpty(StructuralSyntaxChecker.CheckCss("a { color: red; "));
        Assert.NotEmpty(StructuralSyntaxChecker.CheckCss("a { } }"));
    }

    [Fact]
    public void Html_GoodAndBad()
    {
        Assert.Empty(StructuralSyntaxChecker.CheckHtml("<!doctype html><html><head><meta charset=\"utf-8\"><script>if (a<b) {}</script></head><body><div class=\"a>b\"><img src=x><br/></div><p>one<p>two</body></html>"));
        Assert.NotEmpty(StructuralSyntaxChecker.CheckHtml("<div><span></div>"));
        Assert.NotEmpty(StructuralSyntaxChecker.CheckHtml("<section><div></div>"));
        Assert.NotEmpty(StructuralSyntaxChecker.CheckHtml("</div>"));
        Assert.NotEmpty(StructuralSyntaxChecker.CheckHtml("<div class=\"x"));
    }

    [Fact]
    public void GenerateDesignSystem_UnknownPreset_RefusesWithTypedException_KnownStillWorks()
    {
        var ex = Assert.Throws<UnknownDesignPresetException>(() => Stage.Web().GenerateDesignSystem("rainbow-pop"));
        Assert.Equal("rainbow-pop", ex.Requested);
        foreach (var p in FullStackWebSkillEngine.KnownPresets)
            Assert.Equal(p, Stage.Web().GenerateDesignSystem(p).PresetId);
        Assert.Equal("glass-cyber", Stage.Web().GenerateDesignSystem().PresetId);
    }
}

[Trait("Category", "Live")]
public sealed class NodeLiveCheckTests
{
    [Fact(Skip = "Live: needs Node.js installed on this machine (optional full JS parse via `node --check`); product does not depend on Node.")]
    public async Task RealNode_ParsesValidAndInvalidJs()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vaani-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "ok.js"), "const a = 1;");
            File.WriteAllText(Path.Combine(dir, "bad.js"), "const = ;");
            var runner = new DefaultBuildCheckRunner();
            Assert.True((await runner.CheckFilesAsync(dir, new[] { "ok.js" })).FullParse);
            Assert.False((await runner.CheckFilesAsync(dir, new[] { "bad.js" })).Succeeded);
        }
        finally { Directory.Delete(dir, true); }
    }
}
