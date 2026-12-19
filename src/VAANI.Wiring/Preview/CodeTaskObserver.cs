// Owner 2026-12-15 (Live Preview: "while Vaani writes / changes code, show the UI at the same time in another window"). The EVENT STREAM of a code
// task: repo_fix (the repo-fix tool loop) and the work-folder code deliverable report what they did through this small observer. The
// loop logic is unchanged: the observer only HEARS what already happened (a file was changed and read back, a test ran, the task ended). An observer
// that throws never breaks the task (Safe*).
using VAANI.Core.Models;

namespace VAANI.Wiring.Preview;

public enum CodeTaskKind { RepoFix, SelfUpdate, WorkFolder }

/// <summary>A code task started in <paramref name="Root"/> (the folder it may change).</summary>
public sealed record CodeTaskStart(string TaskId, string Root, CodeTaskKind Kind, string Title, LanguageCode Language);

/// <summary>A file was changed (or created) and read back. <paramref name="BeforePath"/> = a copy of the file before THIS change (the edit's backup),
/// null for a new file. <paramref name="RelativePath"/> uses the task's own separators.</summary>
public sealed record CodeFileChange(string TaskId, string Root, string RelativePath, string? BeforePath, bool Created, int Line, int Step);

/// <summary>The project's own tests ran (the exact command and what they said).</summary>
public sealed record CodeTestResult(string TaskId, string Command, bool Started, bool Passed, string Summary, int Step);

/// <summary>The task ended (<paramref name="End"/>: Finished / GaveUp / NoProgress / Stopped / Grant / Cancelled / Saved).</summary>
public sealed record CodeTaskEnd(string TaskId, string End, IReadOnlyList<string> ChangedFiles);

/// <summary>Hears a code task. Called on the task's own thread; must return quickly and never block the task.</summary>
public interface ICodeTaskObserver
{
    void Started(CodeTaskStart start);
    void FileChanged(CodeFileChange change);
    void TestRan(CodeTestResult test);
    void Finished(CodeTaskEnd end);
}

/// <summary>Calls an observer without ever letting it break the task.</summary>
public static class CodeTaskObserverExtensions
{
    public static void SafeStarted(this ICodeTaskObserver? o, CodeTaskStart s) { if (o is null) return; try { o.Started(s); } catch (Exception) { } }
    public static void SafeFileChanged(this ICodeTaskObserver? o, CodeFileChange c) { if (o is null) return; try { o.FileChanged(c); } catch (Exception) { } }
    public static void SafeTestRan(this ICodeTaskObserver? o, CodeTestResult t) { if (o is null) return; try { o.TestRan(t); } catch (Exception) { } }
    public static void SafeFinished(this ICodeTaskObserver? o, CodeTaskEnd e) { if (o is null) return; try { o.Finished(e); } catch (Exception) { } }
}
