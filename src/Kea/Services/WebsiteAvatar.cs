using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kea.Services;

/// <summary>Generates a stable website avatar from the embedded mail kea artwork.</summary>
internal static class WebsiteAvatar
{
    private const int Size = 128;
    private static readonly Dictionary<string, ImageSource> Cache = new(StringComparer.Ordinal);
    private static byte[]? _sourcePixels;

    public static string ColorFor(string url)
    {
        var hue = HueFor(url);
        return HsvColor.ToHex(HsvColor.ToRgb(hue, 0.55, 0.82));
    }

    public static ImageSource Get(string? url)
    {
        var key = url ?? "";
        if (Cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var hue = HueFor(key);
        var source = _sourcePixels ??= LoadSource();
        var pixels = new byte[source.Length];
        for (var i = 0; i < source.Length; i += 4)
        {
            var color = Color.FromArgb(source[i + 3], source[i + 2], source[i + 1], source[i]);
            HsvColor.FromRgb(color, out _, out var saturation, out var value);

            // Keep the light envelope and the highlights in the eye.
            var isLight = value > 0.72 && saturation < 0.30;
            if (!isLight && color.A > 0)
            {
                var tinted = HsvColor.ToRgb(
                    hue,
                    value < 0.12 ? 0.25 : 0.72,
                    Math.Clamp(0.12 + (Math.Sqrt(value) * 0.88), 0, 1));
                color = Color.FromArgb(color.A, tinted.R, tinted.G, tinted.B);
            }

            pixels[i] = color.B;
            pixels[i + 1] = color.G;
            pixels[i + 2] = color.R;
            pixels[i + 3] = color.A;
        }

        var bird = BitmapSource.Create(Size, Size, 96, 96, PixelFormats.Bgra32, null, pixels, Size * 4);
        bird.Freeze();

        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var context = visual.RenderOpen())
        {
            var background = new SolidColorBrush(HsvColor.ToRgb(hue + 180, 0.16, 0.98));
            context.DrawRectangle(background, null, new Rect(0, 0, Size, Size));
            context.DrawImage(bird, new Rect(8, 10, Size - 16, Size - 16));
        }

        var bitmap = new RenderTargetBitmap(Size, Size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        Cache[key] = bitmap;
        return bitmap;
    }

    private static double HueFor(string url)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(url));
        return BinaryPrimitives.ReadUInt32BigEndian(hash) / (double)uint.MaxValue * 360;
    }

    private static byte[] LoadSource()
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = 256;
        image.UriSource = new Uri("pack://application:,,,/Kea;component/Assets/Kea.png", UriKind.Absolute);
        image.EndInit();
        image.Freeze();

        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var context = visual.RenderOpen())
        {
            context.DrawImage(image, new Rect(0, 0, Size, Size));
        }

        var rendered = new RenderTargetBitmap(Size, Size, 96, 96, PixelFormats.Pbgra32);
        rendered.Render(visual);
        var converted = new FormatConvertedBitmap(rendered, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[Size * Size * 4];
        converted.CopyPixels(pixels, Size * 4, 0);
        return pixels;
    }
}
