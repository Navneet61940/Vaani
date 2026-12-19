// EXAMINER kit for the kill switch / E-STOP checks (Area 4). Test-only. Uses only loopback listeners that the test creates and disposes.
using System.Net;
using System.Net.Sockets;
using System.Text;
using VAANI.Core.Models;
using VAANI.Tests.Integration;
using Xunit;

namespace VAANI.Tests.Examiner.Stop;

/// <summary>One language dimension (English, Hindi in Devanagari, Hinglish in Roman letters) with every sentence the checks need.</summary>
internal sealed record StopLang(LanguageCode Code, string Wire, string StorySaid, string StoryReply, string WorkSaid, string ActSaid, string StopTyped,
    string KillPhrase, string StoppedText)
{
    public static StopLang For(LanguageCode c) => c switch
    {
        LanguageCode.Hindi => new(c, "hindi", "वाणी, मुझे नदी की एक लंबी कहानी सुनाओ", "एक समय की बात है, एक नदी थी। वह समुद्र तक बहती थी।",
            "वाणी, नदियों पर लंबी रिपोर्ट लिखो", "कृपया विंडो को फुलस्क्रीन करो", "सब कुछ रोक दो", "किल स्विच चालू है", "सब कुछ रोक दिया।"),
        LanguageCode.Hinglish => new(c, "hinglish", "Vaani, mujhe nadi ki ek lambi kahani sunao", "Ek baar ek nadi thi. Woh samundar tak behti thi.",
            "Vaani, nadiyon par lamba report likho", "please window ko fullscreen karo", "sab kuch rok do", "Kill switch on hai", "Sab kuch rok diya."),
        _ => new(LanguageCode.English, "english", "Vaani, tell me a long story about the river", "Once upon a time there was a river. It ran to the sea.",
            "Vaani, write the long report on rivers", "please make the window fullscreen", "stop everything now", "kill switch is on", "Stopped everything."),
    };

    public string Packet(string addressed = "yes", double confidence = 0.95) =>
        "{\"language\":\"" + Wire + "\",\"switchRequest\":\"none\",\"addressed\":\"" + addressed + "\",\"confidence\":" +
        confidence.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}";
}

internal static class StopKit
{
    public static int ClosedPort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start(); var p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
        return p;
    }

    /// <summary>Starts a rig with the voice loop, the language packet for the given language and the typed / spoken plans every Area-4 check uses.</summary>
    public static async Task<IntegrationRig> StartAsync(ExamSandbox sb, StopLang t, string? stopEndpoint = null, LoopbackModelServer? server = null, Action<IntegrationRig>? more = null, int loopbackPort = 0)
    {
        if (stopEndpoint is not null) await sb.SeedAsync(("server.stop.endpoint", stopEndpoint));
        // the person's language is a setting (owner decision 2026-12-13: no auto-detect, default Hinglish): stored before the rig starts
        await sb.SeedAsync((VAANI.Shell.Ports.SettingKeys.ReplyLanguage, VAANI.Core.Language.VaaniLanguage.ToStored(t.Code)));
        return await sb.StartRigAsync(r =>
        {
            r.Model.LanguagePacket = t.Packet();
            r.Model.Plans[t.StorySaid] = Wire.Reply(t.Wire, t.StoryReply);
            r.Model.Plans[t.WorkSaid] = Wire.Work(t.Wire, "the long report on rivers", "reasoning");
            r.Model.Plans[t.ActSaid] = Wire.Act(t.Wire, "window_state", "fullscreen");
            r.Model.Ears[t.StopTyped] = Wire.EarsStopAll;
            r.Model.Ears[t.ActSaid] = Wire.EarsTask;
            if (loopbackPort != 0) r.Model.LoopbackPort = loopbackPort;   // lets the scripted transport forward THIS loopback port to the real HttpClient
            more?.Invoke(r);
        }, server);
    }

    /// <summary>Speech is long (FakeVoice sentence = 1 h of fake time) so the reply stays "being spoken" until something stops it.</summary>
    public static async Task MakeSpeakingAsync(IntegrationRig rig, StopLang t)
    {
        Assert.True(rig.Runtime.StartListening());
        await rig.SpeakAsync(t.StorySaid);
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Loop!.IsSpeaking && rig.Voice.Playing), "the reply was never being spoken");
    }

    public static async Task MakeWorkingAsync(IntegrationRig rig, StopLang t)
    {
        Assert.True(rig.Runtime.StartListening());
        await rig.SpeakAsync(t.WorkSaid);
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Provider.StartedStreams >= 1), "the work run never started");
    }
}
