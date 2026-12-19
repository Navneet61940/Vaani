using VAANI.App.Core;
using VAANI.Native.Embeddings;
using Xunit;
using Xunit.Abstractions;

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace VAANI.Tests.Native.Embeddings;

public class WordPieceTokenizerTests
{
    private static readonly string[] Vocab =
    {
        "[PAD]", "[UNK]", "[CLS]", "[SEP]", "hello", "world", "un", "##aff", "##able", ",", "!", "cafe", "play", "##ing",
        "नमस्ते", "दुनिया", "中",
    };
    private static WordPieceTokenizer Tok(bool lower = true) => new(Vocab, lower);

    [Fact]
    public void Basic_words_and_punctuation_split()
        => Assert.Equal(new[] { "hello", ",", "world", "!" }, Tok().Tokenize("Hello, WORLD!"));

    [Fact]
    public void Greedy_longest_match_wordpiece()
    {
        Assert.Equal(new[] { "un", "##aff", "##able" }, Tok().Tokenize("unaffable"));
        Assert.Equal(new[] { "play", "##ing" }, Tok().Tokenize("playing"));
    }

    [Fact]
    public void Unknown_word_becomes_UNK_and_accents_are_stripped()
    {
        Assert.Equal(new[] { "[UNK]" }, Tok().Tokenize("zzzz"));
        Assert.Equal(new[] { "cafe" }, Tok().Tokenize("Café"));
    }

    [Fact]
    public void Hindi_and_cjk_are_tokenised_not_dropped()
    {
        Assert.Equal(new[] { "नमस्ते", "दुनिया" }, Tok().Tokenize("नमस्ते दुनिया"));
        Assert.Equal(new[] { "中", "hello" }, Tok().Tokenize("中hello"));
    }

    [Fact]
    public void Encode_adds_cls_sep_and_truncates_keeping_sep()
    {
        var t = Tok();
        Assert.Equal(new[] { 2, 4, 5, 3 }, t.Encode("hello world"));
        var cut = t.Encode("hello world hello world hello", 5);
        Assert.Equal(5, cut.Length); Assert.Equal(2, cut[0]); Assert.Equal(3, cut[^1]);
    }

    [Fact]
    public void Vocab_without_special_tokens_is_rejected()
        => Assert.Throws<InvalidDataException>(() => new WordPieceTokenizer(new[] { "a", "b" }));

    [Fact]
    public void Empty_text_encodes_to_cls_sep()
        => Assert.Equal(new[] { 2, 3 }, Tok().Encode(""));
}

public class PoolingAndServiceTests
{
    private readonly ITestOutputHelper _out;
    public PoolingAndServiceTests(ITestOutputHelper o) => _out = o;

    [Fact]
    public void MeanPool_respects_attention_mask()
    {
        var hidden = new float[] { 1, 2, 3, 4, 100, 100 }; // 3 tokens x 2 dims
        var v = OnnxEmbeddingService.MeanPool(hidden, 3, 2, new long[] { 1, 1, 0 });
        Assert.Equal(new float[] { 2, 3 }, v);
    }

    [Fact]
    public void Normalize_gives_unit_length_and_leaves_zero_vector()
    {
        var v = new float[] { 3, 4 };
        OnnxEmbeddingService.Normalize(v);
        Assert.Equal(0.6f, v[0], 5); Assert.Equal(0.8f, v[1], 5);
        var z = new float[3]; OnnxEmbeddingService.Normalize(z);
        Assert.All(z, x => Assert.Equal(0f, x));
    }

    [Fact]
    public void MeanPool_shape_mismatch_throws()
        => Assert.Throws<ArgumentException>(() => OnnxEmbeddingService.MeanPool(new float[2], 3, 2, new long[] { 1, 1, 1 }));

    [Fact]
    public async Task Missing_model_throws_the_honest_unavailable_exception()
    {
        var svc = new OnnxEmbeddingService(_ => null);
        var ex = await Assert.ThrowsAsync<EmbeddingUnavailableException>(() => svc.EmbedAsync("hi"));
        Assert.Contains("embeddings.model.path", ex.Message);
        var p = Path.Combine(Path.GetTempPath(), "vaani-nomodel-" + Guid.NewGuid().ToString("N") + ".onnx");
        var svc2 = new OnnxEmbeddingService(k => k == OnnxEmbeddingService.SettingModelPath ? p : null);
        ex = await Assert.ThrowsAsync<EmbeddingUnavailableException>(() => svc2.EmbedAsync("hi"));
        Assert.Contains(p, ex.Message);
    }

    [Fact]
    public async Task Missing_tokenizer_with_present_model_file_is_unavailable()
    {
        var dir = Directory.CreateTempSubdirectory("vaani-emb").FullName;
        try
        {
            var m = Path.Combine(dir, "m.onnx"); await File.WriteAllBytesAsync(m, new byte[8]);
            var svc = new OnnxEmbeddingService(k => k == OnnxEmbeddingService.SettingModelPath ? m : null);
            var ex = await Assert.ThrowsAsync<EmbeddingUnavailableException>(() => svc.EmbedAsync("hi"));
            Assert.Contains("tokenizer", ex.Message);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Corrupt_model_file_is_unavailable_not_fake_vector()
    {
        var dir = Directory.CreateTempSubdirectory("vaani-emb").FullName;
        try
        {
            var m = Path.Combine(dir, "m.onnx"); await File.WriteAllBytesAsync(m, new byte[64]);
            await File.WriteAllLinesAsync(Path.Combine(dir, "vocab.txt"), new[] { "[PAD]", "[UNK]", "[CLS]", "[SEP]" });
            var svc = new OnnxEmbeddingService(k => k == OnnxEmbeddingService.SettingModelPath ? m : null);
            var ex = await Assert.ThrowsAsync<EmbeddingUnavailableException>(() => svc.EmbedAsync("hi"));
            Assert.Contains("could not be loaded", ex.Message);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact, Trait("Category", "Live")]
    public async Task Real_model_gives_deterministic_unit_vectors()
    {
        string? model = null, vocab = null;
        foreach (var d in new[] { @"%LOCALAPPDATA%\Vaani\models", Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? "", "Vaani") }.Where(Directory.Exists))
            foreach (var f in Directory.EnumerateFiles(d, "*.onnx", SearchOption.AllDirectories))
            {
                var v = Path.Combine(Path.GetDirectoryName(f)!, "vocab.txt");
                if (File.Exists(v)) { model = f; vocab = v; break; }
            }
        if (model is null) { _out.WriteLine("SKIPPED: no .onnx embedding model with vocab.txt in known dirs (not downloading)."); return; }
        var svc = new OnnxEmbeddingService(k => k == OnnxEmbeddingService.SettingModelPath ? model : null);
        var a = await svc.EmbedAsync("namaste duniya", 0);
        var b = await svc.EmbedAsync("namaste duniya", 0);
        Assert.Equal(a.Vector, b.Vector);
        Assert.Equal(1.0, Math.Sqrt(a.Vector.Sum(x => (double)x * x)), 3);
        _out.WriteLine($"MEASURED {a.Detail}");
    }
}
