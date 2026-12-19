// Owner 2026-12-15 (camera): ONE photo from this PC's own camera (webcam, USB or laptop camera) through Windows.Media.Capture (MediaCapture), saved
// as a JPEG in the folder Vaani gives (her work folder: the photo stays on this PC). No camera, the camera switched off for desktop apps in Windows'
// privacy settings, or a camera busy in another app are told as exactly that: never a made-up photo.
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Devices.Enumeration;
using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.Storage.Streams;

namespace VAANI.Native.Camera;

public enum LocalCameraProblem { None, NoCamera, AccessDenied, Busy, Failed }

/// <summary>The result of one capture: the saved photo (path, size, which camera) or the honest problem.</summary>
public sealed record LocalCameraShot(LocalCameraProblem Problem, string? Path, string? DeviceName, long Bytes, string? Detail)
{
    public bool Ok => Problem == LocalCameraProblem.None && Path is not null;
}

/// <summary>A camera attached to this PC.</summary>
public interface ILocalCamera
{
    /// <summary>The names of the cameras Windows lists (empty = none).</summary>
    Task<IReadOnlyList<string>> ListAsync(CancellationToken ct);

    /// <summary>Takes one photo with the first camera (or the one whose name contains <paramref name="preferredName"/>) into <paramref name="folder"/>.</summary>
    Task<LocalCameraShot> CaptureAsync(string folder, string? preferredName, CancellationToken ct);
}

public sealed class WindowsLocalCamera : ILocalCamera
{
    /// <summary>Time the camera gets after it starts before the photo is taken (auto exposure / white balance settle; a first frame is often dark).</summary>
    public TimeSpan ExposureSettle { get; init; } = TimeSpan.FromMilliseconds(700);

    public async Task<IReadOnlyList<string>> ListAsync(CancellationToken ct)
    {
        var all = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture).AsTask(ct).ConfigureAwait(false);
        return all.Where(d => d.IsEnabled).Select(d => d.Name).ToList();
    }

    public async Task<LocalCameraShot> CaptureAsync(string folder, string? preferredName, CancellationToken ct)
    {
        DeviceInformationCollection all;
        try { all = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture).AsTask(ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return new(LocalCameraProblem.Failed, null, null, 0, "Windows could not list cameras (" + ex.GetType().Name + ")"); }
        var enabled = all.Where(d => d.IsEnabled).ToList();
        if (enabled.Count == 0) return new(LocalCameraProblem.NoCamera, null, null, 0, all.Count == 0 ? "Windows lists no camera on this PC" : "the cameras Windows lists are disabled");
        var device = (preferredName is { Length: > 0 } p ? enabled.FirstOrDefault(d => d.Name.Contains(p, StringComparison.OrdinalIgnoreCase)) : null) ?? enabled[0];
        MediaCapture? capture = null;
        try
        {
            capture = new MediaCapture();
            await capture.InitializeAsync(new MediaCaptureInitializationSettings
            {
                VideoDeviceId = device.Id,
                StreamingCaptureMode = StreamingCaptureMode.Video,
                PhotoCaptureSource = PhotoCaptureSource.Auto,
            }).AsTask(ct).ConfigureAwait(false);
            if (ExposureSettle > TimeSpan.Zero) await Task.Delay(ExposureSettle, ct).ConfigureAwait(false);
            using var stream = new InMemoryRandomAccessStream();
            await capture.CapturePhotoToStreamAsync(ImageEncodingProperties.CreateJpeg(), stream).AsTask(ct).ConfigureAwait(false);
            var bytes = new byte[stream.Size];
            stream.Seek(0);
            await stream.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None).AsTask(ct).ConfigureAwait(false);
            if (bytes.Length == 0) return new(LocalCameraProblem.Failed, null, device.Name, 0, "the camera returned an empty photo");
            Directory.CreateDirectory(folder);
            var path = System.IO.Path.Combine(folder, "photo-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..4] + ".jpg");
            await File.WriteAllBytesAsync(path, bytes, ct).ConfigureAwait(false);
            return new(LocalCameraProblem.None, path, device.Name, bytes.Length, null);
        }
        catch (OperationCanceledException) { throw; }
        catch (UnauthorizedAccessException) { return new(LocalCameraProblem.AccessDenied, null, device.Name, 0, "Windows does not let desktop apps use the camera (Settings > Privacy & security > Camera)"); }
        catch (Exception ex) when ((uint)ex.HResult is 0xC00D3704 or 0xC00DABE4 or 0x80070020)
        {
            return new(LocalCameraProblem.Busy, null, device.Name, 0, "the camera is in use by another app");
        }
        catch (Exception ex) { return new(LocalCameraProblem.Failed, null, device.Name, 0, "the camera did not take the photo (" + ex.GetType().Name + " 0x" + ex.HResult.ToString("X8") + ")"); }
        finally { capture?.Dispose(); }
    }
}
