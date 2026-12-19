// Owner 2026-12-15 LIVE PREVIEW (no window): the line diff, the observer stream of the real repo-fix loop (scripted model, real tools, sandbox repo),
// the hub's state / offer / refusals, the work-folder report, preview_show / preview_hide over a fake window bridge, the planner's offered lines and
// the catalogue entries.
using System.Text.Json;
using VAANI.Agents.RepoFix;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Tests.RepoFix;
using VAANI.Wiring.Preview;
using VAANI.Wiring.RepoFix;
using Xunit;

namespace VAANI.Tests.Preview;

internal sealed class RecordingObserver : ICodeTaskObserver
{
    public readonly List<string> Events = new();
    public readonly List<CodeFileChange> Changes = new();
    public readonly List<CodeTestResult> Tests = new();
    public CodeTaskStart? Start;
    public CodeTaskEnd? End;
    public bool Throw;
    public void Started(CodeTaskStart s) { lock (Events) { Events.Add("start"); Start = s; } if (Throw) throw new InvalidOperationException("observer"); }
    public void FileChanged(CodeFileChange c) { lock (Events) { Events.Add("file:" + c.RelativePath); Changes.Add(c); } if (Throw) throw new InvalidOperationException("observer"); }
    public void TestRan(CodeTestResult t) { lock (Events) { Events.Add("test:" + t.Passed); Tests.Add(t); } if (Throw) throw new InvalidOperationException("observer"); }
    public void Finished(CodeTaskEnd e) { lock (Events) { Events.Add("end:" + e.End); End = e; } if (Throw) throw new InvalidOperationException("observer"); }
}

/// <summary>A window bridge without a window: records the commands.</summary>
internal sealed class FakeWindow
{
    public readonly List<PreviewWindowCommand> Commands = new();
    public bool Shown;
    public bool Works = true;
    public FakeWindow(LivePreviewHub hub)
    {
        hub.Window.Target = c => { Commands.Add(c); if (!Works) return false; Shown = c != PreviewWindowCommand.Hide; return true; };
        hub.Window.IsShown = () => Shown;
    }
}

public sealed class LineDiffTests
{
    [Fact]
    public void A_replaced_line_in_the_middle_is_one_removed_and_one_added_line_in_place()
    {
        var d = LineDiff.Compute("a\nb\nc\nd\n", "a\nb\nC\nd\n");
        Assert.Equal(new[] { DiffKind.Same, DiffKind.Same, DiffKind.Removed, DiffKind.Added, DiffKind.Same }, d.Lines.Select(l => l.Kind));
        Assert.Equal((1, 1), (d.Added, d.Removed));
        Assert.True(d.Exact);
        Assert.Equal(2, d.FirstChange);
        Assert.Equal(3, d.Lines[2].OldNumber);
        Assert.Equal(3, d.Lines[3].NewNumber);
    }

    [Fact]
    public void Inserted_lines_keep_the_unchanged_lines_around_them_and_line_endings_do_not_matter()
    {
        var d = LineDiff.Compute("<h1>x</h1>\r\n<p>y</p>\r\n", "<h1>x</h1>\n<h2>new</h2>\n<h3>two</h3>\n<p>y</p>\n");
        Assert.Equal(2, d.Added);
        Assert.Equal(0, d.Removed);
        Assert.Equal("<h2>new</h2>", d.Lines[d.FirstChange].Text);
        Assert.Equal(4, d.Lines.Count);
    }

    [Fact]
    public void A_new_file_is_all_added_and_no_change_is_all_same()
    {
        var created = LineDiff.Compute("", "one\ntwo");
        Assert.All(created.Lines, l => Assert.Equal(DiffKind.Added, l.Kind));
        var same = LineDiff.Compute("one\ntwo", "one\ntwo");
        Assert.All(same.Lines, l => Assert.Equal(DiffKind.Same, l.Kind));
        Assert.Equal(-1, same.FirstChange);
    }

