using System.Globalization;

namespace VAANI.MicLab.Ui;

/// <summary>
/// Parsed command line of VaaniMicLab.exe. <c>--selftest &lt;png&gt; [--size WxH] [--tab history|compare|accuracy|diagnostics]</c> renders the window with SAMPLE data and exits.
/// <c>--state idle|recording|transcribing|error</c> (selftest only) picks the SAMPLE state shown. Error is set when the arguments are not understood (exit code 2).
/// </summary>
public sealed record MicLabCommandLine(string? SelfTestPath, string? Error, int Width = 1440, int Height = 900, string Tab = "history", string State = "idle")
{
    public const int MinSize = 640, MaxSize = 7680;
    public static readonly string[] Tabs = { "history", "compare", "accuracy", "diagnostics" };
    public static readonly string[] States = { "idle", "recording", "transcribing", "error" };
    public bool IsSelfTest => SelfTestPath is not null;
    public bool Ok => Error is null;

    public static MicLabCommandLine Parse(IReadOnlyList<string> args)
    {
        string? path = null, tab = null, state = null;
        int w = 1440, h = 900; var sizeGiven = false;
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
                if (i + 1 >= args.Count) return new(null, "--size needs WxH, for example 1440x900");
                var e = ParseSize(args[++i], out w, out h); if (e is not null) return new(null, e);
                sizeGiven = true;
            }
            else if (a.StartsWith("--size=", StringComparison.OrdinalIgnoreCase))
            {
                var e = ParseSize(a["--size=".Length..], out w, out h); if (e is not null) return new(null, e);
                sizeGiven = true;
            }
            else if (a.Equals("--tab", StringComparison.OrdinalIgnoreCase) || a.StartsWith("--tab=", StringComparison.OrdinalIgnoreCase))
            {
                string v;
                if (a.Contains('=')) v = a[(a.IndexOf('=') + 1)..];
                else { if (i + 1 >= args.Count) return new(null, "--tab needs one of: " + string.Join(", ", Tabs)); v = args[++i]; }
                tab = v.Trim().ToLowerInvariant();
                if (!Tabs.Contains(tab)) return new(null, "--tab must be one of: " + string.Join(", ", Tabs) + ", got: " + v);
            }
            else if (a.Equals("--state", StringComparison.OrdinalIgnoreCase) || a.StartsWith("--state=", StringComparison.OrdinalIgnoreCase))
            {
                string v;
                if (a.Contains('=')) v = a[(a.IndexOf('=') + 1)..];
                else { if (i + 1 >= args.Count) return new(null, "--state needs one of: " + string.Join(", ", States)); v = args[++i]; }
                state = v.Trim().ToLowerInvariant();
                if (!States.Contains(state)) return new(null, "--state must be one of: " + string.Join(", ", States) + ", got: " + v);
            }
            else return new(null, "unknown argument: " + a);
        }
        if (path is null && (tab is not null || state is not null || sizeGiven)) return new(null, "--size, --tab and --state are only used together with --selftest");
        return new(path, null, w, h, tab ?? "history", state ?? "idle");
    }

    private static string? ParseSize(string s, out int w, out int h)
    {
        w = 1440; h = 900;
        var parts = s.Split('x', 'X');
        if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var pw)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ph))
            return "--size must look like 1440x900, got: " + s;
        if (pw < MinSize || ph < MinSize || pw > MaxSize || ph > MaxSize)
            return "--size must be between " + MinSize + " and " + MaxSize + " in both directions, got: " + s;
        w = pw; h = ph; return null;
    }
}
