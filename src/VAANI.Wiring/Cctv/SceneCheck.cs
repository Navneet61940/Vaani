// Owner 2026-12-15 (CCTV): Vaani's OWN look at a camera picture, next to the camera's events. The picture now is compared with the camera's
// empty-scene picture (the baseline) on a brightness grid (one cell = 8 x 8 pixels): the overall lighting change is compensated (median ratio), cells
// that changed far more than the noise form connected shapes, and a PERSON is an upright shape of person size (taller than wide, at least ~16 % of the
// frame high, not wider than ~35 %). A cat, a car, a swaying branch or a light switched on is not a person. Ported from skill pack core/cctv.mjs
// analyzeScene (read, not copied). This is a picture-CHANGE check, not a trained person detector: it is honest about that in what Vaani says
// ("picture check"), and a trained ONNX person detector can be added when a commercially licensed model is on this PC.
using VAANI.Native.Camera;

namespace VAANI.Wiring.Cctv;

public sealed record SceneShape(double X, double Y, double W, double H, int Area, double Fill, double Aspect);

public sealed record SceneVerdict(bool Person, string Reason, double Gain, double ChangedPercent, SceneShape? Box, IReadOnlyList<SceneShape> Shapes);

public static class SceneCheck
{
    public sealed record Options(double MinHeightFrac = 0.16, double MinAspect = 1.15, double DiffMin = 20, double MaxWidthFrac = 0.35, double MinFill = 0.3);

    public static SceneVerdict Analyze(LumaGrid? baseline, LumaGrid? now, Options? options = null)
    {
        var o = options ?? new Options();
        if (baseline is null || now is null || baseline.Width != now.Width || baseline.Height != now.Height)
            return new(false, "no empty-scene picture of this camera to compare with", 1, 0, null, Array.Empty<SceneShape>());
        int gw = now.Width, gh = now.Height, n = gw * gh;
        var ratios = new List<double>();
        for (int i = 0; i < n; i += 3) if (baseline.Cells[i] > 12) ratios.Add(now.Cells[i] / baseline.Cells[i]);
        ratios.Sort();
        var gain = ratios.Count > 0 ? ratios[ratios.Count / 2] : 1.0;
        var d = new double[n];
        for (int i = 0; i < n; i++) d[i] = Math.Abs(now.Cells[i] - gain * baseline.Cells[i]);
        var sorted = (double[])d.Clone();
        Array.Sort(sorted);
        var noise = sorted[(int)Math.Floor(n * 0.6)];
        var thr = Math.Max(o.DiffMin, noise * 3);
        var mask = new bool[n];
        int changed = 0;
        for (int i = 0; i < n; i++) if (d[i] > thr) { mask[i] = true; changed++; }
        // close one-cell gaps between rows (a striped shirt stays one shape)
        var m2 = (bool[])mask.Clone();
        for (int y = 1; y < gh - 1; y++)
            for (int x = 0; x < gw; x++)
            {
                int i = y * gw + x;
                if (!mask[i] && mask[i - gw] && mask[i + gw]) m2[i] = true;
            }
        var seen = new bool[n];
        var shapes = new List<SceneShape>();
        var stack = new Stack<int>();
        for (int i = 0; i < n; i++)
        {
            if (!m2[i] || seen[i]) continue;
            int x0 = gw, x1 = -1, y0 = gh, y1 = -1, area = 0;
            stack.Push(i);
            seen[i] = true;
            while (stack.Count > 0)
            {
                int j = stack.Pop(), x = j % gw, y = j / gw;
                area++;
                if (x < x0) x0 = x;
                if (x > x1) x1 = x;
                if (y < y0) y0 = y;
                if (y > y1) y1 = y;
                foreach (var k in new[] { j - 1, j + 1, j - gw, j + gw })
                    if (k >= 0 && k < n && !seen[k] && m2[k] && Math.Abs(k % gw - x) <= 1) { seen[k] = true; stack.Push(k); }
            }
            if (area < 3) continue;
            int w = x1 - x0 + 1, h = y1 - y0 + 1;
            shapes.Add(new SceneShape((double)x0 / gw, (double)y0 / gh, (double)w / gw, (double)h / gh, area, (double)area / (w * h), (double)h / w));
        }
        shapes.Sort((a, b) => b.Area.CompareTo(a.Area));
        var person = shapes.FirstOrDefault(s => s.H >= o.MinHeightFrac && s.Aspect >= o.MinAspect && s.Fill >= o.MinFill && s.W <= o.MaxWidthFrac);
        var top = shapes.FirstOrDefault();
        string reason = person is not null ? $"an upright person-size shape ({Math.Round(person.H * 100)} % of the frame high, {person.Aspect:0.0}:1)"
            : Math.Abs(gain - 1) > 0.15 && (top is null || top.H < 0.1) ? $"only a lighting change (brightness x{gain:0.00})"
            : top is null ? "no change against the empty scene"
            : top.Aspect < o.MinAspect ? $"a wide / low shape ({top.Aspect:0.0}:1, {Math.Round(top.H * 100)} % high: an animal, vehicle or object, not a standing person)"
            : $"a small change ({Math.Round(top.H * 100)} % of the frame high: too small for a person)";
        return new(person is not null, reason, Math.Round(gain, 2), Math.Round(changed * 100.0 / n, 1), person, shapes.Take(5).ToList());
    }
}
