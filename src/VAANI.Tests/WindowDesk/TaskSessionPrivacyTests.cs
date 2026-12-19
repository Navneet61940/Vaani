// Skydive S6 / gate G9: a task session keeps NO screenshot and NO audio. Only the text summary and the audit record exist.
// 1) behaviour: acts run inside a session with a real work-trail file; every file created under the watched folders is listed, none is an image or audio file.
// 2) guard: the code that a session can cover (its scope handlers + the screen read path) has no image / audio writer in it; the only screenshot writer
//    (ScreenshotSaveHandler, action screenshot_save) is NOT in the session scope, so a session can never cover it.
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Native.Screen;
using VAANI.Security;
using VAANI.Tests.Actions;
using VAANI.Wiring.Actions;
using VAANI.Wiring.TaskSessions;
using VAANI.Wiring.WindowDesk;
using Xunit;

namespace VAANI.Tests.WindowDesk;

public class TaskSessionPrivacyTests
{
    private static readonly string[] MediaExt = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".wav", ".mp3", ".ogg", ".flac", ".m4a", ".mp4", ".avi", ".mkv", ".webm", ".pcm" };

    private static string[] Snapshot(params string[] roots) =>
        roots.Where(Directory.Exists).SelectMany(r => Directory.EnumerateFiles(r, "*", SearchOption.AllDirectories)).ToArray();

    [Fact]
    public async Task A_session_run_writes_no_image_and_no_audio_file_only_the_text_trail()
    {
        var data = Path.Combine(Path.GetTempPath(), "vaani-s6-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(data);
        var temp = Path.GetTempPath();
        try
        {
            var before = Snapshot(data).Concat(Directory.EnumerateFiles(temp, "*", SearchOption.TopDirectoryOnly)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var desk = new FakeWindowDesk();
            desk.Add("Untitled - Notepad", "notepad", new DeskRect(50, 50, 700, 500), pid: 10);
            desk.Add("Calculator", "calculator", new DeskRect(900, 80, 400, 600), pid: 11);
            var clock = new FixedClock(new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.FromHours(5.5)));
            var svc = new WindowDeskService(desk, new WorkTrail(Path.Combine(data, "work-trail.json"), desk, clock), new HashSet<int>());
            var session = new TaskSession(clock);
            IActionHandler[] hs = { new WindowListHandler(svc), new WindowArrangeHandler(svc), new WorkBackHandler(svc), new WorkForwardHandler(svc), new SessionStartHandler(session), new SessionStopHandler(session) };
            var exec = new TurnExecutor(new ActionPorts(hs, null, null, null, null), new PermissionManager(new NonDestructiveGuard()),
                (_, _) => Task.FromResult(""), clock, session: session);
            session.Start(10, 20);

            TurnResult Act(string a, string t, params (string K, string V)[] args) =>
                new(TurnKind.Act, LanguageCode.Hinglish, null, new ActionRequest(a, t, args.ToDictionary(x => x.K, x => x.V)), null, null,
                    new Trigger(TriggerSource.UserWords, "words"), "asked", TurnOutcomeBy.SelfBrain, false, null, null, null) { MustConfirm = true };

            await exec.ExecuteAsync(Act("window_list", ""), "t1", CancellationToken.None);
            await exec.ExecuteAsync(Act("window_arrange", "left_right", ("windows", "notepad,calculator")), "t2", CancellationToken.None);
            await exec.ExecuteAsync(Act("work_back", ""), "t3", CancellationToken.None);
            await exec.ExecuteAsync(Act("work_forward", ""), "t4", CancellationToken.None);
            Assert.True(session.Current()!.ActsUsed >= 3, "the acts really ran under the session");

            var created = Snapshot(data).Concat(Directory.EnumerateFiles(temp, "*", SearchOption.TopDirectoryOnly))
                .Where(f => !before.Contains(f)).ToList();
            Assert.Contains(created, f => f.EndsWith("work-trail.json", StringComparison.OrdinalIgnoreCase));   // the text trail IS written
            Assert.DoesNotContain(created, f => MediaExt.Contains(Path.GetExtension(f).ToLowerInvariant()));
        }
        finally { try { Directory.Delete(data, true); } catch { } }
    }

    [Fact]
    public void The_screenshot_writer_is_not_in_the_session_scope()
    {
        Assert.DoesNotContain("screenshot_save", TaskSession.Scope);
        Assert.DoesNotContain(TaskSession.Scope, a => a.Contains("screenshot", StringComparison.OrdinalIgnoreCase) || a.Contains("record", StringComparison.OrdinalIgnoreCase)
            || a.Contains("camera", StringComparison.OrdinalIgnoreCase) || a.Contains("audio", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void The_code_a_session_can_cover_has_no_image_or_audio_writer()
    {
        var src = FindSrc();
        var files = new[]
        {
            "VAANI.Wiring/WindowDesk/WindowDeskHandlers.cs", "VAANI.Wiring/WindowDesk/WindowDeskService.cs", "VAANI.Wiring/WindowDesk/WorkTrail.cs",
            "VAANI.Wiring/VoiceDoc/ScreenScrollHandler.cs", "VAANI.Wiring/Actions/ScreenExplainHandler.cs", "VAANI.Wiring/Actions/TaskSession.cs",
            "VAANI.Native/Screen/WindowsScreenContextSource.cs", "VAANI.Native/Screen/UiaReader.cs", "VAANI.Native/Screen/WindowsOcr.cs", "VAANI.Native/Screen/Win32WindowDesk.cs",
        };
        var banned = new[] { "PngEncoder", "SaveAsync(", "IScreenshotSource", ".png\"", ".jpg\"", ".bmp\"", ".wav\"", "WavWriter", "WaveFileWriter", "BitmapEncoder", "CopyFromScreen" };
        foreach (var f in files)
        {
            var path = Path.Combine(src, f.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(path), "guarded file missing (renamed? update the guard): " + f);
            var text = File.ReadAllText(path);
            foreach (var b in banned) Assert.False(text.Contains(b, StringComparison.Ordinal), $"{f} contains '{b}': a session-covered path must not write an image or audio file");
        }
    }

    private static string FindSrc()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "VAANI.Wiring")) && Directory.Exists(Path.Combine(d.FullName, "VAANI.Native"))) return d.FullName;
        throw new InvalidOperationException("src folder not found from " + AppContext.BaseDirectory);
    }
}
