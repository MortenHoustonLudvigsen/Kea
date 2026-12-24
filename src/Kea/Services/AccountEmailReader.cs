using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;

namespace Kea.Services;

internal static class AccountEmailReader
{
    private static readonly Regex EmailPattern = new(
        @"[A-Z0-9._%+\-]+@[A-Z0-9.\-]+\.[A-Z]{2,}",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private const string Script = """
        (() => {
          const pattern = /[A-Z0-9._%+\-]+@[A-Z0-9.\-]+\.[A-Z]{2,}/i;
          const take = (value) => {
            if (!value) return '';
            const match = String(value).match(pattern);
            return match ? match[0] : '';
          };
          const fromTitle = take(document.title);
          if (fromTitle) return fromTitle;
          const nodes = document.querySelectorAll('[aria-label], [data-email], [email], a[href*="SignOutOptions"], img[aria-label]');
          for (const node of nodes) {
            const found = take(node.getAttribute('aria-label'))
              || take(node.getAttribute('data-email'))
              || take(node.getAttribute('email'))
              || take(node.getAttribute('title'));
            if (found) return found;
          }
          return take(document.body ? document.body.innerText : '');
        })()
        """;

    public static async Task<string?> TryReadAsync(CoreWebView2 core)
    {
        ArgumentNullException.ThrowIfNull(core);

        var fromTitle = FindEmail(core.DocumentTitle);
        if (fromTitle is not null)
        {
            return fromTitle;
        }

        try
        {
            var raw = await core.ExecuteScriptAsync(Script).ConfigureAwait(true);
            var text = JsonSerializer.Deserialize<string>(raw);
            return FindEmail(text);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static string? FindEmail(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var match = EmailPattern.Match(text);
        return match.Success ? match.Value : null;
    }
}
