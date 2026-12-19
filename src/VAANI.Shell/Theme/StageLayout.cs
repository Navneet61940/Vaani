using System;
using VAANI.Render;

namespace VAANI.Shell.Theme;

/// <summary>How the Talk stage is arranged.</summary>
public enum StageMode
{
    /// <summary>Stage column on the left at full content height, conversation glass panel on the right.</summary>
    Wide,
    /// <summary>Small windows (&lt; <see cref="StageLayout.NarrowBelowWidth"/>): stage on top at full width, conversation as a bottom sheet.</summary>
    Narrow,
    /// <summary>Presence collapsed (Ctrl+Shift+P): a header strip with a bust medallion, the conversation takes the rest.</summary>
    Collapsed,
}

/// <summary>An axis-aligned rectangle in DIPs (no WPF types so the layout stays a pure, testable function).</summary>
public readonly record struct StageRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;

    /// <summary>True when the two rectangles share any area (touching edges do not count).</summary>
    public bool Overlaps(StageRect o) => !IsEmpty && !o.IsEmpty && X < o.Right - 0.5 && o.X < Right - 0.5 && Y < o.Bottom - 0.5 && o.Y < Bottom - 0.5;
}

/// <summary>Window chrome around the content area (outer margins, ribbon row, rail column).</summary>
public readonly record struct StageChrome(double Margin, double BottomMargin, double RibbonHeight, double RibbonGap, double RailWidth, double RailGap)
{
    /// <summary>The content area left after the chrome for a window of <paramref name="w"/> x <paramref name="h"/>.</summary>
    public (double Width, double Height) Content(double w, double h) =>
        (Math.Max(0, w - 2 * Margin - RailWidth - RailGap), Math.Max(0, h - Margin - RibbonHeight - RibbonGap - BottomMargin));
}

/// <summary>Result of <see cref="StageLayout.Compute"/>: rectangles are relative to the content area's top-left corner.</summary>
public sealed record StageLayoutResult(
    StageMode Mode,
    StageRect Stage,
    StageRect Avatar,
    StageRect Caption,
    StageRect Conversation,
    StageRect Input,
    int RenderWidth,
    int RenderHeight,
    AvatarFraming Framing)
{
    /// <summary>True when the work drawer could not be given its own column and floats over the conversation (it then stops
    /// above the input bar so typing and the mic stay reachable).</summary>
    public bool DrawerOverlaps { get; init; }

    /// <summary>Where the work drawer goes on the Talk view (empty when it is closed): its own column when the width allows,
    /// over the stage's free right side in the narrow layout (the figure moves left), or floating above the input bar.</summary>
    public StageRect Drawer { get; init; }

    /// <summary>The conversation glass panel (transcript + input bar).</summary>
    public StageRect ConversationPanel => new(Conversation.X, Conversation.Y, Conversation.Width, Input.Bottom - Conversation.Y);
}

/// <summary>
/// The Talk stage layout (pure): content size + window size + collapsed flag -> stage / avatar / caption / conversation / input
/// rectangles, the avatar bitmap size and the camera framing. Rules (tests in VAANI.Tests.Ux.Stage):
/// <list type="bullet">
/// <item>Wide: stage width = clamp(content - preferred conversation, contentHeight * 9/16, 45 % of the window), conversation &gt;= 420;
/// the avatar fills the stage above a caption band (full body, feet and floor glow visible).</item>
/// <item>Narrow (window &lt; 1100 wide): stage on top at full width, at least 60 % of the window height when the conversation
/// sheet can keep 200; three-quarter framing; the caption overlays the lower avatar edge; input pinned at the bottom.</item>
/// <item>Collapsed: a 180-220 high header strip with a bust medallion on the left and the caption beside it.</item>
/// <item>Render size: the avatar rectangle's aspect, scaled to at most 720 x 1280 and about 1 Mpx, multiples of 8.</item>
/// </list>
/// </summary>
public static class StageLayout
{
    public const double NarrowBelowWidth = 1100;
    public const double ConversationMinWidth = 420;
    public const double ConversationMinHeight = 200;
    public const double StageMaxWidthFraction = 0.45;
    public const double AvatarMinHeightFraction = 0.60;
    public const double Gap = 16;
    public const double InputHeight = 84;
    public const double CollapsedMinHeight = 180;
    public const double CollapsedMaxHeight = 220;
    public const int MaxRenderWidth = 720;
    public const int MaxRenderHeight = 1280;
    public const double MaxRenderPixels = 1_000_000;
    public const int RenderMultiple = 8;
    public const int MinRenderSide = 64;

    /// <summary>Default chrome estimate (ribbon ~60, rail as given). Narrow windows use tighter margins and a bottom-sheet edge.</summary>
    public static StageChrome DefaultChrome(double windowWidth, double railWidth, double ribbonHeight = 60) =>
        windowWidth < NarrowBelowWidth
            ? new StageChrome(Margin: 8, BottomMargin: 0, RibbonHeight: ribbonHeight, RibbonGap: 8, RailWidth: Math.Max(0, railWidth), RailGap: 8)
            : new StageChrome(Margin: 16, BottomMargin: 16, RibbonHeight: ribbonHeight, RibbonGap: 12, RailWidth: Math.Max(0, railWidth), RailGap: 16);

