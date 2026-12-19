// Native embeddings over ONNX Runtime. Settings: `embeddings.model.path` (.onnx), optional `embeddings.tokenizer.path`
// (default: vocab.txt beside the model), optional `embeddings.lowercase` ("false" for cased vocabs, default true).
// Supports BERT-style WordPiece encoders (inputs input_ids / attention_mask / optional token_type_ids; output
// last_hidden_state [1,seq,dim] mean-pooled with the attention mask, or a 2-D sentence vector used as is) + L2 normalisation.
// Missing model/tokenizer => EmbeddingUnavailableException. Never downloads, never returns fake vectors.
using VAANI.App.Core;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace VAANI.Native.Embeddings;

public sealed class OnnxEmbeddingService : IEmbeddingService, IDisposable
{
    public const string SettingModelPath = "embeddings.model.path";
    public const string SettingTokenizerPath = "embeddings.tokenizer.path";
    public const string SettingLowercase = "embeddings.lowercase";
    public const int MaxTokens = 256;

    private readonly Func<string, string?> _settings;
    private readonly object _gate = new();
    private InferenceSession? _session;
    private WordPieceTokenizer? _tok;
    private string? _loadedModel;

    public OnnxEmbeddingService(Func<string, string?> settingsReader)
        => _settings = settingsReader ?? throw new ArgumentNullException(nameof(settingsReader));

    private string? ModelPath => _settings(SettingModelPath)?.Trim().Trim('"');

    private string? TokenizerPath
    {
        get
        {
            var t = _settings(SettingTokenizerPath)?.Trim().Trim('"');
            if (!string.IsNullOrEmpty(t)) return t;
            var m = ModelPath;
            return string.IsNullOrEmpty(m) ? null : Path.Combine(Path.GetDirectoryName(m) ?? "", "vocab.txt");
        }
    }

    public Task<EmbeddingResult> EmbedAsync(string? text, int dimensions = 64, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var input = text ?? UnavailableEmbeddingService.ProbeText;
        var model = ModelPath;
        if (string.IsNullOrWhiteSpace(model))
            throw new EmbeddingUnavailableException($"embedding model not installed: setting '{SettingModelPath}' is empty (an ONNX sentence-embedding model + its vocab.txt is required; models are not downloaded automatically)");
        if (!File.Exists(model))
            throw new EmbeddingUnavailableException($"embedding model not installed: expected file '{model}' (setting '{SettingModelPath}')");
        var tokPath = TokenizerPath;
        if (string.IsNullOrWhiteSpace(tokPath) || !File.Exists(tokPath))
            throw new EmbeddingUnavailableException($"embedding tokenizer not installed: expected WordPiece vocab file '{tokPath}' (setting '{SettingTokenizerPath}')");

        Load(model, tokPath!);
        var ids = _tok!.Encode(input, MaxTokens);
        var (vec, outName) = Run(ids);
        Normalize(vec);
        var detail = $"onnx:{Path.GetFileName(model)};tokens={ids.Length};output={outName};dim={vec.Length}";
        if (dimensions > 0 && dimensions < vec.Length)
        {
            vec = vec.AsSpan(0, dimensions).ToArray();
            Normalize(vec);
            detail += $";truncated-to={dimensions}(renormalised)";
        }
        return Task.FromResult(new EmbeddingResult(vec, detail));
    }

    private void Load(string model, string tokPath)
    {
        lock (_gate)
        {
            if (_session is not null && _tok is not null && string.Equals(_loadedModel, model, StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                _session?.Dispose();
                bool lower = !string.Equals(_settings(SettingLowercase)?.Trim(), "false", StringComparison.OrdinalIgnoreCase);
                _tok = WordPieceTokenizer.FromFile(tokPath, lower);
                _session = new InferenceSession(model);
                _loadedModel = model;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _session = null; _tok = null; _loadedModel = null;
                throw new EmbeddingUnavailableException($"embedding model could not be loaded ({ex.GetType().Name}): {ex.Message}");
            }
        }
    }

    private (float[] Vector, string OutputName) Run(int[] ids)
    {
        var s = _session!;
        long[] l = ids.Select(i => (long)i).ToArray();
        var dims = new[] { 1, l.Length };
        var inputs = new List<NamedOnnxValue>();
        foreach (var name in s.InputMetadata.Keys)
        {
            long[] data = name switch
            {
                "input_ids" => l,
                "attention_mask" => Enumerable.Repeat(1L, l.Length).ToArray(),
                "token_type_ids" => new long[l.Length],
                _ => throw new EmbeddingUnavailableException($"embedding model has unsupported input '{name}' (supported: input_ids, attention_mask, token_type_ids)"),
            };
            inputs.Add(NamedOnnxValue.CreateFromTensor(name, new DenseTensor<long>(data, dims)));
        }
        using var results = s.Run(inputs);
        var first = results.FirstOrDefault(r => r.Name is "last_hidden_state" or "token_embeddings") ?? results.First();
        var t = first.AsTensor<float>();
        var shape = t.Dimensions.ToArray();
        var flat = t.ToArray();
        if (shape.Length == 3) return (MeanPool(flat, shape[1], shape[2], Enumerable.Repeat(1L, shape[1]).ToArray()), first.Name);
        if (shape.Length == 2) return (flat.AsSpan(0, shape[1]).ToArray(), first.Name);
        throw new EmbeddingUnavailableException($"embedding model output '{first.Name}' has unsupported rank {shape.Length}");
    }

    /// <summary>Mean over tokens where mask==1. hidden is [seq*dim] row-major.</summary>
    public static float[] MeanPool(float[] hidden, int seq, int dim, long[] attentionMask)
    {
        if (hidden.Length < seq * dim || attentionMask.Length != seq) throw new ArgumentException("shape mismatch");
        var acc = new double[dim]; double n = 0;
        for (int t = 0; t < seq; t++)
        {
            if (attentionMask[t] == 0) continue;
            n++;
            for (int d = 0; d < dim; d++) acc[d] += hidden[t * dim + d];
        }
        var res = new float[dim];
        if (n == 0) return res;
        for (int d = 0; d < dim; d++) res[d] = (float)(acc[d] / n);
        return res;
    }

    /// <summary>In-place L2 normalisation; a zero vector is left as zeros.</summary>
    public static void Normalize(float[] v)
    {
        double ss = 0; foreach (var x in v) ss += (double)x * x;
        if (ss <= 0) return;
        var inv = (float)(1.0 / Math.Sqrt(ss));
        for (int i = 0; i < v.Length; i++) v[i] *= inv;
    }

    public void Dispose() { lock (_gate) { _session?.Dispose(); _session = null; } }
}
