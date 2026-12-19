// Owner QA 2026-12-18: Live Mode teaches with TWO things on the screen, like a teacher:
//   1. the NOTES PAD (paper notepad, right edge): the chapter title, numbered points that appear one by one, and the yellow "easy way" sticky note. Notes only, no drawing.
//   2. the BLACKBOARD (a separate board under the pad): the teacher's chalk drawing of the example, drawn box by box and arrow by arrow while she explains, with the concrete example below it.
// Both are click-through (they never take a click or the focus), kept out of screenshots (Vaani never reads her own pad as the page) and taken away when Live Mode ends.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using VAANI.Wiring.LiveMode;

namespace VAANI.Shell.Overlay;

public enum PadRowKind { Header, Point, Easy }

/// <summary>One line of the pad: the header (title + pages), a numbered point, or the easy example.</summary>
public sealed record PadRow(PadRowKind Kind, string Text, int Number = 0, string Sub = "");

public sealed class LiveNotesOverlay
{
    private readonly Dispatcher _dispatcher;
    private LiveNotesPadWindow? _pad;
    private LiveBlackboardWindow? _board;

    private LiveNotesOverlay(Dispatcher dispatcher) { _dispatcher = dispatcher; }

    /// <summary>The surface the runtime draws on (<see cref="VAANI.Wiring.VaaniRuntime.LiveNotesSurface"/>).</summary>
    public static Action<LiveNotes?> Create(Dispatcher dispatcher) => new LiveNotesOverlay(dispatcher ?? throw new ArgumentNullException(nameof(dispatcher))).Show;

    public void Show(LiveNotes? notes) => _dispatcher.BeginInvoke(() =>
    {
        if (notes is null) { _pad?.Hide(); _pad?.Reset(); _board?.Hide(); _board?.Reset(); return; }
        _pad ??= new LiveNotesPadWindow();
        _pad.Render(Rows(notes));
        if (notes.Diagram is { Nodes.Count: > 0 } d)
        {
            _board ??= new LiveBlackboardWindow();
            _board.Render(d, _pad.Dismissed || !_pad.IsVisible ? null : _pad.LeftPx, _pad.Dismissed || !_pad.IsVisible ? 0 : _pad.BelowPx);   // left of the pad (the screen's left side is free too); under it only when the screen is too narrow
        }
        else { _board?.Hide(); _board?.Reset(); }
    });

    /// <summary>The notes as pad rows (notes only: the drawing is the blackboard's). Public for tests.</summary>
    public static IReadOnlyList<PadRow> Rows(LiveNotes n)
    {
        var rows = new List<PadRow> { new(PadRowKind.Header, n.Title.Length > 0 ? n.Title : "Notes", 0, n.Pages) };
        for (var i = 0; i < n.Points.Count; i++) rows.Add(new PadRow(PadRowKind.Point, n.Points[i], i + 1));
        if (n.Easy.Length > 0) rows.Add(new PadRow(PadRowKind.Easy, n.Easy));
        return rows;
    }
}

/// <summary>Shared by the two windows: the click-through overlay window and its placement on the monitor of the window in front.</summary>
public abstract class OverlayCardWindow : Window
{
    protected static readonly FontFamily Font = new("Segoe UI Variable, Segoe UI, Nirmala UI");
    /// <summary>False in tests that render the finished look.</summary>
    public static bool Animations { get; set; } = true;

