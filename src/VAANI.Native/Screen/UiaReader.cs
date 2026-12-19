// UI Automation reader: named controls with screen rectangles + Document / Edit text. Never touches the window (no focus, click, type).
// Ported from screen-context.ps1 lines 55-85, with a depth / visited / deadline cap instead of FindAll(Descendants) on an unbounded tree.
// Password fields (IsPassword) are never read: only their rectangle is returned, flagged.
using System.Windows.Automation;

namespace VAANI.Native.Screen;

internal sealed record UiaResult(List<RawUiaElement> Elements, List<RawDoc> Docs, bool Truncated, string? Error);

internal static class UiaReader
{
    public static UiaResult Read(nint hwnd, ScreenReadOptions o, DateTime deadlineUtc, CancellationToken ct)
    {
        var els = new List<RawUiaElement>(); var docs = new List<RawDoc>(); bool trunc = false; string? err = null;
        try
        {
            var root = AutomationElement.FromHandle(hwnd);
            var cr = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.Full };
            cr.Add(AutomationElement.NameProperty); cr.Add(AutomationElement.ControlTypeProperty); cr.Add(AutomationElement.BoundingRectangleProperty);
            cr.Add(AutomationElement.IsOffscreenProperty); cr.Add(AutomationElement.IsPasswordProperty);
            var walker = TreeWalker.ControlViewWalker;
            var stack = new Stack<(AutomationElement El, int Depth)>();
            using (cr.Activate())
            {
                var first = walker.GetFirstChild(root, cr);
                // push children in reverse so the DFS visits in document order
                var kids = new List<AutomationElement>();
                for (var c = first; c is not null; c = walker.GetNextSibling(c, cr)) kids.Add(c);
                for (int i = kids.Count - 1; i >= 0; i--) stack.Push((kids[i], 1));
                int visited = 0;
                while (stack.Count > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    if (visited >= o.MaxUiaVisited || DateTime.UtcNow > deadlineUtc) { trunc = true; break; }
                    var (e, depth) = stack.Pop(); visited++;
                    try
                    {
                        var c = e.Cached;
                        if (c.IsOffscreen) continue;
                        string t = c.ControlType.ProgrammaticName.Replace("ControlType.", "");
                        var rc = c.BoundingRectangle;
                        bool pwd = c.IsPassword;
                        if (!rc.IsEmpty && rc.Width > 2 && rc.Height > 2 && !double.IsInfinity(rc.X))
                        {
                            // Name of a password control is not read at all.
                            els.Add(new RawUiaElement(t, pwd ? "" : c.Name ?? "", rc.X, rc.Y, rc.Width, rc.Height, pwd, false));
                            if (!pwd && (t == "Document" || t == "Edit"))
                            {
                                var v = ReadText(e, o.MaxDocChars);
                                if (!string.IsNullOrEmpty(v)) docs.Add(new RawDoc(t, c.Name ?? "", v, rc.X, rc.Y, rc.Width, rc.Height));
                            }
                        }
                        if (depth < o.MaxUiaDepth)
                        {
                            var ch = new List<AutomationElement>();
                            for (var k = walker.GetFirstChild(e, cr); k is not null; k = walker.GetNextSibling(k, cr)) ch.Add(k);
                            for (int i = ch.Count - 1; i >= 0; i--) stack.Push((ch[i], depth + 1));
                        }
                        else trunc = true;
                    }
                    catch (ElementNotAvailableException) { }
                    catch (InvalidOperationException) { }
                }
                if (stack.Count > 0) trunc = true;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { err = ex.Message; }
        return new UiaResult(els, docs, trunc, err);
    }

    private static string? ReadText(AutomationElement e, int max)
    {
        try
        {
            if (e.TryGetCurrentPattern(TextPattern.Pattern, out var tp)) return ((TextPattern)tp).DocumentRange.GetText(max);
        }
        catch { }
        try
        {
            if (e.TryGetCurrentPattern(ValuePattern.Pattern, out var vp)) return ((ValuePattern)vp).Current.Value;
        }
        catch { }
        return null;
    }
}
