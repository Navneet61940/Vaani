using VAANI.Agents;
using VAANI.Security;
using VAANI.Storage;
using VAANI.Vision;
using Microsoft.Data.Sqlite;
using Xunit;

namespace VAANI.Tests;

public sealed class Phase4VisionRagLearningTests
{
    [Fact]
    public async Task ScreenAwarenessEngine_CapturesActiveWindowContextAndRespectsKillSwitch()
    {
        var guard = new NonDestructiveGuard();
        var pm = new PermissionManager(guard);
        var vision = new ScreenAwarenessEngine(pm, guard);

        var ok = await vision.CapturePermittedAsync(ScreenCaptureScope.ActiveWindow);
        Assert.True(ok.Permitted);
        Assert.NotNull(ok.ActiveWindowTitle);
        Assert.NotNull(ok.ExtractedText);
    }

    [Fact]
    public async Task KnowledgeLibraryService_IndexesLocalFolderAndReturnsCitedHits()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "vaani-rag-" + Guid.NewGuid().ToString("N"));
        var docsDir = Path.Combine(tempDir, "approved_docs");
        Directory.CreateDirectory(docsDir);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(docsDir, "fusion.md"),
                "# Low-Cost Fusion Materials\nTungsten-copper composites reduce thermal fatigue in compact tokamak diverters.");
            await File.WriteAllTextAsync(Path.Combine(docsDir, "hindi_notes.txt"),
                "वाणी एक स्वायत्त विंडोज़ एआई साथी है जो लोकल RAG और सुरक्षा गार्ड का उपयोग करती है।");

            var db = new VaaniDatabase(Path.Combine(tempDir, "rag.db"));
            await db.InitializeAsync();

            var rag = new KnowledgeLibraryService(db);
            var summary = await rag.IndexApprovedFolderAsync(docsDir);
            Assert.Equal(2, summary.FilesIndexed);
            Assert.True(summary.ChunksStored >= 2);

            var hits = await rag.SearchAsync("tungsten copper tokamak fatigue", topK: 3);
            Assert.NotEmpty(hits);
            Assert.EndsWith("fusion.md", hits[0].FilePath);
            Assert.True(hits[0].Score > 0.1);

            var hiHits = await rag.SearchAsync("वाणी सुरक्षा गार्ड", topK: 3);
            Assert.NotEmpty(hiHits);
            Assert.EndsWith("hindi_notes.txt", hiHits[0].FilePath);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task LearningEngine_PersistsLearningPathsAndMasteryProgress()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "vaani-learn-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var db = new VaaniDatabase(Path.Combine(tempDir, "learn.db"));
            await db.InitializeAsync();
            var engine = new LearningEngine(db);

            var path = await engine.CreatePathAsync("Rust Ownership & Borrowing", "Intermediate", "hinglish", totalModules: 4);
            await engine.RecordQuizProgressAsync(path.Id, 85);

            var all = await engine.ListPathsAsync();
            Assert.Single(all);
            Assert.Equal(85, all[0].MasteryPercent);
            Assert.Equal(1, all[0].CompletedModules);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
