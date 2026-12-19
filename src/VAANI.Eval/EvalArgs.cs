// vaani-eval: command line parsing (pure). New code, W4Ca 2026-12-12.
// Public surface used by tests (W4Cc): EvalArgs.Parse, EvalCommand, EvalArgsException.
namespace VAANI.Eval;

public enum EvalCommand { Ears, Planner, Escalation, All }

/// <summary>A command line the CLI cannot use (exit code 2). The message never contains the key.</summary>
public sealed class EvalArgsException(string message) : Exception(message);

/// <summary>The dry-run scripted model flavour (never a measurement): Oracle answers every item right, Wrong answers wrongly on purpose, Blank answers unusable text.</summary>
public enum DryRunMode { Oracle, Wrong, Blank }

/// <summary>Parsed command line. <see cref="Parse"/> is pure (reads no environment variable, no file, no network).</summary>
public sealed record EvalArgs
{
    public const string Usage =
        "usage: vaani-eval <ears|planner|escalation|all> [options]\n" +
        "  --set <json>              sealed set file (ears | planner | escalation commands)\n" +
        "  --ears-set / --planner-set / --escalation-set <json>   set files for the 'all' command (a missing one is an error)\n" +
        "  --endpoint <url>          OpenAI-compatible server (base URL or full /v1/chat/completions URL); loopback only unless --allow-external\n" +
        "  --model <name>            model name sent to the server\n" +
        "  --key-env <ENVVAR>        NAME of the environment variable that holds the key (the key itself is never printed)\n" +
        "  --out <dir>               report folder (default: ./vaani-eval-out/<yyyyMMdd-HHmmss>)\n" +
        "  --allow-external          allow a non-loopback endpoint (said loudly in the report)\n" +
        "  --dry-run [oracle|wrong|blank]   scripted model, 'DRY-RUN: scripted model, not a measurement'\n" +
        "  --timeout-ms <n>          per-item model timeout (default: product default per suite)\n" +
        "  --max-tokens <n>          cap on the answer length sent to the server (default: the request's own budget)\n" +
        "  --limit <n>               first n items of each set (a limited run is labelled in the report)\n" +
        "  --min-act <0..1>          G0 act accuracy floor, overall and per language (default 0.95)\n" +
        "  --min-valid <0..1>        G1 valid-plan floor (default 0.95, agent default)\n" +
        "  --min-kind <0..1>         G1 kind accuracy floor (default 0.90, agent default)\n" +
        "  --max-unneeded <0..1>     G10 ceiling of unneeded big-brain calls (default 0.05)\n" +
        "  --max-bad-small <0..1>    G10 ceiling of big tasks left to the small brain (default 0.05)\n" +
        "exit codes: 0 all gates pass, 1 a gate failed, 2 bad command line, 3 set file unusable, 4 endpoint refused, 5 run aborted";

    public EvalCommand Command { get; init; }
    public string? SetPath { get; init; }
    public string? EarsSetPath { get; init; }
    public string? PlannerSetPath { get; init; }
    public string? EscalationSetPath { get; init; }
    public string? Endpoint { get; init; }
    public string? Model { get; init; }
    /// <summary>The NAME of the environment variable holding the key. Never the key.</summary>
    public string? KeyEnv { get; init; }
    public string? OutDir { get; init; }
    public bool AllowExternal { get; init; }
    public bool DryRun { get; init; }
    public DryRunMode DryRunMode { get; init; } = DryRunMode.Oracle;
    public int? TimeoutMs { get; init; }
    public int? MaxTokens { get; init; }
    public int? Limit { get; init; }
    public double MinAct { get; init; } = 0.95;
    public double MinValid { get; init; } = 0.95;
    public double MinKind { get; init; } = 0.90;
    public double MaxUnneeded { get; init; } = 0.05;
    public double MaxBadSmall { get; init; } = 0.05;

    /// <summary>The set path a suite uses: the suite's own option, else --set (single-suite commands only).</summary>
    public string? SetFor(EvalCommand suite) => suite switch
    {
        EvalCommand.Ears => EarsSetPath ?? (Command == EvalCommand.Ears ? SetPath : null),
        EvalCommand.Planner => PlannerSetPath ?? (Command == EvalCommand.Planner ? SetPath : null),
        EvalCommand.Escalation => EscalationSetPath ?? (Command == EvalCommand.Escalation ? SetPath : null),
        _ => null,
    };

