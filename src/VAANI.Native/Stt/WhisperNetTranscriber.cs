// Native speech-to-text over Whisper.net (whisper.cpp). Model: ggml file at setting `stt.model.path`.
// Never downloads a model. No model => typed failure "speech model not installed: ..." (app stays typed-only).
// Language tags: "en" (decoded as en), "hi" and "hinglish" (decoded as hi; Hinglish labelled best effort). Owner decision 2026-12-13: there is
// NO language auto-detect - a missing, empty, "auto" or unknown tag means Hinglish (decoded as hi), and no detection call is made. Only Mic Lab's
// explicit experiment tag <see cref="LabAutoDetectTag"/> still lets Whisper detect (a lab tool, never Vaani's runtime).
using VAANI.App.Interact;
using VAANI.Native.Mic;
using Whisper.net;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace VAANI.Native.Stt;

/// <summary>Typed speech-to-text preflight result (VAANI.Wiring adapts it to its own ISttAvailability: Native cannot reference Wiring).</summary>
public enum SttProbeKind { Installed, NotConfigured, ModelMissing, ModelInvalid, RuntimeMissing }

public sealed record SttProbe(SttProbeKind Kind, string? Reason, string? ModelPath);

/// <summary>Result of looking for the native whisper library (whisper.dll from the Whisper.net.Runtime package or a hand-placed copy).</summary>
public sealed record WhisperRuntimeProbe(bool Found, string? Detail);

/// <summary>Optional decode settings (Mic Lab). All null = the engine defaults used by the app. Prompt = Whisper initial prompt (WithPrompt);
/// Temperature = sampling temperature (WithTemperature); BeamSize = beam search width (WithBeamSearchSamplingStrategy + WithBeamSize), null/less than 2 = greedy default.</summary>
public sealed record WhisperDecodeOptions(string? Prompt = null, float? Temperature = null, int? BeamSize = null);

public sealed class WhisperNetTranscriber : IDisposable, IWavTranscriber
{
    /// <summary>The Error text of a transcription that ran fine but recognised nothing.</summary>
    public const string NoSpeechError = "no speech recognised";
    /// <summary>whisper.cpp ggml file magic 0x67676d6c ("ggml", read as a little-endian int32). Whisper.net 1.9.1 loads ggml model files only; a GGUF file is refused.</summary>
    public const uint GgmlMagic = 0x67676d6c;
    public const long MinModelBytes = 1024 * 1024;

    public const string SettingModelPath = "stt.model.path";
    public const double MinSeconds = 0.2;

    private readonly Func<string, string?> _settings;
    private readonly object _gate = new();
    private WhisperFactory? _factory;
    private string? _loadedPath;

    private readonly Func<WhisperRuntimeProbe> _runtimeProbe;
    private (string Path, long Length, long WriteTicks, SttProbeKind Kind, string? Reason)? _fileCache;
    private WhisperRuntimeProbe? _runtimeCache;
    private string? _runtimeFailure;   // the native library failed to load when a transcription was tried

    private readonly string[] _defaultModelDirs;

    /// <summary>Milliseconds the last transcription spent loading the model (WhisperFactory.FromPath); 0 when the model was already loaded (cache hit) or nothing was loaded.</summary>
    public double LastModelLoadMs { get; private set; }

    /// <summary>Tester PC 2026-12-13: Whisper (large-v3-turbo, lang=auto) heard "Vaani, abhi kya time hua hai" as "पुर्वी सुरी तुनती ..." / "मुरुवी ..." and
    /// auto-detected some takes as es / ja. The DEFAULT path (no Mic Lab options) gives Whisper this fixed initial prompt: ONLY the wake-name forms and a
    /// tiny Hindi / Hinglish context (never the product name, which the model would then hear instead of the name).</summary>
    // owner 2026-12-18 ("she does not understand my words"): the prompt also shows the engine the command words in the three ways the person says them, so it spells them right
    public const string DefaultWakePrompt = "Vaani, वाणी, Hi Vaani, wake up Vaani. वाणी";

