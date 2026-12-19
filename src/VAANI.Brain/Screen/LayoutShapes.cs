// Overlay shapes in PHYSICAL SCREEN PIXELS: plain records a native renderer draws later (no HTML, no web page).
// Shape of the objects produced by layoutOverlay in the original screen-explain design lines 117-149
// (k:'rect' | 'badge' | 'note' | 'arrow' | 'diagram') and of the stored overlay (OverlayStore.set, lines 152-157, companion.explain 188).
namespace VAANI.Brain.Screen;

public enum OverlayTone { Highlight, Step, Note, General }

public abstract record OverlayShape;

/// <summary>JS { k:'rect', x,y,w,h, tone, ref }: a frame around an anchored screen item.</summary>
public sealed record OverlayRect(double X, double Y, double W, double H, OverlayTone Tone, string Ref) : OverlayShape;

/// <summary>JS { k:'badge', x,y,n }: the step number beside an anchor.</summary>
public sealed record OverlayBadge(double X, double Y, int N) : OverlayShape;

/// <summary>Connector line between a note and its anchor.</summary>
public sealed record OverlayLink(double X1, double Y1, double X2, double Y2);

/// <summary>JS { k:'note', x,y,w,h, lines, tone, n?, link }. N is the step number (0 = not a step). Link is null for a general note.</summary>
public sealed record OverlayNote(double X, double Y, double W, double H, IReadOnlyList<string> Lines, OverlayTone Tone, int N, OverlayLink? Link) : OverlayShape;

/// <summary>JS { k:'arrow', x1,y1,x2,y2, label, from, to }.</summary>
public sealed record OverlayArrow(double X1, double Y1, double X2, double Y2, string Label, string From, string To) : OverlayShape;

public sealed record OverlayDiagramNode(double X, double Y, double W, double H, string Label);
public sealed record OverlayDiagramEdge(double X1, double Y1, double X2, double Y2, string Label);

/// <summary>JS { k:'diagram', x,y,w,h, title, nodes, edges }: one layered (left to right) diagram box.</summary>
public sealed record OverlayDiagram(double X, double Y, double W, double H, string Title, IReadOnlyList<OverlayDiagramNode> Nodes, IReadOnlyList<OverlayDiagramEdge> Edges) : OverlayShape;

/// <summary>The overlay currently on the screen. Id / CreatedAt / ExpiresAt are set by <see cref="OverlayStore"/>.</summary>
public sealed record Overlay(
    string Id, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt,
    ScreenLang Lang, string Title, string Spoken, ScreenWindow Window, ScreenRect Screen,
    IReadOnlyList<OverlayShape> Shapes, string Request);
