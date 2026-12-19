namespace VAANI.Vision;

public enum ScreenCaptureScope
{
    ActiveWindow,
    FullMonitor,
    SelectedRegion
}

public sealed record ScreenCaptureResult(
    bool Permitted,
    ScreenCaptureScope Scope,
    string? ActiveWindowTitle,
    string? ExtractedText,
    DateTimeOffset CapturedAtUtc);

public interface IScreenAwarenessEngine
{
    Task<ScreenCaptureResult> CapturePermittedAsync(ScreenCaptureScope scope, CancellationToken ct = default);
}
