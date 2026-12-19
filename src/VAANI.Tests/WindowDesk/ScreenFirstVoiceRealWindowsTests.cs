// LIVE, owner request 2026-12-16: "open multiple windows, in voice mode ask to go back to the previous layout, like the Skydive tests".
// REAL pieces: three real top-level windows in OTHER processes (they appear on the desktop), the real Win32WindowDesk, the real Work Trail, the real runtime graph, the real
// fine-tuned 2B (llama-server on CPU, hosting DOWN), and the real offline Whisper model hearing real speech (Windows' own voice says each sentence into a WAV).
// NOT real: no microphone (the speech comes from a WAV, not from a person in the room) and no loudspeaker. The window rectangles are read back with independent Win32 calls.
// Opt-in: VAANI_REALWINDOW_TESTS=1 + VAANI_LIVE_SCREENBRAIN_GGUF + VAANI_LIVE_LLAMA_SERVER (and the Whisper model on this PC).
using System.Diagnostics;
using System.Runtime.InteropServices;
using VAANI.Core.Models;
using VAANI.Native.Screen;
using VAANI.Native.SelfBrain;
using VAANI.Native.Stt;
using VAANI.Tests.Integration;
using VAANI.Tests.SelfBrainLadder;
using VAANI.Wiring.Voice;
using VAANI.Brain.Gateway;
using VAANI.Brain.Gateway.Http;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.WindowDesk;

