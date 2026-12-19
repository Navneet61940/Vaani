using VAANI.Core.Models;
using VAANI.Security;
using Xunit;

namespace VAANI.Tests.Wave5Security;

/// <summary>SEC-01 (E-STOP service) and SEC-05 (kill switch blocks every tier except the allowlist).</summary>
public sealed class EmergencyStopTests
{
    private sealed class FakeServer(ServerStopResult? result, Exception? toThrow = null) : IServerStop
    {
        public int Calls;
        public bool KillSwitchWasOnAtCall;
        public PermissionManager? Pm;
        public string Name => "fake-server";
        public Task<ServerStopResult> StopAsync(CancellationToken cancellationToken)
        {
            Calls++;
            KillSwitchWasOnAtCall = Pm?.IsKillSwitchEngaged == true;
            if (toThrow is not null) throw toThrow;
            return Task.FromResult(result!);
        }
    }

    private static (PermissionManager pm, EmergencyStop es) Make(IServerStop? server = null)
    {
        var pm = new PermissionManager(new NonDestructiveGuard());
        return (pm, new EmergencyStop(pm, server));
    }

    [Fact]
    public async Task Engage_SetsKillSwitch()
    {
        var (pm, es) = Make();
        var r = await es.EngageAsync();
        Assert.True(pm.IsKillSwitchEngaged);
        Assert.True(r.KillSwitchEngaged);
    }

    [Theory]
    [InlineData(PermissionTier.Level1Read)]
    [InlineData(PermissionTier.Level2Assist)]
    [InlineData(PermissionTier.Level3Execute)]
    [InlineData(PermissionTier.Level4Sensitive)]
    public async Task Engaged_BlocksEveryTier_ForOrdinaryActions(PermissionTier tier)
    {
        var (pm, es) = Make();
        pm.ConfigureLevel3Permission("*");
        await es.EngageAsync();
        var d = pm.Authorize("agent", "Fetch web page", tier, explicitUserConfirmed: true);
        Assert.False(d.Allowed);
        Assert.Contains("Kill-Switch", d.Reason);
    }

    [Theory]
    [InlineData("status.read")]
    [InlineData("STATUS.READ")]
    [InlineData("stop.server")]
    [InlineData("stop.all")]
    [InlineData("stop.")]
    public async Task Engaged_AllowlistPasses_AtLevel1(string action)
    {
        var (pm, es) = Make();
        await es.EngageAsync();
        Assert.True(pm.Authorize("shell", action, PermissionTier.Level1Read).Allowed);
    }

    [Theory]
    [InlineData("status.readall")]
    [InlineData("status.write")]
    [InlineData("stopper.x")]
    [InlineData("web.fetch stop.x")]
    [InlineData("xstop.server")]
    public async Task Engaged_NearMissesOfAllowlist_StayBlocked(string action)
    {
        var (pm, es) = Make();
        await es.EngageAsync();
        Assert.False(pm.Authorize("shell", action, PermissionTier.Level1Read).Allowed);
    }

    [Fact]
    public async Task Engaged_AllowlistIsLevel1Only_HigherTiersStayBlocked()
    {
        var (pm, es) = Make();
        await es.EngageAsync();
        Assert.False(pm.Authorize("shell", "stop.server", PermissionTier.Level3Execute, explicitUserConfirmed: true).Allowed);
        Assert.False(pm.Authorize("shell", "status.read", PermissionTier.Level4Sensitive, explicitUserConfirmed: true).Allowed);
    }

    [Fact]
    public async Task Registered_CtsCancelled_CallbackInvoked_CountCorrect()
    {
        var (_, es) = Make();
        using var cts = new CancellationTokenSource();
        var called = 0;
        using var r1 = es.Register(cts);
        using var r2 = es.Register(() => called++);
        var r = await es.EngageAsync();
        Assert.True(cts.IsCancellationRequested);
        Assert.Equal(1, called);
        Assert.Equal(2, r.ClientOperationsCancelled);
        Assert.Equal(0, r.ClientOperationFailures);
    }