    /// <summary>Initial prompt of the default path (null / empty = none). Mic Lab calls with their own options are never changed.</summary>
    public string? DefaultPrompt { get; set; } = DefaultWakePrompt;

    /// <summary>Mic Lab ONLY: the explicit experiment tag that lets Whisper detect the language itself. Vaani's runtime never sends it
    /// (its tags are hinglish / hi / en from the person's setting).</summary>
    public const string LabAutoDetectTag = "lab:auto-detect";

    /// <summary>CPU threads for one transcription. Whisper.net's own default is small (it caps at a few threads); 0 = use <see cref="DefaultThreads"/>.</summary>
    public int Threads { get => _threads > 0 ? _threads : DefaultThreads; set => _threads = Math.Max(0, value); }
    private int _threads;
    public static int DefaultThreads => Math.Max(2, Math.Min(Environment.ProcessorCount - 2, 12));

    /// <summary>The app's own models folder (%LOCALAPPDATA%\Vaani\models, or the folder in env VAANI_MODELS_DIR). A ggml-*.bin placed here is used when the setting is empty; an explicit setting always wins.</summary>
    public static string StandardModelDir => Environment.GetEnvironmentVariable("VAANI_MODELS_DIR") is { Length: > 0 } o
        ? o
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vaani", "models");

    public WhisperNetTranscriber(Func<string, string?> settingsReader) : this(settingsReader, null) { }

    /// <param name="runtimeProbe">Looks for the native library. Null = the real probe (<see cref="ProbeRuntime"/>); tests pass their own.</param>
    public WhisperNetTranscriber(Func<string, string?> settingsReader, Func<WhisperRuntimeProbe>? runtimeProbe) : this(settingsReader, runtimeProbe, null) { }

    /// <param name="defaultModelDirs">Folders searched for ggml-*.bin when the setting is empty (largest file first). Null/empty = no search (tests); production passes <see cref="StandardModelDir"/>.</param>
    public WhisperNetTranscriber(Func<string, string?> settingsReader, Func<WhisperRuntimeProbe>? runtimeProbe, IEnumerable<string>? defaultModelDirs)
    {
        _settings = settingsReader ?? throw new ArgumentNullException(nameof(settingsReader));
        _runtimeProbe = runtimeProbe ?? ProbeRuntime;
        _defaultModelDirs = defaultModelDirs?.Where(d => !string.IsNullOrWhiteSpace(d)).ToArray() ?? Array.Empty<string>();
    }

    /// <summary>
    /// Cheap preflight: setting -> file present -> ggml header sane -> native runtime present. Never loads the model. The file check is cached on
    /// (path, length, last write time); the runtime probe is cached until <see cref="Recheck"/>. Model problems are reported before runtime problems.
    /// Limit: a file cut off in the middle of its tensors cannot be told from a whole one without loading it.
    /// </summary>
    public SttProbe Probe()
    {
        var p = ConfiguredModelPath;
        if (string.IsNullOrWhiteSpace(p))
            return new(SttProbeKind.NotConfigured, $"setting '{SettingModelPath}' is empty (no Whisper ggml model is configured)", null);
        FileInfo fi;
        try { fi = new FileInfo(p); } catch (Exception e) { return new(SttProbeKind.ModelInvalid, $"the model path '{p}' is not usable: {e.Message}", p); }
        if (!fi.Exists) { lock (_gate) _fileCache = null; return new(SttProbeKind.ModelMissing, $"the model file '{p}' does not exist", p); }
        (SttProbeKind Kind, string? Reason) file;
        lock (_gate)
        {
            if (_fileCache is { } c && c.Path == p && c.Length == fi.Length && c.WriteTicks == fi.LastWriteTimeUtc.Ticks) file = (c.Kind, c.Reason);
            else
            {
                file = CheckHeader(fi);
                _fileCache = (p, fi.Length, fi.LastWriteTimeUtc.Ticks, file.Kind, file.Reason);
            }
        }
        if (file.Kind != SttProbeKind.Installed) return new(file.Kind, file.Reason, p);
        WhisperRuntimeProbe rt;
        string? failure;
        lock (_gate) { _runtimeCache ??= SafeRuntimeProbe(); rt = _runtimeCache; failure = _runtimeFailure; }
        if (!rt.Found) return new(SttProbeKind.RuntimeMissing, rt.Detail, p);
        if (failure is not null) return new(SttProbeKind.RuntimeMissing, failure, p);
        return new(SttProbeKind.Installed, null, p);
    }