public class ScreenFirstVoiceRealWindowsTests(ITestOutputHelper output)
{
    private static string? Gguf => Environment.GetEnvironmentVariable("VAANI_LIVE_SCREENBRAIN_GGUF");
    private static string? Server => Environment.GetEnvironmentVariable("VAANI_LIVE_LLAMA_SERVER");
    private const string WhisperPath = @"%LOCALAPPDATA%\Vaani\models\whisper-ggml\ggml-large-v3-turbo-q5_0.bin";
    private static bool Enabled => Environment.GetEnvironmentVariable("VAANI_REALWINDOW_TESTS") == "1" && Gguf is { Length: > 0 } && Server is { Length: > 0 }
        && File.Exists(Gguf) && File.Exists(Server) && File.Exists(WhisperPath);

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindow(string? cls, string title);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint h, out RECT r);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int hh, uint flags);

    /// <summary>Hosting down (port 8780 refuses); every other loopback call (the self brain's llama-server) goes over the real network stack.</summary>
    private sealed class ScreenFirstLiveTransport(ScriptedModelTransport inner, HttpClientTransport real) : IHttpTransport
    {
        private static bool IsSelf(HttpTransportRequest r) => r.Url.IsLoopback && r.Url.Port != 8780;
        public Task<HttpTransportResponse> SendAsync(HttpTransportRequest request, CancellationToken ct)
        {
            if (request.Url.IsLoopback && request.Url.Port == 8780) throw new HttpRequestException("connection refused (hosting is down in this test)");
            return IsSelf(request) ? real.SendAsync(request, ct) : inner.SendAsync(request, ct);
        }
        public Task<HttpTransportStream> OpenStreamAsync(HttpTransportRequest request, CancellationToken ct) =>
            IsSelf(request) ? real.OpenStreamAsync(request, ct) : inner.OpenStreamAsync(request, ct);
    }

    private static Process StartWindow(string title, int x, int y, int w, int h)
    {
        var script = "Add-Type -AssemblyName System.Windows.Forms; $f = New-Object System.Windows.Forms.Form; $f.Text = '" + title + "'; $f.StartPosition = 'Manual'; "
            + $"$f.Location = New-Object System.Drawing.Point({x},{y}); $f.Size = New-Object System.Drawing.Size({w},{h}); $f.TopMost = $false; [System.Windows.Forms.Application]::Run($f)";
        return Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -WindowStyle Hidden -Command \"" + script + "\"") { UseShellExecute = false, CreateNoWindow = true })!;
    }

    private static async Task<nint> WaitWindow(string title)
    {
        for (var i = 0; i < 100; i++) { var h = FindWindow(null, title); if (h != 0) return h; await Task.Delay(100); }
        throw new TimeoutException("window never appeared: " + title);
    }

    private static (int X, int Y, int W, int H) Rect(nint h) { GetWindowRect(h, out var r); return (r.L, r.T, r.R - r.L, r.B - r.T); }

    /// <summary>Windows' own voice says the sentence into a WAV (hidden child process); the offline Whisper model hears it. Returns what was heard.</summary>
    private static async Task<(string Text, double Conf, long Ms)> HearAsync(WhisperNetTranscriber whisper, string said, string dir, int rate = 0, string lang = "hinglish")
    {
        var wav = Path.Combine(dir, "say-" + Guid.NewGuid().ToString("N")[..6] + ".wav");
        var safe = said.Replace("'", "''");
        var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -WindowStyle Hidden -Command \"Add-Type -AssemblyName System.Speech; "
            + "$s = New-Object System.Speech.Synthesis.SpeechSynthesizer; $s.Rate = " + rate + ";  $s.SetOutputToWaveFile('" + wav + "'); $s.Speak('" + safe + "'); $s.Dispose()\"") { CreateNoWindow = true, UseShellExecute = false };
        using (var p = Process.Start(psi)!) await p.WaitForExitAsync();
        var sw = Stopwatch.StartNew();
        var r = await whisper.TranscribeWavAsync(await File.ReadAllBytesAsync(wav), lang);
        return (r.Succeeded ? r.Transcript.Trim() : "(not heard: " + r.Error + ")", r.Confidence, sw.ElapsedMilliseconds);
    }

    [Fact, Trait("Category", "Live")]
    public async Task Voice_asks_to_arrange_three_real_windows_then_go_back_to_the_previous_layout()
    {
        if (!Enabled) { output.WriteLine("LIVE-NOT-RUN: needs VAANI_REALWINDOW_TESTS=1, VAANI_LIVE_SCREENBRAIN_GGUF, VAANI_LIVE_LLAMA_SERVER and the Whisper model."); return; }
        var tag = Guid.NewGuid().ToString("N")[..4];
        string tNotes = "Vaani Demo Notes " + tag, tMail = "Vaani Demo Mail " + tag, tSheet = "Vaani Demo Sheet " + tag;
        var procs = new List<Process>
        {
            StartWindow(tNotes, 120, 140, 520, 360), StartWindow(tMail, 300, 220, 520, 360), StartWindow(tSheet, 480, 300, 520, 360),
        };
        using var temp = new IntTemp();
        using var whisper = new WhisperNetTranscriber(k => k == WhisperNetTranscriber.SettingModelPath ? WhisperPath : null);
        try
        {
            var hNotes = await WaitWindow(tNotes); var hMail = await WaitWindow(tMail); var hSheet = await WaitWindow(tSheet);
            await Task.Delay(800);
            var (rn0, rm0, rs0) = (Rect(hNotes), Rect(hMail), Rect(hSheet));
            output.WriteLine($"start: notes {rn0} | mail {rm0} | sheet {rs0}");

            var opts = new SelfBrainServerOptions(Server!, Gguf!) { MinFreeRamBytes = 1L << 30, Threads = Math.Max(2, Environment.ProcessorCount / 2) };
            await using var brain = new SelfBrainServer(opts);
            var real = new HttpClientTransport(HttpClientTransport.CreateDefaultClient());
            await using var rig = await IntegrationRig.StartAsync(temp, r =>
            {
                r.Options.Transport = new ScreenFirstLiveTransport(r.Model, real);
                r.Options.SelfBrainLadder = true; r.Options.SelfBrain = brain; r.Options.WebLookup = new FakeWebLookup();
                r.Options.ScreenFirst = true;                                                    // WindowDesk stays null = the REAL Win32WindowDesk
            }, voice: false);
            rig.UseLanguage(LanguageCode.Hinglish);
            await brain.EnsureReadyAsync(CancellationToken.None);

            async Task<string> Voice(string said, int rate = 0, string lang = "hinglish")
            {
                var heard = await HearAsync(whisper, said, temp.Dir, rate, lang);
                var sw = Stopwatch.StartNew();
                using var _ = VoiceTurnContext.Begin(new VoiceHeard(heard.Conf, "whisper.net"));
                var res = await rig.Runtime.HandleVoiceTurnAsync(heard.Text, LanguageCode.Hinglish, CancellationToken.None);
                output.WriteLine($"SAID \"{said}\" | HEARD \"{heard.Text}\" (conf {heard.Conf:0.00}, whisper {heard.Ms} ms) | VAANI ({sw.ElapsedMilliseconds} ms): {res.ReplyText}");
                return res.ReplyText ?? "";
            }

            // 1. a voice order: asked first, nothing moved before the yes
            await Voice("Vaani demo notes and demo mail ko side by side laga do");
            Assert.Equal(rn0, Rect(hNotes)); Assert.Equal(rm0, Rect(hMail));
            // 2. the spoken yes: the two REAL windows move
            await Voice("haan karo");
            var (rn1, rm1) = (Rect(hNotes), Rect(hMail));
            output.WriteLine($"after the yes: notes {rn1} | mail {rm1} | sheet (untouched) {Rect(hSheet)}");
            Assert.NotEqual(rn0, rn1); Assert.NotEqual(rm0, rm1);
            Assert.True(Math.Abs(rn1.Y - rm1.Y) <= 40 && Math.Abs((rn1.X + rn1.W) - rm1.X) <= 60 || Math.Abs((rm1.X + rm1.W) - rn1.X) <= 60, "the two windows should be side by side");
            Assert.Equal(rs0, Rect(hSheet));                                                      // the third window was not named: not touched
            // the synthetic English voice gets a low Whisper confidence on some phrasings (measured: 0.47 on a correctly heard sentence). Vaani refuses to act below the
            // voice-confidence minimum - that is the safe behaviour, not a bug - so each step tries phrasings in order and uses the first the speech engine is sure about.
            // a phrasing is used only when the engine is sure (>= Vaani's own voice minimum, 0.60) AND what it heard really contains the key words (Whisper sometimes hallucinates text with a high confidence)
            async Task<string> VoiceSure(string[] mustHear, params string[] candidates)
            {
                foreach (var said in candidates)
                    foreach (var rate in new[] { 0, -2, -1 })
                    {
                        var heard = await HearAsync(whisper, said, temp.Dir, rate, "en");
                        var low = heard.Text.ToLowerInvariant();
                        if (heard.Conf >= VAANI.Security.PermissionManager.DefaultVoiceMinConfidence && mustHear.All(w => low.Contains(w))) return await Voice(said, rate, "en");
                        output.WriteLine($"SKIPPED \"{said}\" (rate {rate}): heard \"{heard.Text}\" confidence {heard.Conf:0.00}");
                    }
                throw new InvalidOperationException("no phrasing was heard well enough: " + string.Join(" | ", candidates));
            }

            // 3. a second voice order on a different pair: sheet + mail side by side
            await VoiceSure(new[] { "demo sheet", "demo mail" }, "Vaani, arrange demo sheet and demo mail side by side", "Vaani, place demo sheet and demo mail next to each other", "Vaani, put demo mail and demo sheet side by side");
            await Voice("haan karo");
            var (rm2, rs2) = (Rect(hMail), Rect(hSheet));
            output.WriteLine($"after the second order: mail {rm2} | sheet {rs2} | notes {Rect(hNotes)}");
            Assert.NotEqual(rs0, rs2);                                                            // the sheet moved (the mail was already in the right half)
            Assert.True(Math.Abs(rs2.Y - rm2.Y) <= 40, "sheet and mail should be side by side");
            // 4. go back by voice: the LAST layout change is undone (mail returns to where the first order put it, sheet to where it started)
            await VoiceSure(new[] { "undo" }, "Vaani, undo that", "Vaani, undo the last window change");
            await Voice("haan karo");
            var (rm3, rs3) = (Rect(hMail), Rect(hSheet));
            output.WriteLine($"after the first go-back: mail {rm3} (was {rm1} after order 1) | sheet {rs3} (started {rs0})");
            Assert.True(Math.Abs(rs3.X - rs0.X) <= 30 && Math.Abs(rs3.W - rs0.W) <= 30, "the sheet window should be back where it started");
            Assert.True(Math.Abs(rm3.X - rm1.X) <= 30 && Math.Abs(rm3.W - rm1.W) <= 30, "the mail window should be back where the first order put it");
            // 5. go back once more: the first order is undone too
            await VoiceSure(new[] { "undo" }, "Vaani, undo that", "Vaani, undo the last window change");
            await Voice("haan karo");
            var (rn4, rm4) = (Rect(hNotes), Rect(hMail));
            output.WriteLine($"after the second go-back: notes {rn4} | mail {rm4}   (started at {rn0} | {rm0})");
            Assert.True(Math.Abs(rn4.X - rn0.X) <= 30 && Math.Abs(rn4.W - rn0.W) <= 30, "notes should be back where it started");
            Assert.True(Math.Abs(rm4.X - rm0.X) <= 30 && Math.Abs(rm4.W - rm0.W) <= 30, "mail should be back where it started");
        }
        finally { foreach (var p in procs) { try { if (!p.HasExited) p.Kill(true); } catch { } p.Dispose(); } }
    }
}