    protected OverlayCardWindow(double width, string automationName)
    {
        AllowsTransparency = true; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; Background = Brushes.Transparent;
        ShowInTaskbar = false; ShowActivated = false; Topmost = true; Focusable = false; IsHitTestVisible = false;
        SizeToContent = SizeToContent.Height; Width = width; WindowStartupLocation = WindowStartupLocation.Manual;
        System.Windows.Automation.AutomationProperties.SetName(this, automationName);
        IsHitTestVisible = true; Cursor = System.Windows.Input.Cursors.SizeAll;
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle; OverlayWindowStyles.ApplyTo(h); OverlayWindowStyles.ExcludeFromCapture(h);
            // owner 2026-12-18: the card can be dragged and closed, so it takes mouse clicks; it still never takes the focus (WS_EX_NOACTIVATE stays) and its transparent shadow margin passes clicks through
            SetWindowLong(h, -20, GetWindowLong(h, -20) & ~0x20);
        };
        // drag anywhere on the card; after a drag the card stays where the person put it
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.Handled || e.ButtonState != System.Windows.Input.MouseButtonState.Pressed) return;
            var l = Left; var t = Top;
            try { DragMove(); } catch (InvalidOperationException) { return; }
            if (Math.Abs(Left - l) > 2 || Math.Abs(Top - t) > 2) UserMoved = true;
        };
    }

    /// <summary>The person dragged the card: it is not placed automatically any more.</summary>
    public bool UserMoved { get; private set; }
    /// <summary>The person closed the card (the cross): it stays away until Live Mode ends.</summary>
    public bool Dismissed { get; protected set; }
    /// <summary>What the card shows now (a part / chapter), and what it showed when the person closed it. Owner 2026-12-18: closing a card hides THAT part only; a new part
    /// (explain chapter 3) shows the card again, otherwise the notes stayed gone and only the other card was visible.</summary>
    protected string CurrentKey { get; set; } = "";
    private string _dismissedKey = "";
    protected bool StillDismissedFor(string key) { CurrentKey = key; if (Dismissed && _dismissedKey != key) Dismissed = false; return Dismissed; }
    /// <summary>Physical pixel under this window (its top + its height), after <see cref="PlaceAt"/>.</summary>
    public int BelowPx { get; private set; }
    /// <summary>Physical pixel of the left edge of this window, after <see cref="PlaceAt"/>.</summary>
    public int LeftPx { get; private set; }

    /// <summary>The round cross in the card's corner. Its click closes the card and is not a drag.</summary>
    protected UIElement CloseButton(Brush foreground, Brush hover)
    {
        var x = new TextBlock { Text = "\u2715", FontFamily = Font, FontSize = 13, FontWeight = FontWeights.Bold, Foreground = foreground, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var b = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = Brushes.Transparent, Child = x, Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "Close", Margin = new Thickness(0, 0, 8, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(b, "Close");
        b.MouseEnter += (_, _) => b.Background = hover; b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonDown += (_, e) => { e.Handled = true; Dismissed = true; _dismissedKey = CurrentKey; Hide(); };
        return b;
    }

    public void Undismiss() => Dismissed = false;

    /// <summary>On the monitor of the window in front (the document she explains), at its right edge. <paramref name="topPx"/> null = just below the top bar.
    /// Physical pixels, so per-monitor DPI cannot skew it. Returns false when the window would not fit above the bottom of the work area.</summary>
    protected bool PlaceAt(int? topPx, int? rightEdgePx = null)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return false;
        var mon = MonitorFromWindow(GetForegroundWindow() is var fg && fg != IntPtr.Zero ? fg : hwnd, 2);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(mon, ref mi)) return false;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var widthPx = (int)Math.Round(Width * scale);
        MaxHeight = Math.Max(300, (mi.rcWork.B - mi.rcWork.T) / scale - 80);
        // owner 2026-12-18: a long card was cut at the bottom of the screen; it is shrunk (down to 60 %) so all of it shows
        if (Content is FrameworkElement card)
        {
            card.LayoutTransform = Transform.Identity; Measure(new Size(Width, double.PositiveInfinity));
            var natural = DesiredSize.Height; var k = natural > MaxHeight ? Math.Max(0.6, MaxHeight / natural) : 1.0;
            if (k < 1.0) card.LayoutTransform = new ScaleTransform(k, k);
        }
        Measure(new Size(Width, MaxHeight)); UpdateLayout();
        // owner QA 2026-12-19 (photos + measured: the card stayed at its first, header-only height while the points were added, so the notes were cut off): SizeToContent does not follow later
        // content changes of this transparent no-activate window, so the height is set from the measured content every time.
        var wantH = Math.Min(Math.Max(DesiredSize.Height, 40), MaxHeight);
        if (double.IsNaN(Height) || Math.Abs(Height - wantH) > 0.5 || SizeToContent != SizeToContent.Manual) { SizeToContent = SizeToContent.Manual; Height = wantH; UpdateLayout(); }
        var heightPx = (int)Math.Round(Math.Max(ActualHeight, DesiredSize.Height) * scale);
        if (UserMoved && GetWindowRect(hwnd, out var cur)) { LeftPx = cur.L; BelowPx = cur.T + heightPx; return true; }   // where the person put it
        var top = topPx ?? mi.rcWork.T + (int)(56 * scale);
        var right = rightEdgePx ?? mi.rcWork.R - (int)(8 * scale);
        var left = right - widthPx;
        var fits = top + heightPx <= mi.rcWork.B && left >= mi.rcWork.L;
        SetWindowPos(hwnd, new IntPtr(-1), left, top, 0, 0, 0x0001 | 0x0010);   // TOPMOST, no size, no activate
        BelowPx = top + heightPx; LeftPx = left;
        return fits;
    }

    protected static void Reveal(UIElement el, int ms = 380, double fromY = 14)
    {
        if (!Animations) return;
        el.Opacity = 0;
        var move = new TranslateTransform(0, fromY); el.RenderTransform = move;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease });
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, 0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease });
    }

    protected static Color Color(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    protected static SolidColorBrush Brush(string hex) { var b = new SolidColorBrush(Color(hex)); b.Freeze(); return b; }

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int index, int value);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
}

