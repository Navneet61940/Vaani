using VAANI.Agents;
using VAANI.AI;
using VAANI.Core.Models;
using Xunit;

namespace VAANI.Tests;

public sealed class BuiltInConversationMindTests
{
    private static ConversationMindContext MakeCtx(
        string text,
        LanguageCode lang = LanguageCode.English,
        IReadOnlyList<MemoryItem>? memories = null,
        IReadOnlyList<FocusTask>? tasks = null) =>
        new(
            UserText: text,
            Language: lang,
            Memories: memories ?? Array.Empty<MemoryItem>(),
            FocusTasks: tasks ?? Array.Empty<FocusTask>(),
            MatchedExtensions: Array.Empty<ExtensionSelectionMatch>(),
            TotalInstalledExtensions: 2,
            KnowledgeHits: Array.Empty<ConversationKnowledgeSnippet>());

    [Fact]
    public void RespondsWarmlyToGreetingAndHowAreYou()
    {
        var reply = BuiltInConversationMind.Respond(MakeCtx("Hi how are you"));
        Assert.Equal("greeting_wellbeing", reply.Intent);
        Assert.Equal("happy", reply.Emotion);
        Assert.Contains("doing great", reply.Content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SQLite", reply.Content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RespondsInHinglishAndRecallsUserName()
    {
        var memories = new[]
        {
            new MemoryItem("m1", "user_name", "Amit", "user_preference", "user_explicit", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)
        };
        var reply = BuiltInConversationMind.Respond(MakeCtx("Hi kaise ho", LanguageCode.Hinglish, memories));
        Assert.Equal("greeting_wellbeing", reply.Intent);
        Assert.Contains("Amit", reply.Content);
    }

    [Fact]
    public void DoesNotConfuseIAmFineWithNameIntroduction()
    {
        var reply = BuiltInConversationMind.Respond(MakeCtx("I am fine"));
        Assert.Equal("user_mood_positive", reply.Intent);
        Assert.DoesNotContain("Nice to meet you", reply.Content);
    }

    [Fact]
    public void EvaluatesSimpleMath()
    {
        var reply = BuiltInConversationMind.Respond(MakeCtx("what is 25 * 4?"));
        Assert.Equal("math", reply.Intent);
        Assert.Contains("100", reply.Content);
    }

    [Fact]
    public void ReportsIdentityCapabilitiesAndFocusTasks()
    {
        var idReply = BuiltInConversationMind.Respond(MakeCtx("Who are you?"));
        Assert.Equal("identity", idReply.Intent);
        Assert.Contains("VAANI", idReply.Content);

        var tasks = new[]
        {
            new FocusTask("t1", "Upload YouTube video", false, DateTimeOffset.UtcNow)
        };
        var taskReply = BuiltInConversationMind.Respond(MakeCtx("show my tasks", tasks: tasks));
        Assert.Equal("tasks", taskReply.Intent);
        Assert.Contains("Upload YouTube video", taskReply.Content);
    }

    [Fact]
    public void HybridBudgetStaysWithin2GbVramAndSupportsCpuFallback()
    {
        var hybrid = EmbeddedBasicBrainProvider.ComputeHybridBudget(availableVramMb: 4096, logicalCores: 8, modelSizeGb: 1.12);
        Assert.Equal(2048, hybrid.MaxVramMb);
        Assert.True(hybrid.GpuLayers > 0);
        Assert.Equal(2048, hybrid.ContextSize);

        var cpuOnly = EmbeddedBasicBrainProvider.ComputeHybridBudget(availableVramMb: 0, logicalCores: 6, modelSizeGb: 1.12);
        Assert.Equal(0, cpuOnly.GpuLayers);
        Assert.Contains("RAM + CPU", cpuOnly.ModeLabel);
    }
}
