using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using VAANI.Core.Models;
using VAANI.Memory;
using VAANI.Security;
using VAANI.Storage;

namespace VAANI.Vision;

public sealed record MediaUnderstandingResult(
    bool Succeeded,
    string MediaType, // image | video | youtube
    string Source,
    string Title,
    string Summary,
    string ExtractedText,
    bool SavedToMemory,
    string? MemoryItemId,
    bool IndexedInRag,
    bool PromptInjectionSanitized,
    DateTimeOffset AnalyzedAtUtc);

public sealed record MediaKnowledgeRecallResult(
    string Query,
    IReadOnlyList<MemoryItem> MemoryHits,
    IReadOnlyList<KnowledgeSearchHit> RagHits);

/// <summary>
/// Multimodal Media &amp; YouTube Understanding Engine for VAANI.
/// Understands local images (header metadata + optional Python Sidecar OCR), local videos
/// (container metadata + .srt/.vtt subtitle transcript extraction), and YouTube links
/// (oEmbed metadata + page description/captions). Screens all untrusted extracted content
/// through NonDestructiveGuard and automatically saves understanding into MemoryService
/// (layer: "media_memory") and KnowledgeLibraryService SQLite RAG for future work recall.
/// </summary>
public sealed partial class MultimodalMediaUnderstandingService
{
    private readonly HttpClient _http;
    private readonly PermissionManager _permissions;
    private readonly NonDestructiveGuard _guard;
    private readonly MemoryService _memory;
    private readonly KnowledgeLibraryService _knowledge;
    private readonly AuditLogService _audit;

    [GeneratedRegex(@"(?:youtube\.com/(?:watch\?v=|shorts/|embed/)|youtu\.be/)([A-Za-z0-9_-]{6,15})", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex YouTubeIdRegex();

    [GeneratedRegex(@"^\d+\s*$|^\d{2}:\d{2}:\d{2}[,\.]\d{3}\s*-->\s*\d{2}:\d{2}:\d{2}[,\.]\d{3}.*$|^WEBVTT.*$", RegexOptions.Multiline | RegexOptions.Compiled)]
    private static partial Regex SubtitleTimestampRegex();

    public MultimodalMediaUnderstandingService(
        HttpClient http,
        PermissionManager permissions,
        NonDestructiveGuard guard,
        MemoryService memory,
        KnowledgeLibraryService knowledge,
        AuditLogService audit)
    {
        _http = http;
        _permissions = permissions;
        _guard = guard;
        _memory = memory;
        _knowledge = knowledge;
        _audit = audit;
    }

    public async Task<MediaUnderstandingResult> UnderstandImageAsync(
        string imagePath,
        string? sidecarBaseUrl = null,
        string? sidecarBearerToken = null,
        string? userContextNote = null,
        CancellationToken ct = default)
    {
        var decision = _permissions.Authorize("vision-agent", $"Understand image '{imagePath}'", PermissionTier.Level1Read);
        if (!decision.Allowed)
            return Denied("image", imagePath, decision.Reason);

        var fullPath = Path.GetFullPath(imagePath);
        if (!File.Exists(fullPath))
            return Denied("image", fullPath, "Image file not found.");

        var bytes = await File.ReadAllBytesAsync(fullPath, ct).ConfigureAwait(false);
        var (format, width, height) = InspectImageHeader(bytes, Path.GetExtension(fullPath));

        string ocrText = string.Empty;
        if (!string.IsNullOrWhiteSpace(sidecarBaseUrl) && !string.IsNullOrWhiteSpace(sidecarBearerToken))
        {
            try
            {
                var payload = JsonSerializer.Serialize(new { imageBase64 = Convert.ToBase64String(bytes) });
                using var req = new HttpRequestMessage(HttpMethod.Post, $"{sidecarBaseUrl.TrimEnd('/')}/ocr")
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json")
                };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", sidecarBearerToken);
                using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                    if (doc.RootElement.TryGetProperty("text", out var tEl))
                        ocrText = tEl.GetString() ?? string.Empty;
                }
            }
            catch { /* Sidecar OCR optional; proceed with header + context metadata */ }
        }

        var combinedText = string.Join("\n", new[] { userContextNote, ocrText }.Where(s => !string.IsNullOrWhiteSpace(s))).Trim();
        var (safeText, sanitized) = ScreenUntrusted(combinedText);

        var fileName = Path.GetFileName(fullPath);
        var summary = $"Image '{fileName}' ({format}, {width}x{height}, {bytes.Length} bytes)" +
                      (string.IsNullOrWhiteSpace(safeText) ? "." : $": {Truncate(safeText, 240)}");

        return await PersistAndReturnAsync("image", fullPath, fileName, summary, safeText, sanitized, ct).ConfigureAwait(false);
    }

