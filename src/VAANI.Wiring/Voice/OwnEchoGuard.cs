// Owner QA 2026-12-18: "some time self words send to Vaani". There is no acoustic echo cancellation, so her own voice can come back through the microphone as a sentence.
// A real speech-recognition result that is (nearly) only words she said in the last 25 seconds is her own echo.
namespace VAANI.Wiring.Voice;

public sealed class OwnEchoGuard
{
    private readonly Queue<(long At, HashSet<string> Words)> _recent = new();
    private readonly Func<long> _now;
    private static readonly char[] Split = " \t\r\n,.;:!?।-()\"'/".ToCharArray();
    public OwnEchoGuard(Func<long>? nowMs = null) => _now = nowMs ?? (() => Environment.TickCount64);
    private static HashSet<string> WordsOf(string t) => t.Split(Split, StringSplitOptions.RemoveEmptyEntries).Select(w => w.ToLowerInvariant()).ToHashSet();

    public void Note(string sentence) { lock (_recent) { _recent.Enqueue((_now(), WordsOf(sentence))); while (_recent.Count > 12) _recent.Dequeue(); } }

    /// <summary>True when 3 or more words were heard and at least 75 % of them are words Vaani said in the last 25 seconds.</summary>
    public bool IsEcho(string heardText, double share = 0.75)
    {
        var heard = WordsOf(heardText); if (heard.Count < 3) return false;
        var now = _now(); var pool = new HashSet<string>();
        lock (_recent) foreach (var (at, words) in _recent) if (now - at <= 25_000) pool.UnionWith(words);
        return pool.Count > 0 && heard.Count(pool.Contains) >= Math.Ceiling(heard.Count * share);
    }
}

/// <summary>Lets things that speak on their own (Live Mode) tell the voice loop that Vaani is talking. Set once by the runtime factory.</summary>
public static class SpeechEcho
{
    public static VoiceConversationLoop? Loop { get; set; }
    public static void Note(string text) { try { Loop?.NoteExternalSpeech(text); } catch (Exception) { } }
}