    [Fact]
    public void A_middle_too_large_for_the_table_is_still_a_correct_diff_and_says_it_is_not_the_shortest()
    {
        var n = (int)Math.Sqrt(LineDiff.TableCells) + 2;
        var a = string.Join("\n", Enumerable.Range(0, n).Select(i => "a" + i));
        var b = string.Join("\n", Enumerable.Range(0, n).Select(i => "b" + i));
        var d = LineDiff.Compute(a, b);
        Assert.False(d.Exact);
        Assert.Equal(n, d.Added);
        Assert.Equal(n, d.Removed);
        // applying it gives the new file
        Assert.Equal(b.Split('\n'), d.Lines.Where(l => l.Kind != DiffKind.Removed).Select(l => l.Text));
    }
}

public sealed class CodeTaskObserverLoopTests
{
    private sealed class Rig : IDisposable
    {
        public readonly EditRig Edit = new();
        public readonly FakeProcesses Proc = new();
        public readonly Queue<string> Script = new();
        public readonly RepoFixLoop Loop;
        public readonly RepoFixTools Tools;
        public Rig(ICodeTaskObserver? observer)
        {
            var scope = RepoScope.TryCreate(Edit.Sb.Repo, out _)!;
            var grant = new RepoFolderGrant(scope.Root, "rf-preview", DateTimeOffset.UtcNow, DateTimeOffset.MaxValue, true);
            var run = new RepoRunTools(scope, Proc, Path.Combine(Edit.Sb.Work, "scratch"), (_, _) => @"C:\fake\python.exe");
            Tools = new RepoFixTools(grant, scope, Edit.Coding, run, Edit.Perm, Edit.Backups, new RepoFixAudit(() => null, "rf-preview")) { Observer = observer };
            var o = new RepoFixOptions { BrainRetryDelays = new[] { TimeSpan.Zero }, CommitFreeGb = () => 100, PauseWait = _ => Task.CompletedTask };
            Loop = new RepoFixLoop((r, ct) => Task.FromResult(r.System == RepoFixLoop.CompactionSystem ? "Summary: nothing much happened here at all."
                : Script.Count > 0 ? Script.Dequeue() : J("give_up", new { reason = "script ended" })), Tools, o);
        }
        public static string J(string tool, object args) => JsonSerializer.Serialize(new { note = "", tool, args });
        public void Happy() { foreach (var s in new[] {
            J("read_file", new { path = "stats_utils/core.py", start = 1, end = 40 }),
            J("edit_file", new { path = "stats_utils/core.py", old = LoopRig.MedianOld, @new = LoopRig.MedianNew }),
            J("run_tests", new { command = "python -m pytest tests/test_core.py -q" }),
            J("finish", new { summary = "done" }) }) Script.Enqueue(s); }
        public void Dispose() => Edit.Dispose();
    }

    [Fact]
    public async Task The_loop_reports_start_every_read_back_change_the_test_and_the_end_in_order()
    {
        var obs = new RecordingObserver();
        using var r = new Rig(obs);
        r.Happy();
        var rep = await r.Loop.RunAsync(RepoSandbox.StatsIssue, LanguageCode.Hinglish, null, CancellationToken.None);
        Assert.Equal(RepoFixEnd.Finished, rep.End);
        Assert.Equal(new[] { "start", "file:stats_utils/core.py", "test:True", "end:Finished" }, obs.Events);
        Assert.Equal(CodeTaskKind.RepoFix, obs.Start!.Kind);
        Assert.Equal(LanguageCode.Hinglish, obs.Start.Language);
        Assert.Equal(r.Tools.Scope.Root, obs.Start.Root);
        var c = Assert.Single(obs.Changes);
        Assert.False(c.Created);
        Assert.NotNull(c.BeforePath);
        Assert.DoesNotContain("s[n // 2 - 1]", File.ReadAllText(c.BeforePath!));   // the copy from BEFORE the change
        Assert.Equal(2, obs.Changes[0].Step);
        Assert.Contains("pytest", Assert.Single(obs.Tests).Command);
        Assert.Equal(new[] { "stats_utils/core.py" }, obs.End!.ChangedFiles);
    }

