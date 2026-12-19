using System;
using System.Collections.Generic;
using System.Globalization;
using VAANI.Shell.Theme;

namespace VAANI.Shell.Startup;

/// <summary>
/// Parsed command line. SelfTestPath is set for --selftest &lt;png&gt;; Error is set when the arguments are not understood.
/// Optional: --size WxH (selftest PNG size, default 1280x800), --lang en|hi|hinglish (UI chrome language; overrides the stored ui.language),
/// --section Talk|Research|Screen|Memory|Settings and --collapsed (selftest only: which view, presence collapsed),
/// --fake-runtime (selftest only: drive the Talk view through the real runtime adapters over a scripted fake runtime).
/// </summary>
public sealed record ShellCommandLine(string? SelfTestPath, string? Error,
    int Width = 1280, int Height = 800, UiLanguage Language = UiLanguage.English, string Section = "Talk", bool Collapsed = false,
    bool FakeRuntime = false)
{
    /// <summary>True when --lang was on the command line: it then overrides the stored ui.language setting.</summary>
    public bool LanguageGiven { get; init; }

    /// <summary>--avatar-sequence &lt;dir&gt; (selftest only): render the avatar PNG sequence + contact sheet into this folder (needs --fake-runtime).</summary>
    public string? AvatarSequenceDir { get; init; }
    /// <summary>--avatar-model &lt;vrm&gt; (repeatable, selftest only): the VRM files the sequence renders. None given = the dev models under dev-assets when present, else discovery.</summary>
    public IReadOnlyList<string> AvatarModels { get; init; } = Array.Empty<string>();

    /// <summary>--diagnostics [&lt;out.zip&gt;] (headless): writes the diagnostics zip and exits (0 ok, 3 blocked by the redaction self-check, 1 error). No path = the Desktop.</summary>
    public bool IsDiagnostics { get; init; }
    /// <summary>The zip path given after --diagnostics, or null (then the Desktop is used).</summary>
    public string? DiagnosticsPath { get; init; }
    /// <summary>--include-voice-takes (with --diagnostics): add the support-mode voice takes.</summary>
    public bool IncludeVoiceTakes { get; init; }
    /// <summary>--include-support-text (with --diagnostics): keep the support-mode recognised text in the logs.</summary>
    public bool IncludeSupportText { get; init; }
    /// <summary>--health-check (headless): prints the health list and exits (0 all green, 2 amber, 3 red).</summary>
    public bool IsHealthCheck { get; init; }
    /// <summary>True for the headless diagnostics commands: no window is opened.</summary>
    public bool IsHeadlessDiagnostics => IsDiagnostics || IsHealthCheck;

    public const int MinSize = 640, MaxSize = 7680;
    public bool IsSelfTest => SelfTestPath is not null;
    public bool Ok => Error is null;

    public static ShellCommandLine Parse(IReadOnlyList<string> args)
    {
        string? path = null, section = null, seqDir = null; var models = new List<string>();
        int w = 1280, h = 800; var lang = UiLanguage.English; var collapsed = false; var sizeGiven = false; var fake = false; var langGiven = false;
        var diag = false; string? diagPath = null; var takes = false; var text = false; var health = false;
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (a.Equals("--selftest", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(args[i + 1]))
                    return new(null, "--selftest needs a PNG output path");
                path = args[++i];
            }
            else if (a.StartsWith("--selftest=", StringComparison.OrdinalIgnoreCase))
            {
                var v = a["--selftest=".Length..];
                if (string.IsNullOrWhiteSpace(v)) return new(null, "--selftest needs a PNG output path");
                path = v;
            }
            else if (a.Equals("--size", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Count) return new(null, "--size needs WxH, for example 1920x1080");
                var e = ParseSize(args[++i], out w, out h); if (e is not null) return new(null, e);
                sizeGiven = true;
            }
            else if (a.StartsWith("--size=", StringComparison.OrdinalIgnoreCase))
            {
                var e = ParseSize(a["--size=".Length..], out w, out h); if (e is not null) return new(null, e);
                sizeGiven = true;
            }
            else if (a.Equals("--lang", StringComparison.OrdinalIgnoreCase) || a.StartsWith("--lang=", StringComparison.OrdinalIgnoreCase))
            {
                string? code;
                if (a.Contains('=')) code = a[(a.IndexOf('=') + 1)..];
                else { if (i + 1 >= args.Count) return new(null, "--lang needs en, hi or hinglish"); code = args[++i]; }
                var l = UiText.Parse(code);
                if (l is null) return new(null, "--lang must be en, hi or hinglish, got: " + code);
                lang = l.Value; langGiven = true;
            }
            else if (a.Equals("--section", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Count) return new(null, "--section needs one of: Talk, Research, Screen, Memory, Settings");
                section = args[++i];
            }
            else if (a.Equals("--avatar-sequence", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(args[i + 1]))
                    return new(null, "--avatar-sequence needs an output folder");
                seqDir = args[++i];
            }
            else if (a.Equals("--avatar-model", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(args[i + 1]))
                    return new(null, "--avatar-model needs a .vrm file path");
                models.Add(args[++i]);
            }
            else if (a.Equals("--diagnostics", StringComparison.OrdinalIgnoreCase))
            {
                diag = true;
                // the output path is optional: the next argument is the path unless it is another option
                if (i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(args[i + 1])) diagPath = args[++i];
            }
            else if (a.StartsWith("--diagnostics=", StringComparison.OrdinalIgnoreCase))
            {
                var v = a["--diagnostics=".Length..];
                if (string.IsNullOrWhiteSpace(v)) return new(null, "--diagnostics= needs a zip path (or use --diagnostics alone for the Desktop)");
                diag = true; diagPath = v;
            }
            else if (a.Equals("--include-voice-takes", StringComparison.OrdinalIgnoreCase)) takes = true;
            else if (a.Equals("--include-support-text", StringComparison.OrdinalIgnoreCase)) text = true;
            else if (a.Equals("--health-check", StringComparison.OrdinalIgnoreCase)) health = true;
            else if (a.Equals("--collapsed", StringComparison.OrdinalIgnoreCase)) collapsed = true;
            else if (a.Equals("--fake-runtime", StringComparison.OrdinalIgnoreCase)) fake = true;
            else return new(null, "unknown argument: " + a);
        }
        if ((takes || text) && !diag) return new(null, "--include-voice-takes and --include-support-text only apply together with --diagnostics");
        if (diag && health) return new(null, "--diagnostics and --health-check cannot be combined");
        if ((diag || health) && (path is not null || seqDir is not null || models.Count > 0 || sizeGiven || section is not null || collapsed || fake))
            return new(null, "--diagnostics and --health-check cannot be combined with the --selftest options");
        if (section is not null && Array.FindIndex(VAANI.Shell.ViewModels.MainViewModel.Sections, s => s.Equals(section, StringComparison.OrdinalIgnoreCase)) < 0)
            return new(null, "--section must be one of: " + string.Join(", ", VAANI.Shell.ViewModels.MainViewModel.Sections));
        if (path is null && (sizeGiven || section is not null || collapsed || fake))
            return new(null, "--size, --section, --collapsed and --fake-runtime only apply together with --selftest <png>");
        if ((seqDir is not null || models.Count > 0) && path is null)
            return new(null, "--avatar-sequence and --avatar-model only apply together with --selftest <png>");
        if (seqDir is null && models.Count > 0) return new(null, "--avatar-model needs --avatar-sequence <folder>");
        if (seqDir is not null && !fake) return new(null, "--avatar-sequence needs --fake-runtime");
        var canon = section is null ? "Talk" : Array.Find(VAANI.Shell.ViewModels.MainViewModel.Sections, s => s.Equals(section, StringComparison.OrdinalIgnoreCase))!;
        return new(path, null, w, h, lang, canon, collapsed, fake) { LanguageGiven = langGiven, AvatarSequenceDir = seqDir, AvatarModels = models,
            IsDiagnostics = diag, DiagnosticsPath = diagPath, IncludeVoiceTakes = takes, IncludeSupportText = text, IsHealthCheck = health };
    }

    private static string? ParseSize(string text, out int w, out int h)
    {
        w = 1280; h = 800;
        var parts = text.Split('x', 'X');
        if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var pw)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ph))
            return "--size must look like 1280x800, got: " + text;
        if (pw < MinSize || ph < MinSize / 2 || pw > MaxSize || ph > MaxSize) return "--size out of range (" + MinSize + ".." + MaxSize + "): " + text;
        w = pw; h = ph; return null;
    }
}
