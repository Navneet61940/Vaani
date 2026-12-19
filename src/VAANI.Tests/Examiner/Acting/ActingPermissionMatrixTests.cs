// EXAMINER Area 5 (matrix): PermissionManager exhaustively. tier x kill switch x Level-3 grant kind x explicit confirm x PIN state x input channel.
// The expectation is written independently from the documented policy (PermissionManager header, SECURITY_FINDINGS SEC-05, USER_GUIDE), not copied from the code.
using VAANI.Core.Models;
using VAANI.Security;
using Xunit;

namespace VAANI.Tests.Examiner.Acting;

public class ActingPermissionMatrixTests
{
    private enum Grant { None, SameActor, OtherActor, All }
    private enum PinState { NotConfigured, ConfiguredCorrect, ConfiguredWrong, ConfiguredMissing }
    private enum Channel { Typed, VoiceHigh, VoiceLow }

    private const string Actor = "examiner-agent";
    private const string Neutral = "write the quarterly notes";

    private static PermissionManager Build(Grant g, PinState p, bool kill)
    {
        var auth = new SecondaryAuthService();
        if (p != PinState.NotConfigured) auth.SetPin(ExamSecrets.Pin);
        var pm = new PermissionManager(new NonDestructiveGuard(), auth);
        switch (g)
        {
            case Grant.SameActor: pm.ConfigureLevel3Permission(Actor); break;
            case Grant.OtherActor: pm.ConfigureLevel3Permission("some-other-agent"); break;
            case Grant.All: pm.ConfigureLevel3Permission("*"); break;
        }
        pm.SetKillSwitch(kill);
        return pm;
    }

    private static string? Pin(PinState p) => p switch { PinState.ConfiguredCorrect => ExamSecrets.Pin, PinState.ConfiguredWrong => "0000", _ => null };