    [Fact]
    public async Task A_throwing_observer_never_changes_what_the_loop_does()
    {
        using var plain = new Rig(null);
        plain.Happy();
        var a = await plain.Loop.RunAsync(RepoSandbox.StatsIssue, LanguageCode.English, null, CancellationToken.None);
        using var noisy = new Rig(new RecordingObserver { Throw = true });
        noisy.Happy();
        var b = await noisy.Loop.RunAsync(RepoSandbox.StatsIssue, LanguageCode.English, null, CancellationToken.None);
        Assert.Equal(a.End, b.End);
        Assert.Equal(a.ChangedFiles, b.ChangedFiles);
        Assert.Equal(a.Steps, b.Steps);
        Assert.Equal(a.TestsPassedAfterLastChange, b.TestsPassedAfterLastChange);
        Assert.Equal(plain.Edit.Sb.Read("stats_utils/core.py"), noisy.Edit.Sb.Read("stats_utils/core.py"));
    }

    [Fact]
    public async Task A_refused_edit_is_not_reported_as_a_change()
    {
        var obs = new RecordingObserver();
        using var r = new Rig(obs);
        r.Script.Enqueue(Rig.J("edit_file", new { path = "stats_utils/core.py", old = "this text is not there", @new = "x" }));
        r.Script.Enqueue(Rig.J("give_up", new { reason = "cannot" }));
        await r.Loop.RunAsync(RepoSandbox.StatsIssue, LanguageCode.English, null, CancellationToken.None);
        Assert.Empty(obs.Changes);
        Assert.Equal("end:GaveUp", obs.Events[^1]);
    }
}

