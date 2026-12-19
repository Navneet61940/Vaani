// Owner 2026-12-16 (Skydive S4 + the core of S3): the pointer GLIDES to its target at a speed the person chose, and the person's own mouse ALWAYS wins.
//   - MouseSpeed: Instant (today's behaviour, default), Fast, Balanced, Deliberate (Skydive's "action speed" idea, for the pointer only; it is not model speed).
//   - Take-over: before every step, and again right before a click / typing / hotkey, the real pointer is compared with where Vaani last put it. If the person moved it
//     (more than a few pixels), Vaani stops at once (UserTookOverException), clicks nothing and says so. Vaani never fights the person for the mouse.
// Pure logic (steps, easing, take-over test) is separate from Win32 so it is unit-tested without a screen.
using System.Runtime.InteropServices;

namespace VAANI.Native.Screen;

public enum MouseSpeed { Instant, Fast, Balanced, Deliberate }

/// <summary>The person moved the mouse (or pressed a key) while Vaani was acting: the act is stopped, nothing further is sent.</summary>
public sealed class UserTookOverException(string message) : InvalidOperationException(message);

public interface ICursorReader
{
    /// <summary>The real pointer position in physical screen pixels, or false when it cannot be read.</summary>
    bool TryGet(out int x, out int y);
}

public static class MouseGlideMath
{
    public static MouseSpeed Parse(string? s) => (s ?? "").Trim().ToLowerInvariant() switch
    {
        "fast" => MouseSpeed.Fast, "balanced" => MouseSpeed.Balanced, "deliberate" or "slow" => MouseSpeed.Deliberate, _ => MouseSpeed.Instant,
    };

    /// <summary>Glide time for a full-screen-diagonal move; shorter moves take proportionally less (never below a quarter of it).</summary>
    public static int FullGlideMs(MouseSpeed s) => s switch { MouseSpeed.Fast => 160, MouseSpeed.Balanced => 380, MouseSpeed.Deliberate => 800, _ => 0 };

    public const int StepMs = 16;
    public const int TakeoverTolerancePx = 6;

    /// <summary>Points (absolute 0..65535 units) from start to end, ease-in-out, ending EXACTLY on the target. Empty for Instant or no distance.</summary>
    public static IReadOnlyList<(int X, int Y)> Path(int sx, int sy, int ex, int ey, MouseSpeed speed)
    {
        var full = FullGlideMs(speed);
        if (full == 0) return Array.Empty<(int, int)>();
        var dist = Math.Sqrt(Math.Pow(ex - sx, 2) + Math.Pow(ey - sy, 2));
        if (dist < 1) return Array.Empty<(int, int)>();
        var diag = Math.Sqrt(2) * 65535.0;
        var ms = (int)Math.Round(full * Math.Clamp(dist / diag, 0.25, 1.0));
        var n = Math.Max(2, ms / StepMs);
        var pts = new List<(int, int)>(n);
        for (var i = 1; i <= n; i++)
        {
            var t = (double)i / n;
            var e = t < 0.5 ? 2 * t * t : 1 - Math.Pow(-2 * t + 2, 2) / 2;      // ease in-out quad
            pts.Add(i == n ? (ex, ey) : ((int)Math.Round(sx + (ex - sx) * e), (int)Math.Round(sy + (ey - sy) * e)));
        }
        return pts;
    }

    /// <summary>True when the real pointer is not where Vaani last put it (the person moved it). Distance in physical pixels.</summary>
    public static bool MovedByPerson(int realX, int realY, int expectedX, int expectedY, int tolerance = TakeoverTolerancePx) =>
        Math.Abs(realX - expectedX) > tolerance || Math.Abs(realY - expectedY) > tolerance;
}

/// <summary>Wraps a raw injector: glides MoveTo at the chosen speed and stops the moment the person touches the mouse.</summary>
public sealed class GlideInjector : IScreenInputInjector
{
    private readonly IScreenInputInjector _inner;
    private readonly ICursorReader _cursor;
    private readonly Func<VirtualScreenRect> _screen;
    private readonly Action<int> _sleep;
    private readonly MouseSpeed _speed;
    private (int X, int Y)? _lastPx;          // where Vaani last put the pointer, physical pixels

    public GlideInjector(IScreenInputInjector inner, ICursorReader cursor, Func<VirtualScreenRect> screen, MouseSpeed speed, Action<int>? sleep = null)
    {
        _inner = inner; _cursor = cursor; _screen = screen; _speed = speed; _sleep = sleep ?? (ms => Thread.Sleep(ms));
    }

    private static (int X, int Y) ToPx(int ax, int ay, VirtualScreenRect v) =>
        (v.X + (int)Math.Round(ax * (v.W - 1) / 65535.0), v.Y + (int)Math.Round(ay * (v.H - 1) / 65535.0));

    private static (int Ax, int Ay) ToAbs(int x, int y, VirtualScreenRect v) =>
        ((int)Math.Round((x - v.X) * 65535.0 / Math.Max(1, v.W - 1)), (int)Math.Round((y - v.Y) * 65535.0 / Math.Max(1, v.H - 1)));

    private void CheckPerson()
    {
        if (_lastPx is not { } last || !_cursor.TryGet(out var x, out var y)) return;
        if (MouseGlideMath.MovedByPerson(x, y, last.X, last.Y))
            throw new UserTookOverException("The person moved the mouse, so I stopped and clicked nothing.");
    }

    public void MoveTo(int ax, int ay)
    {
        var v = _screen();
        CheckPerson();
        if (_speed != MouseSpeed.Instant && _cursor.TryGet(out var cx, out var cy))
        {
            var (sx, sy) = ToAbs(cx, cy, v);
            foreach (var (px, py) in MouseGlideMath.Path(sx, sy, ax, ay, _speed))
            {
                _inner.MoveTo(px, py);
                _lastPx = ToPx(px, py, v);
                _sleep(MouseGlideMath.StepMs);
                CheckPerson();                      // the person moved it during the glide: stop here
            }
        }
        _inner.MoveTo(ax, ay);
        _lastPx = ToPx(ax, ay, v);
    }

    public void LeftClick() { CheckPerson(); _inner.LeftClick(); }
    public void TypeText(string text) { CheckPerson(); _inner.TypeText(text); }
    public void KeyChord(IReadOnlyList<ushort> virtualKeys) { CheckPerson(); _inner.KeyChord(virtualKeys); }
}

public sealed class Win32CursorReader : ICursorReader
{
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    public bool TryGet(out int x, out int y) { var ok = GetCursorPos(out var p); x = p.X; y = p.Y; return ok; }
}
