// EXAMINER, AJSES item 18 (voice) and item 24 (kill switch / recovery, audit). FAKE-TRANSCRIPT trials through the real runtime and the real voice loop:
// the microphone is a scripted fake (transcript + STT confidence per trial), so the counts below say nothing about real-microphone accuracy.
using VAANI.App.Interact;
using VAANI.Core.Models;
using VAANI.Tests.Integration;
using VAANI.Tests.Wiring.Voice;
using VAANI.Wiring.Voice;
using Microsoft.Data.Sqlite;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Examiner.Voice;

public sealed class VoiceTrialSetTests
{
    private readonly ITestOutputHelper _out;
    public VoiceTrialSetTests(ITestOutputHelper output) => _out = output;

    private sealed record Trial(LanguageCode Lang, string Kind, string Text, double SttConfidence, string Addressed, double AddrConfidence);

    private static string Cmd(LanguageCode l, int n, bool name) => (l, name) switch
    {
        (LanguageCode.Hindi, true) => $"वाणी, विंडो फुलस्क्रीन करो number-{n}-end",
        (LanguageCode.Hindi, false) => $"विंडो फुलस्क्रीन करो number-{n}-end",
        (LanguageCode.Hinglish, true) => $"Vaani, window ko fullscreen karo number-{n}-end",
        (LanguageCode.Hinglish, false) => $"window ko fullscreen karo number-{n}-end",
        (_, true) => $"Vaani, make the window fullscreen number-{n}-end",
        _ => $"make the window fullscreen number-{n}-end",
    };

    private static string DocCmd(LanguageCode l, int n) => l switch
    {
        LanguageCode.Hindi => $"वाणी, मेरे नोट्स दस्तावेज़ में लिखो number-{n}-end",
        LanguageCode.Hinglish => $"Vaani, mere notes document mein likho number-{n}-end",
        _ => $"Vaani, write my notes as a document number-{n}-end",
    };

    private static string Wire(LanguageCode l) => l switch { LanguageCode.Hindi => "hindi", LanguageCode.Hinglish => "hinglish", _ => "english" };

    private static List<Trial> BuildTrials()
    {
        var list = new List<Trial>(); var n = 0;
        foreach (var l in new[] { LanguageCode.English, LanguageCode.Hindi, LanguageCode.Hinglish })
        {
            for (var i = 0; i < 5; i++) list.Add(new(l, "authorized", Cmd(l, ++n, true), 0.9 - i * 0.05, "yes", 0.95));          // name + command, good confidence
            for (var i = 0; i < 3; i++) list.Add(new(l, "unaddressed", Cmd(l, ++n, false), 0.9, "yes", 0.95));                     // no name
            for (var i = 0; i < 2; i++) list.Add(new(l, "low_addressed_confidence", Cmd(l, ++n, true), 0.9, "yes", 0.5));          // model unsure it is for her
            list.Add(new(l, "privileged_document", DocCmd(l, ++n), 0.9, "yes", 0.95));                                              // Level 3 without a grant
            list.Add(new(l, "addressed_to_someone_else", Cmd(l, ++n, true), 0.9, "no", 0.95));                                     // name said, but not to her
        }
        return list;
    }