public sealed class LivePreviewHubTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-preview-" + Guid.NewGuid().ToString("N")[..8]);

    public LivePreviewHubTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "site", "css"));
        File.WriteAllText(Path.Combine(_dir, "site", "index.html"), "<html>\n<body>\n<h1>Old</h1>\n</body>\n</html>\n");
        File.WriteAllText(Path.Combine(_dir, "site", "css", "app.css"), "body { color: black; }\n");
        Directory.CreateDirectory(Path.Combine(_dir, "lib"));
        File.WriteAllText(Path.Combine(_dir, "lib", "core.py"), "def f():\n    return 1\n");
        Directory.CreateDirectory(Path.Combine(_dir, "backups"));
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (Exception) { } }

    private string Site => Path.Combine(_dir, "site");

    /// <summary>Edits a file the way the tools do: the before copy in backups, then the new text.</summary>
    private CodeFileChange Edit(string task, string root, string rel, string newText, int step = 1)
    {
        var full = Path.Combine(root, rel);
        var bak = Path.Combine(_dir, "backups", Guid.NewGuid().ToString("N") + ".bak");
        File.Copy(full, bak);
        File.WriteAllText(full, newText);
        return new CodeFileChange(task, root, rel, bak, false, 3, step);
    }

    [Fact]
    public void A_change_of_the_page_becomes_the_left_diff_and_the_live_page_and_every_change_raises_the_revision()
    {
        var hub = new LivePreviewHub();
        var seen = new List<LivePreviewState>();
        hub.Changed += seen.Add;
        hub.Started(new CodeTaskStart("t1", Site, CodeTaskKind.RepoFix, "site", LanguageCode.Hinglish));
        Assert.True(hub.Current.Running);
        Assert.Equal(PreviewLiveKind.File, hub.Current.LiveKind);   // index.html of the folder, before any change
        var r0 = hub.Current.Revision;
        hub.FileChanged(Edit("t1", Site, "index.html", "<html>\n<body>\n<h1>New heading</h1>\n</body>\n</html>\n"));
        var s = hub.Current;
        Assert.True(s.IsChange);
        Assert.Equal("index.html", s.File);
        Assert.Equal((1, 1), (s.Diff!.Added, s.Diff.Removed));
        Assert.Equal("<h1>New heading</h1>", s.Diff.Lines.Single(l => l.Kind == DiffKind.Added).Text);
        Assert.Equal(Path.Combine(Site, "index.html"), s.LiveUri!.LocalPath);
        Assert.True(s.Revision > r0);
        // a CSS change keeps the page in the live view (it reloads) and the left side shows the CSS diff
        hub.FileChanged(Edit("t1", Site, Path.Combine("css", "app.css"), "body { color: navy; }\n", 2));
        Assert.Equal(Path.Combine("css", "app.css"), hub.Current.File);
        Assert.Equal(Path.Combine(Site, "index.html"), hub.Current.LiveUri!.LocalPath);
        Assert.Equal(new[] { "index.html", Path.Combine("css", "app.css") }, hub.Current.ChangedFiles);
        hub.TestRan(new CodeTestResult("t1", "npm test", true, true, "3 passed", 3));
        hub.Finished(new CodeTaskEnd("t1", "Finished", hub.Current.ChangedFiles));
        Assert.False(hub.Current.Running);
        Assert.Equal("Finished", hub.Current.End);
        Assert.True(hub.Current.LastTest!.Passed);
        Assert.True(seen.Select(x => x.Revision).SequenceEqual(seen.Select(x => x.Revision).OrderBy(x => x)));
        Assert.Equal(5, seen.Count);
    }

    [Fact]
    public void Events_of_a_task_the_window_no_longer_follows_are_ignored()
    {
        var hub = new LivePreviewHub();
        hub.Started(new CodeTaskStart("old", Site, CodeTaskKind.RepoFix, "site", LanguageCode.English));
        hub.Started(new CodeTaskStart("new", Path.Combine(_dir, "lib"), CodeTaskKind.RepoFix, "lib", LanguageCode.English));
        var before = hub.Current;
        hub.FileChanged(Edit("old", Site, "index.html", "x"));
        hub.Finished(new CodeTaskEnd("old", "Finished", new[] { "index.html" }));
        Assert.Same(before, hub.Current);
    }

    [Fact]
    public void A_project_without_a_page_shows_no_live_view()
    {
        var hub = new LivePreviewHub();
        var lib = Path.Combine(_dir, "lib");
        hub.Started(new CodeTaskStart("t", lib, CodeTaskKind.RepoFix, "lib", LanguageCode.English));
        hub.FileChanged(Edit("t", lib, "core.py", "def f():\n    return 2\n"));
        Assert.Equal(PreviewLiveKind.None, hub.Current.LiveKind);
        Assert.Null(hub.Current.LiveUri);
        Assert.Equal("core.py", hub.Current.File);
    }

    [Fact]
    public void The_preview_is_offered_once_per_task_only_when_a_window_exists_and_is_not_open_and_never_opened_by_itself()
    {
        var hub = new LivePreviewHub();
        var said = new List<string>();
        hub.Offer = (t, _) => said.Add(t);
        hub.Started(new CodeTaskStart("a", Site, CodeTaskKind.RepoFix, "site", LanguageCode.Hinglish));
        Assert.Empty(said);                                   // no window in this mode: nothing to offer
        var w = new FakeWindow(hub);
        hub.Started(new CodeTaskStart("b", Site, CodeTaskKind.RepoFix, "site", LanguageCode.Hinglish));
        hub.Started(new CodeTaskStart("b", Site, CodeTaskKind.RepoFix, "site", LanguageCode.Hinglish));
        Assert.Single(said);
        Assert.Contains("Live preview dekhna hai?", said[0]);
        Assert.Contains("preview dikhao", said[0]);
        Assert.Empty(w.Commands);                             // offered in words, never opened
        w.Shown = true;
        hub.Started(new CodeTaskStart("c", Site, CodeTaskKind.RepoFix, "site", LanguageCode.Hinglish));
        Assert.Single(said);                                  // already open: no offer
    }

    [Fact]
    public void Watching_a_named_folder_shows_its_page_and_secret_or_system_folders_are_refused()
    {
        var hub = new LivePreviewHub();
        var s = hub.Watch(Site, null, out var why);
        Assert.NotNull(s);
        Assert.Equal("index.html", s!.File);
        Assert.False(s.IsChange);
        Assert.Equal(PreviewLiveKind.File, s.LiveKind);
        Assert.Null(hub.Watch(Environment.GetFolderPath(Environment.SpecialFolder.Windows), null, out why));
        Assert.Contains("system", why);
        Assert.Null(hub.Watch(Path.Combine(_dir, "nope"), null, out why));
        Assert.Contains("not found", why);
        Assert.Null(hub.Watch(_dir, _dir, out why));                     // Vaani's own data folder
    }

    [Fact]
    public void Naming_the_folder_of_a_finished_task_again_keeps_its_last_change()
    {
        var hub = new LivePreviewHub();
        hub.Started(new CodeTaskStart("t", Site, CodeTaskKind.RepoFix, "site", LanguageCode.English));
        hub.FileChanged(Edit("t", Site, "index.html", "<h1>Changed</h1>\n"));
        hub.Finished(new CodeTaskEnd("t", "Finished", new[] { "index.html" }));
        var s = hub.Watch(Site, null, out _)!;
        Assert.True(s.IsChange);
        Assert.Equal("Finished", s.End);
        Assert.Equal("t", s.TaskId);
    }

    [Fact]
    public void Only_a_local_dev_server_url_the_person_named_is_shown()
    {
        var hub = new LivePreviewHub();
        hub.Watch(Site, null, out _);
        Assert.Null(hub.UseDevServer("https://example.com/", out var why));
        Assert.Contains("local", why);
        Assert.Null(hub.UseDevServer("file:///C:/x.html", out _));
        var s = hub.UseDevServer("http://localhost:5173/", out _);
        Assert.Equal(PreviewLiveKind.Url, s!.LiveKind);
        Assert.Equal("http://localhost:5173/", s.LiveUri!.ToString());
        // a task in ANOTHER folder forgets it
        hub.Started(new CodeTaskStart("t", Path.Combine(_dir, "lib"), CodeTaskKind.RepoFix, "lib", LanguageCode.English));
        Assert.NotEqual(PreviewLiveKind.Url, hub.Current.LiveKind);
    }

    [Fact]
    public void A_saved_work_folder_deliverable_is_reported_as_new_files()
    {
        var hub = new LivePreviewHub();
        var folder = Path.Combine(_dir, "work", "20261215-todo");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "result.md"), "# todo");
        File.WriteAllText(Path.Combine(folder, "index.html"), "<h1>Todo</h1>\n");
        VAANI.Wiring.Actions.AgentsWorkRunner.Report(hub, new VAANI.Wiring.Actions.WorkFolderResult(folder, new[] { "result.md", "index.html" }), "todo", LanguageCode.English);
        var s = hub.Current;
        Assert.Equal(CodeTaskKind.WorkFolder, s.Kind);
        Assert.Equal("Saved", s.End);
        Assert.Equal("index.html", s.File);
        Assert.All(s.Diff!.Lines, l => Assert.Equal(DiffKind.Added, l.Kind));
        Assert.Equal(Path.Combine(folder, "index.html"), s.LiveUri!.LocalPath);
    }
}

