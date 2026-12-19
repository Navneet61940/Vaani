// Owner 2026-12-15 ("take a screenshot of it and attach it in an email"): SAVING a screenshot. The screen reader (WindowsScreenContextSource) keeps its
// picture in memory only; this source writes a PNG file on purpose, for the person. What it captures: the whole screen (every monitor), the window in
// front (the same pick as the screen reader: Vaani's own window, terminals and tool windows are skipped) or a window the person names (title or program).
// Secrets, with the screen reader's own rules: a password manager / credential / UAC window is never captured (ScreenReadOptions.SensitiveProcesses /
// SensitiveTitleFragments; for the whole screen, when one is visible), UI Automation password fields are painted black, and text the OCR reads that
// SecretRedactor takes for a secret ("password: ...", API keys, OTP lines) is painted black word by word. Everything else on screen IS in the picture:
// the caller says so to the person. The PNG is encoded here (zlib from the BCL), no System.Drawing.
using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using VAANI.Brain.Screen;
using VAANI.Security;

namespace VAANI.Native.Screen;

public enum ScreenshotScope { Screen, FrontWindow, NamedWindow }

public enum ScreenshotError { None, NoWindow, WindowNotFound, WindowMinimized, SensitiveWindow, Locked, Blank, Failed }

/// <summary>What to capture. <see cref="WindowName"/> is used for <see cref="ScreenshotScope.NamedWindow"/> (a part of the title or the program name).</summary>
public sealed record ScreenshotRequest(ScreenshotScope Scope, string? WindowName = null);

/// <summary>The saved picture (or why there is none). <see cref="Subject"/> = "the whole screen" or the window title.</summary>
public sealed record ScreenshotResult(ScreenshotError Error, string? Detail, string? File, int Width, int Height, long Bytes, string Subject,
    int MaskedPasswordFields, int MaskedSecretWords, IReadOnlyList<string> Notes)
{
    public bool Ok => Error == ScreenshotError.None;
    public static ScreenshotResult Failure(ScreenshotError error, string detail, string subject = "") =>
        new(error, detail, null, 0, 0, 0, subject, 0, 0, Array.Empty<string>());
}

/// <summary>Takes and saves a screenshot as PNG at <c>file</c>. Never clicks, types or activates a window.</summary>
public interface IScreenshotSource
{
    Task<ScreenshotResult> SaveAsync(ScreenshotRequest request, string file, CancellationToken ct);
}

/// <summary>A minimal PNG writer: 8-bit RGB, one IDAT, filter "Sub" per row (screenshots compress well with it).</summary>
public static class PngEncoder
{
    private static readonly uint[] CrcTable = BuildCrc();

    private static uint[] BuildCrc()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }

    public static uint Crc32(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        var c = 0xFFFFFFFFu;
        foreach (var x in a) c = CrcTable[(c ^ x) & 0xFF] ^ (c >> 8);
        foreach (var x in b) c = CrcTable[(c ^ x) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    /// <summary>PNG bytes of a top-down BGRA buffer (stride = w * 4; alpha is dropped).</summary>
    public static byte[] EncodeBgra(ReadOnlySpan<byte> bgra, int w, int h)
    {
        if (w <= 0 || h <= 0) throw new ArgumentOutOfRangeException(nameof(w), "empty image");
        if (bgra.Length < (long)w * h * 4) throw new ArgumentException("the pixel buffer is smaller than the image", nameof(bgra));
        using var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Optimal, leaveOpen: true))
        {
            var row = new byte[1 + w * 3];
            for (var y = 0; y < h; y++)
            {
                row[0] = 1;   // filter Sub
                var src = bgra.Slice(y * w * 4, w * 4);
                byte pr = 0, pg = 0, pb = 0;
                for (var x = 0; x < w; x++)
                {
                    byte b = src[x * 4], g = src[x * 4 + 1], r = src[x * 4 + 2];
                    row[1 + x * 3] = (byte)(r - pr); row[2 + x * 3] = (byte)(g - pg); row[3 + x * 3] = (byte)(b - pb);
                    pr = r; pg = g; pb = b;
                }
                z.Write(row);
            }
        }
        using var png = new MemoryStream();
        png.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, w);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), h);
        ihdr[8] = 8; ihdr[9] = 2; ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0;
        Chunk(png, "IHDR", ihdr);
        Chunk(png, "IDAT", raw.ToArray());
        Chunk(png, "IEND", Array.Empty<byte>());
        return png.ToArray();
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        s.Write(len);
        var t = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(t);
        s.Write(data);
        Span<byte> crc = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32(t, data));
        s.Write(crc);
    }
}

