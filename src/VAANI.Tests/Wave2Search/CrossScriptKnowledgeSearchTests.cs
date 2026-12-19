using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using VAANI.Storage;
using Microsoft.Data.Sqlite;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Wave2Search;

/// <summary>
/// WAVE2 A3.6: KnowledgeLibraryService.SearchAsync finds the same word across Devanagari / Roman Hindi / English
/// spelling variants, keeps exact matches ranked first, and leaves exact-only English results unchanged.
/// Temp sandbox SQLite only; no network, no model.
/// </summary>
public sealed class CrossScriptKnowledgeSearchTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "w2search-" + Guid.NewGuid().ToString("N"));
    private readonly ITestOutputHelper _out;

    public CrossScriptKnowledgeSearchTests(ITestOutputHelper output)
    {
        _out = output;
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, true); } catch { /* temp cleanup best effort */ }
    }

    private KnowledgeLibraryService NewLibrary() =>
        new(new VaaniDatabase(Path.Combine(_root, "k-" + Guid.NewGuid().ToString("N") + ".db")));

    private static async Task<KnowledgeLibraryService> With(KnowledgeLibraryService lib, params (string Uri, string Text)[] docs)
    {
        foreach (var (uri, text) in docs) await lib.IndexRawDocumentAsync(uri, "", text);
        return lib;
    }

    private static async Task<List<string>> Uris(KnowledgeLibraryService lib, string query, int topK = 10) =>
        (await lib.SearchAsync(query, topK)).Select(h => h.FilePath).ToList();

    [Theory]
    [InlineData("नौकरी", "mem://roman", "mujhe nayi naukri chahiye")]
    [InlineData("naukri", "mem://dev", "मुझे नई नौकरी चाहिए")]
    [InlineData("ghar", "mem://dev", "मेरा घर बड़ा है")]
    [InlineData("घर", "mem://roman", "mera ghar bada hai")]
    [InlineData("hindi", "mem://dev", "मैं हिंदी बोलता हूँ")]
    [InlineData("hindi", "mem://dev", "मैं हिन्दी बोलता हूँ")]
    [InlineData("हिंदी", "mem://dev", "मैं हिन्दी बोलता हूँ")]
    [InlineData("हिन्दी", "mem://roman", "main hindi bolta hoon")]
    [InlineData("zindagi", "mem://dev", "यह ज़िंदगी है")]
    [InlineData("jindagi", "mem://dev", "यह ज़िंदगी है")]
    [InlineData("ज़िंदगी", "mem://roman", "yeh jindagi hai")]
    [InlineData("जिंदगी", "mem://dev", "यह ज़िंदगी है")]
    public async Task Query_finds_the_same_word_in_the_other_script(string query, string expectedUri, string text)
    {
        var lib = await With(NewLibrary(), (expectedUri, text), ("mem://other", "quarterly budget planning with the finance team"));
        var hits = await lib.SearchAsync(query);
        Assert.NotEmpty(hits);
        Assert.Equal(expectedUri, hits[0].FilePath);
        Assert.DoesNotContain(hits, h => h.FilePath == "mem://other");
    }

    [Fact]
    public async Task Roman_spelling_variants_meet_only_through_devanagari_not_through_each_other()
    {
        // decision: inside Latin text there is no Hindi respelling (seen/sin, wet/vet would collide), so zindagi
        // does not find a Roman "jindagi" note; both find the Devanagari note.
        var lib = await With(NewLibrary(), ("mem://roman", "yeh jindagi hai"), ("mem://dev", "यह ज़िंदगी है"));
        var hits = await Uris(lib, "zindagi");
        Assert.Contains("mem://dev", hits);
        Assert.DoesNotContain("mem://roman", hits);
    }

    [Fact]
    public async Task Exact_match_ranks_above_cross_script_and_stem_matches()
    {
        var lib = await With(NewLibrary(),
            ("mem://exact", "naukri dhoondh raha hoon"),
            ("mem://dev", "नौकरी ढूंढ रहा हूँ"));
        var hits = await lib.SearchAsync("naukri");
        Assert.Equal(2, hits.Count);
        Assert.Equal("mem://exact", hits[0].FilePath);
        Assert.True(hits[0].Score > hits[1].Score, $"exact {hits[0].Score} must beat phonetic {hits[1].Score}");

        var lib2 = await With(NewLibrary(),
            ("mem://running", "running shoes for the marathon"),
            ("mem://run", "run shoes for the marathon"));
        var en = await lib2.SearchAsync("running");
        Assert.Equal("mem://running", en[0].FilePath);
        Assert.Equal("mem://run", en[1].FilePath);
        Assert.True(en[0].Score > en[1].Score);

        var lib3 = await With(NewLibrary(),
            ("mem://exactdev", "नौकरी ढूंढ रहा हूँ"),
            ("mem://roman", "naukri dhoondh raha hoon"));
        var hi = await lib3.SearchAsync("नौकरी");
        Assert.Equal("mem://exactdev", hi[0].FilePath);
        Assert.True(hi[0].Score > hi[1].Score);
    }

    [Fact]
    public async Task English_exact_results_are_identical_to_the_old_exact_only_search()
    {
        var docs = new (string, string)[]
        {
            ("mem://a", "Quarterly budget planning meeting notes with finance team and forecast"),
            ("mem://b", "The tokamak wall uses tungsten copper tiles to resist thermal fatigue"),
            ("mem://c", "Release checklist: build, sign, publish the installer and update notes"),
            ("mem://d", "Customer invoice overdue reminder for March with payment link"),
            ("mem://e", "Flutter Riverpod state management with isolates for heavy parsing"),
        };
        var lib = await With(NewLibrary(), docs);
        foreach (var q in new[] { "budget forecast finance", "tungsten tokamak", "installer release", "invoice March", "Riverpod isolates", "notes" })
        {
            var expected = OldExactOnly(docs, q);
            var actual = await lib.SearchAsync(q, topK: 10);
            Assert.Equal(expected.Select(e => (e.Uri, e.Score)), actual.Select(h => (h.FilePath, h.Score)));
        }
    }

    [Fact]
    public async Task English_stemming_adds_recall_below_exact()
    {
        var lib = await With(NewLibrary(),
            ("mem://files", "upload all the files to the shared drive"),
            ("mem://file", "upload the file to the shared drive"),
            ("mem://studies", "two studies on sleep quality"),
            ("mem://unrelated", "a filling recipe for dumplings"));
        var hits = await lib.SearchAsync("file");
        Assert.Equal("mem://file", hits[0].FilePath);
        Assert.Contains(hits, h => h.FilePath == "mem://files");
        Assert.DoesNotContain(hits, h => h.FilePath == "mem://unrelated");

        Assert.Equal("mem://studies", (await lib.SearchAsync("studied"))[0].FilePath);
    }

    [Fact]
    public async Task Hindi_and_hinglish_plurals_meet_their_singular_in_all_three_forms()
    {
        var lib = await With(NewLibrary(),
            ("mem://dev", "सरकारी नौकरियों की सूची"),
            ("mem://hing", "sarkari naukriyon ki list"),
            ("mem://other", "weather report for today"));
        foreach (var q in new[] { "नौकरी", "naukri", "नौकरियों", "naukriyon" })
        {
            var u = await Uris(lib, q);
            Assert.Contains("mem://dev", u);
            Assert.Contains("mem://hing", u);
            Assert.DoesNotContain("mem://other", u);
        }

        var lib2 = await With(NewLibrary(), ("mem://dev", "उनके घरों में बिजली नहीं है"));
        Assert.NotEmpty(await lib2.SearchAsync("ghar"));
        Assert.NotEmpty(await lib2.SearchAsync("घर"));
    }

    [Theory]
    [InlineData("gaur", "mera ghar bada hai")]
    [InlineData("gaur", "मेरा घर बड़ा है")]
    [InlineData("dil", "aaj dal chawal banega")]
    [InlineData("dil", "आज दाल चावल बनेगा")]
    [InlineData("nakri", "mujhe nayi naukri chahiye")]
    [InlineData("nakri", "मुझे नई नौकरी चाहिए")]
    [InlineData("kaal", "kal milte hain")]
    [InlineData("काल", "कल मिलते हैं")]
    [InlineData("sin", "I have seen it")]
    [InlineData("vet", "the floor is wet")]
    [InlineData("diner", "dinner at eight")]
    [InlineData("hopping", "hoping for rain")]
    [InlineData("thi", "this one please")]
    [InlineData("कमर", "बड़ा कमरा खाली है")]
    public async Task Near_but_different_words_are_not_false_positives(string query, string text)
    {
        var lib = await With(NewLibrary(), ("mem://doc", text));
        Assert.Empty(await lib.SearchAsync(query));
    }

    [Fact]
    public async Task Mixed_script_document_is_found_from_every_script()
    {
        var lib = await With(NewLibrary(),
            ("mem://mixed", "Meeting notes: मेरी naukri ka interview कल है, ghar se 10 baje niklna"),
            ("mem://other", "grocery list milk bread eggs"));
        foreach (var q in new[] { "नौकरी interview", "naukri", "घर", "ghar", "interview", "kal" })
        {
            var hits = await lib.SearchAsync(q);
            Assert.NotEmpty(hits);
            Assert.Equal("mem://mixed", hits[0].FilePath);
            Assert.DoesNotContain(hits, h => h.FilePath == "mem://other");
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("?!.,;:—")]
    [InlineData("।॥")]
    [InlineData("😀🙏🏽🔥")]
    [InlineData("a")]
    public async Task Empty_punctuation_and_emoji_queries_return_nothing(string query)
    {
        var lib = await With(NewLibrary(), ("mem://doc", "मेरा घर बड़ा है । mera ghar 😀 bada hai!"));
        Assert.Empty(await lib.SearchAsync(query));
    }

    [Fact]
    public async Task Danda_no_longer_glues_onto_the_last_hindi_word()
    {
        var lib = await With(NewLibrary(), ("mem://doc", "यह मेरा घर।"));
        var hits = await lib.SearchAsync("घर");
        Assert.Single(hits);
        Assert.True(hits[0].Score > 0.4, $"exact match expected, got {hits[0].Score}");
    }

    [Fact]
    public async Task Rows_written_before_this_change_are_found_without_migration()
    {
        // the store keeps raw chunk text only; write a row directly the way the old indexer did
        var dbPath = Path.Combine(_root, "legacy.db");
        var lib = new KnowledgeLibraryService(new VaaniDatabase(dbPath));
        await lib.EnsureSchemaAsync();
        await using (var conn = new SqliteConnection(new VaaniDatabase(dbPath).ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO knowledge_chunks (id, folder_root, file_path, chunk_index, content, indexed_at_utc) VALUES ('x1','old','old://note',0,'पुरानी नौकरी की फ़ाइल','2026-01-01T00:00:00Z');";
            await cmd.ExecuteNonQueryAsync();
        }
        var hits = await lib.SearchAsync("naukri");
        Assert.Single(hits);
        Assert.Equal("old://note", hits[0].FilePath);
    }

    [Fact]
    public async Task Five_thousand_chunks_index_and_query_batch_within_a_generous_bound()
    {
        var words = new[]
        {
            "budget", "forecast", "invoice", "report", "meeting", "release", "server", "customer", "payment", "schedule",
            "naukri", "ghar", "paani", "kaam", "bazaar", "doctor", "school", "kitaab", "dost", "parivaar",
            "नौकरी", "घर", "पानी", "काम", "बाज़ार", "डॉक्टर", "स्कूल", "किताब", "दोस्त", "परिवार", "हिंदी", "ज़िंदगी",
        };
        var rng = new Random(1234); // fixed seed: deterministic corpus
        const int chunkStep = 780; // KnowledgeLibraryService chunks 900 chars with 120 overlap
        const int chunks = 5000;
        var sb = new StringBuilder(chunkStep * chunks + 200);
        while (sb.Length < chunkStep * (chunks - 1) + 900)
        {
            sb.Append(words[rng.Next(words.Length)]).Append(' ');
        }
        var db = new VaaniDatabase(Path.Combine(_root, "perf.db"));
        var lib = new KnowledgeLibraryService(db);
        var sw = Stopwatch.StartNew();
        var stored = await lib.IndexRawDocumentAsync("mem://big", "", sb.ToString(0, chunkStep * (chunks - 1) + 900 - 1));
        var indexMs = sw.ElapsedMilliseconds;
        Assert.True(stored >= chunks, $"expected >= {chunks} chunks, got {stored}");

        var queries = new[] { "naukri", "नौकरी", "ghar", "हिंदी", "zindagi", "budget forecast", "kitab", "परिवार dost", "payments", "zzqqxx" };
        sw.Restart();
        foreach (var q in queries) await lib.SearchAsync(q, topK: 5);
        var queryMs = sw.ElapsedMilliseconds;
        _out.WriteLine($"indexed {stored} chunks in {indexMs} ms; {queries.Length} queries in {queryMs} ms ({queryMs / (double)queries.Length:F1} ms/query)");

        // context only (not asserted): the old exact-only scorer over the same stored chunks, read back from SQLite
        var rows = new List<(string, string)>();
        sw.Restart();
        await using (var conn = new SqliteConnection(db.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT file_path, content FROM knowledge_chunks;";
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) rows.Add((r.GetString(0), r.GetString(1)));
        }
        var arr = rows.ToArray();
        foreach (var q in queries) OldExactOnly(arr, q);
        _out.WriteLine($"old exact-only reference (same chunks, one read + {queries.Length} scorings): {sw.ElapsedMilliseconds} ms");

        Assert.True(indexMs < 60_000, $"index took {indexMs} ms");
        Assert.True(queryMs < 60_000, $"query batch took {queryMs} ms");
        Assert.NotEmpty(await lib.SearchAsync("नौकरी"));
        Assert.Empty(await lib.SearchAsync("zzqqxx"));
    }

    // ---- reference: the exact-only scoring KnowledgeLibraryService used before A3.6 (copied for the comparison) ----
    private static List<(string Uri, double Score)> OldExactOnly((string Uri, string Text)[] docs, string query)
    {
        static Dictionary<string, int> Tok(string text)
        {
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in Regex.Matches(text, @"[A-Za-z0-9ऀ-ॿ]+"))
            {
                var w = m.Value.ToLowerInvariant();
                if (w.Length < 2) continue;
                map[w] = map.TryGetValue(w, out var c) ? c + 1 : 1;
            }
            return map;
        }
        var q = Tok(query);
        var res = new List<(string, double)>();
        foreach (var (uri, text) in docs)
        {
            var d = Tok("\n" + text);
            double dot = 0, qn = 0, dn = 0;
            foreach (var kv in q) { qn += kv.Value * kv.Value; if (d.TryGetValue(kv.Key, out var dv)) dot += kv.Value * dv; }
            foreach (var kv in d) dn += kv.Value * kv.Value;
            var denom = Math.Sqrt(qn) * Math.Sqrt(dn);
            var s = denom > 0 ? dot / denom : 0;
            if (s > 0.01) res.Add((uri, Math.Round(s, 4)));
        }
        return res.OrderByDescending(r => r.Item2).ToList();
    }
}
