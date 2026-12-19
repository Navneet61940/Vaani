using System;
using VAANI.Security;
using VAANI.Shell.Ports;

namespace VAANI.Shell.Composition;

/// <summary>The kill switch of the real permission layer (SEC-01). Engaged = Level 2+ actions are refused until a person releases it.</summary>
public sealed class PermissionKillSwitch : IKillSwitchControl
{
    private readonly PermissionManager _permissions;
    public PermissionKillSwitch(PermissionManager permissions) => _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
    public bool IsEngaged => _permissions.IsKillSwitchEngaged;
    public void Set(bool engaged) => _permissions.SetKillSwitch(engaged);
}