/// <summary>Pure masking logic (testable without a screen).</summary>
public static class ScreenshotMask
{
    /// <summary>Paints the rectangle (screen pixels) black in a BGRA image whose top-left pixel is at (originX, originY). Returns false when it is off the image.</summary>
    public static bool Fill(byte[] bgra, int w, int h, ScreenRect rect, double originX, double originY)
    {
        var x0 = (int)Math.Floor(rect.X - originX) - 1; var y0 = (int)Math.Floor(rect.Y - originY) - 1;
        var x1 = (int)Math.Ceiling(rect.X - originX + rect.W) + 1; var y1 = (int)Math.Ceiling(rect.Y - originY + rect.H) + 1;
        x0 = Math.Max(0, x0); y0 = Math.Max(0, y0); x1 = Math.Min(w, x1); y1 = Math.Min(h, y1);
        if (x1 <= x0 || y1 <= y0) return false;
        for (var y = y0; y < y1; y++)
        {
            var o = (y * w + x0) * 4;
            for (var x = x0; x < x1; x++, o += 4) { bgra[o] = 0; bgra[o + 1] = 0; bgra[o + 2] = 0; bgra[o + 3] = 255; }
        }
        return true;
    }

    /// <summary>The word boxes of OCR lines that <see cref="SecretRedactor"/> takes for secrets: the words the redaction removed (the whole line when
    /// the words cannot be told apart). The same rule as ScreenSecretFilter applies to the screen reader's text.</summary>
    public static List<ScreenRect> SecretWordRects(IEnumerable<(ScreenRect Rect, string Text, List<ScreenWord> Words)> lines)
    {
        var rects = new List<ScreenRect>();
        foreach (var l in lines)
        {
            if (string.IsNullOrWhiteSpace(l.Text)) continue;
            var red = SecretRedactor.Redact(l.Text);
            if (string.Equals(red, l.Text, StringComparison.Ordinal)) continue;
            var gone = l.Words.Where(w => w.T.Length > 0 && !red.Contains(w.T, StringComparison.Ordinal)).Select(w => w.Rect).ToList();
            if (gone.Count == 0) rects.Add(l.Rect); else rects.AddRange(gone);
        }
        return rects;
    }

