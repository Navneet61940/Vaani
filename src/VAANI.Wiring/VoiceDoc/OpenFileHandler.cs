// Owner 2026-12-15 ("I say open the document"): the catalogue action open_file = open a DOCUMENT file the person names in the app Windows uses for it
// (PDF reader, Word, Photos, the media player ...). open_folder opens folders only and open_app starts apps by name; a file had no way to be opened.
// Tier: like open_folder. Level 2 inside the person's own profile (it starts the file's viewer, which changes nothing in the file); a file outside the
// profile (another drive, Program Files, another user) is Level 3 and asked every time. Only document kinds are opened: a program, script, shortcut
// or any other type is refused (opening those = RUNNING something, which is not what "open the document" means). Places that hold keys / secrets
// are refused (read_document's rule).
using System.Diagnostics;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Storage;
using VAANI.Wiring.Actions;
using VAANI.Wiring.Documents;

namespace VAANI.Wiring.VoiceDoc;

public sealed class OpenFileHandler : ILocalizedActionHandler, IRequestRiskHandler
{
    public const string ActionName = "open_file";

    /// <summary>Document kinds that are opened (besides DocumentText's PDF / Office / OpenDocument / picture / recording sets).</summary>
    public static readonly IReadOnlySet<string> TextKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".txt", ".md", ".markdown", ".csv", ".tsv", ".log", ".json", ".xml", ".rtf", ".epub", ".html", ".htm", ".mht", ".mhtml", ".eml", ".msg" };

    private readonly Func<string, bool>? _open;
    private readonly string? _dataRoot;
    private readonly string _profile;
    private readonly VoiceDocState? _state;

    /// <param name="open">Opens the file with its default app; false = Windows did not open it. Null = no file opener is connected (said honestly;
    /// tests never open a real file). The app passes <see cref="ShellOpen"/>.</param>
    public OpenFileHandler(Func<string, bool>? open, string? dataRoot = null, string? profile = null, VoiceDocState? state = null)
    {
        _open = open;
        _dataRoot = dataRoot;
        _profile = profile ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _state = state;
    }

    public string Name => ActionName;
    public PermissionTier Tier => ActionCatalog.Find(Name)?.Tier ?? PermissionTier.Level2Assist;
    public string Actor => "shell-agent";

    public static bool IsDocumentKind(string path)
    {
        var ext = Path.GetExtension(path);
        if (ext.Length == 0) return false;
        return string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase) || DocumentText.OpenXmlExtensions.Contains(ext) || DocumentText.OpenDocumentExtensions.Contains(ext)
            || DocumentText.LegacyOfficeExtensions.Contains(ext) || DocumentText.ImageExtensions.Contains(ext) || DocumentText.MediaExtensions.Contains(ext) || TextKinds.Contains(ext);
    }

    private static string? Full(string? target)
    {
        try { return string.IsNullOrWhiteSpace(target) ? null : Path.GetFullPath(Environment.ExpandEnvironmentVariables(target.Trim().Trim('"', '\''))).TrimEnd('\\', '/'); }
        catch (Exception) { return null; }
    }

    private bool InsideProfile(string full) => _profile.Length > 0 && FolderTargets.IsInside(_profile.TrimEnd('\\'), full);

    /// <summary>Why the file is not opened (null = it may be).</summary>
    public string? Refusal(string? target)
    {
        var full = Full(target);
        if (full is null) return "no file was named";
        if (Directory.Exists(full)) return "that is a folder (open_folder opens folders)";
        if (DocumentReadHandler.Refusal(full, _dataRoot) is { } why) return why;
        if (!IsDocumentKind(full)) return $"{(Path.GetExtension(full) is { Length: > 0 } e ? e : "a file without an extension")} is not a document kind I open (opening programs, scripts or shortcuts would run them)";
        return null;
    }

    public string Describe(ActionRequest r) => $"open the document '{ConversationText.Clip(Full(r.Target) ?? r.Target, 200)}' in its own app";

    public ActionRisk RiskOf(ActionRequest r, LanguageCode language) =>
        Full(r.Target) is { } full && File.Exists(full) && !InsideProfile(full) && Refusal(full) is null
            ? new ActionRisk(PermissionTier.Level3Execute, true, null, Describe(r))
            : new ActionRisk(Tier, false, null, Describe(r));

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, VaaniLanguage.Default, ct);

    public Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        if (Refusal(r.Target) is { } why) return Task.FromResult(new ActionHandlerResult(false, "refused: " + why, VoiceDocText.OpenRefused(lang, why)));
        var full = Full(r.Target)!;
        if (!InsideProfile(full) && !userApproved)
            return Task.FromResult(new ActionHandlerResult(false, "a file outside your own folders needs your yes", VoiceDocText.OpenRefused(lang, lang == LanguageCode.English ? "it is outside your own folders and you did not say yes" : "yeh aapke apne folders se bahar hai aur aapne haan nahi kaha")));
        var name = Path.GetFileName(full);
        if (_open is null) return Task.FromResult(new ActionHandlerResult(false, "no file opener is connected", VoiceDocText.NotConnected(lang)));
        bool ok;
        try { ok = _open(full); } catch (Exception) { ok = false; }
        if (!ok) return Task.FromResult(new ActionHandlerResult(false, "Windows did not open " + full, VoiceDocText.OpenFailed(lang, name)));
        _state?.NoteDocument(full);
        return Task.FromResult(new ActionHandlerResult(true, "opened " + full, VoiceDocText.Opening(lang, name)));
    }

    /// <summary>The real opener: the file's default app through the Windows shell.</summary>
    public static bool ShellOpen(string full)
    {
        if (!File.Exists(full)) return false;
        using var p = Process.Start(new ProcessStartInfo(full) { UseShellExecute = true });
        return true;
    }
}
