// Native port of legacy handler "vision.capture".
// Legacy: the earlier prototype's IpcDispatcher.cs lines ~1301-1314
//   (capture active window via ScreenAwarenessEngine; if permitted and text was extracted,
//    ask the chat model "Explain what is currently on the user's screen concisely").
// Native differences: no JSON event to a web page; typed request/result; the explain step is an
// optional IRuntimeProvider call whose failure is reported honestly instead of being dropped.
using VAANI.AI;
using VAANI.Vision;

namespace VAANI.App.Interact;

public sealed record VisionCaptureRequest(
    ScreenCaptureScope Scope = ScreenCaptureScope.ActiveWindow,
    bool Explain = true,
    string TargetLanguage = "en");

public enum VisionStatus
{
    /// <summary>Capture permitted and text extracted (explanation attached if requested and available).</summary>
    Ok,
    /// <summary>Screen capture is not permitted (permission gate said no).</summary>
    NotPermitted,
    /// <summary>Capture was permitted but no readable text was found on screen.</summary>
    NoText,
    /// <summary>The capture engine threw.</summary>
    CaptureFailed,
    /// <summary>Capture worked but the explain model call failed; Capture is still returned.</summary>
    ExplainFailed,
    Cancelled
}

public sealed record VisionCaptureResult(
    VisionStatus Status,
    ScreenCaptureResult? Capture,
    string? Explanation,
    string? ErrorMessage)
{
    public bool Succeeded => Status == VisionStatus.Ok;
}

public sealed class VisionService
{
    private readonly IScreenAwarenessEngine _engine;
    private readonly IRuntimeProvider? _explainer;

    public VisionService(IScreenAwarenessEngine engine, IRuntimeProvider? explainer = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _explainer = explainer;
    }

    /// <summary>Builds the legacy explain prompt (kept verbatim from IpcDispatcher ~1309).</summary>
    public static string BuildExplainPrompt(string extractedText) =>
        $"Explain what is currently on the user's screen concisely:\n{extractedText}";

    public async Task<VisionCaptureResult> CaptureAsync(VisionCaptureRequest? request = null, CancellationToken ct = default)
    {
        request ??= new VisionCaptureRequest();
        if (ct.IsCancellationRequested)
            return new VisionCaptureResult(VisionStatus.Cancelled, null, null, "Cancelled before capture.");

        ScreenCaptureResult cap;
        try
        {
            cap = await _engine.CapturePermittedAsync(request.Scope, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new VisionCaptureResult(VisionStatus.Cancelled, null, null, "Capture cancelled.");
        }
        catch (Exception ex)
        {
            return new VisionCaptureResult(VisionStatus.CaptureFailed, null, null, $"Screen capture failed: {ex.Message}");
        }

        if (!cap.Permitted)
            return new VisionCaptureResult(VisionStatus.NotPermitted, cap, null, "Screen capture is not permitted.");

        if (string.IsNullOrWhiteSpace(cap.ExtractedText))
            return new VisionCaptureResult(VisionStatus.NoText, cap, null, "No readable text was found on the screen.");

        if (!request.Explain || _explainer is null)
            return new VisionCaptureResult(VisionStatus.Ok, cap, null, null);

        try
        {
            var resp = await _explainer.GenerateAsync(new ChatCompletionRequest(
                BuildExplainPrompt(cap.ExtractedText!),
                "You describe the user's screen content briefly and accurately. Reply in the user's language.",
                request.TargetLanguage,
                ModelRole.Vision), ct).ConfigureAwait(false);

            return resp.Succeeded
                ? new VisionCaptureResult(VisionStatus.Ok, cap, resp.Content, null)
                : new VisionCaptureResult(VisionStatus.ExplainFailed, cap, null,
                    resp.ErrorMessage ?? "The model could not explain the screen.");
        }
        catch (OperationCanceledException)
        {
            return new VisionCaptureResult(VisionStatus.Cancelled, cap, null, "Explain cancelled.");
        }
        catch (Exception ex)
        {
            return new VisionCaptureResult(VisionStatus.ExplainFailed, cap, null, $"Explain failed: {ex.Message}");
        }
    }
}
