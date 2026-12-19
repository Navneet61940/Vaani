using VAANI.Security;

namespace VAANI.Tests;

/// <summary>
/// Test precondition: the user has turned on the standing Level-3 (Execute) permission.
/// PermissionManager grants nothing by default (wave 2); production wiring sets this from the user's setting.
/// Negative tests that need the grant to be absent must NOT use this helper.
/// </summary>
internal static class TestGrants
{
    public static PermissionManager L3(PermissionManager pm)
    {
        pm.ConfigureLevel3Permission("*", true);
        return pm;
    }
}
