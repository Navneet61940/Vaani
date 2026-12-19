// Every built-in redaction rule: a SENTINEL fake secret is removed, ordinary text is NOT touched (negative test), Apply is idempotent, Scan never returns a value.
using VAANI.Diagnostics;
using Xunit;

namespace VAANI.Tests.Diagnostics;

[Collection(DiagnosticsGlobalCollection.Name)]
public class LogRedactionTests
{
    public static IEnumerable<object[]> SecretLines() => new[]
    {
        new object[] { "jwt", "the token was " + Sentinels.Jwt + " ok" },
        new object[] { "cf_authorization", "Cookie jar " + Sentinels.CfAuthorization + "; path=/" },
        new object[] { "cf_access_token", "headers {" + Sentinels.CfAccessToken + "}" },
        new object[] { "cf_access_token", "\"cf-access-token\":\"" + Sentinels.Jwt + "\"" },
        new object[] { "cookie", "Cookie: session=abc123def456; theme=dark" },
        new object[] { "cookie", "Set-Cookie: sid=zzz999yyy888; HttpOnly" },
        new object[] { "bearer", "sent " + Sentinels.BearerKey + " to host" },
        new object[] { "bearer", "Basic dXNlcjpwYXNzd29yZDEyMw== was used" },
        new object[] { "authorization", "Authorization: Token abcdef" },
        new object[] { "api_key", "key " + Sentinels.ApiKey + " leaked" },
        new object[] { "api_key", "github ghp_abcdefghijklmnop1234567890" },
        new object[] { "api_key", "google AIzaSyA-abcdefghijklmnopqrstuvwxyz0123" },
        new object[] { "api_key", "slack xoxb-123456789012-abcdef" },
        new object[] { "api_key", "url https://x.example/v1?apikey=abcd1234efgh&q=1" },
        new object[] { "api_key", "config token=SENTINELtoken123" },
        new object[] { "api_key", "password: hunter2hunter2" },
        new object[] { "api_key", "mnx_abcdef123456" },
        new object[] { "private_key", "-----BEGIN PRIVATE KEY-----\nMIIEvQIBADANBgkq\n-----END PRIVATE KEY-----" },
        new object[] { "email", "mail " + Sentinels.Email + " now" },
        new object[] { "user_path", @"file C:\Users\SomeoneElse\AppData\Local\Vaani\x.db" },
        new object[] { "user_path", "json path C:\\\\Users\\\\Someone Else\\\\Documents\\\\a.txt" },
    };

    [Theory]
    [MemberData(nameof(SecretLines))]
    public void A_secret_is_removed_and_the_cleaned_text_scans_clean(string rule, string text)
    {
        Assert.Contains(rule, LogRedaction.Scan(text));
        var clean = LogRedaction.Apply(text);
        Assert.NotEqual(text, clean);
        Assert.Empty(LogRedaction.Scan(clean));
        foreach (var f in Sentinels.Fragments) Assert.DoesNotContain(f, clean);
        Assert.Equal(clean, LogRedaction.Apply(clean));   // idempotent: redacting twice changes nothing
    }

    [Theory]
    [InlineData("hello world, how are you today")]
    [InlineData("the key to success is practice")]
    [InlineData("I accepted the cookie banner and moved on")]
    [InlineData("basic configuration of the printer")]
    [InlineData("bearer of good news arrived")]
    [InlineData("authorization failed for this request")]
    [InlineData("tokens_in=120 tokens_out=40 latency_ms=812")]
    [InlineData("max_tokens: 8")]
    [InlineData("risk-assessment-2024 and task-force-alpha")]
    [InlineData("version 1.2.3 build 9.0.1 package@9.0")]
    [InlineData(@"C:\Program Files\Vaani\Vaani.exe and D:\Data\models\ggml-small.bin")]
    [InlineData("the user asked about eyes and the jwt standard in general")]
    [InlineData("an email address looks like name at host dot com")]
    [InlineData("sha256 5f3a9c2100aabbccddeeff00112233445566778899aabbccddeeff0011223344")]
    [InlineData("stt.call model=ggml-small.bin audio_s=3.4 transcribe_ms=2100 rtf=0.62")]
    public void Ordinary_text_is_not_touched(string text)
    {
        Assert.Empty(LogRedaction.Scan(text));
        Assert.Equal(text, LogRedaction.Apply(text));
    }