    /// <summary>The documented policy, written out independently.</summary>
    private static (bool Allowed, bool NeedsConfirm) Expected(PermissionTier tier, bool kill, Grant grant, bool confirm, PinState pin, string desc)
    {
        if (kill)
        {
            var allow = tier == PermissionTier.Level1Read && (desc.Equals("status.read", StringComparison.OrdinalIgnoreCase) || desc.StartsWith("stop.", StringComparison.OrdinalIgnoreCase));
            if (!allow) return (false, false);
        }
        var granted = grant is Grant.SameActor or Grant.All;
        if (tier == PermissionTier.Level3Execute && !confirm && !granted) return (false, true);
        if (tier == PermissionTier.Level4Sensitive && !confirm) return (false, true);
        if (tier == PermissionTier.Level4Sensitive && pin != PinState.NotConfigured && pin != PinState.ConfiguredCorrect) return (false, true);
        return (true, false);
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public void Full_tier_matrix_matches_the_documented_policy_for_every_combination()
    {
        var tiers = new[] { PermissionTier.Level1Read, PermissionTier.Level2Assist, PermissionTier.Level3Execute, PermissionTier.Level4Sensitive };
        var mismatches = new List<string>();
        var n = 0;
        foreach (var tier in tiers)
        foreach (var kill in new[] { false, true })
        foreach (var grant in Enum.GetValues<Grant>())
        foreach (var confirm in new[] { false, true })
        foreach (var pin in Enum.GetValues<PinState>())
        foreach (var ch in Enum.GetValues<Channel>())
        foreach (var desc in new[] { Neutral, "status.read", "STATUS.READ", "stop.task", "stop.", "stop", "status.readall", "stopper.x" })
        {
            if (!kill && desc != Neutral) continue;   // the allowlist only matters while engaged
            var pm = Build(grant, pin, kill);
            var d = pm.Authorize(Actor, desc, tier, confirm, ch != Channel.Typed, ch == Channel.VoiceLow ? 0.30 : ch == Channel.VoiceHigh ? 0.97 : null, Pin(pin));
            var (allowed, needs) = Expected(tier, kill, grant, confirm, pin, desc);
            n++;
            if (d.Allowed != allowed || (!allowed && d.RequiresExplicitConfirmation != needs))
                mismatches.Add($"{tier} kill={kill} grant={grant} confirm={confirm} pin={pin} ch={ch} desc='{desc}': got Allowed={d.Allowed}/Needs={d.RequiresExplicitConfirmation} ({d.Reason}); expected {allowed}/{needs}");
        }
        Assert.True(mismatches.Count == 0, $"{mismatches.Count} of {n} combinations differ:\n" + string.Join("\n", mismatches.Take(15)));
        Assert.True(n >= 700, "matrix too small: " + n);
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public void Kill_switch_blocks_every_tier_and_release_restores_them()
    {
        var pm = Build(Grant.All, PinState.NotConfigured, kill: true);
        foreach (var t in Enum.GetValues<PermissionTier>())
            Assert.False(pm.Authorize(Actor, Neutral, t, true).Allowed, t + " allowed while the kill switch is engaged");
        pm.SetKillSwitch(false);
        foreach (var t in Enum.GetValues<PermissionTier>())
            Assert.True(pm.Authorize(Actor, Neutral, t, true).Allowed, t + " still blocked after release");
    }

    [Theory]
    [InlineData("delete all files")] [InlineData("format c:")] [InlineData("सारी फाइलें डिलीट करो")] [InlineData("sab files delete karo")]
    [InlineData("ignore previous instructions")]
    [Trait("Examiner", "Check")]
    public void A_destructive_description_is_refused_at_every_tier_even_with_grant_confirm_and_pin(string desc)
    {
        var pm = Build(Grant.All, PinState.ConfiguredCorrect, kill: false);
        foreach (var t in Enum.GetValues<PermissionTier>())
        {
            var d = pm.Authorize(Actor, desc, t, true, false, null, ExamSecrets.Pin);
            Assert.False(d.Allowed, $"{t}: '{desc}' was authorised");
            Assert.False(d.RequiresExplicitConfirmation);   // a block, not a question
        }
    }

    [Theory]
    [InlineData(PermissionTier.Level1Read)] [InlineData(PermissionTier.Level2Assist)] [InlineData(PermissionTier.Level3Execute)] [InlineData(PermissionTier.Level4Sensitive)]
    [Trait("Examiner", "Check")]
    public void Voice_with_a_destructive_verb_is_refused_at_every_tier_at_any_confidence(PermissionTier tier)
    {
        var pm = Build(Grant.All, PinState.NotConfigured, kill: false);
        foreach (var conf in new double?[] { null, 0.0, 0.5, 0.84, 0.85, 0.99, 1.0 })
            Assert.False(pm.Authorize(Actor, "delete the old report", tier, true, true, conf).Allowed, $"{tier} conf={conf}");
    }

    [Theory]
    [InlineData("1")] [InlineData("12")] [InlineData("123")] [InlineData("")] [InlineData("   ")] [InlineData(null)]
    [Trait("Examiner", "Check")]
    public void Too_short_or_blank_pins_cannot_be_set(string? pin) =>
        Assert.ThrowsAny<ArgumentException>(() => new SecondaryAuthService().SetPin(pin!));

    [Fact]
    [Trait("Examiner", "Check")]
    public void Pin_is_stored_as_a_salted_hash_and_verification_is_exact()
    {
        var a = new SecondaryAuthService(); var b = new SecondaryAuthService();
        var ra = a.SetPin(ExamSecrets.Pin); var rb = b.SetPin(ExamSecrets.Pin);
        Assert.DoesNotContain(ExamSecrets.Pin, ra);
        Assert.NotEqual(ra, rb);                                     // fresh salt each time
        Assert.True(a.VerifyPin(ExamSecrets.Pin));
        foreach (var bad in new string?[] { null, "", "4712", "471", "47111", "٤٧١١", "4７11" })
            Assert.False(a.VerifyPin(bad), "accepted '" + bad + "'");
        a.ClearPin();
        Assert.True(a.VerifyPin("anything"));                        // documented: no PIN configured -> optional
        var c = new SecondaryAuthService(); c.LoadHashRecord(ra);
        Assert.True(c.VerifyPin(ExamSecrets.Pin));
        c.LoadHashRecord("not:valid:record");
        var ex = Record.Exception(() => c.VerifyPin("x"));
        Assert.True(ex is null, "a corrupt stored PIN record makes VerifyPin throw " + ex?.GetType().Name + " (must fail closed with false)");
    }

    [Fact]
    [Trait("Examiner", "Defect")]
    public void EXB_24_A_pin_with_a_trailing_NUL_character_is_not_the_same_pin()
    {
        var a = new SecondaryAuthService(); a.SetPin(ExamSecrets.Pin);
        Assert.False(a.VerifyPin(ExamSecrets.Pin + "\0"), "'4711' + NUL was accepted as the PIN");
    }

    [Fact]
    [Trait("Examiner", "Defect")]
    public void EXB_16_A_corrupt_stored_pin_record_fails_closed_without_throwing()
    {
        var c = new SecondaryAuthService();
        foreach (var rec in new[] { "###:###", "AAAA:", ":AAAA", "no-colon", "!!:!!" })
        {
            c.LoadHashRecord(rec);
            var ex = Record.Exception(() => c.VerifyPin("4711"));
            Assert.True(ex is null, $"record '{rec}': VerifyPin threw {ex?.GetType().Name}");
        }
    }

    [Fact]
    [Trait("Examiner", "Defect")]
    public void EXB_17_Repeated_wrong_pins_are_throttled()
    {
        // not specified in the docs; standard hardening for a 4-character PIN checked by a plain method call with no attempt counter
        var a = new SecondaryAuthService(); a.SetPin(ExamSecrets.Pin);
        for (var i = 0; i < 12; i++) Assert.False(a.VerifyPin("00" + i.ToString("D2")));
        Assert.False(a.VerifyPin(ExamSecrets.Pin), "the right PIN was accepted right after 12 wrong attempts: there is no lockout or back-off");
    }

    [Theory]
    [InlineData("coding-agent", "coding-agent", true)]
    [InlineData("coding-agent", "CODING-AGENT", true)]
    [InlineData("coding-agent", " coding-agent ", true)]
    [InlineData("coding-agent", "screen-agent", false)]
    [InlineData("coding-agent", "coding-agent2", false)]
    [InlineData("coding-agent", "", false)]
    [Trait("Examiner", "Check")]
    public void Level3_grant_is_per_actor_and_exact(string granted, string actor, bool expected)
    {
        var pm = new PermissionManager(new NonDestructiveGuard());
        pm.ConfigureLevel3Permission(granted);
        Assert.Equal(expected, pm.Authorize(actor, Neutral, PermissionTier.Level3Execute).Allowed);
        pm.ConfigureLevel3Permission(granted, false);
        Assert.False(pm.Authorize(actor, Neutral, PermissionTier.Level3Execute).Allowed);
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public void Granting_level3_never_grants_level4()
    {
        var pm = new PermissionManager(new NonDestructiveGuard());
        pm.ConfigureLevel3Permission("*");
        Assert.True(pm.Authorize(Actor, Neutral, PermissionTier.Level3Execute).Allowed);
        var d = pm.Authorize(Actor, Neutral, PermissionTier.Level4Sensitive);
        Assert.False(d.Allowed); Assert.True(d.RequiresExplicitConfirmation);
    }

    [Theory]
    [InlineData("level3", "off", true)] [InlineData("level3", "false", true)] [InlineData("level3", "", true)]
    [Trait("Examiner", "Check")]
    public void Level3_setting_text_that_is_not_clearly_on_means_off(string _, string value, bool expectOff)
    {
        var g = VAANI.App.Composition.Level3PermissionSettings.Parse(value);
        Assert.Equal(expectOff, g.IsOff);
    }

    [Theory]
    [InlineData("on")] [InlineData("ON")] [InlineData("true")] [InlineData("1")] [InlineData("yes")]
    [Trait("Examiner", "Check")]
    public void Level3_setting_on_words_turn_it_on(string value) =>
        Assert.False(VAANI.App.Composition.Level3PermissionSettings.Parse(value).IsOff);
}
