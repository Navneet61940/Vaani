// Options + raw (pre-merge) data types for the native Windows screen context source.
// Ported from the original design tools/screen/screen-context.ps1 (params, caps, skip list, lines 8, 26, 31-52) - behaviour kept, native C#.
namespace VAANI.Native.Screen;

public sealed class ScreenReadOptions
{
    /// <summary>UIA items kept (PS1 -MaxUia 220).</summary>
    public int MaxUia { get; init; } = 220;
    /// <summary>OCR lines kept (PS1 line 114: 260).</summary>
    public int MaxOcrLines { get; init; } = 260;
    /// <summary>Total items handed to the Brain (JS normalizeContext maxItems 260).</summary>
    public int MaxItems { get; init; } = 260;
    public int MaxDocTexts { get; init; } = 4;
    public int MaxDocChars { get; init; } = 1500;
    /// <summary>UIA tree walk caps (the PS1 had none and could hang on huge trees).</summary>
    public int MaxUiaDepth { get; init; } = 40;
    public int MaxUiaVisited { get; init; } = 4000;
    public bool EnableOcr { get; init; } = true;
    /// <summary>
    /// null = the user-profile OCR engine only. Otherwise language tags, e.g. {"en","hi"}: every available engine runs and the
    /// lines are merged; a tag whose OCR language pack is missing is reported in Notes, never silently skipped.
    /// </summary>
    public IReadOnlyList<string>? OcrLanguages { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(25);
    public int MinWindowWidth { get; init; } = 240;
    public int MinWindowHeight { get; init; } = 160;
    /// <summary>Windows of these processes are never the target (terminals, shell, the overlay's own host...).</summary>
    public IReadOnlySet<string> SkipProcesses { get; init; } = DefaultSkipProcesses;
    /// <summary>Windows of these processes are never read at all (password managers, credential / lock UI). Safety deny-list, not intent routing.</summary>
    public IReadOnlySet<string> SensitiveProcesses { get; init; } = DefaultSensitiveProcesses;
    public IReadOnlyList<string> SensitiveTitleFragments { get; init; } = new[] { "Windows Security", "User Account Control", "Credential" };

    public static readonly IReadOnlySet<string> DefaultSkipProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "VAANI", "Vaani", "VAANI.Shell", "the original design", "WindowsTerminal", "cmd", "conhost", "powershell", "pwsh", "claude", "OpenConsole",
        "Shell_TrayWnd", "SearchHost", "StartMenuExperienceHost", "ShellExperienceHost", "TextInputHost", "LockApp",
    };

    public static readonly IReadOnlySet<string> DefaultSensitiveProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "LogonUI", "CredentialUIBroker", "consent", "KeePass", "KeePassXC", "1Password", "Bitwarden", "Dashlane", "LastPass", "Enpass", "NordPass",
    };
}

/// <summary>A top-level window as the enumerator saw it (fixture-friendly).</summary>
public sealed record WindowCandidate(
    nint Hwnd, string Title, string Process, int Pid, int X, int Y, int W, int H,
    bool Visible = true, bool Iconic = false, bool ToolWindow = false, bool NoActivate = false, bool Transparent = false, bool Cloaked = false);

public sealed record RawUiaElement(string ControlType, string Name, double X, double Y, double W, double H, bool IsPassword = false, bool IsOffscreen = false);
public sealed record RawDoc(string ControlType, string Name, string Text, double X, double Y, double W, double H, bool IsPassword = false);
public sealed record RawOcrWord(string Text, double X, double Y, double W, double H);
public sealed record RawOcrLine(string Text, IReadOnlyList<RawOcrWord> Words);

/// <summary>What happened during one read; the caller can log latency without touching the Brain types.</summary>
public sealed record ScreenReadDiagnostics(
    int CaptureMs, int UiaMs, int OcrMs, int TotalMs, string? CaptureBy, string? OcrLang,
    int RedactedFields, int RedactedOcrLines, IReadOnlyList<string> OcrLanguagesInstalled, string? SessionState);

public static class ScreenErrors
{
    public const string NoWindow = "no suitable window is open (only Vaani / terminals / tool windows)";
    public const string SensitiveWindow = "the window in front is a sensitive window (password manager or credential prompt); it is not read";
    public const string LockedNoWindowImage = "the session is locked and the window could not be rendered; nothing was read";
    public const string CaptureFailed = "neither the screen nor the window could be captured";
    public const string NoOcrLanguage = "no OCR language is installed (Settings > Time & language > Language)";
    public static string Timeout(int ms) => $"screen read timed out after {ms} ms";
}
