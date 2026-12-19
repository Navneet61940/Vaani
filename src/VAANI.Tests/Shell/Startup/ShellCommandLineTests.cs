using VAANI.Shell.Startup;
using Xunit;

namespace VAANI.Tests.Shell.Startup;

public class ShellCommandLineTests
{
    [Fact]
    public void No_args_is_normal_start()
    {
        var c = ShellCommandLine.Parse(Array.Empty<string>());
        Assert.True(c.Ok); Assert.False(c.IsSelfTest);
    }

    [Fact]
    public void Selftest_with_path()
    {
        var c = ShellCommandLine.Parse(new[] { "--selftest", @"C:\tmp\a b\x.png" });
        Assert.True(c.Ok); Assert.True(c.IsSelfTest); Assert.Equal(@"C:\tmp\a b\x.png", c.SelfTestPath);
    }

    [Fact]
    public void Selftest_equals_form_and_case_insensitive()
    {
        Assert.Equal("x.png", ShellCommandLine.Parse(new[] { "--SelfTest=x.png" }).SelfTestPath);
    }

    [Theory]
    [InlineData("--selftest")]
    [InlineData("--selftest", "--other")]
    [InlineData("--selftest=")]
    [InlineData("--selftest", " ")]
    public void Selftest_without_path_is_an_error(params string[] args)
    {
        var c = ShellCommandLine.Parse(args);
        Assert.False(c.Ok); Assert.Contains("PNG", c.Error);
    }

    [Theory]
    [InlineData("--bogus")]
    [InlineData("file.txt")]
    public void Unknown_args_are_errors(string a)
    {
        var c = ShellCommandLine.Parse(new[] { a });
        Assert.False(c.Ok); Assert.Contains("unknown argument", c.Error);
    }

    [Fact]
    public void Unknown_after_selftest_is_still_an_error()
        => Assert.False(ShellCommandLine.Parse(new[] { "--selftest", "a.png", "--x" }).Ok);

    [Fact]
    public void FirstRunMarker_is_first_run_until_marked()
    {
        var p = Path.Combine(Path.GetTempPath(), "vaani-fr-" + Guid.NewGuid().ToString("N"), "m.txt");
        var m = new FirstRunMarker(p);
        try
        {
            Assert.True(m.IsFirstRun);
            Assert.Null(m.MarkDone());
            Assert.False(m.IsFirstRun);
        }
        finally { try { Directory.Delete(Path.GetDirectoryName(p)!, true); } catch { } }
    }
}

public class ShellCommandLinePolishTests
{
    [Fact]
    public void Defaults_are_1280x800_english_talk()
    {
        var c = ShellCommandLine.Parse(new[] { "--selftest", "a.png" });
        Assert.Equal(1280, c.Width); Assert.Equal(800, c.Height);
        Assert.Equal(VAANI.Shell.Theme.UiLanguage.English, c.Language); Assert.Equal("Talk", c.Section); Assert.False(c.Collapsed);
    }

    [Fact]
    public void Size_lang_section_and_collapsed_parse()
    {
        var c = ShellCommandLine.Parse(new[] { "--selftest", "a.png", "--size", "1920x1080", "--lang", "hi", "--section", "memory", "--collapsed" });
        Assert.True(c.Ok, c.Error);
        Assert.Equal(1920, c.Width); Assert.Equal(1080, c.Height);
        Assert.Equal(VAANI.Shell.Theme.UiLanguage.Hindi, c.Language); Assert.Equal("Memory", c.Section); Assert.True(c.Collapsed);
        Assert.Equal(VAANI.Shell.Theme.UiLanguage.Hindi, ShellCommandLine.Parse(new[] { "--lang=hi", "--selftest=x.png" }).Language);
    }

    [Theory]
    [InlineData("--size", "big")]
    [InlineData("--size", "100x100")]
    [InlineData("--size", "1920")]
    [InlineData("--lang", "fr")]
    [InlineData("--section", "Nope")]
    public void Bad_values_are_errors(string flag, string value)
        => Assert.False(ShellCommandLine.Parse(new[] { "--selftest", "a.png", flag, value }).Ok);

    [Fact]
    public void Lang_alone_is_fine_but_size_without_selftest_is_an_error()
    {
        Assert.True(ShellCommandLine.Parse(new[] { "--lang", "hi" }).Ok);
        Assert.False(ShellCommandLine.Parse(new[] { "--size", "1920x1080" }).Ok);
    }
}
