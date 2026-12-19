// Owner 2026-12-15 (option 2, "with all file types"): the catalogue action read_document = read a file or a folder the person names (typed, or put in
// the message by the attach button) and answer their question from it, locally. Level 2 (reads only, changes nothing; says what it does). Flow:
//   1. the planner picks read_document(target = the path) because the turn's note offered it (DocumentWiring.Hint) or the engine's rescue did;
//   2. the target is checked: it must exist, and places that hold keys / secrets (Vaani's own data, Windows credential folders, .ssh / .aws / .gnupg,
//      key and .env files, Vaani's data) are refused with the reason;
//   3. the question is the person's FULL sentence of that turn (bound to this request), else the planner's one-line question, else "summarize it";
//   4. the read runs as WORK (work card, progress, per-item stop, E-STOP): DocumentReader reads every part, answers; <work>\documents\<task>\answer.md.
using System.Runtime.CompilerServices;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Wiring.Actions;

namespace VAANI.Wiring.Documents;

public sealed class DocumentReadServices
{
    public Func<ModelRequest, CancellationToken, Task<string>>? Model { get; init; }
    /// <summary>Vaani's work folder (&lt;data&gt;\work): the text read, the notes and the answer go to &lt;work&gt;\documents\&lt;task&gt;.</summary>
    public required string WorkRoot { get; init; }
    /// <summary>Vaani's data root (never read).</summary>
    public string? DataRoot { get; init; }
    public DocumentReadOptions Options { get; init; } = new();
    public TimeProvider Time { get; init; } = TimeProvider.System;
    public DocumentSentences Sentences { get; init; } = new();
    public Action<string, LanguageCode>? Notify { get; init; }
}

public sealed class DocumentReadHandler : ILocalizedActionHandler, IRequestRiskHandler
{
    public const string ActionName = "read_document";

    private readonly DocumentReadServices? _s;
    private readonly ConditionalWeakTable<ActionRequest, string> _questionOf = new();

    public DocumentReadHandler(DocumentReadServices? services) => _s = services;

    public string Name => ActionName;
    public PermissionTier Tier => ActionCatalog.Find(Name)?.Tier ?? PermissionTier.Level2Assist;
    public string Actor => "document-reader";
    public DocumentReadReport? LastReport { get; private set; }

    private static string Arg(ActionRequest r, string key) => r.Args is not null && r.Args.TryGetValue(key, out var v) ? (v ?? "").Trim() : "";

    public string Describe(ActionRequest r) => $"read the file or folder '{ConversationText.Clip(r.Target, 200)}' on this PC and answer from it (read only, nothing changed, nothing sent out)";

    /// <summary>Why a path may not be read (null = it may): missing, or a place that holds keys / secrets / Vaani's own data.</summary>
    public static string? Refusal(string? target, string? dataRoot)
    {
        if (string.IsNullOrWhiteSpace(target)) return "no file or folder was named";
        string full;
        try { full = Path.GetFullPath(target.Trim().Trim('"', '\'')).TrimEnd('\\', '/'); } catch (Exception) { return "not a valid path"; }
        var isFile = File.Exists(full);
        if (!isFile && !Directory.Exists(full)) return $"\"{full}\" does not exist on this PC";
        string real;
        try { real = SafePathPolicy.RealPath(full); } catch (Exception) { real = full; }
        foreach (var p in new[] { full, real })
        {
            var folder = isFile ? Path.GetDirectoryName(p) ?? p : p;
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            foreach (var secret in new[] { local.Length > 0 ? Path.Combine(local, "Vaani") : "", roaming.Length > 0 ? Path.Combine(roaming, "Microsoft") : "", local.Length > 0 ? Path.Combine(local, "Microsoft") : "" })
                if (secret.Length > 0 && (string.Equals(folder, secret, StringComparison.OrdinalIgnoreCase) || SafePathPolicy.IsInside(secret, folder) || (!isFile && SafePathPolicy.IsInside(folder, secret))))
                    return "places that hold keys or app secrets are not read";
            if (dataRoot is { Length: > 0 } k)
            {
                var kr = Path.GetFullPath(k).TrimEnd('\\', '/');
                if (string.Equals(folder, kr, StringComparison.OrdinalIgnoreCase) || SafePathPolicy.IsInside(kr, folder) || (!isFile && SafePathPolicy.IsInside(folder, kr)))
                    return "Vaani's own data folder is not read";
            }
            var segments = p.Split('\\', '/');
            if (segments.Any(s => s is ".ssh" or ".aws" or ".gnupg" or ".azure" or ".kube" or ".docker")) return "key folders (.ssh, .aws, .gnupg ...) are not read";
            if (isFile && IsSecretFileName(Path.GetFileName(p))) return "key and secret files (.env, .pem, .key, id_rsa ...) are not read";
        }
        return null;
    }

