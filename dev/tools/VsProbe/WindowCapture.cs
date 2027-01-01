using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace RealtimeDebugger.VsProbe;

/// <summary>Captures a window with PrintWindow, so it comes out whole even when other windows cover it.</summary>
internal static class WindowCapture
{
    public static void Shot(CommandOptions options)
    {
        var path = options.RequireOutputPath();
        var window = options.Has("any") ? WindowInfo.SelectFromAllProcesses(options) : WindowInfo.Select(options);
        using var image = Print(window);
        if (options.Has("popups"))
        {
            DrawPopups(image, window, options.Pid);
        }

        image.Save(path, ImageFormat.Png);
        Console.WriteLine($"saved {path} ({image.Width}x{image.Height})");
    }

    /// <summary>Menus, drop-downs and completion lists are windows of their own. Draws those that overlap the captured window, from back to front.</summary>
    private static void DrawPopups(Bitmap image, WindowInfo window, int pid)
    {
        using var graphics = Graphics.FromImage(image);
        var popups = WindowInfo.All(pid).Where(other => other.Handle != window.Handle && Overlaps(other, window));
        foreach (var popup in popups.Reverse())
        {
            using var popupImage = Print(popup);
            ClearBlackBorder(popupImage);
            graphics.DrawImage(popupImage, popup.X - window.X, popup.Y - window.Y);
            Console.WriteLine($"overlaid: {popup}");
        }
    }

    private static bool Overlaps(WindowInfo a, WindowInfo b) =>
        a.X < b.X + b.Width && a.X + a.Width > b.X && a.Y < b.Y + b.Height && a.Y + a.Height > b.Y;

    private static Bitmap Print(WindowInfo window)
    {
        var image = new Bitmap(window.Width, window.Height, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(image);
        var deviceContext = graphics.GetHdc();
        var printed = NativeMethods.PrintWindow(window.Handle, deviceContext, NativeMethods.PwRenderFullContent);
        graphics.ReleaseHdc(deviceContext);
        return printed ? image : throw new InvalidOperationException($"PrintWindow failed: {window}");
    }

    /// <summary>A popup window includes the room for its shadow, which PrintWindow fills with black. Makes the black pixels connected to the edge transparent.</summary>
    private static void ClearBlackBorder(Bitmap image)
    {
        var (width, height) = (image.Width, image.Height);
        var data = image.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        var pixels = new int[width * height];
        Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);

        var pending = new Queue<int>();
        for (var x = 0; x < width; x++)
        {
            pending.Enqueue(x);
            pending.Enqueue(((height - 1) * width) + x);
        }

        for (var y = 0; y < height; y++)
        {
            pending.Enqueue(y * width);
            pending.Enqueue((y * width) + width - 1);
        }

        while (pending.TryDequeue(out var index))
        {
            var isOpaqueBlack = (pixels[index] & 0xFFFFFF) == 0 && (pixels[index] >>> 24) != 0;
            if (!isOpaqueBlack)
            {
                continue;
            }

            pixels[index] = 0;
            var (x, y) = (index % width, index / width);
            if (x > 0)
            {
                pending.Enqueue(index - 1);
            }

            if (x < width - 1)
            {
                pending.Enqueue(index + 1);
            }

            if (y > 0)
            {
                pending.Enqueue(index - width);
            }

            if (y < height - 1)
            {
                pending.Enqueue(index + width);
            }
        }

        Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
        image.UnlockBits(data);
    }
}
