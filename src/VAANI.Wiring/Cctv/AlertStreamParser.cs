// Owner 2026-12-15 (CCTV): the Hikvision event stream (/ISAPI/Event/notification/alertStream) is multipart/mixed: XML EventNotificationAlert parts
// (motion "VMD", smart events "fielddetection" / "linedetection" / "regionEntrance" ... with detectionTarget human / vehicle), heartbeats (eventType
// videoloss, state inactive) and, after an alert that announces a picture, a JPEG part. Each part may carry Content-Length; without it the part ends at
// the next boundary. Ported from skill pack core/cctv.mjs AlertStream / parseAlert (read, not copied).
using System.Text;
using System.Text.RegularExpressions;

namespace VAANI.Wiring.Cctv;

/// <summary>One alert of the stream (names lower-case). <see cref="Picture"/> = the JPEG the camera attached, if any.</summary>
public sealed record CameraAlert(string EventType, string EventState, int Channel, string? DateTime, string? Description, string? Target, bool ExpectsPicture)
{
    public byte[]? Picture { get; set; }

    /// <summary>The "I am alive" message (videoloss, inactive).</summary>
    public bool Heartbeat => EventType == "videoloss" && EventState == "inactive";

    /// <summary>The smart events that are about people crossing / entering (the target class may still say vehicle).</summary>
    public static readonly IReadOnlySet<string> PersonEvents = new HashSet<string>(StringComparer.Ordinal)
    {
        "fielddetection", "linedetection", "regionentrance", "regionexiting", "intrusion", "humandetection", "humanrecognition", "pir", "facedetection",
    };

    /// <summary>Events that may mean someone came: motion plus the person events.</summary>
    public bool IsMovement => EventState == "active" && (EventType is "vmd" or "motion" || PersonEvents.Contains(EventType));

    public static CameraAlert Parse(string xml)
    {
        var target = (Xml.Tag(xml, "detectionTarget") ?? Xml.Tag(xml, "targetType") ?? "").Trim().ToLowerInvariant();
        var type = (Xml.Tag(xml, "eventType") ?? "").Trim().ToLowerInvariant();
        var state = (Xml.Tag(xml, "eventState") ?? "").Trim().ToLowerInvariant();
        int ch = int.TryParse(Xml.Tag(xml, "channelID") ?? Xml.Tag(xml, "dynChannelID"), out var c) ? c : 1;
        var expects = Regex.IsMatch(xml, @"<\s*(?:\w+:)?pictureInfoList|<\s*bkgUrl|<\s*picNum>\s*[1-9]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        return new CameraAlert(type, state, ch, Xml.Tag(xml, "dateTime"), Xml.Tag(xml, "eventDescription"), target.Length == 0 ? null : target, expects);
    }
}

/// <summary>Feeds bytes in, gets alerts out (a picture part is attached to the alert that announced it). Not thread-safe; one per stream.</summary>
public sealed class AlertStreamParser(string boundary)
{
    /// <summary>A stream that sends no boundary for this many bytes is broken: the buffer is dropped rather than growing without end.</summary>
    public const int MaxPending = 8 << 20;

    private readonly byte[] _delim = Encoding.ASCII.GetBytes("--" + boundary);
    private byte[] _buf = Array.Empty<byte>();
    private int _len;
    private CameraAlert? _pending;

    public IReadOnlyList<CameraAlert> Feed(ReadOnlySpan<byte> chunk)
    {
        if (_len + chunk.Length > _buf.Length) Array.Resize(ref _buf, Math.Max(_buf.Length * 2, _len + chunk.Length));
        chunk.CopyTo(_buf.AsSpan(_len));
        _len += chunk.Length;
        var outList = new List<CameraAlert>();
        while (true)
        {
            var span = _buf.AsSpan(0, _len);
            var at = span.IndexOf(_delim);
            if (at < 0)
            {
                if (_len > MaxPending) _len = 0;
                break;
            }
            var hEnd = IndexOf(span, "\r\n\r\n"u8, at);
            if (hEnd < 0) break;
            var head = Encoding.ASCII.GetString(span[(at + _delim.Length)..hEnd]);
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in head.Split("\r\n"))
            {
                var i = line.IndexOf(':');
                if (i > 0) headers[line[..i].Trim()] = line[(i + 1)..].Trim();
            }
            var start = hEnd + 4;
            int end;
            if (headers.TryGetValue("Content-Length", out var cl) && int.TryParse(cl, out var n) && n >= 0)
            {
                end = start + n;
                if (_len < end) break;
            }
            else
            {
                var nx = IndexOf(span, _delim, start);
                if (nx < 0) break;
                end = nx;
            }
            var body = span[start..end].ToArray();
            // drop what was consumed
            span[end.._len].CopyTo(_buf);
            _len -= end;
            headers.TryGetValue("Content-Type", out var ctype);
            ctype ??= "";
            var bodyStartsXml = body.Length > 0 && Encoding.ASCII.GetString(body, 0, Math.Min(64, body.Length)).Contains('<');
            if (ctype.Contains("xml", StringComparison.OrdinalIgnoreCase) || (!ctype.Contains("image", StringComparison.OrdinalIgnoreCase) && bodyStartsXml))
            {
                if (_pending is not null) outList.Add(_pending);
                var a = CameraAlert.Parse(Encoding.UTF8.GetString(body));
                if (a.ExpectsPicture) _pending = a;
                else { outList.Add(a); _pending = null; }
            }
            else if (ctype.Contains("image/jp", StringComparison.OrdinalIgnoreCase))
            {
                var k = Array.IndexOf(body, (byte)0xFF);
                if (_pending is not null)
                {
                    _pending.Picture = k <= 0 ? body : body[k..];
                    outList.Add(_pending);
                    _pending = null;
                }
            }
        }
        return outList;
    }

    private static int IndexOf(ReadOnlySpan<byte> span, ReadOnlySpan<byte> what, int from)
    {
        if (from >= span.Length) return -1;
        var i = span[from..].IndexOf(what);
        return i < 0 ? -1 : from + i;
    }
}