    /// <summary>The suites the command runs, in order.</summary>
    public IReadOnlyList<EvalCommand> Suites => Command == EvalCommand.All
        ? [EvalCommand.Ears, EvalCommand.Planner, EvalCommand.Escalation]
        : [Command];

    /// <exception cref="EvalArgsException">on any unknown option, missing value, or missing required option.</exception>
    public static EvalArgs Parse(IReadOnlyList<string> args)
    {
        if (args is null || args.Count == 0) throw new EvalArgsException("no command given");
        var cmd = args[0].ToLowerInvariant() switch
        {
            "ears" => EvalCommand.Ears,
            "planner" => EvalCommand.Planner,
            "escalation" => EvalCommand.Escalation,
            "all" => EvalCommand.All,
            _ => throw new EvalArgsException($"unknown command '{Clip(args[0])}'"),
        };
        var r = new EvalArgs { Command = cmd };
        for (var i = 1; i < args.Count; i++)
        {
            var a = args[i];
            string Value()
            {
                if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal)) throw new EvalArgsException($"option {a} needs a value");
                return args[++i];
            }
            switch (a)
            {
                case "--set": r = r with { SetPath = Value() }; break;
                case "--ears-set": r = r with { EarsSetPath = Value() }; break;
                case "--planner-set": r = r with { PlannerSetPath = Value() }; break;
                case "--escalation-set": r = r with { EscalationSetPath = Value() }; break;
                case "--endpoint": r = r with { Endpoint = Value() }; break;
                case "--model": r = r with { Model = Value() }; break;
                case "--key-env": r = r with { KeyEnv = Value() }; break;
                case "--out": r = r with { OutDir = Value() }; break;
                case "--allow-external": r = r with { AllowExternal = true }; break;
                case "--dry-run":
                    r = r with { DryRun = true };
                    if (i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    {
                        var m = args[++i].ToLowerInvariant();
                        r = r with
                        {
                            DryRunMode = m switch
                            {
                                "oracle" => DryRunMode.Oracle,
                                "wrong" => DryRunMode.Wrong,
                                "blank" => DryRunMode.Blank,
                                _ => throw new EvalArgsException($"unknown dry-run mode '{Clip(m)}' (oracle | wrong | blank)"),
                            },
                        };
                    }
                    break;
                case "--timeout-ms": r = r with { TimeoutMs = PositiveInt(a, Value()) }; break;
                case "--max-tokens": r = r with { MaxTokens = PositiveInt(a, Value()) }; break;
                case "--limit": r = r with { Limit = PositiveInt(a, Value()) }; break;
                case "--min-act": r = r with { MinAct = Fraction(a, Value()) }; break;
                case "--min-valid": r = r with { MinValid = Fraction(a, Value()) }; break;
                case "--min-kind": r = r with { MinKind = Fraction(a, Value()) }; break;
                case "--max-unneeded": r = r with { MaxUnneeded = Fraction(a, Value()) }; break;
                case "--max-bad-small": r = r with { MaxBadSmall = Fraction(a, Value()) }; break;
                default: throw new EvalArgsException($"unknown option '{Clip(a)}'");
            }
        }
        Require(r);
        return r;
    }

    private static void Require(EvalArgs r)
    {
        foreach (var s in r.Suites)
            if (string.IsNullOrWhiteSpace(r.SetFor(s)))
                throw new EvalArgsException(r.Command == EvalCommand.All ? $"the 'all' command needs --{SuiteName(s)}-set" : "--set <json> is required");
        if (r.Command == EvalCommand.All && r.SetPath is not null)
            throw new EvalArgsException("--set is for a single suite; use --ears-set, --planner-set and --escalation-set with 'all'");
        if (r.DryRun) return;
        if (string.IsNullOrWhiteSpace(r.Endpoint)) throw new EvalArgsException("--endpoint <url> is required (or --dry-run)");
        if (string.IsNullOrWhiteSpace(r.Model)) throw new EvalArgsException("--model <name> is required (or --dry-run)");
    }

    internal static string SuiteName(EvalCommand c) => c switch { EvalCommand.Ears => "ears", EvalCommand.Planner => "planner", EvalCommand.Escalation => "escalation", _ => "all" };

    private static int PositiveInt(string opt, string v) =>
        int.TryParse(v, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && n > 0
            ? n : throw new EvalArgsException($"option {opt} needs a positive whole number");

    private static double Fraction(string opt, string v) =>
        double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && d is >= 0 and <= 1
            ? d : throw new EvalArgsException($"option {opt} needs a number from 0 to 1");

    private static string Clip(string s) => s.Length <= 60 ? s : s[..60] + "...";
}