    /// <summary>Forgets every cached result and probes again.</summary>
    public SttProbe Recheck()
    {
        lock (_gate) { _fileCache = null; _runtimeCache = null; _runtimeFailure = null; }
        return Probe();
    }

    private WhisperRuntimeProbe SafeRuntimeProbe()
    {
        try { return _runtimeProbe(); } catch (Exception e) { return new(false, $"the native whisper library could not be probed: {e.Message}"); }
    }

    private static (SttProbeKind, string?) CheckHeader(FileInfo fi)
    {
        if (fi.Length < MinModelBytes) return (SttProbeKind.ModelInvalid, $"the model file is only {fi.Length} bytes (a Whisper ggml model is at least {MinModelBytes} bytes): it is empty or cut off");
        var head = new byte[48];
        try
        {
            using var fs = new FileStream(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var n = 0;
            while (n < head.Length) { var r = fs.Read(head, n, head.Length - n); if (r <= 0) break; n += r; }
            if (n < head.Length) return (SttProbeKind.ModelInvalid, "the model file ends inside its header: it is cut off");
        }
        catch (Exception e) { return (SttProbeKind.ModelInvalid, $"the model file cannot be read: {e.Message}"); }
        var magic = BitConverter.ToUInt32(head, 0);
        if (magic == 0x46554747) return (SttProbeKind.ModelInvalid, "the model file is GGUF; Whisper.net 1.9.1 loads Whisper ggml files only (for example ggml-small.bin)");
        if (magic != GgmlMagic) return (SttProbeKind.ModelInvalid, $"the file is not a Whisper ggml model (wrong magic 0x{magic:x8}, expected 0x{GgmlMagic:x8})");
        var nVocab = BitConverter.ToInt32(head, 4);
        var nAudioState = BitConverter.ToInt32(head, 12);
        if (nVocab is < 51000 or > 52500 || nAudioState is not (384 or 512 or 768 or 1024 or 1280))
            return (SttProbeKind.ModelInvalid, $"the ggml header is not a Whisper model (n_vocab {nVocab}, n_audio_state {nAudioState})");
        return (SttProbeKind.Installed, null);
    }

    /// <summary>
    /// Looks for whisper.dll where Whisper.net loads it from: RuntimeOptions.LibraryPath, the app folder and runtimes\** under it (the
    /// Whisper.net.Runtime NuGet packages copy it to runtimes\win-x64 and its cuda / vulkan / noavx variants). File presence only: nothing is loaded.
    /// </summary>
    public static WhisperRuntimeProbe ProbeRuntime()
    {
        var searched = new List<string>();
        try
        {
            var lp = Whisper.net.LibraryLoader.RuntimeOptions.LibraryPath;
            if (!string.IsNullOrWhiteSpace(lp))
            {
                searched.Add(lp);
                if (File.Exists(lp)) return new(true, lp);
                if (Directory.Exists(lp) && Directory.EnumerateFiles(lp, "whisper.dll", SearchOption.AllDirectories).FirstOrDefault() is { } inLp) return new(true, inLp);
            }
        }
        catch (Exception) { /* an unusable LibraryPath only means it adds nothing to the search */ }
        var baseDir = AppContext.BaseDirectory;
        var direct = Path.Combine(baseDir, "whisper.dll");
        searched.Add(baseDir);
        if (File.Exists(direct)) return new(true, direct);
        var rt = Path.Combine(baseDir, "runtimes");
        searched.Add(rt);
        try
        {
            if (Directory.Exists(rt) && Directory.EnumerateFiles(rt, "whisper.dll", SearchOption.AllDirectories).FirstOrDefault() is { } found) return new(true, found);
        }
        catch (Exception) { }
        return new(false, "the native Whisper library (whisper.dll) was not found: the Whisper.net.Runtime package is not installed with this app (looked in " + string.Join("; ", searched) + ")");
    }

    Task<VoiceTranscription> IWavTranscriber.TranscribeWavAsync(byte[] wav16kMono, string languageTag, string engine, CancellationToken ct)
        => TranscribeWavAsync(wav16kMono, languageTag, ct);

    /// <summary>The explicit setting; when it is empty, the largest ggml-*.bin in the default model folders (if any); else null.</summary>
    public string? ConfiguredModelPath
    {
        get
        {
            var set = _settings(SettingModelPath)?.Trim().Trim('"');
            if (!string.IsNullOrWhiteSpace(set)) return set;
            foreach (var d in _defaultModelDirs)
            {
                try
                {
                    if (!Directory.Exists(d)) continue;
                    var best = new DirectoryInfo(d).EnumerateFiles("ggml-*.bin").OrderByDescending(f => f.Length).FirstOrDefault();
                    if (best is not null) return best.FullName;
                }
                catch (Exception) { /* an unreadable folder is just "no default model" */ }
            }
            return null;
        }
    }

    /// <summary>Honest reason text when the model is missing; null when a model file is present.</summary>
    public string? ModelMissingReason()
    {
        var p = ConfiguredModelPath;
        if (string.IsNullOrWhiteSpace(p))
            return $"speech model not installed: setting '{SettingModelPath}' is empty. Put a Whisper ggml model (e.g. ggml-small.bin) on this machine and set '{SettingModelPath}' to its full path (models are not downloaded automatically).";
        if (!File.Exists(p))
            return $"speech model not installed: expected file '{p}' (setting '{SettingModelPath}'). Place a Whisper ggml model there or change the setting (models are not downloaded automatically).";
        return null;
    }

    /// <summary>Maps a tag to (whisper language code, label suffix): en* -> en; hi* -> hi; hinglish, and a missing / empty / "auto" / unknown
    /// tag -> hi as Hinglish (the default language). Only <see cref="LabAutoDetectTag"/> (Mic Lab) maps to Whisper's "auto".</summary>
    public static (string WhisperLang, string Label) MapLanguage(string? tag)
    {
        var t = (tag ?? "").Trim().ToLowerInvariant();
        if (t == LabAutoDetectTag) return ("auto", "lang=auto;lab-experiment");
        if (t.StartsWith("hinglish") || t is "hi-latn" or "hi-en") return ("hi", "lang=hi;hinglish-best-effort");
        if (t.StartsWith("hi")) return ("hi", "lang=hi");
        if (t.StartsWith("en")) return ("en", "lang=en");
        return ("hi", "lang=hi;hinglish-best-effort");   // no tag / "auto" / unknown = the default language, Hinglish (never auto-detect)
    }

    public Task<VoiceTranscription> TranscribeWavAsync(byte[] wavBytes, string languageTag, CancellationToken ct = default)
    {
        float[] samples;
        try { samples = WavAudio.ToWhisperInput(wavBytes, out _); }
        catch (WavFormatException ex)
        {
            return Task.FromResult(new VoiceTranscription(false, "", 0, "whisper.net", $"audio not readable: {ex.Message}"));
        }
        return TranscribeSamplesAsync(samples, languageTag, ct);
    }

    /// <summary>Transcribes 16 kHz mono float samples.</summary>
    public Task<VoiceTranscription> TranscribeSamplesAsync(float[] samples16kMono, string languageTag, CancellationToken ct = default)
        => TranscribeSamplesAsync(samples16kMono, languageTag, null, ct);

    /// <summary>Transcribes 16 kHz mono float samples with optional decode settings (null = exactly the behaviour of the overload without options).</summary>
    /// <summary>The graphics card Whisper runs on, or null (CPU). Plan 2026-12-19: VAANI_STT_GPU=0 keeps the CPU; VAANI_STT_GPU_DEVICE=n forces a Vulkan device index; otherwise the last
    /// discrete GPU (see <see cref="VulkanDevices.ChooseForSpeech"/>).</summary>
    public static VulkanDevices.Device? ChooseGpu()
    {
        if (Environment.GetEnvironmentVariable("VAANI_STT_GPU") == "0") return null;
        var all = VulkanDevices.List();
        if (int.TryParse(Environment.GetEnvironmentVariable("VAANI_STT_GPU_DEVICE"), out var dev) && dev >= 0)
            return all.FirstOrDefault(d => d.Index == dev) ?? new VulkanDevices.Device(dev, "device " + dev, true);
        return VulkanDevices.ChooseForSpeech(all);
    }

    /// <summary>"gpu:&lt;name&gt;" or "cpu": what the loaded model runs on (written to the stt.call log).</summary>
    public static string Device { get; private set; } = "cpu";

    private WhisperFactory LoadFactory(string path)
    {
        var gpu = ChooseGpu();
        if (gpu is not null)
        {
            try
            {
                var f = WhisperFactory.FromPath(path, new WhisperFactoryOptions { UseGpu = true, GpuDevice = gpu.Index });
                Device = "gpu:" + gpu.Name; return f;
            }
            catch (Exception) { /* the card could not take the model: honest fallback to the CPU below */ }
        }
        Device = "cpu";
        return WhisperFactory.FromPath(path, new WhisperFactoryOptions { UseGpu = false });
    }

    /// <summary>The first decode on a GPU compiles its shaders (measured 11.7 s once). Run this once in the background at start so the person never waits for it.</summary>
    public async Task WarmUpAsync()
    {
        if (ModelMissingReason() is not null) return;
        var noise = new float[WavAudio.WhisperSampleRate * 2]; var r = new Random(7);
        for (var i = 0; i < noise.Length; i++) noise[i] = (float)(Math.Sin(i / 9.0) * 0.05 + (r.NextDouble() - 0.5) * 0.02);
        await TranscribeSamplesAsync(noise, "en", null, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>Raises a quiet clip so its loudest point is about 0.5 (at most 10 times louder, never past clipping). Clips that are already loud, or nearly silent (noise only), are returned unchanged.</summary>
    public static float[] NormalizeLoudness(float[] samples)
    {
        if (samples.Length == 0) return samples;
        float peak = 0; foreach (var v in samples) { var a = Math.Abs(v); if (a > peak) peak = a; }
        if (peak < 0.01f || peak >= 0.25f) return samples;
        var gain = Math.Min(10f, 0.5f / peak);
        var o = new float[samples.Length];
        for (var i = 0; i < o.Length; i++) o[i] = Math.Clamp(samples[i] * gain, -0.99f, 0.99f);
        return o;
    }

    public async Task<VoiceTranscription> TranscribeSamplesAsync(float[] samples16kMono, string languageTag, WhisperDecodeOptions? options, CancellationToken ct)
    {
        LastModelLoadMs = 0;
        var missing = ModelMissingReason();
        if (missing is not null) return new VoiceTranscription(false, "", 0, "whisper.net", missing);
        if (samples16kMono.Length < WavAudio.WhisperSampleRate * MinSeconds)
            return new VoiceTranscription(false, "", 0, "whisper.net", "audio too short to transcribe");

        samples16kMono = NormalizeLoudness(samples16kMono);   // owner 2026-12-18: a quiet (remote-audio) microphone is brought up to a normal level before Whisper hears it
        var (lang, label) = MapLanguage(languageTag);
        var path = ConfiguredModelPath!;
        try
        {
            WhisperFactory factory;
            lock (_gate)
            {
                if (_factory is null || !string.Equals(_loadedPath, path, StringComparison.OrdinalIgnoreCase))
                {
                    _factory?.Dispose();
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    _factory = LoadFactory(path);
                    sw.Stop();
                    LastModelLoadMs = sw.Elapsed.TotalMilliseconds;
                    _loadedPath = path;
                }
                factory = _factory;
            }
            var builder = factory.CreateBuilder().WithLanguage(lang).WithProbabilities().WithThreads(Threads);
            if (options is not null)
            {
                if (!string.IsNullOrWhiteSpace(options.Prompt)) builder = builder.WithPrompt(options.Prompt);
                if (options.Temperature is { } temp) builder = builder.WithTemperature(temp);
                if (options.BeamSize is { } beam && beam >= 2) builder = builder.WithBeamSearchSamplingStrategy(b => b.WithBeamSize(beam));
            }
            else if (!string.IsNullOrWhiteSpace(DefaultPrompt)) builder = builder.WithPrompt(DefaultPrompt);
            // owner 2026-12-18 (measured: 1.5 s of speech took 6-12 s on the CPU, because Whisper always encodes a 30 s window): a short utterance gets a proportionally short audio context
            // (50 frames per second + a margin, rounded up to 64). VAANI_STT_FULL_CONTEXT=1 switches this off for an A/B.
            var seconds = samples16kMono.Length / 16000.0;
            if (seconds <= 12 && Environment.GetEnvironmentVariable("VAANI_STT_FULL_CONTEXT") != "1")
            {
                var ctx = (int)Math.Ceiling((seconds * 50 + 192) / 64.0) * 64;
                builder = builder.WithAudioContextSize(Math.Clamp(ctx, 448, 1500));
                // a short command is one segment, and without the temperature fallback (each fallback re-decodes the whole clip: a 1.5 s clip took 5-6 s, a 7 s clip 2.6 s)
                if (seconds <= 4) builder = builder.WithSingleSegment();   // the temperature fallback stays ON: without it Whisper loops on silence ("कर दो, कर दो, ..." typed by itself, owner 2026-12-18)
            }
            await using var processor = builder.Build();
            var text = new System.Text.StringBuilder();
            double probSum = 0; int n = 0; string? detected = null;
            await foreach (var seg in processor.ProcessAsync(samples16kMono, ct))
            {
                var s = seg.Text?.Trim();
                if (string.IsNullOrEmpty(s)) continue;
                if (text.Length > 0) text.Append(' ');
                text.Append(s);
                probSum += seg.Probability; n++;
                detected ??= seg.Language;
            }
            var transcript = text.ToString().Trim();
            if (transcript.Length > 0 && IsRepetitionLoop(transcript)) transcript = "";   // Whisper hallucination on silence / noise: nobody said that
            transcript = CollapseEcho(transcript, samples16kMono.Length / (double)WavAudio.WhisperSampleRate);
            if (transcript.Length == 0)
                return new VoiceTranscription(false, "", 0, EngineLabel(path, label, detected), NoSpeechError);
            return new VoiceTranscription(true, transcript, n == 0 ? 0 : probSum / n, EngineLabel(path, label, detected), null);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            if (ex is DllNotFoundException or BadImageFormatException || ex.Message.Contains("native", StringComparison.OrdinalIgnoreCase) && ex.Message.Contains("librar", StringComparison.OrdinalIgnoreCase))
                lock (_gate) _runtimeFailure = $"the native Whisper library failed to load ({ex.GetType().Name}): {ex.Message}";
            return new VoiceTranscription(false, "", 0, "whisper.net",
                $"speech engine failed to run ({ex.GetType().Name}): {ex.Message}");
        }
    }

    /// <summary>Owner QA 2026-12-19 ("repeating my voice like a ghost"): on a short clip Whisper sometimes says the whole sentence twice ("Stop the live mode. Stop the live mode."). When the text is
    /// exactly one sentence twice AND that is faster than a person can speak (under 0.8 s per word: the owner's real clip "Open vendor. Open vendor." was 4 words in 2.4 s = 0.6), it is the engine's echo, not the person: keep it once. Works on any language; no word list.</summary>
    public static string CollapseEcho(string text, double seconds)
    {
        if (string.IsNullOrWhiteSpace(text) || seconds <= 0) return text;
        var words = text.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 4 || words.Length % 2 != 0 || seconds / words.Length >= 0.8) return text;
        static string N(string w) => new string(w.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        var h = words.Length / 2;
        for (var i = 0; i < h; i++) if (N(words[i]) != N(words[h + i])) return text;
        return string.Join(" ", words.Take(h));
    }

    /// <summary>True when the text is one word or phrase repeated over and over (a Whisper loop on silence or noise). Real speech does not look like that.</summary>
    public static bool IsRepetitionLoop(string text)
    {
        var words = text.Split(new[] { ' ', '\t', '\r', '\n', ',', '.', '!', '?', '।', '-' }, StringSplitOptions.RemoveEmptyEntries).Select(w => w.ToLowerInvariant()).ToList();
        if (words.Count < 6) return false;
        if (words.Distinct().Count() <= Math.Max(2, words.Count / 6)) return true;   // very few different words for many words
        for (var len = 1; len <= 4; len++)                                            // the same 1..4 word phrase back to back at least 4 times
            for (var i = 0; i + len * 4 <= words.Count; i++)
            {
                var run = 1;
                while (i + (run + 1) * len <= words.Count && Enumerable.Range(0, len).All(k => words[i + k] == words[i + run * len + k])) run++;
                if (run >= 4) return true;
            }
        return false;
    }

    private static string EngineLabel(string path, string label, string? detected)
        => $"whisper.net:{Path.GetFileName(path)};{label}" + (string.IsNullOrEmpty(detected) ? "" : $";detected={detected}") + ";dev=" + Device;

    /// <summary>
    /// Model-less self-test: decodes a synthetic 44.1 kHz stereo WAV, resamples to 16 kHz mono and checks length/energy,
    /// then (when no model is installed) checks the honest "model missing" result. Returns (ok, detail).
    /// </summary>
    public async Task<(bool Ok, string Detail)> SelfTestAsync()
    {
        const int srcRate = 44100;
        var tone = new float[srcRate]; // 1 s, 440 Hz
        for (int i = 0; i < tone.Length; i++) tone[i] = (float)(0.5 * Math.Sin(2 * Math.PI * 440 * i / srcRate));
        var stereo = new float[tone.Length * 2];
        for (int i = 0; i < tone.Length; i++) { stereo[2 * i] = tone[i]; stereo[2 * i + 1] = tone[i]; }
        var wav = WavAudio.EncodePcm16(stereo, srcRate, 2);
        var s16 = WavAudio.ToWhisperInput(wav, out var info);
        if (info.Channels != 2 || info.SampleRate != srcRate) return (false, "WAV header decode mismatch");
        if (Math.Abs(s16.Length - 16000) > 2) return (false, $"resample length {s16.Length} != 16000");
        double rms = Math.Sqrt(s16.Sum(v => (double)v * v) / s16.Length);
        if (rms < 0.30 || rms > 0.40) return (false, $"resampled RMS {rms:F3} outside 0.30-0.40 (expected ~0.354)");
        if (ModelMissingReason() is { } reason)
        {
            var r = await TranscribeWavAsync(wav, "en");
            return r.Succeeded || r.Error != reason ? (false, "model-missing path did not report the honest reason") : (true, "pipeline ok; model missing reported honestly");
        }
        return (true, "pipeline ok; model file present (not run in self-test)");
    }

    public void Dispose() { lock (_gate) { _factory?.Dispose(); _factory = null; } }
}