public sealed class LiveNotesPadWindow : OverlayCardWindow
{
    public const double PadWidth = 470, Margin = 22;
    private static readonly Brush Ink = Brush("#1B2250"), Navy = Brush("#0B1442"), Soft = Brush("#6B7399"), Rule = Brush("#EADFC2");
    private readonly StackPanel _rows = new();
    private int _shown;

    public LiveNotesPadWindow() : base(PadWidth + 2 * Margin, "Vaani notes pad") { Content = BuildPad(); }

    public void Reset() { _shown = 0; _rows.Children.Clear(); Dismissed = false; }

    /// <summary>Draws the rows; the ones that were not on the pad before fade in and slide up.</summary>
    public void Render(IReadOnlyList<PadRow> rows)
    {
        if (StillDismissedFor(rows.Count > 0 ? rows[0].Text + "|" + rows[0].Sub : "")) return;   // the person closed the pad for THIS part only
        if (rows.Count < _shown) _shown = 0;   // a new part: start again
        _rows.Children.Clear();
        for (var i = 0; i < rows.Count; i++)
        {
            var el = RowVisual(rows[i], i == rows.Count - 1 || rows[i + 1].Kind == PadRowKind.Easy);
            _rows.Children.Add(el);
            if (i >= _shown) Reveal(el);
        }
        _shown = rows.Count;
        if (!IsVisible) { Left = -10000; Top = -10000; Show(); }
        PlaceAt(null);
    }

    private UIElement BuildPad()
    {
        // binding strip with the spiral holes
        var holes = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        for (var i = 0; i < 9; i++) holes.Children.Add(new Ellipse { Width = 10, Height = 10, Margin = new Thickness(9, 0, 9, 0), Fill = Brush("#E6EBFF"), Stroke = Brush("#0A2FC0"), StrokeThickness = 1 });
        var strip = new Border
        {
            Height = 30, CornerRadius = new CornerRadius(16, 16, 0, 0), Child = new Grid { Children = { holes, CloseButton(Brushes.White, Brush("#33FFFFFF")) } },
            Background = new LinearGradientBrush(Color("#0B3CF2"), Color("#5B7BFF"), 0),
        };
        var paper = new Border
        {
            CornerRadius = new CornerRadius(16), ClipToBounds = true, BorderThickness = new Thickness(1), BorderBrush = Brush("#E3D8B8"),
            Background = new LinearGradientBrush(Color("#FFFEFA"), Color("#FFF8E6"), 90),
            Child = new StackPanel { Children = { strip, _rows } },
        };
        return new Border
        {
            Margin = new Thickness(Margin), Child = paper, CornerRadius = new CornerRadius(16),
            Effect = new DropShadowEffect { BlurRadius = 26, ShadowDepth = 6, Direction = 270, Opacity = 0.38, Color = Colors.Black },
        };
    }