    /// <summary>Layout for a whole window (chrome from <see cref="DefaultChrome"/>).</summary>
    public static StageLayoutResult ForWindow(double windowWidth, double windowHeight, double railWidth, bool collapsed, double ribbonHeight = 60, double dpiScale = 1.0)
    {
        var chrome = DefaultChrome(windowWidth, railWidth, ribbonHeight);
        var (cw, ch) = chrome.Content(Safe(windowWidth), Safe(windowHeight));
        return Compute(cw, ch, windowWidth, windowHeight, collapsed, dpiScale);
    }

    /// <summary>Layout for a measured content area of <paramref name="contentWidth"/> x <paramref name="contentHeight"/> inside a window.</summary>
    public static StageLayoutResult Compute(double contentWidth, double contentHeight, double windowWidth, double windowHeight, bool collapsed, double dpiScale = 1.0)
        => Compute(contentWidth, contentHeight, windowWidth, windowHeight, collapsed, dpiScale, 0);

    /// <summary>
    /// Same, with <paramref name="drawerWidth"/> (DIPs, 0 = closed) reserved on the right for the work drawer when the wide layout can
    /// spare it without the conversation dropping under <see cref="ConversationMinWidth"/>; otherwise the drawer overlaps
    /// (<see cref="StageLayoutResult.DrawerOverlaps"/>).
    /// </summary>
    public static StageLayoutResult Compute(double contentWidth, double contentHeight, double windowWidth, double windowHeight, bool collapsed, double dpiScale, double drawerWidth)
    {
        var r = ComputeCore(contentWidth, contentHeight, windowWidth, windowHeight, collapsed, dpiScale);
        if (!(drawerWidth > 0) || !double.IsFinite(drawerWidth)) return r;
        double cw = Safe(contentWidth), ch = Safe(contentHeight);
        double reserve = drawerWidth + Gap;
        if (r.Mode == StageMode.Wide)
        {
            // lay the stage and conversation out in the width left of the drawer (the stage gives back space first, down to 9:16)
            var narrowed = ComputeCore(cw - reserve, contentHeight, windowWidth, windowHeight, false, dpiScale);
            if (narrowed.Mode == StageMode.Wide && narrowed.Conversation.Width >= ConversationMinWidth
                && narrowed.Stage.Width >= Math.Min(ch * 9.0 / 16.0, StageMaxWidthFraction * Safe(windowWidth)) - 0.5)
                return narrowed with { Drawer = new StageRect(cw - drawerWidth, 0, drawerWidth, ch) };
        }
        else if (r.Mode == StageMode.Collapsed && cw - reserve >= ConversationMinWidth)
        {
            var narrowed = ComputeCore(cw - reserve, contentHeight, windowWidth, windowHeight, true, dpiScale);
            return narrowed with { Drawer = new StageRect(cw - drawerWidth, 0, drawerWidth, ch) };
        }
        else if (r.Mode == StageMode.Narrow)
        {
            // the drawer takes the stage's right side; the figure (and its caption) move into the left part, nothing covers her
            double dw = Math.Floor(Math.Min(drawerWidth, cw * 0.5));
            double aw = Math.Max(0, cw - dw - Gap / 2);
            var avatar = r.Avatar with { Width = aw };
            var caption = r.Caption with { Width = aw };
            double scale = double.IsFinite(dpiScale) && dpiScale > 0 ? Math.Clamp(dpiScale, 0.5, 4.0) : 1.0;
            var (rw, rh) = RenderSize(avatar.Width * scale, avatar.Height * scale);
            return r with { Avatar = avatar, Caption = caption, RenderWidth = rw, RenderHeight = rh, Drawer = new StageRect(cw - dw, 0, dw, r.Stage.Height) };
        }
        // no room for a column: the drawer floats over the conversation's right side and stops above the input bar
        return r with { DrawerOverlaps = true, Drawer = new StageRect(Math.Max(0, cw - drawerWidth), 0, Math.Min(drawerWidth, cw), Math.Max(0, r.Input.Y - 8)) };
    }

    private static StageLayoutResult ComputeCore(double contentWidth, double contentHeight, double windowWidth, double windowHeight, bool collapsed, double dpiScale)
    {
        double cw = Safe(contentWidth), ch = Safe(contentHeight), ww = Safe(windowWidth), wh = Safe(windowHeight);
        if (ww <= 0) ww = cw;
        if (wh <= 0) wh = ch;
        double scale = double.IsFinite(dpiScale) && dpiScale > 0 ? Math.Clamp(dpiScale, 0.5, 4.0) : 1.0;

        if (collapsed) return Collapsed(cw, ch, wh, scale);
        if (ww < NarrowBelowWidth) return Narrow(cw, ch, wh, scale);
        return Wide(cw, ch, ww, scale);
    }

