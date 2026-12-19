// Restored from src/VAANI.Tests/Phase3VoiceAndSidecarTests.cs (parked). Legacy IPC layer is not involved in these cases;
// the voice engine lives in VAANI.Voice, the sidecar replacement in VAANI.App.Core.IEmbeddingService.
//
// Mapping:
//   VoiceLoopController_DetectsWakeWordLanguageOverridesAndImmediateBargeIn -> same name (below)
//   ClauseStreamSplitter_SplitsEnglishAndHindiDevanagariClauses            -> same name (below)
//   PythonSidecar_StartsOnLoopbackAuthenticatesAndComputesEmbeddings       -> OBSOLETE: Python sidecar, loopback HTTP and bearer token
//        are removed; honest native equivalent = Embedding_EngineAbsent_FailsHonestlyWithTypedError (no fake vectors).
using VAANI.App.Core;
using VAANI.Core.Models;
using VAANI.Voice;
using Xunit;

namespace VAANI.Tests.Restored.G1;

public sealed class Phase3VoiceRestoredTests
{
    [Fact]
    public async Task VoiceLoopController_DetectsWakeWordLanguageOverridesAndImmediateBargeIn()
    {
        var voice = new VoiceLoopController();
        Assert.True(VoiceLoopController.ContainsWakeWord("Hey VAANI, show my system status"));
        Assert.True(VoiceLoopController.ContainsWakeWord("हे वाणी आज का प्लान बताओ"));
        Assert.False(VoiceLoopController.ContainsWakeWord("Open notepad"));

        var lang1 = voice.ResolveTurnLanguage("Ab Hinglish mein samjhao", out var changed1);
        Assert.Equal(LanguageCode.Hinglish, lang1);
        Assert.True(changed1);

        var lang2 = voice.ResolveTurnLanguage("Switch to English please", out var changed2);
        Assert.Equal(LanguageCode.English, lang2);
        Assert.True(changed2);

        var bargedIn = false;
        voice.OnBargeIn += () => bargedIn = true;
        var ct = voice.BeginNewTurnCancellationToken();
        Assert.False(ct.IsCancellationRequested);

        await voice.InterruptImmediateAsync();
        Assert.True(bargedIn);
        Assert.True(ct.IsCancellationRequested);
        Assert.Equal(VoiceLoopState.Interrupted, voice.State);
    }

    [Fact]
    public void ClauseStreamSplitter_SplitsEnglishAndHindiDevanagariClauses()
    {
        var splitter = new ClauseStreamSplitter();
        var clauses = new List<string>();
        foreach (var tok in new[] { "Namaste ", "Alex. ", "Aapka system ", "bilkul healthy hai। ", "Next step?" })
        {
            clauses.AddRange(splitter.PushToken(tok));
        }
        var rem = splitter.FlushRemainder();
        if (rem is not null) clauses.Add(rem);

        Assert.Equal(3, clauses.Count);
        Assert.Contains("Namaste Alex.", clauses[0]);
        Assert.Contains("।", clauses[1]);
    }

    [Fact]
    public async Task Embedding_EngineAbsent_FailsHonestlyWithTypedError()
    {
        // Native replacement for the sidecar /embed probe: no engine installed -> typed failure, never a fake vector.
        IEmbeddingService svc = new UnavailableEmbeddingService();
        var ex = await Assert.ThrowsAsync<EmbeddingUnavailableException>(
            () => svc.EmbedAsync(new[] { "VAANI autonomous companion", "हिन्दी और Hinglish support" }[0], 64));
        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
        await Assert.ThrowsAsync<EmbeddingUnavailableException>(() => svc.EmbedAsync("हिन्दी और Hinglish support", 64));
    }
}
