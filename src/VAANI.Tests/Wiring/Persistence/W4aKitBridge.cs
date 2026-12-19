// The W3 test kit (Kit) is internal to this test assembly in namespace VAANI.Tests.BrainConversation; this bridge exposes the few plan builders
// the W4Aa tests need, so a rename there breaks one file only.
namespace VAANI.Tests.BrainConversation;

internal static class W4aKitBridge
{
    public static string Act(string wire, string action, string target, string why = "the user asked for it") => Kit.Act(wire, action, target, why: why);
    public static string Reply(string wire, string text) => Kit.Reply(wire, text);
    public static string Work(string wire, string goal) => Kit.Work(wire, goal, needsBig: false, reason: "");
    public static string Remember(string wire, string text) => Kit.Remember(wire, text);
    public const string EarsTask = Kit.EarsTask;
}
