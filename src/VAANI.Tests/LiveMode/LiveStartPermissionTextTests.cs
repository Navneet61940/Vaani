using VAANI.Brain.Conversation;
using VAANI.Security;
using VAANI.Wiring.LiveMode;
using Xunit;

namespace VAANI.Tests.LiveMode;

// Owner 2026-12-18: "Live Mode, on, करो" by voice was refused ("destructive verb at low confidence") because the permission text of live_start itself contained the word "delete".
public sealed class LiveStartPermissionTextTests
{
    [Theory]
    [InlineData(0.99)] [InlineData(0.76)] [InlineData(0.6)]
    public void The_text_the_guard_reads_for_live_start_never_trips_the_voice_guard(double conf)
    {
        var text = new LiveStartHandler(null!, null!).Describe(new ActionRequest("live_start", "", new Dictionary<string, string>()));
        var e = new NonDestructiveGuard().EvaluateInput(text, isVoiceInput: true, asrConfidence: conf);
        Assert.False(e.IsBlocked, e.Reason);
    }
}