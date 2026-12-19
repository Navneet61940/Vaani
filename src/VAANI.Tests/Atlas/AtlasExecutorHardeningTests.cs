// The hardened executor: a value is DATA. Injection attempts (; rm, && del, backticks, $(...), | , newline, NUL, bidi / zero-width / full-width
// look-alikes, a leading '-') are refused or stay inert; PowerShell values travel in the child's environment, POSIX values as positional
// parameters, adb shell values single-quoted; nothing ever elevates; output is capped and redacted; refusals are typed.
using System.Text.Json.Nodes;
using VAANI.OsAtlas;
using Xunit;

namespace VAANI.Tests.Atlas;

public class AtlasExecutorHardeningTests
{
    private static string U(int cp) => char.ConvertFromUtf32(cp);

    /// <summary>An action with one string arg "text" (pattern = anything printable) for windows11 (PowerShell), linux (bash pipeline) and android (adb shell).</summary>
    private static AtlasCatalog EchoAtlas(string pattern = "^.{1,200}$")
    {
        var a = AtlasFx.Action("test.echo.say", "say the test words", "टेस्ट शब्द बोलो", "test shabd bolo");
        a["args"] = new JsonArray(new JsonObject { ["name"] = "text", ["type"] = "string", ["required"] = true, ["pattern"] = pattern, ["hint"] = "words" },
            new JsonObject { ["name"] = "count", ["type"] = "int", ["required"] = false, ["min"] = 1, ["max"] = 5, ["hint"] = "n" });
        var v = AtlasFx.W11(a);
        v["shell"] = "powershell"; v["argv"] = new JsonArray("Write-Output", "{{text}}");
        a["variants"]!["windows10"] = new JsonObject { ["method"] = "cli", ["shell"] = "none", ["argv"] = new JsonArray("cmd-free-tool", "--n={{count}}", "{{text}}"), ["privilege"] = "user", ["risk"] = "L1", ["source"] = "x", ["verified"] = "REFERENCE_ONLY" };
        a["variants"]!["linux_generic"] = new JsonObject { ["method"] = "cli", ["shell"] = "bash", ["argv"] = new JsonArray("echo", "{{text}}", "|", "tr", "a-z", "A-Z"), ["privilege"] = "user", ["risk"] = "L1", ["source"] = "echo(1)", ["verified"] = "REFERENCE_ONLY" };
        a["variants"]!["android"] = new JsonObject { ["method"] = "cli", ["shell"] = "adb", ["argv"] = new JsonArray("adb", "shell", "echo", "{{text}}"), ["privilege"] = "user", ["risk"] = "L1", ["source"] = "adb", ["verified"] = "REFERENCE_ONLY" };
        var cat = AtlasFx.Catalog(a);
        Assert.Empty(cat.Issues);
        return cat;
    }

    private static BuildResult Build(AtlasCatalog cat, string os, params (string K, string V)[] args)
    {
        var a = cat.Get("test.echo.say")!;
        return CommandBuilder.Build(a, a.For(os)!, args.ToDictionary(x => x.K, x => x.V));
    }

    public static IEnumerable<object[]> Injections => new[]
    {
        new object[] { "; rm -rf /" }, new object[] { "x && del /s /q C:\\" }, new object[] { "`whoami`" }, new object[] { "$(Remove-Item C:\\x)" },
        new object[] { "a | Out-File C:\\pwn.txt" }, new object[] { "'; Write-Output INJECTED; '" }, new object[] { "\"; calc; \"" }, new object[] { "${env:PATH}" },
    };

    [Theory]
    [MemberData(nameof(Injections))]
    public void PowerShell_values_never_enter_the_script_text(string evil)
    {
        var r = Build(EchoAtlas(), "windows11", ("text", evil));
        Assert.True(r.Ok, r.Reason);
        var p = r.Plan!;
        Assert.Equal("powershell.exe", p.FileName);
        Assert.DoesNotContain(evil, p.Script);
        Assert.Contains("$env:VAANI_ARG_TEXT", p.Script);
        Assert.Equal(evil, p.Environment["VAANI_ARG_TEXT"]);
        Assert.Contains("-EncodedCommand", p.Arguments);
        Assert.DoesNotContain(p.Arguments, a => a.Contains(evil, StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Injections))]
    public void Direct_exe_values_are_one_argument_each(string evil)
    {
        var p = Build(EchoAtlas(), "windows10", ("text", evil), ("count", "2")).Plan!;
        Assert.Equal("cmd-free-tool", p.FileName);
        Assert.Equal(new[] { "--n=2", evil }, p.Arguments);
    }

    [Theory]
    [MemberData(nameof(Injections))]
    public void Bash_pipelines_take_values_as_positional_parameters(string evil)
    {
        var p = Build(EchoAtlas(), "linux_generic", ("text", evil)).Plan!;
        Assert.Equal("/bin/bash", p.FileName);
        Assert.Equal("-c", p.Arguments[0]);
        Assert.Equal("echo \"$1\" | tr a-z A-Z", p.Arguments[1]);
        Assert.Equal("vaani", p.Arguments[2]);
        Assert.Equal(evil, p.Arguments[3]);
    }