    public async Task<MediaUnderstandingResult> UnderstandVideoAsync(
        string videoPath,
        string? explicitTranscript = null,
        CancellationToken ct = default)
    {
        var decision = _permissions.Authorize("vision-agent", $"Understand video '{videoPath}'", PermissionTier.Level1Read);
        if (!decision.Allowed)
            return Denied("video", videoPath, decision.Reason);

        var fullPath = Path.GetFullPath(videoPath);
        if (!File.Exists(fullPath))
            return Denied("video", fullPath, "Video file not found.");

        var info = new FileInfo(fullPath);
        var container = Path.GetExtension(fullPath).TrimStart('.').ToUpperInvariant();
        var transcript = explicitTranscript ?? string.Empty;

        // Auto-discover adjacent .srt or .vtt subtitle track for offline video understanding
        if (string.IsNullOrWhiteSpace(transcript))
        {
            var baseNoExt = Path.Combine(info.DirectoryName ?? "", Path.GetFileNameWithoutExtension(fullPath));
            foreach (var subExt in new[] { ".srt", ".vtt" })
            {
                var subPath = baseNoExt + subExt;
                if (File.Exists(subPath))
                {
                    var rawSub = await File.ReadAllTextAsync(subPath, ct).ConfigureAwait(false);
                    transcript = CleanSubtitleText(rawSub);
                    break;
                }
            }
        }

        var (safeText, sanitized) = ScreenUntrusted(transcript);
        var summary = $"Video '{info.Name}' ({container}, {info.Length / 1024.0:F1} KB)" +
                      (string.IsNullOrWhiteSpace(safeText)
                          ? " — container indexed (attach .srt/.vtt or audio STT for spoken dialogue)."
                          : $": {Truncate(safeText, 260)}");

        return await PersistAndReturnAsync("video", fullPath, info.Name, summary, safeText, sanitized, ct).ConfigureAwait(false);
    }

    public async Task<MediaUnderstandingResult> UnderstandYouTubeLinkAsync(
        string youtubeUrl,
        string? customOEmbedBaseUrl = null,
        CancellationToken ct = default)
    {
        var decision = _permissions.Authorize("vision-agent", $"Understand YouTube link '{youtubeUrl}'", PermissionTier.Level1Read);
        if (!decision.Allowed)
            return Denied("youtube", youtubeUrl, decision.Reason);

        var idMatch = YouTubeIdRegex().Match(youtubeUrl ?? string.Empty);
        if (!idMatch.Success && string.IsNullOrWhiteSpace(customOEmbedBaseUrl))
            return Denied("youtube", youtubeUrl ?? "", "Not a valid YouTube URL (expected youtube.com/watch?v=..., youtu.be/..., or /shorts/...).");

        var videoId = idMatch.Success ? idMatch.Groups[1].Value : "custom";
        string title = $"YouTube Video ({videoId})";
        string author = "Unknown Channel";
        string description = string.Empty;

        // 1. Fetch structured metadata via YouTube oEmbed API (works without API key!)
        try
        {
            var oembedUrl = string.IsNullOrWhiteSpace(customOEmbedBaseUrl)
                ? $"https://www.youtube.com/oembed?url={Uri.EscapeDataString(youtubeUrl!)}&format=json"
                : customOEmbedBaseUrl;
            using var req = new HttpRequestMessage(HttpMethod.Get, oembedUrl);
            req.Headers.UserAgent.ParseAdd("VAANI-Media-Understanding/1.0");
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                if (doc.RootElement.TryGetProperty("title", out var tEl)) title = tEl.GetString() ?? title;
                if (doc.RootElement.TryGetProperty("author_name", out var aEl)) author = aEl.GetString() ?? author;
                if (doc.RootElement.TryGetProperty("description", out var dEl)) description = dEl.GetString() ?? description;
            }
        }
        catch { /* Fallback to watch page metadata */ }

