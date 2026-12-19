// W4Aa: DPAPI secret provider. Sentinel keys only. The real-DPAPI test round-trips on the local Windows user (no network, no key file).
using VAANI.Brain.Gateway;
using VAANI.Tests.Wiring.Persistence;
using VAANI.Wiring.Secrets;
using Xunit;

namespace VAANI.Tests.Wiring.Secrets;

public class DpapiSecretProviderTests
{
    private static (DpapiSecretProvider P, W4aTemp T, W4aFakeProtector Prot) Make()
    {
        var t = new W4aTemp();
        var prot = new W4aFakeProtector();
        return (new DpapiSecretProvider(t.Path_("secrets"), prot), t, prot);
    }

    [Fact]
    public void Set_get_has_delete_roundtrip_and_file_has_no_plain_key()
    {
        var (p, t, _) = Make();
        using var _t = t;
        Assert.False(p.Has(SecretNames.OpenAiKey));
        var set = p.Set(SecretNames.OpenAiKey, "  " + W4aKit.Sentinel + "  ");
        Assert.True(set.Ok);
        Assert.True(p.Has(SecretNames.OpenAiKey));
        Assert.True(p.TryGetSecret(SecretNames.OpenAiKey, out var v));
        Assert.True(v!.Matches(W4aKit.Sentinel)); // trimmed
        var raw = File.ReadAllText(Path.Combine(t.Dir, "secrets", "openai_key.secret"));
        Assert.DoesNotContain(W4aKit.Sentinel, raw);
        Assert.False(p.TryGetSecret(SecretNames.ClaudeKey, out _));
        Assert.Equal(SecretStatus.NotSet, p.Delete(SecretNames.OpenAiKey).Status);
        Assert.False(p.Has(SecretNames.OpenAiKey));
        Assert.Equal(SecretStatus.NotSet, p.Delete(SecretNames.OpenAiKey).Status); // idempotent
    }

    [Fact]
    public void Real_dpapi_roundtrip_current_user()
    {
        using var t = new W4aTemp();
        var p = new DpapiSecretProvider(t.Path_("secrets"), new DpapiSecretProtector());
        Assert.True(p.Set(SecretNames.GeminiKey, W4aKit.Sentinel).Ok);
        Assert.DoesNotContain(W4aKit.Sentinel, File.ReadAllText(Path.Combine(t.Dir, "secrets", "gemini_key.secret")));
        Assert.True(p.TryGetSecret(SecretNames.GeminiKey, out var v));
        Assert.True(v!.Matches(W4aKit.Sentinel));
        // survives a new provider instance (restart)
        var again = new DpapiSecretProvider(t.Path_("secrets"), new DpapiSecretProtector());
        Assert.True(again.Has(SecretNames.GeminiKey));
    }

    [Fact]
    public void Unknown_name_is_a_typed_result_and_empty_or_oversized_values_are_refused()
    {
        var (p, t, _) = Make();
        using var _t = t;
        Assert.Equal(SecretStatus.UnknownName, p.Set("evil_key", W4aKit.Sentinel).Status);
        Assert.Equal(SecretStatus.UnknownName, p.Resolve("../x", out var none).Status);
        Assert.Null(none);
        Assert.False(p.TryGetSecret("evil_key", out _));
        Assert.Equal(SecretStatus.InvalidValue, p.Set(SecretNames.ClaudeKey, "   ").Status);
        Assert.Equal(SecretStatus.InvalidValue, p.Set(SecretNames.ClaudeKey, new string('x', DpapiSecretProvider.MaxValueLength + 1)).Status);
        Assert.Empty(Directory.Exists(Path.Combine(t.Dir, "secrets")) ? Directory.GetFiles(Path.Combine(t.Dir, "secrets")) : Array.Empty<string>());
    }

    [Fact]
    public void Sentinel_never_appears_in_tostring_results_or_error_messages()
    {
        var (p, t, prot) = Make();
        using var _t = t;
        var outputs = new List<string> { p.ToString() };
        var set = p.Set(SecretNames.OpenAiKey, W4aKit.Sentinel);
        outputs.Add(set.ToString()); outputs.Add(set.Message);
        p.Resolve(SecretNames.OpenAiKey, out var v);
        outputs.Add(v!.ToString());
        Assert.Equal("***", v.ToString());

        // a protector whose exception text contains the key must not leak through the result
        prot.FailUnprotect = true; prot.ThrowText = "decrypt failed for " + W4aKit.Sentinel;
        var bad = p.Resolve(SecretNames.OpenAiKey, out var none);
        Assert.Equal(SecretStatus.Unreadable, bad.Status);
        Assert.Null(none);
        outputs.Add(bad.ToString()); outputs.Add(bad.Message);

        foreach (var o in outputs) { Assert.DoesNotContain(W4aKit.Sentinel, o); }
    }

    [Fact]
    public void Corrupt_blob_is_unreadable_not_an_exception()
    {
        var (p, t, _) = Make();
        using var _t = t;
        Directory.CreateDirectory(Path.Combine(t.Dir, "secrets"));
        File.WriteAllText(Path.Combine(t.Dir, "secrets", "claude_key.secret"), "garbage!!");
        var r = p.Resolve(SecretNames.ClaudeKey, out var v);
        Assert.Equal(SecretStatus.Unreadable, r.Status);
        Assert.Null(v);
        Assert.False(p.Has(SecretNames.ClaudeKey));
    }

    [Fact]
    public void Only_the_four_brain_keys_exist_and_a_retired_name_is_refused()
    {
        var (p, t, _) = Make();
        using var _t = t;
        Assert.Equal(new[] { SecretNames.OpenRouterKey, SecretNames.GeminiKey, SecretNames.ClaudeKey, SecretNames.OpenAiKey, SecretNames.CustomKey }, SecretNames.All.ToArray());
        Assert.Equal(SecretStatus.UnknownName, p.Set("removed_key", "x").Status);
        Assert.Equal(SecretStatus.UnknownName, p.Delete("removed_key").Status);
        Assert.False(File.Exists(Path.Combine(t.Dir, "secrets", "removed_key.secret")));
    }
}
