// The owner's screenshot (2026-12-15) replayed END TO END through the REAL runtime graph (VaaniRuntimeFactory + view-model) with the brain unreachable:
// the cloud brain refuses every call and Vaani's own small brain is not installed; the internet lookup is connected. Before the fix:
//   1 "tum kya kar sakte ho?"  -> "Mera apna dimaag is PC par install nahi mila. Internet par "tum kya kar sakte ho?" dhoondh loon?"
//   2 "yes"                    -> "Mujhe pakka samajh nahi aaya. Kya main yeh karun: search the internet for ...? Haan ya na?"
//   3 "nhi"                    -> the same question again
//   4 "it is your features?"   -> "Mujhe saaf jawab nahi mila, isliye pichla sawal chhod diya aur kuch nahi kiya."
using VAANI.Brain.Conversation;
using VAANI.Brain.Gateway;
using VAANI.Brain.SelfBrain;
using VAANI.Core.Models;
using VAANI.Tests.Integration;
using VAANI.Tests.SelfBrainLadder;
using Xunit;

namespace VAANI.Tests.FallbackReplies;

public class ScreenshotConversationTests
{
    /// <summary>The hosting (loopback :8780) refuses every call; everything else goes to the rig's scripted model server.</summary>
    private sealed class DeadHosting(ScriptedModelTransport inner) : IHttpTransport
    {
        public int HostingCalls;
        public Task<HttpTransportResponse> SendAsync(HttpTransportRequest request, CancellationToken ct)
        {
            if (request.Url.IsLoopback && request.Url.Port == 8780)
            {
                Interlocked.Increment(ref HostingCalls);
                throw new HttpRequestException("connection refused (the hosting brain is unreachable in this test)");
            }
            return inner.SendAsync(request, ct);
        }
        public Task<HttpTransportStream> OpenStreamAsync(HttpTransportRequest request, CancellationToken ct) => inner.OpenStreamAsync(request, ct);
    }

    private static async Task<(IntegrationRig Rig, DeadHosting T, FakeWebLookup Web)> StartAsync(IntTemp temp, LanguageCode lang)
    {
        var web = new FakeWebLookup();
        DeadHosting? t = null;
        var rig = await IntegrationRig.StartAsync(temp, r =>
        {
            t = new DeadHosting(r.Model);
            r.Options.Transport = t;
            r.Options.SelfBrainLadder = true;
            r.Options.SelfBrain = new FakeEndpoint { Port = 49779, Fault = new(SelfBrainFaultKind.FilesMissing, "no model file") };
            r.Options.WebLookup = web;
        }, voice: false);
        rig.UseLanguage(lang);
        return (rig, t!, web);
    }

    private static string Said(VAANI.Wiring.TurnView v) => v.SpokenReply ?? v.Result.ReplyText ?? "";

    private static async Task<VAANI.Wiring.TurnView> TurnAsync(IntegrationRig rig, string text)
    {
        var before = rig.CompletedTurns;
        await rig.TypeAsync(text);
        Assert.True(await IntegrationRig.UntilAsync(() => rig.CompletedTurns > before, 15000), "the turn did not complete: " + text);
        return rig.ViewsSnapshot().Last();
    }

    public static TheoryData<LanguageCode, string, string, string, string> Turns => new()
    {
        // the owner's exact four turns (Hinglish setting), and the same conversation in English and in Hindi
        { LanguageCode.Hinglish, "tum kya kar sakte ho?", "yes", "nhi", "it is your features?" },
        { LanguageCode.English, "what can you do?", "yes", "no", "it is your features?" },
        { LanguageCode.Hindi, "तुम क्या कर सकती हो?", "हाँ", "नहीं", "आपके फीचर्स क्या हैं?" },
    };

    [Theory]
    [MemberData(nameof(Turns))]
    public async Task The_four_screenshot_turns_with_no_brain_get_honest_useful_replies(LanguageCode lang, string t1, string t2, string t3, string t4)
    {
        using var temp = new IntTemp();
        var (rig, hosting, web) = await StartAsync(temp, lang);
        await using var _rig = rig;

        // 1. her abilities: answered from the real action list, no brain, no internet offer
        var v1 = await TurnAsync(rig, t1);
        Assert.Equal(TurnOutcomeBy.Reflex, v1.Result.By);
        Assert.False(v1.NeedsConfirmation);
        Assert.Contains("AI", Said(v1));
        Assert.Contains(lang switch { LanguageCode.English => "open apps", LanguageCode.Hindi => "ऐप", _ => "apps" }, Said(v1));
        Assert.DoesNotContain("dhoondh loon", Said(v1));

        // 2 + 3. a bare yes / no with nothing pending and no brain: the plain reason and the fix, never a yes/no question about an internet search
        foreach (var bare in new[] { t2, t3 })
        {
            var v = await TurnAsync(rig, bare);
            Assert.False(v.NeedsConfirmation);
            Assert.True(v.Result.Degraded);
            Assert.Equal(LadderReplies.NoBrain(lang, BrainMiss.Unreachable, SelfBrainCallFailure.NotInstalled), Said(v));
            Assert.NotNull(v.BrainUnavailable);   // the "why no brain answered" note with its buttons is shown under it
            Assert.DoesNotContain("Haan ya na", Said(v));
            Assert.DoesNotContain("dhoondh loon", Said(v));
        }

        // 4. "it is your features?": answered, never "pichla sawal chhod diya aur kuch nahi kiya"
        var v4 = await TurnAsync(rig, t4);
        Assert.Equal(TurnOutcomeBy.Reflex, v4.Result.By);
        Assert.Contains("AI", Said(v4));
        Assert.DoesNotContain("chhod diya", Said(v4));
        Assert.Empty(web.Queries);
        Assert.True(hosting.HostingCalls >= 1);   // the hosting really was asked (and refused) for the bare yes / no
    }

    [Fact]
    public async Task A_real_lookup_offer_binds_yes_and_no_with_the_brain_down_and_a_no_is_never_offered_again()
    {
        using var temp = new IntTemp();
        var (rig, _, web) = await StartAsync(temp, LanguageCode.Hinglish);
        await using var _rig = rig;

        var offer = await TurnAsync(rig, "capital of india kya hai");
        Assert.True(offer.NeedsConfirmation);
        Assert.EndsWith("dhoondh loon?", Said(offer));

        var no = await TurnAsync(rig, "nhi");                                    // a typo'd no, with no model to read it
        Assert.False(no.NeedsConfirmation);
        Assert.Equal("Theek hai, main yeh nahi karungi.", Said(no));
        Assert.False(rig.Runtime is null);

        var again = await TurnAsync(rig, "capital of india kya hai");            // the same question right after the no
        Assert.False(again.NeedsConfirmation);
        Assert.Contains("dobara nahi pooch rahi", Said(again));
        Assert.Empty(web.Queries);

        var other = await TurnAsync(rig, "japan ki capital kya hai");             // another question: asked as usual, and a plain yes runs it
        Assert.True(other.NeedsConfirmation);
        var yes = await TurnAsync(rig, "haan");
        Assert.False(yes.NeedsConfirmation);
        Assert.Contains("Internet par mila", Said(yes));
        Assert.Single(web.Queries);
    }
}
