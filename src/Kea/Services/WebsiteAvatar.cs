using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kea.Models;

namespace Kea.Services;

/// <summary>Fetches and caches website favicons, with an initial as a fallback.</summary>
internal sealed class WebsiteAvatar : IDisposable
{
    private const int Size = 128;
    private const int MaxIconBytes = 2 * 1024 * 1024;
    private const int MaxPageBytes = 1024 * 1024;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    private readonly string _directory;
    private readonly HttpClient _http;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<string, BitmapSource?> _icons = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ImageSource> _images = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task> _refreshes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _fetched = new(StringComparer.Ordinal);
    private bool _disposed;

    public WebsiteAvatar(string? directory = null, HttpMessageHandler? handler = null)
    {
        _directory = directory ?? Path.Combine(AppIdentity.DataDirectory, "Avatars");
        _http = new HttpClient(handler ?? new HttpClientHandler
        {
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All
        })
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Kea");
    }

    public event EventHandler? Changed;

    public ImageSource Get(Account account)
    {
        var key = account.Url ?? "";
        var icon = LoadCached(key);
        var imageKey = icon is null ? $"fallback:{key}:{account.Color}" : $"icon:{key}";
        if (_images.TryGetValue(imageKey, out var existing))
        {
            return existing;
        }

        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var context = visual.RenderOpen())
        {
            if (icon is not null)
            {
                context.DrawRectangle(Brushes.White, null, new Rect(0, 0, Size, Size));
                const double available = 88;
                var scale = Math.Min(available / icon.PixelWidth, available / icon.PixelHeight);
                var width = icon.PixelWidth * scale;
                var height = icon.PixelHeight * scale;
                context.DrawImage(icon, new Rect((Size - width) / 2, (Size - height) / 2, width, height));
            }
            else
            {
                var color = ThemeManager.ParseColor(account.Color);
                context.DrawRectangle(new SolidColorBrush(color), null, new Rect(0, 0, Size, Size));
                var text = new FormattedText(
                    InitialFor(account),
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                    68,
                    ThemeManager.ForegroundFor(color),
                    1.0);
                context.DrawText(text, new Point((Size - text.Width) / 2, (Size - text.Height) / 2));
            }
        }

        var bitmap = new RenderTargetBitmap(Size, Size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        _images[imageKey] = bitmap;
        return bitmap;
    }

    public Task RefreshAsync(Account account)
    {
        if (_disposed || !account.IsWebsite || !WebsiteUrl.TryNormalize(account.Url, out var url))
        {
            return Task.CompletedTask;
        }

        if (_refreshes.TryGetValue(url, out var existing))
        {
            return existing;
        }

        // Store the task before starting so a synchronous completion cannot
        // cause duplicate requests.
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _refreshes[url] = completion.Task;
        _ = RunRefreshAsync(url, completion);
        return completion.Task;
    }