    [Fact]
    public void Adb_shell_values_are_single_quoted_for_the_device_shell()
    {
        var p = Build(EchoAtlas(), "android", ("text", "it's; reboot")).Plan!;
        Assert.Equal("adb", p.FileName);
        Assert.Equal(new[] { "shell", "echo", "'it'\\''s; reboot'" }, p.Arguments);
        Assert.Equal("'a'\\''b'", CommandBuilder.ShSingleQuote("a'b"));
    }

    [Fact]
    public async Task A_real_powershell_child_prints_an_injection_attempt_literally_and_runs_nothing_else()
    {
        Assert.True(OperatingSystem.IsWindows());
        var cat = EchoAtlas();
        var evil = "'; Write-Output INJECTED; $(Write-Output SUB); `whoami`";
        var r = await new AtlasExecutor(new SystemProcessRunner()).RunAsync(cat, AtlasFx.Win11, "test.echo.say", new Dictionary<string, string> { ["text"] = evil }, CancellationToken.None);
        Assert.True(r.Ran, r.Code + " " + r.Detail + " " + r.Output);
        var lines = r.Output.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();
        Assert.Equal(new[] { evil }, lines);
    }

    [Theory]
    [InlineData("line1\nline2")]
    [InlineData("nul\0byte")]
    [InlineData("tab\there")]
    public void Control_characters_are_refused(string v) => Assert.Equal("bad_arg", Build(EchoAtlas(), "windows11", ("text", v)).Code);

    [Theory]
    [InlineData(0x202E)]   // right-to-left override
    [InlineData(0x200B)]   // zero-width space
    [InlineData(0x2066)]   // left-to-right isolate
    [InlineData(0xFEFF)]   // BOM
    public void Invisible_and_direction_characters_are_refused(int cp) => Assert.Equal("bad_arg", Build(EchoAtlas(), "windows11", ("text", "abc" + U(cp) + "def")).Code);

    [Theory]
    [InlineData(0xFF1B)]   // full-width semicolon
    [InlineData(0xFF5C)]   // full-width vertical line
    [InlineData(0xFF04)]   // full-width dollar
    public void Full_width_look_alikes_of_shell_characters_are_refused(int cp) => Assert.Equal("bad_arg", Build(EchoAtlas(), "windows11", ("text", "a" + U(cp) + "b")).Code);

    [Fact]
    public void A_leading_dash_is_refused_as_option_injection() => Assert.Equal("bad_arg", Build(EchoAtlas(), "windows11", ("text", "-Recurse")).Code);

    [Fact]
    public void A_value_that_breaks_the_pattern_is_refused()
    {
        var cat = EchoAtlas("^[a-z]{1,10}$");
        Assert.Equal("bad_arg", Build(cat, "windows11", ("text", "; rm -rf /")).Code);
        Assert.True(Build(cat, "windows11", ("text", "hello")).Ok);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("6")]
    [InlineData("two")]
    [InlineData("1; calc")]
    public void Int_values_are_range_checked(string v) => Assert.Equal("bad_arg", Build(EchoAtlas(), "windows10", ("text", "x"), ("count", v)).Code);

    [Fact]
    public void Unknown_and_missing_args_are_typed_refusals()
    {
        Assert.Equal("unknown_arg", Build(EchoAtlas(), "windows11", ("text", "x"), ("extra", "y")).Code);
        Assert.Equal("missing_arg", Build(EchoAtlas(), "windows11").Code);
    }

    [Theory]
    [InlineData(@"\\server\share")]
    [InlineData("//device/x")]
    [InlineData(@"C:\Users\me\..\..\Windows")]
    [InlineData("-rf")]
    public void Paths_refuse_network_parent_and_option_forms(string path)
    {
        var spec = new AtlasArg("folder", "path", true, null, null, null, Array.Empty<string>(), false, "h", false);
        Assert.False(CommandBuilder.CheckValue(spec, path).Ok);
        Assert.True(CommandBuilder.CheckValue(spec, @"C:\Users\me\Downloads").Ok);
    }

    [Fact]
    public void Enum_and_bool_values_are_canonical()
    {
        var e = new AtlasArg("plan", "enum", true, null, null, null, new[] { "SCHEME_BALANCED", "SCHEME_MIN" }, false, "h", false);
        Assert.Equal("SCHEME_BALANCED", CommandBuilder.CheckValue(e, "scheme_balanced").Canonical);
        Assert.False(CommandBuilder.CheckValue(e, "SCHEME_BALANCED; calc").Ok);
        var b = new AtlasArg("on", "bool", true, null, null, null, Array.Empty<string>(), false, "h", false);
        Assert.Equal("true", CommandBuilder.CheckValue(b, "TRUE").Canonical);
        Assert.False(CommandBuilder.CheckValue(b, "yes").Ok);
    }

    [Fact]
    public void Sensitive_values_are_masked_in_what_the_person_and_the_audit_see()
    {
        var specs = new Dictionary<string, AtlasArg> { ["pw"] = new("pw", "string", true, "^.+$", null, null, Array.Empty<string>(), true, "h", false) };
        var shown = CommandBuilder.Display(new[] { "tool", "--key", "{{pw}}" }, new Dictionary<string, string> { ["pw"] = "hunter2" }, specs);
        Assert.Equal("tool --key ****", shown);
    }