    [Fact]
    public async Task ThrowingCallback_IsTolerated_OthersStillCancelled()
    {
        var (_, es) = Make();
        using var cts = new CancellationTokenSource();
        var called = 0;
        using var a = es.Register(() => throw new InvalidOperationException("boom"));
        using var b = es.Register(cts);
        using var c = es.Register(() => called++);
        var r = await es.EngageAsync();
        Assert.True(cts.IsCancellationRequested);
        Assert.Equal(1, called);
        Assert.Equal(2, r.ClientOperationsCancelled);
        Assert.Equal(1, r.ClientOperationFailures);
    }

    [Fact]
    public async Task DisposedRegistration_IsNotCancelled()
    {
        var (_, es) = Make();
        using var cts = new CancellationTokenSource();
        var reg = es.Register(cts);
        reg.Dispose();
        var r = await es.EngageAsync();
        Assert.False(cts.IsCancellationRequested);
        Assert.Equal(0, r.ClientOperationsCancelled);
    }

    [Fact]
    public async Task Server_Reached_IsReported_AndKillSwitchWasAlreadyOn()
    {
        var fake = new FakeServer(new ServerStopResult(ServerStopState.Reached, null));
        var (pm, es) = Make(fake);
        fake.Pm = pm;
        var r = await es.EngageAsync();
        Assert.Equal(ServerStopState.Reached, r.Server.State);
        Assert.Equal(1, fake.Calls);
        Assert.True(fake.KillSwitchWasOnAtCall);
    }

    [Fact]
    public async Task Server_Null_IsNotConfigured()
    {
        var (_, es) = Make(null);
        var r = await es.EngageAsync();
        Assert.Equal(ServerStopState.NotConfigured, r.Server.State);
        Assert.True(r.KillSwitchEngaged);
    }

    [Fact]
    public async Task Server_Failed_Result_IsPassedThrough()
    {
        var fake = new FakeServer(new ServerStopResult(ServerStopState.Failed, "refused"));
        var (_, es) = Make(fake);
        var r = await es.EngageAsync();
        Assert.Equal(ServerStopState.Failed, r.Server.State);
        Assert.Equal("refused", r.Server.Reason);
    }

    [Fact]
    public async Task Server_Throwing_BecomesFailed_WithoutLeakingMessage_AndSwitchStaysOn()
    {
        var fake = new FakeServer(null, new InvalidOperationException("Bearer SECRET-SENTINEL-123"));
        var (pm, es) = Make(fake);
        var r = await es.EngageAsync();
        Assert.Equal(ServerStopState.Failed, r.Server.State);
        Assert.DoesNotContain("SECRET-SENTINEL", r.Server.Reason);
        Assert.True(pm.IsKillSwitchEngaged);
    }

    [Fact]
    public async Task Release_RequiresExplicitCall_AndReAllows()
    {
        var (pm, es) = Make();
        await es.EngageAsync();
        Assert.False(pm.Authorize("a", "Fetch web page", PermissionTier.Level1Read).Allowed);
        await Task.Delay(50);
        Assert.True(pm.IsKillSwitchEngaged); // no auto-release
        es.Release();
        Assert.False(pm.IsKillSwitchEngaged);
        Assert.True(pm.Authorize("a", "Fetch web page", PermissionTier.Level1Read).Allowed);
    }

    [Fact]
    public async Task Concurrency_RegisterDisposeWhileEngaging_DoesNotThrow_AndCountsAreConsistent()
    {
        var (_, es) = Make();
        var cancelledByCallback = 0;
        var tasks = Enumerable.Range(0, 200).Select(i => Task.Run(() =>
        {
            var reg = es.Register(() => Interlocked.Increment(ref cancelledByCallback));
            if (i % 2 == 0) reg.Dispose();
        })).ToArray();
        var engage = es.EngageAsync();
        await Task.WhenAll(tasks);
        var r = await engage;
        var r2 = await es.EngageAsync(); // second engage picks up stragglers
        Assert.Equal(cancelledByCallback, r.ClientOperationsCancelled + r2.ClientOperationsCancelled);
        Assert.Equal(0, es.RegisteredCount);
        Assert.True(r.ClientOperationsCancelled + r2.ClientOperationsCancelled >= 100);
    }
}