    private async Task RunRefreshAsync(string url, TaskCompletionSource completion)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            var token = timeout.Token;
            var page = new Uri(url);
            var candidates = new List<string>();

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, page);
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(true);
                page = response.RequestMessage?.RequestUri ?? page;
                if (response.IsSuccessStatusCode)
                {
                    var bytes = await ReadLimitedAsync(response.Content, MaxPageBytes, allowTruncate: true, token).ConfigureAwait(true);
                    if (bytes is not null)
                    {
                        if (Decode(bytes) is BitmapSource directImage)
                        {
                            SaveFetched(url, directImage);
                            return;
                        }

                        candidates.AddRange(DiscoverIcons(DecodeHtml(bytes, response), page));
                    }
                }
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                // The conventional /favicon.ico address may still work.
            }

            var conventional = new Uri(page, "/favicon.ico").AbsoluteUri;
            if (!candidates.Contains(conventional, StringComparer.Ordinal))
            {
                candidates.Add(conventional);
            }

            var originalConventional = new Uri(new Uri(url), "/favicon.ico").AbsoluteUri;
            if (!candidates.Contains(originalConventional, StringComparer.Ordinal))
            {
                candidates.Add(originalConventional);
            }

            foreach (var candidate in candidates.Take(8))
            {
                if (token.IsCancellationRequested || _disposed)
                {
                    break;
                }

                try
                {
                    var bytes = await DownloadIconAsync(candidate, token).ConfigureAwait(true);
                    if (bytes is not null && Decode(bytes) is BitmapSource icon)
                    {
                        SaveFetched(url, icon);
                        return;
                    }
                }
                catch (Exception ex) when (IsExpected(ex))
                {
                    // Try the next icon declared by the website.
                }
            }
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            // Keep the cached favicon or the generated initial.
        }
        finally
        {
            completion.TrySetResult();
        }
    }

    /// <summary>
    /// Uses the browser's favicon when the direct fetch cannot read it,
    /// including SVG icons and websites that require sign-in.
    /// </summary>
    public async Task CaptureFromBrowserAsync(Account account, Microsoft.Web.WebView2.Core.CoreWebView2 core)
    {
        if (_disposed || !account.IsWebsite || account.Url is not string url)
        {
            return;
        }

        try
        {
            if (_refreshes.TryGetValue(url, out var refresh))
            {
                await refresh.ConfigureAwait(true);
            }

            if (_disposed || _fetched.Contains(url) || string.IsNullOrWhiteSpace(core.FaviconUri))
            {
                return;
            }

            var source = core.Source;
            var favicon = core.FaviconUri;
            if (!Uri.TryCreate(source, UriKind.Absolute, out var current) ||
                (current.Scheme != Uri.UriSchemeHttp && current.Scheme != Uri.UriSchemeHttps))
            {
                return;
            }

            using var stream = await core.GetFaviconAsync(
                Microsoft.Web.WebView2.Core.CoreWebView2FaviconImageFormat.Png).ConfigureAwait(true);
            if (_disposed || stream is null || _fetched.Contains(url) ||
                core.Source != source || core.FaviconUri != favicon)
            {
                return;
            }

            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer).ConfigureAwait(true);
            if (!_disposed && !_fetched.Contains(url) &&
                buffer.Length <= MaxIconBytes &&
                Decode(buffer.ToArray()) is BitmapSource icon)
            {
                SaveFetched(url, icon);
            }
        }
        catch (Exception)
        {
            // The browser may close or navigate while its favicon is being read.
        }
    }

    public bool HasFetched(Account account) =>
        account.Url is string url && _fetched.Contains(url);

    private void SaveFetched(string url, BitmapSource icon)
    {
        if (_disposed)
        {
            return;
        }

        _fetched.Add(url);
        _icons[url] = icon;
        _images.Remove($"icon:{url}");

        try
        {
            Directory.CreateDirectory(_directory);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(icon));
            var path = CachePath(url);
            var temp = path + ".tmp";
            using (var stream = File.Create(temp))
            {
                encoder.Save(stream);
            }

            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // The favicon can still be displayed for this session.
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private BitmapSource? LoadCached(string url)
    {
        if (_icons.TryGetValue(url, out var icon))
        {
            return icon;
        }

        BitmapSource? loaded = null;
        try
        {
            var path = CachePath(url);
            if (File.Exists(path) && new FileInfo(path).Length <= MaxIconBytes)
            {
                loaded = Decode(File.ReadAllBytes(path));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        _icons[url] = loaded;
        return loaded;
    }

    private string CachePath(string url) =>
        Path.Combine(
            _directory,
            "website-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url))).ToLowerInvariant() + ".png");

    private async Task<byte[]?> DownloadIconAsync(string address, CancellationToken token)
    {
        if (address.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
        {
            var comma = address.IndexOf(',');
            if (comma < 0 || address.Length > MaxIconBytes * 2)
            {
                return null;
            }

            var metadata = address[..comma];
            var data = address[(comma + 1)..];
            if (metadata.EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
            {
                return Convert.FromBase64String(Uri.UnescapeDataString(data));
            }

            return null;
        }

        if (!IsWebUri(address, out var uri))
        {
            return null;
        }

        using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(true);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        return await ReadLimitedAsync(response.Content, MaxIconBytes, allowTruncate: false, token).ConfigureAwait(true);
    }

    private static async Task<byte[]?> ReadLimitedAsync(
        HttpContent content,
        int limit,
        bool allowTruncate,
        CancellationToken token)
    {
        if (!allowTruncate && content.Headers.ContentLength > limit)
        {
            return null;
        }

        using var stream = await content.ReadAsStreamAsync(token).ConfigureAwait(true);
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, limit + 1 - (int)output.Length)), token).ConfigureAwait(true);
            if (count == 0)
            {
                break;
            }

            output.Write(buffer, 0, count);
            if (output.Length > limit)
            {
                if (!allowTruncate)
                {
                    return null;
                }

                output.SetLength(limit);
                break;
            }
        }

        return output.ToArray();
    }

    private static string DecodeHtml(byte[] bytes, HttpResponseMessage response)
    {
        var charset = response.Content.Headers.ContentType?.CharSet?.Trim('"', '\'');
        if (!string.IsNullOrWhiteSpace(charset))
        {
            try
            {
                return Encoding.GetEncoding(charset).GetString(bytes);
            }
            catch (ArgumentException)
            {
            }
        }

        return Encoding.UTF8.GetString(bytes);
    }

    internal static IReadOnlyList<string> DiscoverIcons(string html, Uri page)
    {
        var candidates = new List<(string Url, int Priority, int Order)>();
        try
        {
            html = Regex.Replace(html, @"<!--.*?-->", "", RegexOptions.Singleline, RegexTimeout);
            var tags = Regex.Matches(html, """<(?:link|base)\b(?:[^>"']|"[^"]*"|'[^']*')*>""", RegexOptions.IgnoreCase, RegexTimeout);
            var baseUri = page;
            var foundBase = false;
            var parsed = new List<(bool IsBase, Dictionary<string, string> Attributes)>();

            foreach (Match tag in tags)
            {
                var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (Match attribute in Regex.Matches(
                    tag.Value,
                    """([^\s=<>/"']+)\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s>]+))""",
                    RegexOptions.None,
                    RegexTimeout))
                {
                    var value = attribute.Groups[2].Success
                        ? attribute.Groups[2].Value
                        : attribute.Groups[3].Success ? attribute.Groups[3].Value : attribute.Groups[4].Value;
                    attributes.TryAdd(attribute.Groups[1].Value, WebUtility.HtmlDecode(value).Trim());
                }

                var isBase = Regex.IsMatch(tag.Value, @"^<base\b", RegexOptions.IgnoreCase, RegexTimeout);
                parsed.Add((isBase, attributes));
                if (isBase && !foundBase && attributes.TryGetValue("href", out var baseHref))
                {
                    foundBase = true;
                    if (Uri.TryCreate(page, baseHref, out var resolved) && IsWebUri(resolved.AbsoluteUri, out _))
                    {
                        baseUri = resolved;
                    }
                }
            }

            foreach (var (isBase, attributes) in parsed)
            {
                if (isBase ||
                    !attributes.TryGetValue("rel", out var rel) ||
                    !attributes.TryGetValue("href", out var href) ||
                    string.IsNullOrWhiteSpace(href))
                {
                    continue;
                }

                var relations = rel.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                var isIcon = relations.Contains("icon", StringComparer.OrdinalIgnoreCase);
                var isApple = relations.Any(value =>
                    value.Equals("apple-touch-icon", StringComparison.OrdinalIgnoreCase) ||
                    value.Equals("apple-touch-icon-precomposed", StringComparison.OrdinalIgnoreCase));
                if (!isIcon && !isApple)
                {
                    continue;
                }

                string address;
                if (href.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
                {
                    address = href;
                }
                else if (Uri.TryCreate(baseUri, href, out var resolved) && IsWebUri(resolved.AbsoluteUri, out _))
                {
                    address = resolved.AbsoluteUri;
                }
                else
                {
                    continue;
                }

                attributes.TryGetValue("type", out var type);
                var isSvg = string.Equals(type, "image/svg+xml", StringComparison.OrdinalIgnoreCase) ||
                            address.StartsWith("data:image/svg", StringComparison.OrdinalIgnoreCase) ||
                            (Uri.TryCreate(address, UriKind.Absolute, out var iconUri) &&
                             iconUri.AbsolutePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase));
                var priority = isSvg ? 3 : isIcon ? 0 : 1;
                candidates.Add((address, priority, candidates.Count));
            }
        }
        catch (RegexMatchTimeoutException)
        {
        }

        return candidates
            .OrderBy(candidate => candidate.Priority)
            .ThenBy(candidate => candidate.Order)
            .Select(candidate => candidate.Url)
            .Distinct(StringComparer.Ordinal)
            .Take(6)
            .ToList();
    }

    private static BitmapSource? Decode(byte[] bytes)
    {
        try
        {
            if (bytes.Length == 0)
            {
                return null;
            }

            using var stream = new MemoryStream(bytes, writable: false);
            var decoder = BitmapDecoder.Create(
                stream,
                BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);
            var frame = decoder.Frames
                .Where(item => item.PixelWidth > 0 && item.PixelHeight > 0 &&
                               (long)item.PixelWidth * item.PixelHeight <= 16_000_000)
                .OrderBy(item => Math.Max(item.PixelWidth, item.PixelHeight) < 32 ? 1 : 0)
                .ThenBy(item =>
                {
                    var dimension = Math.Max(item.PixelWidth, item.PixelHeight);
                    return dimension >= 32 ? dimension : -dimension;
                })
                .FirstOrDefault();
            if (frame is null)
            {
                return null;
            }

            BitmapSource source = frame;
            var largest = Math.Max(source.PixelWidth, source.PixelHeight);
            if (largest > Size)
            {
                var scale = Size / (double)largest;
                source = new TransformedBitmap(source, new ScaleTransform(scale, scale));
            }

            var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            var stride = converted.PixelWidth * 4;
            var pixels = new byte[stride * converted.PixelHeight];
            converted.CopyPixels(pixels, stride, 0);
            var visible = false;
            for (var i = 3; i < pixels.Length; i += 4)
            {
                if (pixels[i] > 0)
                {
                    visible = true;
                    break;
                }
            }

            if (!visible)
            {
                return null;
            }

            var result = BitmapSource.Create(
                converted.PixelWidth,
                converted.PixelHeight,
                96,
                96,
                PixelFormats.Bgra32,
                null,
                pixels,
                stride);
            result.Freeze();
            return result;
        }
        catch (Exception)
        {
            // Unsupported formats, such as SVG, can be captured from WebView2.
            return null;
        }
    }

    private static string InitialFor(Account account)
    {
        var name = account.AccountName;
        if (WebsiteUrl.TryNormalize(account.Url, out var url))
        {
            name = new Uri(url).Host;
            if (name.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
            {
                name = name[4..];
            }
        }

        var elements = StringInfo.GetTextElementEnumerator(name);
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            if (element.Any(char.IsLetterOrDigit))
            {
                return element.ToUpperInvariant();
            }
        }

        return "?";
    }

    private static bool IsWebUri(string address, out Uri uri) =>
        Uri.TryCreate(address, UriKind.Absolute, out uri!) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private static bool IsExpected(Exception ex) =>
        ex is HttpRequestException or IOException or OperationCanceledException or
            FormatException or ArgumentException or InvalidOperationException or
            NotSupportedException or UnauthorizedAccessException;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetime.Cancel();
        _http.Dispose();
        _lifetime.Dispose();
    }
}
