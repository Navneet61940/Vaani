using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using VAANI.Brain.Conversation;
using VAANI.Render;
using VAANI.Render.Device;
using VAANI.Shell.Ports;
using VAANI.Shell.Presence;

namespace VAANI.Shell.Startup;

/// <summary>
/// `--selftest <png> --fake-runtime --avatar-sequence <dir>`: renders the avatar offscreen (no window, no microphone, no speakers, no network) through the
/// same <see cref="RenderedAvatarSurface"/> the product uses: idle, listening, thinking, speaking with the five mouth shapes aa ih ou ee oh, happy, concerned,
/// apologetic, surprised and stop-all engaged, each as a full-body and a bust PNG, plus a contact sheet per model and one for all models.
/// Dev models are looked up under dev-assets (never bundled); a missing one is reported and skipped, never faked.
/// </summary>
public static class AvatarSequenceSelfTest
{
    public sealed record ModelSpec(string Label, string? Path, string? SkipReason);

    public sealed record Step(string Name, string Title);

    /// <summary>The ordered capture list (pure, pinned by a test).</summary>
    public static IReadOnlyList<Step> Steps { get; } = new[]
    {
        new Step("idle", "idle"), new Step("listening", "listening"), new Step("thinking", "thinking"),
        new Step("speak_aa", "speaking aa"), new Step("speak_ih", "speaking ih"), new Step("speak_ou", "speaking ou"),
        new Step("speak_ee", "speaking ee"), new Step("speak_oh", "speaking oh"),
        new Step("happy", "happy"), new Step("concerned", "concerned"), new Step("apologetic", "apologetic"), new Step("surprised", "surprised"),
        new Step("estop", "E-STOP engaged"),
    };

    /// <summary>SAPI viseme id that shows each mouth shape the most (FaceVisemes table).</summary>
    public static int SapiVisemeFor(string vowel) => vowel switch { "aa" => 2, "ih" => 6, "ou" => 7, "ee" => 4, "oh" => 8, _ => 0 };

    public static string DevAssetsRoot(string? startDir = null)
    {
        var d = new DirectoryInfo(startDir ?? AppContext.BaseDirectory);
        while (d is not null) { var c = System.IO.Path.Combine(d.FullName, "dev-assets"); if (Directory.Exists(c)) return c; d = d.Parent; }
        return "";
    }

    /// <summary>The models to render: the --avatar-model files, else the dev models that exist (each absent one is a skip with a message), else the discovered model / clay bust.</summary>
    public static IReadOnlyList<ModelSpec> ResolveModels(IReadOnlyList<string> given, string? devRoot = null)
    {
        var list = new List<ModelSpec>();
        if (given.Count > 0)
        {
            foreach (var g in given)
            {
                var why = AvatarModelDiscovery.CheckFile(g);
                list.Add(new ModelSpec(System.IO.Path.GetFileNameWithoutExtension(g), why is null ? System.IO.Path.GetFullPath(g) : null, why is null ? null : g + ": " + why));
            }
            return list;
        }
        var root = devRoot ?? DevAssetsRoot();
        foreach (var (label, rel) in new[] { ("Seed-san (VRM 1.0)", "Seed-san/Seed-san.vrm"), ("VRoid (VRM 0.x)", "VRoid-pixiv/2818922592115760586.vrm") })
        {
            var full = root.Length == 0 ? null : System.IO.Path.Combine(root, rel.Replace('/', System.IO.Path.DirectorySeparatorChar));
            list.Add(full is not null && File.Exists(full)
                ? new ModelSpec(label, full, null)
                : new ModelSpec(label, null, "dev model absent: dev-assets/" + rel + " (dev-only, never bundled); skipped"));
        }
        if (list.All(m => m.Path is null))
        {
            var disc = AvatarModelDiscovery.Resolve("");
            list.Add(disc.Path is not null ? new ModelSpec(System.IO.Path.GetFileNameWithoutExtension(disc.Path), disc.Path, null) : new ModelSpec("clay-bust", null, null));
        }
        return list;
    }

    public sealed record Result(int ExitCode, string Message, IReadOnlyList<string> Files);

    public static Result Run(ShellCommandLine cl, Action<string>? log = null)
    {
        var dir = System.IO.Path.GetFullPath(cl.AvatarSequenceDir!);
        Directory.CreateDirectory(dir);
        var files = new List<string>(); var sheets = new List<(string Label, string Path)>();
        var models = ResolveModels(cl.AvatarModels);
        foreach (var m in models)
        {
            if (m.SkipReason is not null) { log?.Invoke("avatar sequence: " + m.Label + " - " + m.SkipReason); continue; }
            var slug = Slug(m.Label);
            using var s = new RenderedAvatarSurface(m.Path, DevicePreference.Auto, 640);
            s.Initialize();
            if (!s.IsRendererAttached) return new(6, "avatar sequence: " + m.Label + " could not render: " + s.InitializationError, files);
            log?.Invoke("avatar sequence: " + m.Label + " | " + s.CaptionText);
            var shots = Capture(s, dir, slug, m.Path is null, files, log);
            var sheet = System.IO.Path.Combine(dir, "contact_" + slug + ".png");
            WriteContactSheet(m.Label + " | " + s.CaptionText, shots, sheet);
            files.Add(sheet); sheets.Add((m.Label, sheet));
        }
        if (sheets.Count == 0) return new(7, "avatar sequence: no model could be rendered (" + string.Join("; ", models.Select(m => m.SkipReason ?? m.Label)) + ")", files);
        var all = System.IO.Path.Combine(dir, "contact_all.png");
        StackSheets(sheets, all); files.Add(all);
        return new(0, "avatar sequence: wrote " + files.Count + " files to " + dir + " (contact sheet " + all + ")", files);
    }

