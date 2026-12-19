using System.IO;
using System.Globalization;

namespace VAANI.Native.Tts;

/// <summary>Classic SAPI 5 via late-bound COM (no package needed). No boundary metadata: envelope only.</summary>
public sealed class SapiEngine : ISpeechSynthEngine
{
    public TtsEngineKind Kind => TtsEngineKind.Sapi;

    public static IEnumerable<VoiceInfo> ListVoices()
    {
        var result = new List<VoiceInfo>();
        RunSta(() =>
        {
            var t = Type.GetTypeFromProgID("SAPI.SpVoice");
            if (t is null) return;
            dynamic v = Activator.CreateInstance(t)!;
            dynamic tokens = v.GetVoices();
            int n = tokens.Count;
            for (int i = 0; i < n; i++)
            {
                dynamic tok = tokens.Item(i);
                string desc = tok.GetDescription();
                string lang = tok.GetAttribute("Language") ?? "";
                string gender = "";
                try { gender = tok.GetAttribute("Gender") ?? ""; } catch { }
                string tag = LcidToTag(lang);
                result.Add(new VoiceInfo(TtsEngineKind.Sapi, tok.Id, desc, tag, gender));
            }
        });
        return result;
    }

    public static string LcidToTag(string attr)
    {
        var first = attr.Split(';', ' ')[0];
        if (int.TryParse(first, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int lcid))
        {
            try { return new CultureInfo(lcid).Name; } catch { }
        }
        return "und";
    }

    public Task<SynthOutput> SynthesizeAsync(VoiceInfo voice, string text, double rate, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<SynthOutput>(TaskCreationOptions.RunContinuationsAsynchronously);
        string path = Path.Combine(Path.GetTempPath(), "vaani-sapi-" + Guid.NewGuid().ToString("N") + ".wav");
        var th = new Thread(() =>
        {
            try
            {
                var tv = Type.GetTypeFromProgID("SAPI.SpVoice") ?? throw new InvalidOperationException("SAPI.SpVoice not registered");
                var tf = Type.GetTypeFromProgID("SAPI.SpFileStream") ?? throw new InvalidOperationException("SAPI.SpFileStream not registered");
                dynamic v = Activator.CreateInstance(tv)!;
                dynamic fs = Activator.CreateInstance(tf)!;
                dynamic tokens = v.GetVoices();
                dynamic? chosen = null;
                int n = tokens.Count;
                for (int i = 0; i < n; i++) { dynamic tk = tokens.Item(i); if ((string)tk.Id == voice.Id) { chosen = tk; break; } }
                if (chosen is null) throw new InvalidOperationException($"SAPI voice not found: {voice.DisplayName}");
                v.Voice = chosen;
                v.Rate = (int)Math.Clamp(Math.Round(Math.Log2(Math.Max(0.1, rate)) * 4.0), -10, 10);
                fs.Open(path, 3, false); // SSFMCreateForWrite
                v.AudioOutputStream = fs;
                v.Speak(text, 0);
                fs.Close();
                tcs.SetResult(new SynthOutput(File.ReadAllBytes(path), Array.Empty<TtsTimingEvent>()));
            }
            catch (Exception ex) { tcs.TrySetException(ex); }
            finally { try { File.Delete(path); } catch { } }
        }) { IsBackground = true };
        th.SetApartmentState(ApartmentState.STA);
        th.Start();
        return tcs.Task;
    }

    private static void RunSta(Action a)
    {
        Exception? err = null;
        var th = new Thread(() => { try { a(); } catch (Exception ex) { err = ex; } }) { IsBackground = true };
        th.SetApartmentState(ApartmentState.STA);
        th.Start(); th.Join();
        if (err is not null) throw err;
    }
}
