// Owner 2026-12-15 (camera): camera_capture = ONE photo from this PC's own camera (webcam / USB / laptop camera), Level 2: it runs at once and says
// what it did; the photo stays on this PC in Vaani's work folder (<data>\work\camera). When the person asks something ABOUT what the camera sees
// ("camera se yeh recipe list padho aur best recipe batao"), the photo is then read on the read_document path (DocumentReader: Windows OCR for the
// text in the picture, then the brain answers from that text) as a work item. The cloud brain does not see pictures (RF8): only the TEXT in the
// photo can be answered from, and Vaani says so when the photo has no readable text. No camera / camera blocked / camera busy = said as that.
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Native.Camera;
using VAANI.Wiring.Actions;
using VAANI.Wiring.Documents;
using static VAANI.Wiring.Cctv.CctvText;

namespace VAANI.Wiring.Cctv;

public sealed class CameraCaptureServices
{
    public required ILocalCamera Camera { get; init; }
    /// <summary>&lt;data&gt;\work: photos go to &lt;work&gt;\camera, the reading to &lt;work&gt;\documents\&lt;task&gt;.</summary>
    public required string WorkRoot { get; init; }
    public Func<ModelRequest, CancellationToken, Task<string>>? Model { get; init; }
    public DocumentReadOptions ReadOptions { get; init; } = new();
    public TimeProvider Time { get; init; } = TimeProvider.System;
    /// <summary>The person's last sentence about the camera (the reader answers exactly what they asked).</summary>
    public Func<string?>? LastSentence { get; init; }
    public Action<string, LanguageCode>? Notify { get; init; }
    /// <summary>Told the path of each photo taken (it becomes "this photo" for remembering a face).</summary>
    public Action<string>? OnPhoto { get; init; }
}

public sealed class CameraCaptureHandler(CameraCaptureServices? services) : ILocalizedActionHandler
{
    public const string ActionName = "camera_capture";
    public string Name => ActionName;
    public PermissionTier Tier => ActionCatalog.Find(Name)?.Tier ?? PermissionTier.Level2Assist;
    public string Actor => "camera";
    public string? LastPhoto { get; private set; }

    public string Describe(ActionRequest r) => "take one photo with this PC's camera and keep it on this PC" + (Question(r) is { Length: > 0 } ? ", then read the text in it and answer" : "");

    private static string? Question(ActionRequest r) => r.Args is not null && r.Args.TryGetValue("question", out var q) && !string.IsNullOrWhiteSpace(q) ? q.Trim() : null;

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, VaaniLanguage.Default, ct);

    public async Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var l = VaaniLanguage.OrDefault(language);
        if (services is null) return new(false, "camera not connected", NotConnected(l));
        var folder = Path.Combine(services.WorkRoot, "camera");
        var shot = await services.Camera.CaptureAsync(folder, string.IsNullOrWhiteSpace(r.Target) ? null : r.Target, ct).ConfigureAwait(false);
        if (!shot.Ok)
        {
            var why = shot.Problem switch
            {
                LocalCameraProblem.NoCamera => L(l, $"There is no camera on this PC ({shot.Detail}). Connect a webcam / USB camera and ask again.",
                    $"इस PC पर कोई कैमरा नहीं है ({shot.Detail})। वेबकैम / USB कैमरा लगाइए और फिर कहिए।", $"Is PC par koi camera nahi hai ({shot.Detail}). Webcam / USB camera lagaiye aur phir kahiye."),
                LocalCameraProblem.AccessDenied => L(l, $"Windows does not let me use the camera: turn on \"Let desktop apps access your camera\" in Settings > Privacy & security > Camera.",
                    "Windows मुझे कैमरा इस्तेमाल नहीं करने दे रहा: Settings > Privacy & security > Camera में \"Let desktop apps access your camera\" चालू कीजिए।",
                    "Windows mujhe camera use nahi karne de raha: Settings > Privacy & security > Camera mein \"Let desktop apps access your camera\" chalu kijiye."),
                LocalCameraProblem.Busy => L(l, $"The camera {shot.DeviceName} is in use by another app; close it and ask again.", $"कैमरा {shot.DeviceName} किसी और ऐप में चल रहा है; उसे बंद करके फिर कहिए।",
                    $"Camera {shot.DeviceName} kisi aur app mein chal raha hai; use band karke phir kahiye."),
                _ => L(l, $"The camera did not take the photo: {shot.Detail}.", $"कैमरे ने फ़ोटो नहीं ली: {shot.Detail}।", $"Camera ne photo nahi li: {shot.Detail}."),
            };
            return new(false, "no photo: " + shot.Problem, why);
        }
        LastPhoto = shot.Path;
        services.OnPhoto?.Invoke(shot.Path!);
        var took = L(l, $"I took a photo with {shot.DeviceName} ({shot.Bytes / 1024} KB); it stays on this PC: {shot.Path}.",
            $"मैंने {shot.DeviceName} से फ़ोटो ली ({shot.Bytes / 1024} KB); यह इसी PC पर है: {shot.Path}।", $"Maine {shot.DeviceName} se photo li ({shot.Bytes / 1024} KB); yeh isi PC par hai: {shot.Path}.");
        var question = Question(r);
        if (question is null) return new(true, "photo " + shot.Path, took);
        if (services.Model is null) return new(true, "photo " + shot.Path + " (no reader)", took + " " + L(l, "Reading it is not connected.", "इसे पढ़ना जुड़ा नहीं है।", "Ise padhna juda nahi hai."));
        // the reader answers the person's own sentence when it is known (the planner's one-line question otherwise)
        var asked = services.LastSentence?.Invoke() is { Length: > 0 } s ? s : question;
        var photo = shot.Path!;
        var taskDir = Path.Combine(services.WorkRoot, "documents", "cam-" + services.Time.GetUtcNow().ToLocalTime().ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..4]);
        var work = new HandlerWork(L(l, "Reading the camera photo", "कैमरा फ़ोटो पढ़ना", "Camera photo padhna"), async (wl, report, wct) =>
        {
            var reader = new DocumentReader(services.Model!, services.ReadOptions) { Notify = services.Notify is { } n ? text => n(text, wl) : null };
            var rep = await reader.RunAsync(photo, asked, wl, taskDir, (done, total) => report(new WorkProgress(done, total)), wct).ConfigureAwait(false);
            if (rep.FilesRead.Count == 0)
                return new WorkRunResult(false, null, L(wl, $"The photo has no text I can read ({photo}). I read only the text in a picture (no image understanding here); hold the page closer, in good light, and ask again.",
                    $"इस फ़ोटो में पढ़ने लायक टेक्स्ट नहीं मिला ({photo})। मैं तस्वीर में सिर्फ़ लिखा हुआ पढ़ती हूँ; पन्ना पास और अच्छी रोशनी में रखकर फिर कहिए।",
                    $"Is photo mein padhne layak text nahi mila ({photo}). Main picture mein sirf likha hua padhti hoon; page paas aur achhi roshni mein rakh kar phir kahiye."));
            return new WorkRunResult(true, rep.Markdown(wl), null);
        });
        return new(true, "photo " + shot.Path + ", reading", took + " " + L(l, "Now I read the text in it and answer.", "अब इसमें लिखा पढ़कर जवाब देती हूँ।", "Ab ismein likha padh kar jawab deti hoon.")) { Work = work };
    }
}
