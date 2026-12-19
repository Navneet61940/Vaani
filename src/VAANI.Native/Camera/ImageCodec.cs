// Owner 2026-12-15 (CCTV): the picture helpers the camera features need, through Windows' own imaging (Windows.Graphics.Imaging, offline, no
// extra package): a JPEG / PNG / BMP picture -> a small brightness grid (one value per cell of `cell` x `cell` pixels, the average luma of that
// cell) for the picture check, and raw pixels -> JPEG (used by the emulated camera of the sandbox and its tests).
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace VAANI.Native.Camera;

/// <summary>Average brightness (0..255) of each cell of a picture: <see cref="Width"/> x <see cref="Height"/> cells, row by row.</summary>
public sealed record LumaGrid(int Width, int Height, double[] Cells, int PixelWidth, int PixelHeight)
{
    public double At(int x, int y) => Cells[y * Width + x];
}

/// <summary>A decoded picture, 4 bytes per pixel (B, G, R, A), row by row.</summary>
public sealed record BgraPicture(int Width, int Height, byte[] Pixels);

public static class ImageCodec
{
    /// <summary>Decodes an encoded picture and averages its brightness per <paramref name="cell"/> x <paramref name="cell"/> block (Fant scaling =
    /// area average). Throws <see cref="InvalidDataException"/> when Windows cannot decode the bytes.</summary>
    public static async Task<LumaGrid> LumaGridAsync(byte[] encoded, int cell = 8, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(encoded);
        if (encoded.Length == 0) throw new InvalidDataException("the picture is empty");
        if (cell < 1) throw new ArgumentOutOfRangeException(nameof(cell));
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(encoded.AsBuffer()).AsTask(ct).ConfigureAwait(false);
        stream.Seek(0);
        BitmapDecoder decoder;
        try { decoder = await BitmapDecoder.CreateAsync(stream).AsTask(ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw new InvalidDataException("the picture could not be decoded (" + ex.GetType().Name + ")", ex); }
        int pw = (int)decoder.PixelWidth, ph = (int)decoder.PixelHeight;
        int gw = Math.Max(1, pw / cell), gh = Math.Max(1, ph / cell);
        var transform = new BitmapTransform { ScaledWidth = (uint)gw, ScaledHeight = (uint)gh, InterpolationMode = BitmapInterpolationMode.Fant };
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform, ExifOrientationMode.IgnoreExifOrientation,
            ColorManagementMode.DoNotColorManage).AsTask(ct).ConfigureAwait(false);
        var px = data.DetachPixelData();
        var cells = new double[gw * gh];
        for (int i = 0; i < cells.Length; i++)
        {
            int k = i * 4;
            cells[i] = 0.114 * px[k] + 0.587 * px[k + 1] + 0.299 * px[k + 2];
        }
        return new LumaGrid(gw, gh, cells, pw, ph);
    }

    /// <summary>Decodes a picture to B, G, R, A bytes (EXIF orientation applied), scaled down so its longer side is at most <paramref name="maxSide"/>.</summary>
    public static async Task<BgraPicture> DecodeBgraAsync(byte[] encoded, int maxSide = 1920, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(encoded);
        if (encoded.Length == 0) throw new InvalidDataException("the picture is empty");
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(encoded.AsBuffer()).AsTask(ct).ConfigureAwait(false);
        stream.Seek(0);
        BitmapDecoder decoder;
        try { decoder = await BitmapDecoder.CreateAsync(stream).AsTask(ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw new InvalidDataException("the picture could not be decoded (" + ex.GetType().Name + ")", ex); }
        int w = (int)decoder.OrientedPixelWidth, h = (int)decoder.OrientedPixelHeight;
        double f = Math.Min(1.0, (double)maxSide / Math.Max(w, h));
        int tw = Math.Max(1, (int)(w * f)), th = Math.Max(1, (int)(h * f));
        // the transform's size is in the decoder's (unrotated) frame
        bool swap = decoder.OrientedPixelWidth != decoder.PixelWidth;
        var transform = new BitmapTransform { ScaledWidth = (uint)(swap ? th : tw), ScaledHeight = (uint)(swap ? tw : th), InterpolationMode = BitmapInterpolationMode.Fant };
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform, ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.DoNotColorManage).AsTask(ct).ConfigureAwait(false);
        var px = data.DetachPixelData();
        if (px.Length != tw * th * 4) throw new InvalidDataException("the decoded picture has an unexpected size");
        return new BgraPicture(tw, th, px);
    }

    /// <summary>True when the bytes start like a JPEG (FF D8).</summary>
    public static bool LooksLikeJpeg(ReadOnlySpan<byte> bytes) => bytes.Length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8;

    /// <summary>Encodes RGB pixels (3 bytes per pixel, row by row) as a JPEG.</summary>
    public static async Task<byte[]> EncodeJpegAsync(byte[] rgb, int width, int height, double quality = 0.85, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rgb);
        if (rgb.Length != width * height * 3) throw new ArgumentException("the pixel buffer does not match the size", nameof(rgb));
        var bgra = new byte[width * height * 4];
        for (int i = 0, j = 0; i < rgb.Length; i += 3, j += 4)
        {
            bgra[j] = rgb[i + 2]; bgra[j + 1] = rgb[i + 1]; bgra[j + 2] = rgb[i]; bgra[j + 3] = 255;
        }
        using var stream = new InMemoryRandomAccessStream();
        var props = new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(quality, global::Windows.Foundation.PropertyType.Single) };
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream, props).AsTask(ct).ConfigureAwait(false);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)width, (uint)height, 96, 96, bgra);
        await encoder.FlushAsync().AsTask(ct).ConfigureAwait(false);
        var bytes = new byte[stream.Size];
        stream.Seek(0);
        await stream.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None).AsTask(ct).ConfigureAwait(false);
        return bytes;
    }
}
