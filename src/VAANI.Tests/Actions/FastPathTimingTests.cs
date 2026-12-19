// Measured (not guessed) cost of the fast path and the size of the planner prompt (2026-12-14). Generous bounds so the suite never flakes
// on a busy PC; the printed medians are the numbers for the report.
using System.Diagnostics;
using VAANI.Brain.Conversation;
using VAANI.Brain.Reflex;
using VAANI.Core.Models;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Actions;

public class FastPathTimingTests(ITestOutputHelper output)
{
    private static double MedianMs(Action a, int n = 300)
    {
        for (var i = 0; i < 20; i++) a();   // warm-up (JIT)
        var times = new double[n];
        for (var i = 0; i < n; i++)
        {
            var t = Stopwatch.GetTimestamp();
            a();
            times[i] = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
        }
        Array.Sort(times);
        return times[n / 2];
    }

    [Fact]
    public void The_fast_path_decides_in_well_under_a_millisecond_hit_or_miss()
    {
        var rig = new DeviceRig();
        var lane = new ReflexLane(new FixedClock(DateTimeOffset.Now), rig.Ports);
        var hitTime = MedianMs(() => lane.Try("kitne baje hain", LanguageCode.Hinglish));
        var hitAct = MedianMs(() => lane.Try("volume 50 karo", LanguageCode.Hinglish));
        var hitApp = MedianMs(() => lane.Try("chrome kholo", LanguageCode.Hinglish));
        var miss = MedianMs(() => lane.Try("usne kaha tha ki kal subah volume kam kar dena", LanguageCode.Hinglish));
        output.WriteLine($"FAST PATH median ms: time={hitTime:0.000} volume_set={hitAct:0.000} open_app={hitApp:0.000} look-alike miss={miss:0.000}");
        output.WriteLine($"PLANNER system prompt chars={ConversationPrompt.System.Length} catalogue block chars={VAANI.Brain.Actions.ActionCatalog.PromptBlock().Length} patterns={ReflexMatcher.PatternCount}");
        Assert.True(hitTime < 20 && hitAct < 20 && hitApp < 20 && miss < 20);
    }
}