    /// <summary>The window to capture for a NAMED request: the program name equal to the name first, else the first title (z-order) that contains it.</summary>
    public static WindowCandidate? FindNamed(IEnumerable<WindowCandidate> windows, string name)
    {
        var n = (name ?? "").Trim().Trim('"', '\'');
        if (n.Length == 0) return null;
        var list = windows.Where(c => c.Visible && !c.Cloaked && !c.ToolWindow && c.W > 0 && c.H > 0 && c.Title.Length > 0).ToList();
        var exe = n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n;
        return list.FirstOrDefault(c => string.Equals(c.Process, exe, StringComparison.OrdinalIgnoreCase))
            ?? list.FirstOrDefault(c => c.Title.Contains(n, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>The Windows screenshot source (GDI capture, per-monitor DPI aware thread, UIA password fields + OCR secret text masked).</summary>
public sealed class WindowsScreenshotSource : IScreenshotSource
{
    private readonly ScreenReadOptions _o;
    public WindowsScreenshotSource(ScreenReadOptions? options = null) { _o = options ?? new ScreenReadOptions(); }

    public async Task<ScreenshotResult> SaveAsync(ScreenshotRequest request, string file, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<ScreenshotResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var th = new Thread(() =>
        {
            nint prev = Win.SetThreadDpiAwarenessContext(Win.DpiPerMonitorAwareV2);
            try { tcs.TrySetResult(Core(request, file, ct).GetAwaiter().GetResult()); }
            catch (OperationCanceledException) { tcs.TrySetCanceled(ct); }
            catch (Exception ex) { tcs.TrySetResult(ScreenshotResult.Failure(ScreenshotError.Failed, ScreenText.Clip(ex.Message, 200))); }
            finally { if (prev != 0) Win.SetThreadDpiAwarenessContext(prev); }
        }) { IsBackground = true, Name = "vaani-screenshot" };
        th.Start();
        using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
        return await tcs.Task.ConfigureAwait(false);
    }

    /// <summary>Every titled top-level window in z-order (top first), minimised ones included (a named window may be minimised).</summary>
    private static IEnumerable<WindowCandidate> AllTopLevel()
    {
        for (nint h = Win.GetTopWindow(0); h != 0; h = Win.GetWindow(h, 2))
        {
            if (!Win.IsWindowVisible(h) || Win.GetWindowTextLengthW(h) <= 0) continue;
            var c = Win.Describe(h); if (c is not null) yield return c;
        }
    }

    private async Task<ScreenshotResult> Core(ScreenshotRequest req, string file, CancellationToken ct)
    {
        var (deskName, openable) = Win.InputDesktop();
        var vs = Win.VirtualScreen();
        var notes = new List<string>();
        BgraImage img; double ox, oy; string subject;
        var maskWindows = new List<WindowCandidate>();

        if (req.Scope == ScreenshotScope.Screen)
        {
            subject = "the whole screen";
            if (CapturePolicy.Decide(deskName, openable, null) != CaptureStrategy.Screen)
                return ScreenshotResult.Failure(ScreenshotError.Locked, "the session is locked or on a secure desktop (" + CapturePolicy.SessionState(deskName, openable) + ")", subject);
            var shown = Win.ZOrder().Where(c => !c.Cloaked && BoundsMath.ClipToScreen(new ScreenRect(c.X, c.Y, c.W, c.H), vs) is not null).ToList();
            if (shown.FirstOrDefault(c => WindowPicker.IsSensitive(c.Title, c.Process, _o)) is { } s)
                return ScreenshotResult.Failure(ScreenshotError.SensitiveWindow, $"a sensitive window is open on the screen ({ScreenText.Clip(s.Title, 80)})", subject);
            try { img = GdiCapture.FromScreen((int)vs.X, (int)vs.Y, (int)vs.W, (int)vs.H); }
            catch (Win32Exception ex) { return ScreenshotResult.Failure(ScreenshotError.Blank, "the screen could not be copied (" + ex.Message + ")", subject); }
            if (CapturePolicy.IsBlank(img.Pixels, img.Stride, img.W, img.H))
                return ScreenshotResult.Failure(ScreenshotError.Blank, "the screen copy is all black (a disconnected or locked Windows session shows nothing)", subject);
            ox = vs.X; oy = vs.Y;
            maskWindows.AddRange(shown);
        }
        else
        {
            WindowCandidate? target;
            if (req.Scope == ScreenshotScope.FrontWindow)
            {
                target = WindowPicker.Pick(Win.ZOrder(), _o);
                if (target is null) return ScreenshotResult.Failure(ScreenshotError.NoWindow, ScreenErrors.NoWindow);
            }
            else
            {
                target = ScreenshotMask.FindNamed(AllTopLevel(), req.WindowName ?? "");
                if (target is null) return ScreenshotResult.Failure(ScreenshotError.WindowNotFound, $"no open window matches \"{ScreenText.Clip(req.WindowName, 60)}\"");
                if (target.Iconic) return ScreenshotResult.Failure(ScreenshotError.WindowMinimized, "the window is minimised", ScreenText.Clip(target.Title, 120));
            }
            subject = ScreenText.Clip(target.Title, 120);
            if (WindowPicker.IsSensitive(target.Title, target.Process, _o)) return ScreenshotResult.Failure(ScreenshotError.SensitiveWindow, ScreenErrors.SensitiveWindow, subject);
            var strategy = CapturePolicy.Decide(deskName, openable, target.Process);
            if (strategy == CaptureStrategy.Refuse) return ScreenshotResult.Failure(ScreenshotError.Locked, ScreenErrors.LockedNoWindowImage, subject);
            try
            {
                var (cap, cx, cy, _, note) = WindowsScreenContextSource.Capture(target, new ScreenRect(target.X, target.Y, target.W, target.H), vs, strategy);
                img = cap; ox = cx; oy = cy;
                if (note is not null) notes.Add(note);
            }
            catch (InvalidOperationException ex) { return ScreenshotResult.Failure(ScreenshotError.Blank, ex.Message, subject); }
            catch (Win32Exception ex) { return ScreenshotResult.Failure(ScreenshotError.Failed, ex.Message, subject); }
            maskWindows.Add(target);
        }

        // 1) password fields of every captured window (UI Automation, the screen reader's reader and caps)
        var deadline = DateTime.UtcNow + _o.Timeout;
        int fields = 0;
        foreach (var w in maskWindows)
        {
            ct.ThrowIfCancellationRequested();
            if (DateTime.UtcNow > deadline) { notes.Add("password fields could not be checked in every window before the time limit"); break; }
            var uia = UiaReader.Read(w.Hwnd, _o, deadline, ct);
            if (uia.Error is { Length: > 0 }) notes.Add($"password fields of \"{ScreenText.Clip(w.Title, 60)}\" could not be checked ({ScreenText.Clip(uia.Error, 100)})");
            else if (uia.Truncated) notes.Add($"\"{ScreenText.Clip(w.Title, 60)}\" has more controls than were checked for password fields");
            foreach (var e in uia.Elements.Where(e => e.IsPassword))
                if (ScreenshotMask.Fill(img.Pixels, img.W, img.H, new ScreenRect(e.X, e.Y, e.W, e.H), ox, oy)) fields++;
        }
        // 2) text that looks like a secret (OCR + SecretRedactor)
        int words = 0;
        try
        {
            var ocr = await WindowsOcr.RecognizeAsync(img, ox, oy, _o, ct).ConfigureAwait(false);
            if (ocr.Error is { Length: > 0 }) notes.Add("secret-looking text could not be checked: " + ScreenText.Clip(ocr.Error, 140));
            foreach (var r in ScreenshotMask.SecretWordRects(ocr.Lines))
                if (ScreenshotMask.Fill(img.Pixels, img.W, img.H, r, ox, oy)) words++;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { notes.Add("secret-looking text could not be checked: " + ScreenText.Clip(ex.Message, 140)); }

        var png = PngEncoder.EncodeBgra(img.Pixels, img.W, img.H);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        await File.WriteAllBytesAsync(file, png, ct).ConfigureAwait(false);
        return new ScreenshotResult(ScreenshotError.None, null, Path.GetFullPath(file), img.W, img.H, png.LongLength, subject, fields, words, notes);
    }
}