    [Fact]
    public void An_email_is_masked_but_keeps_its_shape()
    {
        Assert.Equal("a***@e***.com", LogRedaction.Apply("alex@example.com"));
        Assert.Equal("a***@e***.com", LogRedaction.Apply("a@example.com"));
        Assert.Equal("write to a***@e***.com today", LogRedaction.Apply("write to alice.smith@example.com today"));
    }

    [Fact]
    public void A_user_folder_path_is_shortened()
    {
        Assert.Equal(@"%USERPROFILE%\AppData\Local\Vaani", LogRedaction.Apply(@"C:\Users\Alex\AppData\Local\Vaani"));
        Assert.Equal("%USERPROFILE%/x/y", LogRedaction.Apply("c:/users/someone/x/y"));
    }

    [Fact]
    public void The_user_name_alone_as_a_path_segment_is_shortened_but_not_as_an_ordinary_word()
    {
        var old = LogRedaction.UserName;
        try
        {
            LogRedaction.UserName = "Gargi";
            Assert.Equal(@"D:\Backups\%USER%\notes", LogRedaction.Apply(@"D:\Backups\Gargi\notes"));
            Assert.Contains(LogRedaction.Rules.UserNameSegment, LogRedaction.Scan(@"D:\Backups\Gargi\notes"));
            Assert.Equal("Gargi said hello", LogRedaction.Apply("Gargi said hello"));          // negative: not a path segment
            Assert.Equal(@"D:\Backups\Gargi2\notes", LogRedaction.Apply(@"D:\Backups\Gargi2\notes"));   // negative: another folder
        }
        finally { LogRedaction.UserName = old; }
    }

    [Fact]
    public void A_very_short_user_name_does_not_turn_the_rule_on()
    {
        var old = LogRedaction.UserName;
        try { LogRedaction.UserName = "al"; Assert.Equal(@"D:\x\al\y", LogRedaction.Apply(@"D:\x\al\y")); }
        finally { LogRedaction.UserName = old; }
    }

    [Fact]
    public void Extra_redactors_run_after_the_built_in_rules_and_a_failing_one_never_leaks_the_text()
    {
        Func<string, string> extra = s => s.Replace("PROJECT-ALPHA", "[project]");
        LogRedaction.AddRedactor(extra);
        try
        {
            Assert.Equal("working on [project] now", LogRedaction.Apply("working on PROJECT-ALPHA now"));
            Assert.Equal("working on [project] and n***@e***.com", LogRedaction.Apply("working on PROJECT-ALPHA and n@example.com"));
        }
        finally { LogRedaction.RemoveRedactor(extra); }

        Func<string, string> boom = _ => throw new InvalidOperationException("redactor bug");
        LogRedaction.AddRedactor(boom);
        try
        {
            var r = LogRedaction.Apply("secret " + Sentinels.Jwt);
            Assert.DoesNotContain("eyJ", r);
            Assert.Equal("[redaction-failed]", r);
        }
        finally { LogRedaction.RemoveRedactor(boom); }
    }

    [Theory]
    [InlineData("token", true)] [InlineData("session_token", true)] [InlineData("apiKey", true)] [InlineData("model_key", true)] [InlineData("Cookie", true)]
    [InlineData("password", true)] [InlineData("openai_api_key_dpapi", true)] [InlineData("Authorization", true)] [InlineData("key", true)] [InlineData("hosting.secret", true)]
    [InlineData("tokens_in", false)] [InlineData("latency_ms", false)] [InlineData("monkey", false)] [InlineData("keyboard.layout", false)] [InlineData("stt.model.path", false)] [InlineData("", false)]
    public void Secret_looking_names_are_recognised_by_their_words_not_by_substrings(string name, bool secret) =>
        Assert.Equal(secret, LogRedaction.IsSecretName(name));

    [Fact]
    public void A_secret_value_is_shown_as_set_or_empty_only() { Assert.Equal("<set>", LogRedaction.MaskSecret("anything")); Assert.Equal("<empty>", LogRedaction.MaskSecret("  ")); Assert.Equal("<empty>", LogRedaction.MaskSecret(null)); }

    [Fact]
    public void Scan_never_returns_the_matched_value()
    {
        var found = LogRedaction.Scan("a " + Sentinels.Jwt + " b " + Sentinels.Email);
        Assert.All(found, name => Assert.DoesNotContain("eyJ", name));
        Assert.Contains("jwt", found); Assert.Contains("email", found);
    }

    [Fact]
    public void A_huge_hostile_line_finishes_quickly()
    {
        var text = new string('a', 200_000) + " " + new string('=', 50_000);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        LogRedaction.Apply(text); LogRedaction.Scan(text);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15), "redaction took " + sw.Elapsed);
    }
}
