using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using VAANI.Agents;
using VAANI.Core.Models;
using VAANI.Core.Voe;
using VAANI.Memory;
using VAANI.Security;
using VAANI.Storage;
using VAANI.Vision;
using VAANI.Voice;
using VAANI.Windows;
using Microsoft.Data.Sqlite;
using Xunit;

namespace VAANI.Tests.Restored.G1;

public sealed class BugHardeningRestoredTests
{
    [Fact]
    public async Task SecurityHardening_BlocksSiblingPrefixTraversal_AndSupportsLevel4SecondaryPin()
    {
        var baseDir = Path.Combine(Path.GetTempPath(), $"vaani-hard-{Guid.NewGuid():N}");
        var repoDir = Path.Combine(baseDir, "Repo");
        var evilSibling = Path.Combine(baseDir, "RepoEvil");
        Directory.CreateDirectory(repoDir);
        Directory.CreateDirectory(evilSibling);
        var dbPath = Path.Combine(baseDir, "sec.db");

        try
        {
            var db = new VaaniDatabase(dbPath);
            await db.InitializeAsync();
            var guard = new NonDestructiveGuard();
            var pinSvc = new SecondaryAuthService();
            pinSvc.SetPin("9876");
            var perms = new PermissionManager(guard, pinSvc);
            var voe = new VoeVerifier();
            var audit = new AuditLogService(db.ConnectionString);

            // 1. Sibling-directory prefix traversal MUST be blocked (Repo vs RepoEvil)
            var winExec = new WindowsActionExecutor(perms, voe, audit);
            var travWin = await winExec.WriteApprovedFileWithVoeAsync(repoDir, @"..\RepoEvil\pwn.txt", "bad");
            Assert.False(travWin.Succeeded);
            Assert.False(File.Exists(Path.Combine(evilSibling, "pwn.txt")));

            var coding = new CodingAssistantService(perms, voe, audit);
            var travCode = await coding.ApplyApprovedEditWithBackupAsync(repoDir, @"..\RepoEvil\pwn.cs", "bad", true, secondaryPin: "9876");
            Assert.False(travCode.Succeeded);

            // 2. Level 4 Secondary PIN: missing/wrong PIN blocked, valid PIN succeeds
            var noPin = await coding.ApplyApprovedEditWithBackupAsync(repoDir, "ok.cs", "class Ok {}", explicitUserApproved: true);
            Assert.False(noPin.Succeeded);
            Assert.Contains("PIN", noPin.Evidence);

            var wrongPin = await coding.ApplyApprovedEditWithBackupAsync(repoDir, "ok.cs", "class Ok {}", explicitUserApproved: true, secondaryPin: "0000");
            Assert.False(wrongPin.Succeeded);

            var validPin = await coding.ApplyApprovedEditWithBackupAsync(repoDir, "ok.cs", "class Ok {}", explicitUserApproved: true, secondaryPin: "9876");
            Assert.True(validPin.Succeeded && validPin.VerifiedByVoe);

            // 3. GuardedScreenController respects Level 4 PIN
            var screenCtrl = new GuardedScreenController(perms, guard, audit);
            screenCtrl.SetScreenControlEnabled(true);
            var clickNoPin = await screenCtrl.ClickAtAsync(10, 10, explicitUserApproved: true, dryRun: true, simulatedActiveWindowTitle: "VS Code");
            var clickWithPin = await screenCtrl.ClickAtAsync(10, 10, explicitUserApproved: true, dryRun: true, simulatedActiveWindowTitle: "VS Code", secondaryPin: "9876");
            Assert.False(clickNoPin.Succeeded);
            Assert.True(clickWithPin.Succeeded);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(baseDir)) Directory.Delete(baseDir, true); } catch { }
        }
    }

    [Fact]
    public async Task VoiceMicOff_MultiAgentMissingDep_AndSqliteForeignKeyCascade_AllEnforced()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"vaani-fk-{Guid.NewGuid():N}.db");
        try
        {
            // 1. VoiceLoopController MicOff MUST reject wake word and barge-in
            var voice = new VoiceLoopController();
            voice.SetState(VoiceLoopState.MicOff);
            var decision = voice.EvaluateVoiceInput("Hey VAANI open settings", new float[1024]);
            Assert.False(decision.Accepted);
            Assert.Equal("MicOff", decision.SpeakerVerification.Classification);
            var (interrupted, _) = await voice.TryAuthorizedBargeInAsync(new float[1024]);
            Assert.False(interrupted);

            // 2. MultiTenantAgentMesh MUST fail fast (not hang) on missing dependency agent
            var db = new VaaniDatabase(dbPath);
            await db.InitializeAsync();
            var perms = new PermissionManager(new NonDestructiveGuard());
            var audit = new AuditLogService(db.ConnectionString);
            var mesh = new MultiTenantAgentMesh(perms, audit);
            var tid = mesh.CreateOrGetTenant("t-missing");
            mesh.SpawnAgent(tid, "frontend", "FE", "Build UI", (_, _) => Task.FromResult("ok"), dependsOnAgentIds: ["ghost-designer"]);
            var rep = await mesh.RunTenantTeamAsync(tid, "Missing dep test");
            Assert.False(rep.Succeeded);
            Assert.Contains(rep.Transcript, m => m.Content.Contains("missing upstream dependency", StringComparison.OrdinalIgnoreCase));

            // 3. SQLite ON DELETE CASCADE works on a brand-new SqliteConnection (ForeignKeys=true in ConnectionString)
            var convRepo = new ConversationRepository(db);
            var conv = await convRepo.CreateConversationAsync("Cascade Test");
            await convRepo.AppendMessageAsync(conv.Id, "user", "hello", "en", "neutral");
            await using (var conn = new SqliteConnection(db.ConnectionString))
            {
                await conn.OpenAsync();
                await using var del = conn.CreateCommand();
                del.CommandText = "DELETE FROM conversations WHERE id = $id;";
                del.Parameters.AddWithValue("$id", conv.Id);
                await del.ExecuteNonQueryAsync();

                await using var cnt = conn.CreateCommand();
                cnt.CommandText = "SELECT COUNT(1) FROM messages WHERE conversation_id = $id;";
                cnt.Parameters.AddWithValue("$id", conv.Id);
                var remaining = Convert.ToInt32(await cnt.ExecuteScalarAsync());
                Assert.Equal(0, remaining);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (File.Exists(dbPath)) File.Delete(dbPath); } catch { }
        }
    }

    [Fact]
    public async Task ProfessionalDocumentStudio_CreatesEditsUpdatesAndVerifies_CsvExcelWordAndPdf()
    {
        var root = Path.Combine(Path.GetTempPath(), $"vaani-docs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "docs.db");
        try
        {
            var db = new VaaniDatabase(dbPath);
            await db.InitializeAsync();
            var perms = new PermissionManager(new NonDestructiveGuard());
            var voe = new VoeVerifier();
            var audit = new AuditLogService(db.ConnectionString);
            var studio = new ProfessionalDocumentStudioService(perms, voe, audit);
            var knowledge = new KnowledgeLibraryService(db);

            // 1. CSV Create & Update
            var csvCreate = await studio.CreateCsvAsync(root, "sales.csv", ["Product", "Revenue"], [["Vaani Pro", "12000"]], explicitUserApproved: true);
            Assert.True(csvCreate.Succeeded && csvCreate.VerifiedByVoe);
            var csvUpdate = await studio.UpdateCsvAsync(root, "sales.csv",
                cellUpdates: [new CellUpdate(1, 1, "15500")],
                appendRows: [["Acme Cloud", "28000"]],
                explicitUserApproved: true);
            Assert.True(csvUpdate.Succeeded && csvUpdate.VerifiedByVoe && File.Exists(csvUpdate.BackupPath));

            // 2. Excel (.xlsx) Create & Update
            var xlsxCreate = await studio.CreateExcelAsync(root, "financials.xlsx", "Q4", ["Metric", "Amount"], [["ARR", "450000"]], explicitUserApproved: true);
            Assert.True(xlsxCreate.Succeeded && xlsxCreate.VerifiedByVoe);
            var xlsxUpdate = await studio.UpdateExcelAsync(root, "financials.xlsx",
                cellUpdates: [new CellUpdate(1, 1, "520000")],
                appendRows: [["NetMargin", "38.5"]],
                explicitUserApproved: true);
            Assert.True(xlsxUpdate.Succeeded && xlsxUpdate.VerifiedByVoe && File.Exists(xlsxUpdate.BackupPath));

            // 3. Word (.docx) Create & Update (find-replace + append section)
            var docxCreate = await studio.CreateWordAsync(root, "proposal.docx", "Acme Architecture Proposal", "Draft v1",
                [new DocumentSection("Overview", ["Initial Draft v1 of the VAANI architecture."], ["Local-first SQLite", "DPAPI encrypted secrets"])],
                explicitUserApproved: true);
            Assert.True(docxCreate.Succeeded && docxCreate.VerifiedByVoe);
            var docxUpdate = await studio.UpdateWordAsync(root, "proposal.docx",
                findAndReplace: new Dictionary<string, string> { ["Draft v1"] = "Final v2" },
                appendSections: [new DocumentSection("Sign-Off", ["Approved for Windows 11 production release."])],
                explicitUserApproved: true);
            Assert.True(docxUpdate.Succeeded && docxUpdate.VerifiedByVoe && File.Exists(docxUpdate.BackupPath));

            // 4. PDF (.pdf) Create & Update
            var pdfCreate = await studio.CreatePdfAsync(root, "executive-brief.pdf", "VAANI Executive Brief", "2026 Release",
                [new DocumentSection("Highlights", ["Zero-cloud privacy architecture with verified local execution."])],
                explicitUserApproved: true);
            Assert.True(pdfCreate.Succeeded && pdfCreate.VerifiedByVoe);
            var pdfUpdate = await studio.UpdatePdfAsync(root, "executive-brief.pdf",
                appendLines: ["Updated Q4 milestone: 100 percent acceptance passed."],
                updatedTitle: "VAANI Executive Brief v2",
                explicitUserApproved: true);
            Assert.True(pdfUpdate.Succeeded && pdfUpdate.VerifiedByVoe && File.Exists(pdfUpdate.BackupPath));

            // 5. Verify KnowledgeLibraryService can read & index ALL 4 generated/updated formats!
            var idx = await knowledge.IndexApprovedFolderAsync(root);
            Assert.True(idx.FilesIndexed >= 4);
            Assert.NotEmpty(await knowledge.SearchAsync("Acme Cloud"));
            Assert.NotEmpty(await knowledge.SearchAsync("NetMargin"));
            Assert.NotEmpty(await knowledge.SearchAsync("Final v2"));
            Assert.NotEmpty(await knowledge.SearchAsync("milestone"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public async Task MultimodalMediaUnderstanding_LearnsImageVideoAndYouTube_AndRecallsFromPersistentMemory()
    {
        var root = Path.Combine(Path.GetTempPath(), $"vaani-media-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "media.db");

        // Local loopback oEmbed mock server for deterministic YouTube test (no external internet required in unit test)
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        var port = ((IPEndPoint)tcp.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var serverTask = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    using var client = await tcp.AcceptTcpClientAsync(cts.Token);
                    using var stream = client.GetStream();
                    var buf = new byte[1024];
                    _ = await stream.ReadAsync(buf, cts.Token);
                    var json = """{"title":"Transformers Attention Explained","author_name":"Acme AI Lab","description":"Deep dive into multi-head self-attention and KV caching."}""";
                    var body = Encoding.UTF8.GetBytes(json);
                    var hdr = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(hdr, cts.Token);
                    await stream.WriteAsync(body, cts.Token);
                }
                catch { break; }
            }
        }, cts.Token);

        try
        {
            var db = new VaaniDatabase(dbPath);
            await db.InitializeAsync();
            var guard = new NonDestructiveGuard();
            var perms = new PermissionManager(guard);
            var mem = new MemoryService(db);
            var knowledge = new KnowledgeLibraryService(db);
            var audit = new AuditLogService(db.ConnectionString);
            using var http = new HttpClient();
            var media = new MultimodalMediaUnderstandingService(http, perms, guard, mem, knowledge, audit);

            // 1. Minimal valid PNG header (320x240)
            var pngBytes = new byte[24];
            pngBytes[0] = 0x89; pngBytes[1] = 0x50; pngBytes[2] = 0x4E; pngBytes[3] = 0x47;
            pngBytes[18] = 0x01; pngBytes[19] = 0x40; // width = 320
            pngBytes[22] = 0x00; pngBytes[23] = 0xF0; // height = 240
            var imgPath = Path.Combine(root, "architecture.png");
            await File.WriteAllBytesAsync(imgPath, pngBytes);
            var imgRes = await media.UnderstandImageAsync(imgPath, userContextNote: "System diagram showing API gateway and Redis cache");
            Assert.True(imgRes.Succeeded && imgRes.SavedToMemory && imgRes.IndexedInRag);
            Assert.Contains("320x240", imgRes.Summary);

            // 2. Local Video + adjacent .srt subtitle transcript
            var vidPath = Path.Combine(root, "flutter-lesson.mp4");
            await File.WriteAllBytesAsync(vidPath, Encoding.ASCII.GetBytes("ftypmp42"));
            await File.WriteAllTextAsync(Path.Combine(root, "flutter-lesson.srt"), "1\n00:00:01,000 --> 00:00:04,000\nUse Flutter Riverpod and Isolates for smooth 60fps mobile apps.\n");
            var vidRes = await media.UnderstandVideoAsync(vidPath);
            Assert.True(vidRes.Succeeded && vidRes.SavedToMemory);
            Assert.Contains("Riverpod", vidRes.ExtractedText);

            // 3. YouTube link understanding saved to memory
            var ytRes = await media.UnderstandYouTubeLinkAsync("https://youtu.be/dQw4w9WgXcQ", customOEmbedBaseUrl: $"http://127.0.0.1:{port}/oembed");
            Assert.True(ytRes.Succeeded && ytRes.SavedToMemory);
            Assert.Equal("Transformers Attention Explained", ytRes.Title);

            // 4. Recall across fresh restart (new MemoryService & MultimodalMediaUnderstandingService on same SQLite DB)
            var db2 = new VaaniDatabase(dbPath);
            var media2 = new MultimodalMediaUnderstandingService(http, perms, guard, new MemoryService(db2), new KnowledgeLibraryService(db2), audit);
            var recallYt = await media2.RecallMediaKnowledgeAsync("KV caching");
            var recallVid = await media2.RecallMediaKnowledgeAsync("Riverpod");
            Assert.NotEmpty(recallYt.MemoryHits);
            Assert.NotEmpty(recallYt.RagHits);
            Assert.NotEmpty(recallVid.MemoryHits);
        }
        finally
        {
            cts.Cancel();
            tcp.Stop();
            try { await serverTask; } catch { }
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
        }
    }
}