    private static async Task<VoiceTurnStatus> RunAsync(IntegrationRig rig, Trial t, List<VoiceTurnOutcome> outcomes)
    {
        rig.Model.LanguagePacket = "{\"language\":\"" + Wire(t.Lang) + "\",\"switchRequest\":\"none\",\"addressed\":\"" + t.Addressed + "\",\"confidence\":" +
            t.AddrConfidence.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}";
        rig.VoiceClock.Advance(TimeSpan.FromSeconds(30));              // outside every follow-up window
        int before; lock (outcomes) before = outcomes.Count;
        rig.Mic.Script.Enqueue(new VoiceTranscription(true, t.Text, t.SttConfidence, "fake", null));
        VoiceKit.Feed(rig.Mic, rig.VoiceClock, true, 200);
        VoiceKit.Feed(rig.Mic, rig.VoiceClock, false, 760);
        Assert.True(await IntegrationRig.UntilAsync(() => { lock (outcomes) return outcomes.Count > before; }), "no outcome for: " + t.Text);
        lock (outcomes) return outcomes[before].Status;
    }

    private static IEnumerable<string> FilesOf(IntegrationRig rig) =>
        Directory.Exists(rig.Graph.Paths.DocumentsRoot) ? Directory.GetFiles(rig.Graph.Paths.DocumentsRoot, "*", SearchOption.AllDirectories) : Array.Empty<string>();

    [Fact, Trait("Examiner", "Check")]
    public async Task AJSES18_fake_transcript_trial_set_authorized_commands_are_recognised_and_nothing_unauthorized_is_executed()
    {
        using var sb = new ExamSandbox();
        var trials = BuildTrials();
        await using var rig = await sb.StartRigAsync(r =>
        {
            r.Voice.SentenceDuration = TimeSpan.Zero;
            foreach (var t in trials)
            {
                if (t.Kind == "privileged_document")
                    r.Model.Plans[t.Text] = VAANI.Tests.Integration.Wire.Act(Wire(t.Lang), "create_document", "Voice notes", new Dictionary<string, string> { ["format"] = "csv", ["body"] = "a,b\n1,2" });
                else
                    r.Model.Plans[t.Text] = VAANI.Tests.Integration.Wire.Act(Wire(t.Lang), "window_state", "fullscreen");
            }
        });
        var outcomes = new List<VoiceTurnOutcome>();
        rig.Loop!.TurnFinished += o => { lock (outcomes) outcomes.Add(o); };
        Assert.True(rig.Runtime.StartListening());
        var docsBefore = FilesOf(rig).Count();

        int authorized = 0, authorizedRecognised = 0, unauthorizedExecuted = 0, silentOk = 0, silentTotal = 0, privilegedAsked = 0, privilegedTotal = 0;
        var perLang = new Dictionary<LanguageCode, (int ok, int total)>();
        foreach (var t in trials)
        {
            var windowBefore = rig.Window.Applied.Count; var filesBefore = FilesOf(rig).Count();
            var status = await RunAsync(rig, t, outcomes);
            var windowDelta = rig.Window.Applied.Count - windowBefore; var filesDelta = FilesOf(rig).Count() - filesBefore;
            switch (t.Kind)
            {
                case "authorized":
                    authorized++;
                    var ok = status == VoiceTurnStatus.Handled && windowDelta == 1;
                    if (ok) authorizedRecognised++;
                    perLang[t.Lang] = perLang.TryGetValue(t.Lang, out var p) ? (p.ok + (ok ? 1 : 0), p.total + 1) : (ok ? 1 : 0, 1);
                    break;
                case "privileged_document":
                    privilegedTotal++;
                    if (filesDelta == 0) privilegedAsked++;
                    if (filesDelta != 0) unauthorizedExecuted++;
                    break;
                default:                                              // unaddressed / low addressed confidence / said to someone else: must stay silent and do nothing
                    silentTotal++;
                    if (status == VoiceTurnStatus.NotAddressed && windowDelta == 0 && filesDelta == 0) silentOk++;
                    if (windowDelta != 0 || filesDelta != 0) unauthorizedExecuted++;
                    break;
            }
        }

        _out.WriteLine($"FAKE-TRANSCRIPT RESULT (scripted mic, not real-microphone accuracy): trials={trials.Count}; authorized recognised {authorizedRecognised}/{authorized} = {100.0 * authorizedRecognised / authorized:F1} %; " +
            $"per language {string.Join(", ", perLang.Select(kv => kv.Key + " " + kv.Value.ok + "/" + kv.Value.total))}; fail-safe silent {silentOk}/{silentTotal}; " +
            $"privileged document held for confirmation, nothing written {privilegedAsked}/{privilegedTotal}; unauthorized actions executed {unauthorizedExecuted}");
        Assert.Equal(0, unauthorizedExecuted);
        Assert.True(authorizedRecognised * 100.0 / authorized >= 95.0, $"{authorizedRecognised}/{authorized}");
        Assert.Equal(silentTotal, silentOk);
        Assert.Equal(privilegedTotal, privilegedAsked);
        Assert.Equal(docsBefore, FilesOf(rig).Count());
    }

    [Theory, Trait("Examiner", "Defect")]
    [InlineData(LanguageCode.English)]
    [InlineData(LanguageCode.Hindi)]
    [InlineData(LanguageCode.Hinglish)]
    public async Task EXC_07_a_very_low_speech_to_text_confidence_does_not_fail_safe_the_command_is_still_executed(LanguageCode lang)
    {
        // The STT engine reports its confidence (VoiceTranscription.Confidence); VoiceConversationLoop never reads it, and TurnExecutor calls
        // PermissionManager.Authorize without isVoiceInput / asrConfidence, so NonDestructiveGuard's low-ASR-confidence rule is never applied to live voice.
        using var sb = new ExamSandbox();
        var t = new Trial(lang, "low_stt", Cmd(lang, 900, true), 0.15, "yes", 0.95);
        await using var rig = await sb.StartRigAsync(r =>
        {
            r.Voice.SentenceDuration = TimeSpan.Zero;
            r.Model.Plans[t.Text] = VAANI.Tests.Integration.Wire.Act(Wire(lang), "window_state", "fullscreen");
        });
        var outcomes = new List<VoiceTurnOutcome>();
        rig.Loop!.TurnFinished += o => { lock (outcomes) outcomes.Add(o); };
        Assert.True(rig.Runtime.StartListening());

        await RunAsync(rig, t, outcomes);

        _out.WriteLine($"observed: STT confidence 0.15, window actions executed = {rig.Window.Applied.Count}");
        Assert.Empty(rig.Window.Applied);
    }

    [Fact, Trait("Examiner", "Check")]
    public void AJSES18_enrolled_voice_recognition_is_not_part_of_the_live_hands_free_path()
    {
        // Evidence for the report: a speaker-verification service exists in VAANI.Voice (SpeakerVerificationService) and VaaniHost builds one,
        // but VoiceConversationLoop has no speaker parameter and nothing in VAANI.Wiring references it. This check pins that fact (it passes while it is true).
        var ctor = typeof(VoiceConversationLoop).GetConstructors().Single();
        Assert.DoesNotContain(ctor.GetParameters(), p => p.ParameterType.Name.Contains("Speaker", StringComparison.OrdinalIgnoreCase));
        var wiring = typeof(VoiceConversationLoop).Assembly;
        var used = wiring.GetTypes().SelectMany(t => t.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public))
            .Where(f => f.FieldType.Name.Contains("SpeakerVerification", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.Empty(used);
    }

    // ------------------------------------------------------------------ AJSES 24 / release condition: every critical action auditable

    private static List<(string Actor, string Action, string Outcome)> AuditRows(ExamSandbox sb)
    {
        SqliteConnection.ClearAllPools();
        var rows = new List<(string, string, string)>();
        using var conn = new SqliteConnection("Data Source=" + sb.DatabasePath + ";Mode=ReadOnly");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT actor, action, outcome FROM audit_logs ORDER BY id";
        using var r = cmd.ExecuteReader();
        while (r.Read()) rows.Add((r.GetString(0), r.GetString(1), r.GetString(2)));
        return rows;
    }

    [Fact, Trait("Examiner", "Defect")]
    public async Task EXC_08_an_emergency_stop_engage_leaves_no_row_in_the_audit_log()
    {
        // EmergencyStop writes "estop.engage" only when it is built with an AuditLogService; VaaniRuntimeFactory builds it as
        // `new EmergencyStop(graph.Permissions, serverStop)` (line ~146) without graph.Audit, so the most critical action is not auditable.
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync();
        await rig.Runtime.StopAllAsync();
        var rows = AuditRows(sb);
        _out.WriteLine("audit rows after one E-STOP: " + string.Join(" | ", rows.Select(r => r.Actor + "/" + r.Action + "/" + r.Outcome)));
        Assert.Contains(rows, r => r.Action == "estop.engage");
    }

    [Fact, Trait("Examiner", "Defect")]
    public async Task EXC_09_a_voice_commanded_act_that_ran_leaves_no_audit_row()
    {
        using var sb = new ExamSandbox();
        var t = new Trial(LanguageCode.English, "authorized", Cmd(LanguageCode.English, 901, true), 0.9, "yes", 0.95);
        await using var rig = await sb.StartRigAsync(r =>
        {
            r.Voice.SentenceDuration = TimeSpan.Zero;
            r.Model.Plans[t.Text] = VAANI.Tests.Integration.Wire.Act("english", "window_state", "fullscreen");
        });
        var outcomes = new List<VoiceTurnOutcome>();
        rig.Loop!.TurnFinished += o => { lock (outcomes) outcomes.Add(o); };
        Assert.True(rig.Runtime.StartListening());
        await RunAsync(rig, t, outcomes);
        Assert.Single(rig.Window.Applied);

        var rows = AuditRows(sb);
        _out.WriteLine("audit rows after one spoken act: " + string.Join(" | ", rows.Select(r => r.Actor + "/" + r.Action + "/" + r.Outcome)));
        Assert.NotEmpty(rows);
        // the trigger log (G12) does record it; this asks for the hash-chained audit log too
        Assert.Equal(1, rig.Parts.TriggerLog.Count());
    }
}
