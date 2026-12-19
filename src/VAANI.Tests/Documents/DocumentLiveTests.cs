// Owner 2026-12-15 ("every document"): the REAL engines on real files. Pictures (PNG, a two-page TIFF) through Windows' offline OCR; a recording
// (Windows' own text-to-speech voice, saved as WAV and encoded to AAC .m4a by Media Foundation) through Vaani's offline Whisper model. Skipped
// honestly when the OCR language / the speech model is not on this PC.
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VAANI.Native.Stt;
using VAANI.Storage;
using VAANI.Wiring.Documents;
using Xunit;

namespace VAANI.Tests.Documents;

public sealed class DocumentLiveTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-doclive-" + Guid.NewGuid().ToString("N"));

    public DocumentLiveTests() => Directory.CreateDirectory(_dir);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (Exception) { } }

    private static bool EnglishOcr()
    {
        try { return VAANI.Native.Screen.WindowsOcr.Languages().HasEnglish; } catch (Exception) { return false; }
    }

    /// <summary>Pages rendered as pictures (black text on white) and saved by <paramref name="encoder"/> (one frame per page).</summary>
    private static void SavePages(string path, Func<BitmapEncoder> encoder, params string[] pages)
    {
        Exception? ex = null;
        var t = new Thread(() =>
        {
            try
            {
                var enc = encoder();
                // the first TextBlock rendered on a fresh thread can come out without its glyphs ready: render once and throw it away
                var warm = new TextBlock { Text = "warm up", FontFamily = new FontFamily("Arial"), FontSize = 56 };
                warm.Measure(new Size(800, 200)); warm.Arrange(new Rect(warm.DesiredSize));
                new RenderTargetBitmap(400, 100, 96, 96, PixelFormats.Pbgra32).Render(warm);
                foreach (var text in pages)
                {
                    var tb = new TextBlock { Text = text, FontFamily = new FontFamily("Arial"), FontSize = 56, Foreground = Brushes.Black, Background = Brushes.White, Padding = new Thickness(60) };
                    tb.Measure(new Size(1800, 1000)); tb.Arrange(new Rect(tb.DesiredSize));
                    var rtb = new RenderTargetBitmap((int)Math.Ceiling(tb.DesiredSize.Width), (int)Math.Ceiling(tb.DesiredSize.Height), 96, 96, PixelFormats.Pbgra32);
                    rtb.Render(tb);
                    enc.Frames.Add(BitmapFrame.Create(rtb));
                }
                using var fs = File.Create(path);
                enc.Save(fs);
            }
            catch (Exception e) { ex = e; }
        });
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
        if (ex is not null) throw new InvalidOperationException("render failed", ex);
    }

    /// <summary>True when the rendered picture has dark pixels (WPF draws no glyphs while the Windows session is disconnected).</summary>
    private static bool HasInk(string png)
    {
        var ok = false;
        var t = new Thread(() =>
        {
            var d = new PngBitmapDecoder(new Uri(png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            var f = new FormatConvertedBitmap(d, PixelFormats.Bgra32, null, 0);
            var px = new byte[f.PixelWidth * f.PixelHeight * 4];
            f.CopyPixels(px, f.PixelWidth * 4, 0);
            for (var i = 0; i < px.Length; i += 4) if (px[i] < 100 && px[i + 1] < 100 && px[i + 2] < 100 && px[i + 3] > 200) { ok = true; break; }
        });
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
        return ok;
    }

    [Fact, Trait("Category", "Live")]
    public void A_photo_of_a_page_and_every_page_of_a_tiff_are_read_by_windows_ocr()
    {
        if (!EnglishOcr()) return;   // no English OCR language on this PC: nothing to prove here
        var hooks = new DocumentHooks(VAANI.Native.Screen.WindowsOcr.RecognizeEncodedImageAsync, null);
        SavePages(Path.Combine(_dir, "receipt.png"), () => new PngBitmapEncoder(), "RECEIPT 9182\nPaid to Lucknow depot");
        if (!HasInk(Path.Combine(_dir, "receipt.png"))) return;   // a disconnected Windows session renders no glyphs: nothing to read here
        var png = DocumentText.Extract(Path.Combine(_dir, "receipt.png"), default, hooks);
        Assert.Equal("ocr", png.Method);
        Assert.True(png.Text.Contains("RECEIPT 9182"), png.Text + " | " + png.Why);
        Assert.Contains("Lucknow", png.Text);
        SavePages(Path.Combine(_dir, "fax.tiff"), () => new TiffBitmapEncoder(), "First page Kanpur 1234", "Second page Agra 5678");
        var tif = DocumentText.Extract(Path.Combine(_dir, "fax.tiff"), default, hooks);
        using (var fs = File.OpenRead(Path.Combine(_dir, "fax.tiff"))) Assert.Equal(2, new TiffBitmapDecoder(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.Count);
        Assert.True(tif.Text.Contains("Kanpur 1234") && tif.Text.Contains("Agra 5678"), tif.Text + " / " + tif.Why);   // the second frame is read too
    }

    private static string? WhisperModel()
    {
        var fromEnv = Environment.GetEnvironmentVariable("VAANI_DOC_LIVE_WHISPER");
        if (fromEnv is { Length: > 0 } && File.Exists(fromEnv)) return fromEnv;
        const string local = @"%LOCALAPPDATA%\Vaani\models\whisper-ggml\ggml-large-v3-turbo-q5_0.bin";
        return File.Exists(local) ? local : null;
    }

    [Fact, Trait("Category", "Live")]
    public async Task A_recording_is_turned_into_text_by_the_offline_speech_model()
    {
        if (WhisperModel() is not { } model) return;   // no Whisper model on this PC
        var wav = Path.Combine(_dir, "memo.wav");
        // Windows' own voice says a sentence into a WAV (a hidden child process, no window, no focus)
        var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -WindowStyle Hidden -Command \"Add-Type -AssemblyName System.Speech; "
            + "$s = New-Object System.Speech.Synthesis.SpeechSynthesizer; $s.Rate = -1; $s.SetOutputToWaveFile('" + wav + "'); "
            + "$s.Speak('The delivery to the Lucknow warehouse is on Monday morning.'); $s.Dispose()\"") { CreateNoWindow = true, UseShellExecute = false };
        using (var p = Process.Start(psi)!) { await p.WaitForExitAsync(); }
        if (!File.Exists(wav) || new FileInfo(wav).Length < 10_000) return;   // no voice installed
        // the same speech as AAC in an .m4a (a different decoder path through Media Foundation)
        var m4a = Path.Combine(_dir, "memo.m4a");
        using (var reader = new NAudio.Wave.WaveFileReader(wav)) NAudio.Wave.MediaFoundationEncoder.EncodeToAac(reader, m4a);

        using var whisper = new WhisperNetTranscriber(k => k == WhisperNetTranscriber.SettingModelPath ? model : null);
        var hooks = new DocumentHooks(null, MediaTranscription.For(whisper));
        foreach (var file in new[] { wav, m4a })
        {
            var x = DocumentText.Extract(file, default, hooks);
            Assert.True(x.HasText, file + ": " + x.Why);
            Assert.Equal("speech", x.Method);
            Assert.Contains("Lucknow", x.Text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Monday", x.Text, StringComparison.OrdinalIgnoreCase);
        }
    }
}
