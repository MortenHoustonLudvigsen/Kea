using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;

namespace Kea.Services;

/// <summary>
/// Reads the round account avatar Gmail or Calendar is showing, including the
/// letter image Google creates when the account has no photo.
/// </summary>
internal static class AccountAvatarReader
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    private const string FindScript = """
        (() => {
          const visible = (el) => {
            if (!el) return false;
            const r = el.getBoundingClientRect();
            return r.width >= 16 && r.height >= 16 && r.bottom > 0 && r.right > 0
              && Math.abs(r.width - r.height) <= 8;
          };
          const loaded = (img) => img && img.complete && img.naturalWidth >= 16 && visible(img);
          const bestSrc = (img) => {
            let best = img.currentSrc || img.src || '';
            let bestScore = 0;
            for (const part of (img.srcset || '').split(',')) {
              const bits = part.trim().split(/\s+/);
              if (!bits[0]) continue;
              const size = bits[1] || '1x';
              const score = size.endsWith('x') || size.endsWith('w') ? parseFloat(size) : 1;
              if (score >= bestScore) {
                best = bits[0];
                bestScore = score;
              }
            }
            return best;
          };
          const pack = (el, src) => {
            const r = el.getBoundingClientRect();
            return JSON.stringify({
              src: src || '',
              x: r.x,
              y: r.y,
              w: r.width,
              h: r.height,
              dpr: window.devicePixelRatio || 1
            });
          };
          const accountLabel = (el) => {
            const label = (el.getAttribute('aria-label') || '') + ' ' + (el.getAttribute('href') || '');
            return /google account|google-konto|signoutoptions|@/i.test(label)
              && !/help|support|hjælp/i.test(label);
          };
          const chip = [...document.querySelectorAll('img.gbii, img.gb_4')].find(loaded);
          if (chip) return pack(chip, bestSrc(chip));
          const accounts = [...document.querySelectorAll('a, button, div[role="button"]')].filter(accountLabel);
          for (const account of accounts) {
            const img = [...account.querySelectorAll('img')].find(loaded);
            if (img) return pack(img, bestSrc(img));
            if (account.querySelector('img')) continue;
            const box = account.getBoundingClientRect();
            if (box.width >= 16 && box.height >= 16 && box.width <= 64 && box.height <= 64
                && Math.abs(box.width - box.height) <= 8 && box.bottom > 0 && box.right > 0) {
              return pack(account, '');
            }
          }
          return '';
        })()
        """;

    public static string CachePath(Guid accountId) =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppIdentity.DataFolderName,
            "Avatars",
            accountId.ToString("D") + ".png");

    public static ImageSource? TryLoadCached(Guid accountId)
    {
        var path = CachePath(accountId);
        if (!File.Exists(path))
        {
            return null;
        }

        var image = TryLoadImage(path);
        return image is BitmapSource bitmap && !IsBlankAvatar(bitmap) ? image : null;
    }

    public static async Task<bool> TryCaptureAsync(CoreWebView2 core, Guid accountId)
    {
        ArgumentNullException.ThrowIfNull(core);

        AvatarHit? hit;
        try
        {
            var raw = await core.ExecuteScriptAsync(FindScript).ConfigureAwait(true);
            var json = JsonSerializer.Deserialize<string>(raw);
            hit = string.IsNullOrWhiteSpace(json)
                ? null
                : JsonSerializer.Deserialize<AvatarHit>(json, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });
        }
        catch (Exception)
        {
            return false;
        }

        if (hit is null || hit.W < 16 || hit.H < 16)
        {
            return false;
        }

        // Screenshot the avatar Gmail already drew. That is the photo, or the
        // letter image Google creates when the account has no photo.
        // A blank white capture is not an avatar: keep looking, and do not
        // overwrite a photo that is already cached.
        byte[]? bytes = await TryCaptureElementAsync(core, hit).ConfigureAwait(true);

        if (!IsUsableAvatar(bytes) && !string.IsNullOrWhiteSpace(hit.Src))
        {
            bytes = await TryDownloadAsync(core, hit.Src).ConfigureAwait(true);
        }

        var path = CachePath(accountId);
        if (!IsUsableAvatar(bytes))
        {
            // Keep a photo that is already on disk. A blank capture must never
            // replace it, and the header can keep showing that photo.
            return TryLoadCached(accountId) is not null;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var previous = File.Exists(path) ? await File.ReadAllBytesAsync(path).ConfigureAwait(true) : null;
        var temp = path + ".tmp";
        await File.WriteAllBytesAsync(temp, bytes!).ConfigureAwait(true);
        File.Copy(temp, path, overwrite: true);
        File.Delete(temp);
        if (TryLoadCached(accountId) is not null)
        {
            return true;
        }

        if (previous is not null)
        {
            await File.WriteAllBytesAsync(path, previous).ConfigureAwait(true);
            return TryLoadCached(accountId) is not null;
        }

        File.Delete(path);
        return false;
    }

    private static async Task<byte[]?> TryDownloadAsync(CoreWebView2 core, string src)
    {
        try
        {
            if (src.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
            {
                var comma = src.IndexOf(',');
                if (comma < 0)
                {
                    return null;
                }

                return Convert.FromBase64String(src[(comma + 1)..]);
            }

            if (src.StartsWith("//", StringComparison.Ordinal))
            {
                src = "https:" + src;
            }

            if (!Uri.TryCreate(src, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                return null;
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            var cookies = await core.CookieManager.GetCookiesAsync(uri.AbsoluteUri).ConfigureAwait(true);
            if (cookies.Count > 0)
            {
                request.Headers.TryAddWithoutValidation(
                    "Cookie",
                    string.Join("; ", cookies.Select(cookie => cookie.Name + "=" + cookie.Value)));
            }

            using var response = await Http.SendAsync(request).ConfigureAwait(true);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(true);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async Task<byte[]?> TryCaptureElementAsync(CoreWebView2 core, AvatarHit hit)
    {
        try
        {
            var scale = hit.Dpr >= 1 ? Math.Min(hit.Dpr, 2) : 1;
            var payload = JsonSerializer.Serialize(new
            {
                format = "png",
                clip = new
                {
                    x = Math.Max(0, hit.X),
                    y = Math.Max(0, hit.Y),
                    width = hit.W,
                    height = hit.H,
                    scale
                }
            });
            var raw = await core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", payload)
                .ConfigureAwait(true);
            using var document = JsonDocument.Parse(raw);
            if (!document.RootElement.TryGetProperty("data", out var data))
            {
                return null;
            }

            var base64 = data.GetString();
            return string.IsNullOrWhiteSpace(base64) ? null : Convert.FromBase64String(base64);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static ImageSource? TryLoadImage(string path)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image.PixelWidth > 0 ? image : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static ImageSource? TryLoadImage(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image.PixelWidth > 0 ? image : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool IsUsableAvatar(byte[]? bytes) =>
        bytes is { Length: >= 32 } &&
        LooksLikeImage(bytes) &&
        TryLoadImage(bytes) is BitmapSource bitmap &&
        bitmap.PixelWidth >= 16 &&
        bitmap.PixelHeight >= 16 &&
        !IsBlankAvatar(bitmap);

    private static bool IsBlankAvatar(BitmapSource bitmap)
    {
        try
        {
            var converted = bitmap.Format == PixelFormats.Bgra32
                ? bitmap
                : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            var width = converted.PixelWidth;
            var height = converted.PixelHeight;
            if (width <= 0 || height <= 0)
            {
                return true;
            }

            var stride = width * 4;
            var pixels = new byte[stride * height];
            converted.CopyPixels(pixels, stride, 0);

            var counted = 0;
            var nearWhite = 0;
            var transparent = 0;
            for (var i = 0; i < pixels.Length; i += 4)
            {
                var alpha = pixels[i + 3];
                counted++;
                if (alpha < 16)
                {
                    transparent++;
                    continue;
                }

                if (pixels[i] >= 245 && pixels[i + 1] >= 245 && pixels[i + 2] >= 245)
                {
                    nearWhite++;
                }
            }

            return counted == 0 || transparent + nearWhite >= counted * 0.97;
        }
        catch (Exception)
        {
            return true;
        }
    }

    private static bool LooksLikeImage(byte[] bytes)
    {
        if (bytes.Length >= 8 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
        {
            return true;
        }

        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            return true;
        }

        if (bytes.Length >= 6 &&
            bytes[0] == (byte)'G' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F')
        {
            return true;
        }

        if (bytes.Length >= 12 &&
            bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F' &&
            bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P')
        {
            return true;
        }

        var text = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 64));
        return text.Contains("<svg", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class AvatarHit
    {
        public string Src { get; set; } = "";
        public double X { get; set; }
        public double Y { get; set; }
        public double W { get; set; }
        public double H { get; set; }
        public double Dpr { get; set; } = 1;
    }
}
