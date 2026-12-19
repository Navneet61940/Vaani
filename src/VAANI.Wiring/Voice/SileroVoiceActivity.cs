// Plan "Vaani ko Skydive jaisa banane" step 3 (2026-12-19): a real speech detector instead of loudness. Silero VAD v5 (MIT licence, tools/models/SILERO_VAD_LICENSE.txt), run with ONNX Runtime on the CPU
// (~0.3 ms per 32 ms frame). It asks "is this a human voice?", so a quiet remote-audio microphone (peaks 0.04) still counts and a loud keyboard click does not. The loop's blocks are 20 ms; the model
// takes 512 samples (32 ms) with 64 samples of context, so blocks are buffered and the last decision is returned for the blocks in between. Hysteresis: speech starts above 0.5 and ends below 0.35.
// Any failure (model missing, runtime error) falls back to the loudness detector for that call: listening never stops because of the model.
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace VAANI.Wiring.Voice;

public sealed class SileroVoiceActivity : IVoiceActivity, IDisposable
{
    public const int Frame = 512, Context = 64, Rate = 16000;
    public const float StartProb = 0.5f, EndProb = 0.35f;
    private readonly InferenceSession _session;
    private readonly EnergyVoiceActivity _fallback = new();
    private readonly object _gate = new();
    private float[] _state = new float[2 * 1 * 128];
    private readonly float[] _context = new float[Context];
    private readonly List<float> _buf = new();
    private bool _speaking, _broken;
    public float LastProbability { get; private set; }

    private SileroVoiceActivity(InferenceSession s) => _session = s;

    /// <summary>Loads the model; null when the file is missing or the runtime cannot open it (the caller keeps the loudness detector).</summary>
    public static SileroVoiceActivity? TryCreate(string? modelPath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(modelPath) || !File.Exists(modelPath)) return null;
            var o = new SessionOptions { InterOpNumThreads = 1, IntraOpNumThreads = 1, GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
            return new SileroVoiceActivity(new InferenceSession(modelPath, o));
        }
        catch (Exception) { return null; }
    }

    /// <summary>The model next to the app (vad\silero_vad.onnx), or in VAANI_MODELS_DIR; null when it is nowhere.</summary>
    public static string? FindModel()
    {
        var cands = new List<string> { Path.Combine(AppContext.BaseDirectory, "vad", "silero_vad.onnx") };
        if (Environment.GetEnvironmentVariable("VAANI_MODELS_DIR") is { Length: > 0 } d) cands.Add(Path.Combine(d, "silero_vad.onnx"));
        return cands.FirstOrDefault(File.Exists);
    }

    public bool IsSpeech(short[] pcm16)
    {
        if (_broken) return _fallback.IsSpeech(pcm16);
        try
        {
            lock (_gate)
            {
                foreach (var s in pcm16) _buf.Add(s / 32768f);
                while (_buf.Count >= Frame)
                {
                    var frame = _buf.GetRange(0, Frame).ToArray(); _buf.RemoveRange(0, Frame);
                    var p = Run(frame);
                    LastProbability = p;
                    _speaking = _speaking ? p >= EndProb : p >= StartProb;
                }
                return _speaking;
            }
        }
        catch (Exception) { _broken = true; return _fallback.IsSpeech(pcm16); }
    }

    private float Run(float[] frame)
    {
        var input = new float[Context + Frame];
        Array.Copy(_context, 0, input, 0, Context);
        Array.Copy(frame, 0, input, Context, Frame);
        Array.Copy(frame, Frame - Context, _context, 0, Context);
        using var results = _session.Run(new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input", new DenseTensor<float>(input, new[] { 1, input.Length })),
            NamedOnnxValue.CreateFromTensor("state", new DenseTensor<float>(_state, new[] { 2, 1, 128 })),
            NamedOnnxValue.CreateFromTensor("sr", new DenseTensor<long>(new long[] { Rate }, Array.Empty<int>())),
        });
        var outs = results.ToList();
        _state = outs[1].AsTensor<float>().ToArray();
        return outs[0].AsTensor<float>().ToArray()[0];
    }

    public void Dispose() => _session.Dispose();
}