    [Fact]
    public async Task Another_os_admin_and_gui_variants_are_never_run()
    {
        var runner = new FakeRunner();
        var exec = new AtlasExecutor(runner);
        var cat = AtlasCatalog.Shipped;
        var mac = new OsHost("macos", "15", 0, false, "reference only");
        Assert.Equal("explain_only", (await exec.RunAsync(cat, mac, "net.ip.show", null, CancellationToken.None)).Code);
        Assert.Equal("needs_elevation", (await exec.RunAsync(cat, AtlasFx.Win11, "net.dns.flush", null, CancellationToken.None)).Code);
        Assert.Equal("not_a_command", (await exec.RunAsync(cat, AtlasFx.Win11, "sys.updates.check", null, CancellationToken.None)).Code);
        Assert.Equal("unknown_action", (await exec.RunAsync(cat, AtlasFx.Win11, "no.such.thing", null, CancellationToken.None)).Code);
        Assert.Equal("not_available", (await exec.RunAsync(cat, new OsHost("ios", "18", 0, true, "pretend"), "net.ping", new Dictionary<string, string> { ["host"] = "1.1.1.1" }, CancellationToken.None)).Code);
        Assert.Empty(runner.Plans);
    }

    [Fact]
    public void The_real_runner_never_uses_shell_execute_or_runas()
    {
        var src = File.ReadAllText(Path.Combine(AtlasFx.DataDir(), "..", "..", "src", "VAANI.OsAtlas", "AtlasExecutor.cs"));
        Assert.Contains("UseShellExecute = false", src);
        Assert.False(System.Text.RegularExpressions.Regex.IsMatch(src.Replace("\"runas\" verb", ""), @"\brunas\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
        Assert.DoesNotContain("Verb =", src);
    }

    [Fact]
    public async Task Output_is_redacted_before_it_leaves_the_executor()
    {
        var runner = new FakeRunner { Answer = _ => new ProcessOutcome(0, "SSID: Home\n    Key Content            : SuperSecret123\npassword=abc123 token=xyz\nAuthorization: Bearer abcdefghijklmnop", "", false, false, false, 1) };
        var r = await new AtlasExecutor(runner).RunAsync(AtlasCatalog.Shipped, AtlasFx.Win11, "net.wifi.status", null, CancellationToken.None);
        Assert.True(r.Ran);
        Assert.DoesNotContain("SuperSecret123", r.Output);
        Assert.DoesNotContain("abc123", r.Output);
        Assert.DoesNotContain("abcdefghijklmnop", r.Output);
        Assert.Contains("SSID: Home", r.Output);
    }

    [Fact]
    public async Task Long_output_is_capped_and_says_so()
    {
        var runner = new FakeRunner { Answer = _ => new ProcessOutcome(0, new string('x', 20_000), "", false, false, true, 1) };
        var r = await new AtlasExecutor(runner).RunAsync(AtlasCatalog.Shipped, AtlasFx.Win11, "proc.list", null, CancellationToken.None);
        Assert.True(r.Output.Length <= AtlasExecutor.SpokenOutputMax + 40);
        Assert.Contains("[more output not shown]", r.Output);
    }

    [Theory]
    [InlineData(9009, "", true)]
    [InlineData(127, "", true)]
    [InlineData(1, "The term 'Get-Foo' is not recognized as the name of a cmdlet", true)]
    [InlineData(1, "bash: foo: command not found", true)]
    [InlineData(1, "Access is denied.", false)]
    [InlineData(0, "", false)]
    public void Missing_commands_are_classified(int exit, string err, bool missing) => Assert.Equal(missing, AtlasExecutor.IsCommandMissing(exit, err));

    [Fact]
    public async Task A_timeout_is_reported_as_such()
    {
        var runner = new FakeRunner { Answer = _ => new ProcessOutcome(-1, "", "", true, false, false, 30000) };
        var r = await new AtlasExecutor(runner).RunAsync(AtlasCatalog.Shipped, AtlasFx.Win11, "proc.list", null, CancellationToken.None);
        Assert.Equal("timeout", r.Code);
    }

    [Fact]
    public async Task The_real_runner_kills_a_process_that_runs_too_long()
    {
        var plan = new CommandPlan("t", "windows11", "none", "powershell.exe", new[] { "-NoProfile", "-Command", "Start-Sleep -Seconds 30" }, new Dictionary<string, string>(), "sleep", 1);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var o = await new SystemProcessRunner().RunAsync(plan, CancellationToken.None);
        Assert.True(o.TimedOut);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task A_missing_program_is_reported_not_thrown()
    {
        var plan = new CommandPlan("t", "windows11", "none", "vaani-no-such-tool-" + Guid.NewGuid().ToString("N"), Array.Empty<string>(), new Dictionary<string, string>(), "x", 5);
        var o = await new SystemProcessRunner().RunAsync(plan, CancellationToken.None);
        Assert.True(o.NotFound);
    }
}
