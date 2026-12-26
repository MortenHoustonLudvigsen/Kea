using System.Text.RegularExpressions;

namespace Kea.Services;

internal static class WebsiteUrl
{
    public static bool TryNormalize(string? input, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var text = input.Trim();
        if (text.Any(char.IsWhiteSpace) || text.Any(char.IsControl) || text.Contains('\\'))
        {
            return false;
        }

        if (text.StartsWith("//", StringComparison.Ordinal))
        {
            text = "https:" + text;
        }
        else if (!Regex.IsMatch(text, @"^https?://", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            // A bare host may include a port, such as localhost:3000.
            var bareHostWithPort = Regex.IsMatch(
                text,
                @"^(localhost|[^/:?#]+\.[^/:?#]+):\d+([/?#]|$)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!bareHostWithPort &&
                Regex.IsMatch(text, @"^[a-z][a-z0-9+.-]*:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                return false;
            }

            text = "https://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host) ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        if (!Regex.IsMatch(input.Trim(), @"^https?://", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) &&
            uri.HostNameType == UriHostNameType.Dns &&
            !uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) &&
            !uri.Host.TrimEnd('.').Contains('.'))
        {
            return false;
        }

        normalized = uri.AbsoluteUri;
        return true;
    }

    public static string NameFor(string url)
    {
        var uri = new Uri(url);
        var host = uri.Host;
        if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
        {
            host = host[4..];
        }

        var name = uri.IsDefaultPort ? host : $"{host}:{uri.Port}";
        var suffix = uri.PathAndQuery + uri.Fragment;
        return suffix == "/" ? name : name + suffix;
    }
}