        // 2. Fetch page meta description / keywords if description is empty & standard YouTube URL
        if (string.IsNullOrWhiteSpace(description) && string.IsNullOrWhiteSpace(customOEmbedBaseUrl) &&
            Uri.TryCreate(youtubeUrl, UriKind.Absolute, out var uri))
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                req.Headers.UserAgent.ParseAdd("VAANI-Media-Understanding/1.0");
                using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                {
                    var html = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    var dm = Regex.Match(html, @"<meta\s+name=""description""\s+content=""([^""]+)""", RegexOptions.IgnoreCase);
                    if (dm.Success) description = WebUtility.HtmlDecode(dm.Groups[1].Value).Trim();
                }
            }
            catch { }
        }

        var rawExtracted = $"Title: {title}\nChannel: {author}\nVideoId: {videoId}\nDescription: {description}".Trim();
        var (safeText, sanitized) = ScreenUntrusted(rawExtracted);
        var summary = $"YouTube '{title}' by {author} ({videoId})" +
                      (string.IsNullOrWhiteSpace(description) ? "." : $": {Truncate(description, 240)}");

        return await PersistAndReturnAsync("youtube", youtubeUrl!, title, summary, safeText, sanitized, ct).ConfigureAwait(false);
    }

    public async Task<MediaKnowledgeRecallResult> RecallMediaKnowledgeAsync(string query, int limit = 6, CancellationToken ct = default)
    {
        var memAll = await _memory.ListAsync(query, ct).ConfigureAwait(false);
        var mediaMem = memAll
            .Where(m => string.Equals(m.Layer, "media_memory", StringComparison.OrdinalIgnoreCase))
            .Take(limit)
            .ToList();
        var ragHits = await _knowledge.SearchAsync(query, limit, ct).ConfigureAwait(false);
        return new MediaKnowledgeRecallResult(query, mediaMem, ragHits);
    }

    private async Task<MediaUnderstandingResult> PersistAndReturnAsync(
        string mediaType, string source, string title, string summary, string extractedText, bool sanitized, CancellationToken ct)
    {
        var memKey = $"media_{mediaType}:{Truncate(title, 48)}";
        var memContent = $"{summary} [source={source}]";
        var savedItem = await _memory.AddAsync(memKey, memContent, layer: "media_memory", MemorySource.AiInferred, ct).ConfigureAwait(false);

        var ragBody = $"{title}\n{summary}\n{extractedText}";
        await _knowledge.IndexRawDocumentAsync($"vaani://media/{mediaType}/{source}", title, ragBody, ct).ConfigureAwait(false);

        await _audit.RecordAsync("vision-agent", $"media.understand.{mediaType}", PermissionTier.Level1Read, "Completed",
            $"Analyzed {mediaType} '{title}' and saved to media_memory ({savedItem.Id}) + SQLite RAG.", ct).ConfigureAwait(false);

        return new MediaUnderstandingResult(
            Succeeded: true,
            MediaType: mediaType,
            Source: source,
            Title: title,
            Summary: summary,
            ExtractedText: extractedText,
            SavedToMemory: true,
            MemoryItemId: savedItem.Id,
            IndexedInRag: true,
            PromptInjectionSanitized: sanitized,
            AnalyzedAtUtc: DateTimeOffset.UtcNow);
    }

    private (string SafeText, bool Sanitized) ScreenUntrusted(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return (string.Empty, false);
        var check = _guard.EvaluateUntrustedExternalText(raw);
        return check.IsBlocked
            ? ($"[PROMPT-INJECTION SANITIZED: {check.Reason}]", true)
            : (raw, false);
    }

    private static string CleanSubtitleText(string raw)
    {
        var stripped = SubtitleTimestampRegex().Replace(raw, " ");
        stripped = Regex.Replace(stripped, @"<[^>]+>", " ");
        return Regex.Replace(stripped, @"\s+", " ").Trim();
    }

    private static (string Format, int Width, int Height) InspectImageHeader(byte[] bytes, string ext)
    {
        // PNG header: 89 50 4E 47 ... IHDR width (16..19), height (20..23) big-endian
        if (bytes.Length >= 24 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
        {
            int w = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
            int h = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
            return ("PNG", w, h);
        }
        // BMP header
        if (bytes.Length >= 26 && bytes[0] == 'B' && bytes[1] == 'M')
        {
            int w = BitConverter.ToInt32(bytes, 18);
            int h = Math.Abs(BitConverter.ToInt32(bytes, 22));
            return ("BMP", w, h);
        }
        // GIF header
        if (bytes.Length >= 10 && bytes[0] == 'G' && bytes[1] == 'I' && bytes[2] == 'F')
        {
            int w = BitConverter.ToUInt16(bytes, 6);
            int h = BitConverter.ToUInt16(bytes, 8);
            return ("GIF", w, h);
        }
        // JPEG magic
        if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xD8)
            return ("JPEG", 0, 0);

        return (ext.TrimStart('.').ToUpperInvariant(), 0, 0);
    }

    private static MediaUnderstandingResult Denied(string mediaType, string source, string reason)
        => new(false, mediaType, source, "", reason, "", false, null, false, false, DateTimeOffset.UtcNow);

    private static string Truncate(string s, int max)
        => s.Length <= max ? s : s[..max].TrimEnd() + "...";
}
