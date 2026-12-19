// W4Cc: the loopback guard.
using VAANI.Eval;
using Xunit;

namespace VAANI.Tests.Eval;

public sealed class EndpointGuardTests
{
    [Theory]
    [InlineData("http://127.0.0.1:8080")]
    [InlineData("http://127.0.0.1:8080/v1")]
    [InlineData("http://localhost:11434/v1/chat/completions")]
    [InlineData("http://LOCALHOST:1")]
    [InlineData("http://[::1]:8080")]
    [InlineData("https://127.0.0.1:8443/")]
    public void Loopback_Allowed(string url)
    {
        var d = EndpointGuard.Check(url, allowExternal: false);
        Assert.True(d.Allowed, d.Refusal);
        Assert.False(d.External);
        Assert.EndsWith("/chat/completions", d.ChatUrl!.AbsolutePath);
    }

    [Theory]
    [InlineData("http://127.0.0.1.evil.com:8080")]
    [InlineData("http://localhost.evil.com")]
    [InlineData("http://evil.com/127.0.0.1")]
    [InlineData("http://127.0.0.1@evil.com/")]
    [InlineData("http://example.com")]
    [InlineData("http://10.0.0.5:8080")]
    [InlineData("http://192.168.1.10")]
    [InlineData("http://0.0.0.0:8080")]
    [InlineData("https://api.openai.com/v1")]
    [InlineData("http://[2001:db8::1]:80")]
    public void NonLoopback_Refused(string url)
    {
        var d = EndpointGuard.Check(url, allowExternal: false);
        Assert.False(d.Allowed);
        Assert.NotNull(d.Refusal);
        Assert.Null(d.ChatUrl);
    }

    [Fact]
    public void NonLoopback_WithAllowExternal_AllowedAndFlagged()
    {
        var d = EndpointGuard.Check("https://api.example.com/v1", allowExternal: true);
        Assert.True(d.Allowed); Assert.True(d.External); Assert.Equal("api.example.com", d.Host);
    }

    [Theory]
    [InlineData("")] [InlineData("   ")] [InlineData("not a url")] [InlineData("ftp://127.0.0.1/")] [InlineData("file:///c:/x")]
    [InlineData("http://user:secret@127.0.0.1:8080")]
    public void Garbage_AlwaysRefused_EvenWithAllowExternal(string url)
    {
        Assert.False(EndpointGuard.Check(url, false).Allowed);
        Assert.False(EndpointGuard.Check(url, true).Allowed);
    }

    [Fact]
    public void Refusal_DoesNotLeakUserInfo()
    {
        var d = EndpointGuard.Check("http://user:SENTINEL-PW@127.0.0.1:8080", true);
        Assert.DoesNotContain("SENTINEL-PW", d.Refusal ?? "");
    }
}
