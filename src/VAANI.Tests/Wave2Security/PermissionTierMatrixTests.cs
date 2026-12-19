using VAANI.Core.Models;
using VAANI.Security;
using Xunit;

namespace VAANI.Tests.Wave2Security;

/// <summary>Wave-2 defect 3: Level 3 must not pass by tier alone. Tier x confirmed x kill-switch x configured.</summary>
public sealed class PermissionTierMatrixTests
{
    private static PermissionManager Make(bool kill, bool level3Configured)
    {
        var pm = new PermissionManager(new NonDestructiveGuard());
        pm.SetKillSwitch(kill);
        if (level3Configured) pm.ConfigureLevel3Permission("coding-agent");
        return pm;
    }

    // tier, confirmed, kill, level3Configured, expectedAllowed, expectedNeedsConfirmation
    public static IEnumerable<object[]> Matrix()
    {
        foreach (var tier in new[] { PermissionTier.Level1Read, PermissionTier.Level2Assist, PermissionTier.Level3Execute, PermissionTier.Level4Sensitive })
        foreach (var confirmed in new[] { false, true })
        foreach (var kill in new[] { false, true })
        foreach (var cfg in new[] { false, true })
        {
            bool allowed;
            bool needs = false;
            // SEC-05: the kill switch now blocks every tier incl. Level 1 (was: Level2Assist and above only).
            // "Run unit tests in project" is not on the allowlist (status.read / stop.*).
            if (kill) allowed = false;
            else if (tier == PermissionTier.Level3Execute) { allowed = confirmed || cfg; needs = !allowed; }
            else if (tier == PermissionTier.Level4Sensitive) { allowed = confirmed; needs = !allowed; }
            else allowed = true;
            yield return new object[] { tier, confirmed, kill, cfg, allowed, needs };
        }
    }

    [Theory]
    [MemberData(nameof(Matrix))]
    public void Authorize_FollowsTierPolicy(PermissionTier tier, bool confirmed, bool kill, bool cfg, bool allowed, bool needsConfirmation)
    {
        var d = Make(kill, cfg).Authorize("coding-agent", "Run unit tests in project", tier, explicitUserConfirmed: confirmed);
        Assert.Equal(allowed, d.Allowed);
        Assert.Equal(needsConfirmation, d.RequiresExplicitConfirmation);
    }

    [Fact]
    public void Level3_UnconfirmedAndUnconfigured_IsBlocked_ForCodingAgent()
    {
        var d = Make(false, false).Authorize("coding-agent", "Run dotnet test", PermissionTier.Level3Execute);
        Assert.False(d.Allowed);
        Assert.True(d.RequiresExplicitConfirmation);
    }

    [Fact]
    public void Level3_ConfigurationIsPerActor_AndRevocable()
    {
        var pm = Make(false, false);
        pm.ConfigureLevel3Permission("coding-agent");
        Assert.True(pm.Authorize("coding-agent", "Run dotnet test", PermissionTier.Level3Execute).Allowed);
        Assert.False(pm.Authorize("windows-agent", "Run dotnet test", PermissionTier.Level3Execute).Allowed);
        pm.ConfigureLevel3Permission("coding-agent", granted: false);
        Assert.False(pm.Authorize("coding-agent", "Run dotnet test", PermissionTier.Level3Execute).Allowed);
    }

    [Theory]
    [InlineData("status.read", true)]
    [InlineData("stop.server", true)]
    [InlineData("web.fetch", false)]
    [InlineData("stop", false)]
    public void KillSwitch_Allowlist_IsLevel1Only_SEC05(string action, bool allowed)
    {
        var pm = Make(true, false);
        Assert.Equal(allowed, pm.Authorize("shell", action, PermissionTier.Level1Read).Allowed);
        Assert.False(pm.Authorize("shell", action, PermissionTier.Level2Assist, explicitUserConfirmed: true).Allowed);
    }

    [Fact]
    public void Level4_StillNeedsConfirmation_EvenWhenLevel3Configured()
    {
        var pm = Make(false, true);
        pm.ConfigureLevel3Permission("*");
        Assert.False(pm.Authorize("coding-agent", "Export credentials", PermissionTier.Level4Sensitive).Allowed);
    }
}