    private static UIElement RowVisual(PadRow r, bool lastOfPoints)
    {
        switch (r.Kind)
        {
            case PadRowKind.Header:
            {
                var sp = new StackPanel { Margin = new Thickness(22, 16, 22, 8) };
                sp.Children.Add(new TextBlock { Text = r.Text, FontFamily = Font, FontSize = 22, FontWeight = FontWeights.Bold, Foreground = Navy, TextWrapping = TextWrapping.Wrap });
                if (r.Sub.Length > 0) sp.Children.Add(new TextBlock { Text = r.Sub, FontFamily = Font, FontSize = 12.5, Foreground = Soft, Margin = new Thickness(0, 3, 0, 0) });
                sp.Children.Add(new Rectangle { Height = 2, Margin = new Thickness(0, 10, 0, 0), Fill = Brush("#0B3CF2"), Width = 56, HorizontalAlignment = HorizontalAlignment.Left, RadiusX = 1, RadiusY = 1 });
                return sp;
            }
            case PadRowKind.Point:
            {
                var badge = new Border
                {
                    Width = 28, Height = 28, CornerRadius = new CornerRadius(14), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 12, 0),
                    Background = new LinearGradientBrush(Color("#0B3CF2"), Color("#5B7BFF"), 45),
                    Child = new TextBlock { Text = r.Number.ToString(System.Globalization.CultureInfo.InvariantCulture), FontFamily = Font, FontSize = 14, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                };
                var g = new Grid { Margin = new Thickness(22, 9, 22, 9) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.Children.Add(badge);
                var t = new TextBlock { Text = r.Text, FontFamily = Font, FontSize = 17, Foreground = Ink, TextWrapping = TextWrapping.Wrap, LineHeight = 24, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(t, 1); g.Children.Add(t);
                var host = new StackPanel { Children = { g } };
                if (!lastOfPoints) host.Children.Add(new Rectangle { Height = 1, Fill = Rule, Margin = new Thickness(22, 0, 22, 0) });   // the ruled line of the pad
                return host;
            }
            default:
            {
                var sp = new StackPanel();
                sp.Children.Add(new TextBlock { Text = "EASY WAY", FontFamily = Font, FontSize = 11.5, FontWeight = FontWeights.Bold, Foreground = Brush("#8A6A00") });
                sp.Children.Add(new TextBlock { Text = r.Text, FontFamily = Font, FontSize = 16, Foreground = Brush("#4A3B00"), TextWrapping = TextWrapping.Wrap, LineHeight = 22, Margin = new Thickness(0, 4, 0, 0) });
                return new Border
                {
                    Margin = new Thickness(16, 8, 16, 18), Padding = new Thickness(14, 11, 14, 13), CornerRadius = new CornerRadius(10), Child = sp,
                    Background = Brush("#FFF1B3"), BorderBrush = Brush("#F0D56B"), BorderThickness = new Thickness(1),
                };
            }
        }
    }
}

/// <summary>The teacher's blackboard: a dark green board in a wooden frame; the boxes of the example are chalked one by one, each joined to the one before by an arrow that is drawn
/// (grows) towards it; the concrete example is written under the drawing. Rows of up to three boxes; a row that ends is joined to the next one by an elbow line.</summary>
public sealed class LiveBlackboardWindow : OverlayCardWindow
{
    public const double BoardWidth = 470, Margin = 22, Inner = BoardWidth - 44, NodeH = 54, GapX = 34, GapY = 40;
    private static readonly string[] Chalk = { "#F4F1E6", "#F7DC6F", "#8EC9F5", "#F5A3C7", "#9EE6B0", "#F7B267" };
    private readonly Border _board = new();
    private int _shownNodes; private bool _shownExample; private string _key = "";

    public LiveBlackboardWindow() : base(BoardWidth + 2 * Margin, "Vaani blackboard")
    {
        Content = new Border { Margin = new Thickness(Margin), Child = _board, Effect = new DropShadowEffect { BlurRadius = 26, ShadowDepth = 6, Direction = 270, Opacity = 0.38, Color = Colors.Black } };
    }

    public void Reset() { _shownNodes = 0; _shownExample = false; _key = ""; _board.Child = null; Dismissed = false; }

    /// <summary>Box rectangles of <paramref name="count"/> nodes, three to a row. Public for tests.</summary>
    public static IReadOnlyList<Rect> NodeRects(int count)
    {
        var perRow = Math.Max(1, Math.Min(3, count));
        var rects = new List<Rect>();
        for (var i = 0; i < count; i++)
        {
            var row = i / perRow; var inRow = Math.Min(perRow, count - row * perRow); var col = i % perRow;
            var w = Math.Min(150, (Inner - 24 - (perRow - 1) * GapX) / perRow);
            var rowW = inRow * w + (inRow - 1) * GapX; var x0 = (Inner - rowW) / 2;
            rects.Add(new Rect(x0 + col * (w + GapX), 12 + row * (NodeH + GapY), w, NodeH));
        }
        return rects;
    }

    /// <summary>Draws the diagram with the boxes revealed so far (the controller sends it again with one more box); only the new box and its arrow are animated.
    /// <paramref name="belowPx"/> = the physical pixel under the notes pad (the board goes right under it).</summary>
    public void Render(LiveDiagram d, int? padLeftPx, int padBelowPx)
    {
        var key = d.Title + "|" + d.Nodes[0] + "|" + d.TotalNodes;
        if (StillDismissedFor(d.Title)) return;   // closed by the person for this drawing only
        if (key != _key || d.Nodes.Count < _shownNodes) { _shownNodes = 0; _shownExample = false; _key = key; }
        var total = d.TotalNodes > 0 ? d.TotalNodes : d.Nodes.Count;
        var rects = NodeRects(total);   // the board keeps its final size from the first box on, so nothing jumps while she draws
        var canvas = new Canvas { Width = Inner, Height = rects.Count == 0 ? 40 : rects[^1].Bottom + 10 };
        for (var i = 0; i < d.Nodes.Count; i++)
        {
            var c = Brush(Chalk[i % Chalk.Length]); var rc = rects[i]; var fresh = i >= _shownNodes;
            var box = new Border { Width = rc.Width, Height = rc.Height, CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(2.2), BorderBrush = c, Padding = new Thickness(5, 2, 5, 2), Background = Brush("#10261B") };
            box.Child = new TextBlock { Text = d.Nodes[i], FontFamily = Font, FontSize = 14.5, FontWeight = FontWeights.SemiBold, Foreground = c, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            Canvas.SetLeft(box, rc.X); Canvas.SetTop(box, rc.Y); canvas.Children.Add(box);
            if (fresh) Reveal(box, 320, 6);
            if (i == 0) continue;
            var p = rects[i - 1]; var chalk = Brush("#E9E6D6");
            if (Math.Abs(p.Y - rc.Y) < 1) Arrow(canvas, chalk, new Point(p.Right + 4, p.Y + p.Height / 2), new Point(rc.X - 4, rc.Y + rc.Height / 2), fresh);
            else   // the row ended: down, across to the first box of the next row, down into it
            {
                var midY = p.Bottom + GapY / 2;
                Line(canvas, chalk, new Point(p.X + p.Width / 2, p.Bottom + 3), new Point(p.X + p.Width / 2, midY), fresh);
                Line(canvas, chalk, new Point(p.X + p.Width / 2, midY), new Point(rc.X + rc.Width / 2, midY), fresh);
                Arrow(canvas, chalk, new Point(rc.X + rc.Width / 2, midY), new Point(rc.X + rc.Width / 2, rc.Y - 4), fresh);
            }
        }
        var stack = new StackPanel();
        var head = new Grid { Margin = new Thickness(16, 8, 8, 0) };
        head.Children.Add(new TextBlock { Text = d.Title, FontFamily = Font, FontSize = 13.5, FontWeight = FontWeights.Bold, Foreground = Brush("#F7DC6F"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 34, 0), TextTrimming = TextTrimming.CharacterEllipsis });
        head.Children.Add(CloseButton(Brush("#F4F1E6"), Brush("#33FFFFFF")));
        stack.Children.Add(head);
        stack.Children.Add(new Border { Child = canvas, Margin = new Thickness(0, 6, 0, 4), HorizontalAlignment = HorizontalAlignment.Center });
        if (d.Example.Length > 0)
        {
            var show = d.Nodes.Count >= total;
            var ex = new TextBlock { Text = "e.g.  " + d.Example, FontFamily = Font, FontSize = 14, FontStyle = FontStyles.Italic, Foreground = Brush("#CFE8D5"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(18, 2, 18, 14), HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, Visibility = show ? Visibility.Visible : Visibility.Hidden };
            stack.Children.Add(ex);
            if (show && !_shownExample) Reveal(ex, 420, 6);
            _shownExample = show;
        }
        else stack.Children.Add(new Border { Height = 10 });
        _shownNodes = d.Nodes.Count;
        _board.CornerRadius = new CornerRadius(14); _board.BorderThickness = new Thickness(6); _board.BorderBrush = Brush("#A9783F");
        _board.Background = new LinearGradientBrush(Color("#1F4A34"), Color("#143324"), 90);
        _board.Child = stack;
        if (!IsVisible) { Left = -10000; Top = -10000; Show(); }
        // left of the pad, same top; too narrow a screen for that = under the pad
        if (padLeftPx is { } pl && PlaceAt(null, pl - (int)(6 * VisualTreeHelper.GetDpi(this).DpiScaleX))) return;
        if (!PlaceAt(padBelowPx > 0 ? padBelowPx - 6 : null)) PlaceAt(null);
    }

    private static void Line(Canvas c, Brush b, Point a, Point z, bool draw)
    {
        var l = new System.Windows.Shapes.Line { X1 = a.X, Y1 = a.Y, X2 = z.X, Y2 = z.Y, Stroke = b, StrokeThickness = 2.4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        c.Children.Add(l);
        if (draw && Animations)   // the chalk line is drawn from its start towards the next box
        {
            l.BeginAnimation(System.Windows.Shapes.Line.X2Property, new DoubleAnimation(a.X, z.X, TimeSpan.FromMilliseconds(420)) { BeginTime = TimeSpan.FromMilliseconds(260) });
            l.BeginAnimation(System.Windows.Shapes.Line.Y2Property, new DoubleAnimation(a.Y, z.Y, TimeSpan.FromMilliseconds(420)) { BeginTime = TimeSpan.FromMilliseconds(260) });
        }
    }

    private static void Arrow(Canvas c, Brush b, Point a, Point z, bool draw)
    {
        Line(c, b, a, z, draw);
        var ang = Math.Atan2(z.Y - a.Y, z.X - a.X); const double len = 10, spread = 0.5;
        var head = new Polygon { Fill = b, Points = new PointCollection { z, new Point(z.X - len * Math.Cos(ang - spread), z.Y - len * Math.Sin(ang - spread)), new Point(z.X - len * Math.Cos(ang + spread), z.Y - len * Math.Sin(ang + spread)) } };
        c.Children.Add(head);
        if (draw && Animations) { head.Opacity = 0; head.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { BeginTime = TimeSpan.FromMilliseconds(640) }); }
    }
}
