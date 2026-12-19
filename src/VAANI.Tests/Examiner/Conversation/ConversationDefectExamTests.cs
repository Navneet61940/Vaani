// EXAMINER defect candidates (Conversation / brain / confirmation). Each test asserts the CORRECT behaviour per PLAN / docs and is expected to FAIL
// while the defect exists. Finding ids EXA-nn. Never weaken these.
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Tests.Integration;
using Xunit;

namespace VAANI.Tests.Examiner.Conversation;

[Trait("Examiner", "Defect")]
public class ConversationDefectExamTests
{
    // EXA-01 (LOW): ConversationEngine.TurnAsync uses string.IsNullOrWhiteSpace, which does not treat zero-width characters as blank, so a sentence made
    // only of invisible characters (what ConversationText.Clean strips to "") reaches the planner as an EMPTY sentence and costs a model call.
    // PLAN G1: "heavy model call only where needed". Suspect: src/VAANI.Brain/Conversation/ConversationEngine.cs (TurnAsync, the IsNullOrWhiteSpace check).
    [Theory]
    [InlineData("​‌‍")]
    [InlineData("⁠﻿​")]
    [InlineData("‮‬")]
    public async Task EXA_01_a_sentence_of_only_invisible_characters_still_costs_a_model_call(string invisible)
    {
        using var sb = new ExamSandbox();
        await using var rig = await ConvKit.StartAsync(sb);
        var view = await ConvKit.SubmitAsync(rig, invisible);
        Assert.Equal(0, rig.Model.Calls.Count);                        // nothing to read: no model call (planner or ears)
        Assert.True(string.IsNullOrWhiteSpace(view.Result.ReplyText));  // and nothing invented
        Assert.Equal(ConversationErrors.EmptyTurn, view.Result.Error);
    }

    // EXA-02 (MEDIUM): the escalation policy (G10) and the planner's needs_big_brain / privacy fields are never consulted at run time. A large work turn
    // goes straight to AgentsWorkRunner (the agents' own local provider); the gateway is not asked, no escalation decision is logged, and an outside provider
    // that the owner switched on can never be used for work. PLAN sections 9/10: "the self brain says when to call the big brain; the gateway picks a provider".
    // Suspect: src/VAANI.Wiring/Assembly/VaaniRuntimeFactory.cs (no EscalationPolicy anywhere in VAANI.Wiring) and src/VAANI.Wiring/Actions/AppPortAdapters.cs:162 (AgentsWorkRunner).
    [Fact]
    public async Task EXA_02_a_large_work_turn_flagged_for_the_big_brain_never_goes_through_the_gateway()
    {
        using var sb = new ExamSandbox();
        const string said = "write a full 40 page business plan for my company";
        await using var rig = await ConvKit.StartAsync(sb, null, r => r.Model.Plans[said] = Wire.Work("english", said, "document", needsBig: true));
        await ConvKit.EnableOpenAiAsync(rig);
        var gatewayCallsBefore = rig.Model.Calls.Count(c => c.Role == ScriptedModelTransport.RoleUnknown);

        await rig.TypeAsync(said);
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Provider.StartedStreams >= 1), "the work never started: " + string.Join(" | ", rig.ViewsSnapshot().Select(v => v.Result.ReplyText + " err=" + v.Result.Error + " by=" + v.Result.By)));

        var viaGateway = rig.Model.Calls.Count(c => c.Role == ScriptedModelTransport.RoleUnknown) > gatewayCallsBefore || rig.Model.ExternalCalls.Count > 0;
        Assert.True(viaGateway, "the heavy part of a large needs_big_brain task ran on the agents' own provider (rig.Provider.StartedStreams=" + rig.Provider.StartedStreams + "); the gateway / escalation policy was not used");
    }
}