    private static StageLayoutResult Wide(double cw, double ch, double ww, double scale)
    {
        double captionBand = Math.Clamp(ch * 0.12, 84, 120);
        double preferredConversation = Math.Clamp(cw * 0.5, 460, 860);
        double maxStage = StageMaxWidthFraction * ww;
        double minStage = Math.Min(ch * 9.0 / 16.0, maxStage);
        double stageW = Math.Clamp(cw - preferredConversation, minStage, maxStage);
        if (cw - stageW - Gap < ConversationMinWidth) stageW = Math.Max(0, cw - Gap - ConversationMinWidth);
        stageW = Math.Floor(stageW);

        var stage = new StageRect(0, 0, stageW, ch);
        var avatar = new StageRect(0, 0, stageW, Math.Max(0, ch - captionBand));
        var caption = new StageRect(0, avatar.Bottom, stageW, ch - avatar.Height);
        double convX = stageW + Gap, convW = Math.Max(0, cw - convX);
        double inputH = Math.Min(InputHeight, ch);
        var conversation = new StageRect(convX, 0, convW, Math.Max(0, ch - inputH));
        var input = new StageRect(convX, conversation.Bottom, convW, inputH);
        var (rw, rh) = RenderSize(avatar.Width * scale, avatar.Height * scale);
        return new StageLayoutResult(StageMode.Wide, stage, avatar, caption, conversation, input, rw, rh, AvatarFraming.FullBody);
    }

    private static StageLayoutResult Narrow(double cw, double ch, double wh, double scale)
    {
        double wanted = Math.Ceiling(AvatarMinHeightFraction * wh);
        double stageH = Math.Max(wanted, ch - Math.Max(ConversationMinHeight, ch * 0.36));
        // the conversation sheet keeps its minimum when the window can hold both; otherwise the stage gives way
        if (ch - stageH < ConversationMinHeight) stageH = Math.Max(Math.Min(wanted, ch * 0.55), ch - ConversationMinHeight);
        stageH = Math.Floor(Math.Clamp(stageH, 0, ch));

        var stage = new StageRect(0, 0, cw, stageH);
        var avatar = stage;
        double captionH = Math.Min(96, stageH * 0.25);
        var caption = new StageRect(0, stageH - captionH, cw, captionH);   // overlays the cropped (below-the-knee) edge
        double sheetH = Math.Max(0, ch - stageH);
        double inputH = Math.Min(InputHeight, sheetH);
        var conversation = new StageRect(0, stageH, cw, Math.Max(0, sheetH - inputH));
        var input = new StageRect(0, conversation.Bottom, cw, inputH);
        var (rw, rh) = RenderSize(avatar.Width * scale, avatar.Height * scale);
        return new StageLayoutResult(StageMode.Narrow, stage, avatar, caption, conversation, input, rw, rh, AvatarFraming.ThreeQuarter);
    }

    private static StageLayoutResult Collapsed(double cw, double ch, double wh, double scale)
    {
        double stripH = Math.Floor(Math.Min(Math.Clamp(wh * 0.22, CollapsedMinHeight, CollapsedMaxHeight), Math.Max(0, ch - ConversationMinHeight - Gap)));
        stripH = Math.Max(0, stripH);
        var stage = new StageRect(0, 0, cw, stripH);
        double medallionW = Math.Floor(Math.Min(cw, stripH * 1.5));
        var avatar = new StageRect(0, 0, medallionW, stripH);
        var caption = new StageRect(medallionW, 0, Math.Max(0, cw - medallionW), stripH);
        double top = stripH + Gap;
        double rest = Math.Max(0, ch - top);
        double inputH = Math.Min(InputHeight, rest);
        var conversation = new StageRect(0, top, cw, Math.Max(0, rest - inputH));
        var input = new StageRect(0, conversation.Bottom, cw, inputH);
        var (rw, rh) = RenderSize(avatar.Width * scale, avatar.Height * scale);
        return new StageLayoutResult(StageMode.Collapsed, stage, avatar, caption, conversation, input, rw, rh, AvatarFraming.Bust);
    }

    /// <summary>Bitmap size for an avatar area of <paramref name="w"/> x <paramref name="h"/> pixels: same aspect, at most
    /// <see cref="MaxRenderWidth"/> x <see cref="MaxRenderHeight"/> and <see cref="MaxRenderPixels"/>, never upscaled, multiples of 8.</summary>
    public static (int Width, int Height) RenderSize(double w, double h)
    {
        if (!(w > 0) || !(h > 0) || !double.IsFinite(w) || !double.IsFinite(h)) return (MinRenderSide, MinRenderSide);
        double s = Math.Min(1.0, Math.Min(MaxRenderWidth / w, MaxRenderHeight / h));
        s = Math.Min(s, Math.Sqrt(MaxRenderPixels / (w * h)));
        int rw = RoundDown8(w * s), rh = RoundDown8(h * s);
        return (Math.Max(MinRenderSide, rw), Math.Max(MinRenderSide, rh));
    }

    private static int RoundDown8(double v) => (int)(Math.Floor(v / RenderMultiple) * RenderMultiple);
    private static double Safe(double v) => double.IsFinite(v) && v > 0 ? v : 0;
}