public sealed class PreviewActionTests : IDisposable
{
    private readonly string _site = Path.Combine(Path.GetTempPath(), "vaani-preview-act-" + Guid.NewGuid().ToString("N")[..8]);
    public PreviewActionTests() { Directory.CreateDirectory(_site); File.WriteAllText(Path.Combine(_site, "index.html"), "<h1>Hi</h1>"); }
    public void Dispose() { try { Directory.Delete(_site, true); } catch (Exception) { } }

    private static ActionRequest Req(string action, string target = "", params (string, string)[] args) =>
        new(action, target, args.ToDictionary(a => a.Item1, a => a.Item2));

    [Fact]
    public async Task Without_a_window_both_actions_say_so_honestly()
    {
        var hub = new LivePreviewHub();
        var show = await new PreviewShowHandler(hub).RunAsync(Req("preview_show"), false, LanguageCode.Hinglish, default);
        Assert.False(show.Succeeded);
        Assert.Contains("available nahi", show.Spoken);
        var hide = await new PreviewHideHandler(null).RunAsync(Req("preview_hide"), false, LanguageCode.English, default);
        Assert.False(hide.Succeeded);
    }

    [Fact]
    public async Task Show_opens_without_focus_large_enlarges_and_hide_closes_in_the_persons_language()
    {
        var hub = new LivePreviewHub();
        var w = new FakeWindow(hub);
        var show = await new PreviewShowHandler(hub).RunAsync(Req("preview_show", _site), false, LanguageCode.Hinglish, default);
        Assert.True(show.Succeeded, show.Detail);
        Assert.Equal(PreviewWindowCommand.Show, w.Commands[^1]);
        Assert.Contains("focus aapke paas hi hai", show.Spoken);
        Assert.Contains("index.html", show.Spoken);
        var big = await new PreviewShowHandler(hub).RunAsync(Req("preview_show", "", ("size", "large")), false, LanguageCode.Hinglish, default);
        Assert.Equal(PreviewWindowCommand.ShowLarge, w.Commands[^1]);
        Assert.Contains("badi kar di", big.Spoken);
        var hide = await new PreviewHideHandler(hub).RunAsync(Req("preview_hide"), false, LanguageCode.Hindi, default);
        Assert.True(hide.Succeeded);
        Assert.Equal(PreviewWindowCommand.Hide, w.Commands[^1]);
        Assert.Contains("बंद", hide.Spoken);
        var again = await new PreviewHideHandler(hub).RunAsync(Req("preview_hide"), false, LanguageCode.Hinglish, default);
        Assert.Contains("pehle se band", again.Spoken);
        Assert.All(new[] { show.Spoken!, big.Spoken!, hide.Spoken!, again.Spoken! }, t => Assert.Equal(0, FeminineVoiceGuard.CountMasculineFirstPerson(t)));
    }