    public static bool IsSecretFileName(string name)
    {
        var n = name.ToLowerInvariant();
        return n == ".env" || n.StartsWith(".env.", StringComparison.Ordinal) || n.StartsWith("id_rsa", StringComparison.Ordinal) || n.StartsWith("id_ed25519", StringComparison.Ordinal)
            || n.StartsWith("id_ecdsa", StringComparison.Ordinal) || n.StartsWith("id_dsa", StringComparison.Ordinal)
            || n.EndsWith(".pem", StringComparison.Ordinal) || n.EndsWith(".key", StringComparison.Ordinal) || n.EndsWith(".pfx", StringComparison.Ordinal)
            || n.EndsWith(".p12", StringComparison.Ordinal) || n.EndsWith(".ppk", StringComparison.Ordinal) || n.EndsWith(".kdbx", StringComparison.Ordinal)
            || n.EndsWith(".jks", StringComparison.Ordinal) || n.EndsWith(".keystore", StringComparison.Ordinal)
            || n.StartsWith("credentials", StringComparison.Ordinal) || n.StartsWith("secrets", StringComparison.Ordinal) || n is "acc_key.txt" or ".netrc" or ".pgpass" or ".npmrc" or ".pypirc";
    }

    /// <summary>The question of a request: the captured sentence bound to it, else the planner's question, else "summarize it".</summary>
    public string QuestionOf(ActionRequest r, LanguageCode lang)
    {
        if (_questionOf.TryGetValue(r, out var bound)) return bound;
        var captured = _s?.Sentences.For(r.Target);
        if (captured is { Length: > 0 }) return captured;
        if (Arg(r, "question") is { Length: > 0 } q) return q;
        return DocumentReadText.DefaultQuestion(lang);
    }

    public ActionRisk RiskOf(ActionRequest r, LanguageCode language)
    {
        // reading changes nothing: Level 2 (runs at once, says what it does); a refused path is explained by the run, no card
        _questionOf.AddOrUpdate(r, QuestionOf(r, VaaniLanguage.OrDefault(language)));
        return new ActionRisk(Tier, false, null, Describe(r));
    }

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, VaaniLanguage.Default, ct);

    public Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        if (_s?.Model is null) return Task.FromResult(new ActionHandlerResult(false, "document reading is not connected", DocumentReadText.NotConnected(lang)));
        if (Refusal(r.Target, _s.DataRoot) is { } why) return Task.FromResult(new ActionHandlerResult(false, "refused: " + why, DocumentReadText.BadTarget(lang, why)));
        var target = Path.GetFullPath(r.Target!.Trim().Trim('"', '\'')).TrimEnd('\\', '/');
        var question = QuestionOf(r, lang);
        var name = Path.GetFileName(target);
        if (string.IsNullOrEmpty(name)) name = target;
        var now = _s.Time.GetUtcNow();
        var taskDir = Path.Combine(_s.WorkRoot, "documents", "rd-" + now.ToLocalTime().ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..4]);
        var work = new HandlerWork(DocumentReadText.Title(lang, name), async (wl, report, wct) =>
        {
            var reader = new DocumentReader(_s.Model!, _s.Options) { Notify = _s.Notify is { } n ? text => n(text, wl) : null };
            var rep = await reader.RunAsync(target, question, wl, taskDir, (done, total) => report(new WorkProgress(done, total)), wct).ConfigureAwait(false);
            LastReport = rep;
            return new WorkRunResult(rep.FilesRead.Count > 0, rep.Markdown(wl), rep.FilesRead.Count > 0 ? null : rep.Answer);
        });
        return Task.FromResult(new ActionHandlerResult(true, "reading " + target, DocumentReadText.Starting(lang, name)) { Work = work });
    }
}