    public sealed record Shot(string Title, string FullBody, string Bust);

    private static List<Shot> Capture(RenderedAvatarSurface s, string dir, string slug, bool isClay, List<string> files, Action<string>? log)
    {
        const double dt = 1.0 / 30.0;
        var shots = new List<Shot>();
        void Run(int frames) { for (var i = 0; i < frames; i++) s.Advance(dt); }
        string Snap(string name, AvatarFraming f)
        {
            if (!isClay) s.Framing = f;
            s.RenderFrame(dt);
            var path = System.IO.Path.Combine(dir, slug + "_" + (shots.Count + 1).ToString("00", CultureInfo.InvariantCulture) + "_" + name + (f == AvatarFraming.Bust ? "_bust" : "") + ".png");
            if (!s.SavePng(path)) throw new InvalidOperationException("nothing rendered for " + name);
            files.Add(path); return path;
        }
        void Take(Step st)
        {
            var full = Snap(st.Name, AvatarFraming.FullBody);
            var bust = isClay ? full : Snap(st.Name, AvatarFraming.Bust);
            shots.Add(new Shot(st.Title, full, bust));
        }
        void Neutral(AvatarState st) { s.State = st; s.PushEmotion(AvatarEmotion.Neutral, 0); Run(30); }

        Neutral(AvatarState.Idle); Run(30); Take(Steps[0]);
        Neutral(AvatarState.Listening); Run(20); Take(Steps[1]);
        Neutral(AvatarState.Thinking); Run(20); Take(Steps[2]);
        s.State = AvatarState.Speaking; s.SetVisemeData(true); s.PushEmotion(AvatarEmotion.Warm, 0.3); Run(15);
        foreach (var (v, i) in new[] { "aa", "ih", "ou", "ee", "oh" }.Select((v, i) => (v, i)))
        {
            if (s.Face is { } face) { face.PushVisemeId("v" + SapiVisemeFor(v), 1f, 0.6); Run(7); }
            else log?.Invoke("avatar sequence: " + slug + " has no face engine: mouth shape " + v + " is not shown (clay bust)");
            Take(Steps[3 + i]);
            s.Face?.HaltLipSync(); Run(8);
        }
        s.InterruptSpeech();
        (string Name, AvatarEmotion E, double I)[] emo =
        {
            ("happy", AvatarEmotion.Happy, 0.8), ("concerned", AvatarEmotion.Concerned, 0.8),
            ("apologetic", AvatarEmotion.Apologetic, 0.8), ("surprised", AvatarEmotion.Surprised, 0.8),
        };
        for (var i = 0; i < emo.Length; i++)
        {
            Neutral(AvatarState.Idle); Run(10);
            s.PushEmotion(emo[i].E, emo[i].I); Run(24);
            Take(Steps[8 + i]);
        }
        Neutral(AvatarState.Idle);
        s.Stopped = true; Run(30);
        Take(Steps[12]);
        s.Stopped = false;
        return shots;
    }

    private static string Slug(string label)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var c in label) sb.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : '-');
        return string.Join("-", sb.ToString().Split('-', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Writes the contact sheet with the software compositor (see <see cref="ContactSheetRaster"/>): frames scaled into a grid, a caption under each.</summary>
    public static void WriteContactSheet(string title, List<Shot> shots, string path)
    {
        const int cols = 7, cw = 230, fullH = 400, bustH = 230, labelH = 26, titleH = 34;
        var rows = (shots.Count + cols - 1) / cols; var cellH = fullH + bustH + labelH;
        var sheet = new ContactSheetRaster(cols * cw, titleH + rows * cellH, (0x08, 0x0B, 0x18));
        sheet.Text(title, 8, 10, 2, (0xC9, 0xD2, 0xF5));
        var fullW = (int)(fullH * 0.5625);
        for (var i = 0; i < shots.Count; i++)
        {
            int x = (i % cols) * cw, y = titleH + (i / cols) * cellH;
            var f = ContactSheetRaster.Decode(shots[i].FullBody); var b = ContactSheetRaster.Decode(shots[i].Bust);
            sheet.Blit(f.Bgra, f.W, f.H, x + (cw - fullW) / 2, y, fullW, fullH);
            sheet.Blit(b.Bgra, b.W, b.H, x + (cw - bustH) / 2, y + fullH, bustH, bustH);
            sheet.Text(shots[i].Title, x + 8, y + fullH + bustH + 6, 2, (0xC9, 0xD2, 0xF5));
        }
        sheet.SavePng(path);
    }

    public static void StackSheets(List<(string Label, string Path)> sheets, string path)
    {
        var imgs = sheets.Select(s => ContactSheetRaster.Decode(s.Path)).ToList();
        var w = imgs.Max(i => i.W); var h = imgs.Sum(i => i.H);
        var sheet = new ContactSheetRaster(w, h, (0, 0, 0)); var y = 0;
        foreach (var i in imgs) { sheet.Blit(i.Bgra, i.W, i.H, 0, y, i.W, i.H); y += i.H; }
        sheet.SavePng(path);
    }
}