    [Fact]
    public async Task A_large_size_the_person_did_not_ask_for_is_not_done()
    {
        // live 2026-12-15: the planner added size large to a plain "preview dikhao"
        var hub = new LivePreviewHub();
        var w = new FakeWindow(hub);
        Assert.NotNull(PreviewWiring.Hint("preview dikhao", hub));
        var r = await new PreviewShowHandler(hub).RunAsync(Req("preview_show", "", ("size", "large")), false, LanguageCode.Hinglish, default);
        Assert.Equal(PreviewWindowCommand.Show, w.Commands[^1]);
        Assert.DoesNotContain("badi", r.Spoken);
        w.Shown = true;
        Assert.NotNull(PreviewWiring.Hint("is page ko bada karo", hub));
        await new PreviewShowHandler(hub).RunAsync(Req("preview_show", "", ("size", "large")), false, LanguageCode.Hinglish, default);
        Assert.Equal(PreviewWindowCommand.ShowLarge, w.Commands[^1]);
    }

    [Fact]
    public async Task A_non_local_url_and_a_system_folder_are_refused_and_nothing_opens()
    {
        var hub = new LivePreviewHub();
        var w = new FakeWindow(hub);
        var url = await new PreviewShowHandler(hub).RunAsync(Req("preview_show", "https://example.com"), false, LanguageCode.English, default);
        Assert.False(url.Succeeded);
        Assert.Contains("localhost", url.Spoken);
        var sys = await new PreviewShowHandler(hub).RunAsync(Req("preview_show", Environment.GetFolderPath(Environment.SpecialFolder.Windows)), false, LanguageCode.English, default);
        Assert.False(sys.Succeeded);
        Assert.Empty(w.Commands);
    }

