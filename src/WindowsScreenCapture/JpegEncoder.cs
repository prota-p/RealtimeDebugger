using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace RealtimeDebugger.WindowsScreenCapture;

/// <summary>Scales down full-size BGRA and encodes it to JPEG with the WinRT BitmapEncoder (WIC). No additional package.</summary>
internal static class JpegEncoder
{
    public static (int Width, int Height) FitLongEdge(int width, int height, int longEdge)
    {
        var longest = Math.Max(width, height);
        if (longest <= longEdge)
        {
            return (width, height);
        }

        var ratio = (double)longEdge / longest;
        return (Math.Max(1, (int)Math.Round(width * ratio)), Math.Max(1, (int)Math.Round(height * ratio)));
    }

    public static byte[] Encode(SoftwareBitmap source, int width, int height, int jpegQuality)
    {
        using var stream = new InMemoryRandomAccessStream();
        var options = new BitmapPropertySet
        {
            ["ImageQuality"] = new BitmapTypedValue(Math.Clamp(jpegQuality, 1, 100) / 100f, PropertyType.Single),
        };
        var encoder = BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream, options).AsTask().GetAwaiter().GetResult();
        encoder.SetSoftwareBitmap(source);
        encoder.BitmapTransform.ScaledWidth = (uint)width;
        encoder.BitmapTransform.ScaledHeight = (uint)height;
        encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
        encoder.FlushAsync().AsTask().GetAwaiter().GetResult();

        var bytes = new byte[stream.Size];
        stream.Seek(0);
        using var reader = new DataReader(stream);
        reader.LoadAsync((uint)stream.Size).AsTask().GetAwaiter().GetResult();
        reader.ReadBytes(bytes);
        return bytes;
    }

    public static SoftwareBitmap ToSoftwareBitmap(RawFrame frame)
    {
        var bitmap = new SoftwareBitmap(BitmapPixelFormat.Bgra8, frame.Width, frame.Height, BitmapAlphaMode.Ignore);
        bitmap.CopyFromBuffer(frame.Pixels.AsBuffer());
        return bitmap;
    }
}