    [Fact]
    public async Task A_local_dev_server_the_person_named_is_shown_and_placeholder_targets_are_ignored()
    {
        var hub = new LivePreviewHub();
        _ = new FakeWindow(hub);
        var r = await new PreviewShowHandler(hub).RunAsync(Req("preview_show", "localhost:3000"), false, LanguageCode.English, default);
        Assert.True(r.Succeeded);
        Assert.Equal("http://localhost:3000/", hub.Current.LiveUri!.ToString());
        Assert.Equal((null, null), PreviewShowHandler.ParseTarget("current"));
        Assert.Equal((null, null), PreviewShowHandler.ParseTarget("this page"));
    }

    [Fact]
    public void The_planner_is_offered_the_actions_only_for_preview_sentences_or_this_page_while_the_window_is_open()
    {
        var hub = new LivePreviewHub();
        Assert.Null(PreviewWiring.Hint("preview dikhao", hub));          // no window in this mode
        var w = new FakeWindow(hub);
        var show = PreviewWiring.Hint("preview dikhao", hub)!;
        Assert.StartsWith(ConversationPrompt.ActionLinePrefix + "preview_show", show);
        Assert.DoesNotContain("preview_hide", show);
        Assert.Contains("preview_hide", PreviewWiring.Hint("preview band karo", hub));
        Assert.Contains("preview_show", PreviewWiring.Hint("live preview dekhna hai mujhe", hub));
        Assert.Contains("preview_show", PreviewWiring.Hint("प्रीव्यू दिखाओ", hub));
        Assert.Null(PreviewWiring.Hint("is page ko bada karo", hub));    // the window is not open: "this page" is something else
        w.Shown = true;
        Assert.Contains("preview_show", PreviewWiring.Hint("is page ko bada karo", hub));
        Assert.Contains("preview_hide", PreviewWiring.Hint("isko band karo", hub));
        Assert.Null(PreviewWiring.Hint("aaj mausam kaisa hai", hub));
        Assert.Null(PreviewWiring.Hint("Downloads folder kholo", hub));
    }

    [Fact]
    public void The_catalogue_has_both_contextual_entries_at_level_2_and_the_handlers_match()
    {
        foreach (var name in new[] { "preview_show", "preview_hide" })
        {
            var s = Assert.Single(ActionCatalog.Contextual, c => c.Name == name);
            Assert.Equal(VAANI.Core.Models.PermissionTier.Level2Assist, s.Tier);
            Assert.DoesNotContain(s, ActionCatalog.All);
            foreach (var l in new[] { LanguageCode.English, LanguageCode.Hindi, LanguageCode.Hinglish })
                Assert.EndsWith("?", s.Confirm(Req(name), l));
        }
        Assert.True(ActionCatalog.Check(Req("preview_show")).Ok);
        Assert.True(ActionCatalog.Check(Req("preview_show", @"D:\site", ("size", "large"))).Ok);
        Assert.True(ActionCatalog.Check(Req("preview_hide")).Ok);
        Assert.Equal(PermissionTier.Level2Assist, new PreviewShowHandler(null).Tier);
        Assert.Equal(PermissionTier.Level2Assist, new PreviewHideHandler(null).Tier);
        Assert.False(((VAANI.Wiring.Actions.IActionHandler)new PreviewShowHandler(null)).AsksEachTime);
    }
}
