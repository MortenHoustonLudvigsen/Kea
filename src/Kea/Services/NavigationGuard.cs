using System.Diagnostics;
using Microsoft.Web.WebView2.Core;

namespace Kea.Services;

/// <summary>
/// Keeps Gmail and Google sign-in hops inside the account WebView.
/// Other http/https links open in the default browser.
/// </summary>
public sealed class NavigationGuard
{
    private static readonly string[] AllowedHostSuffixes =
    [
        "mail.google.com",
        "accounts.google.com",
        "google.com",
        "googleusercontent.com",
        "gstatic.com",
        "googleapis.com",
        "accounts.youtube.com"
    ];

    public void Attach(CoreWebView2 core)
    {
        ArgumentNullException.ThrowIfNull(core);

        core.NavigationStarting -= OnNavigationStarting;
        core.NewWindowRequested -= OnNewWindowRequested;
        core.NavigationStarting += OnNavigationStarting;
        core.NewWindowRequested += OnNewWindowRequested;
    }

    public void Detach(CoreWebView2 core)
    {
        ArgumentNullException.ThrowIfNull(core);
        core.NavigationStarting -= OnNavigationStarting;
        core.NewWindowRequested -= OnNewWindowRequested;
    }

    public static bool IsAllowedInApp(string? uriString)
    {
        if (string.IsNullOrWhiteSpace(uriString))
        {
            return true;
        }

        if (!Uri.TryCreate(uriString, UriKind.Absolute, out var uri))
        {
            return uriString.StartsWith("about:", StringComparison.OrdinalIgnoreCase);
        }

        return IsAllowedInApp(uri);
    }

    public static bool IsAllowedInApp(Uri uri)
    {
        if (uri.Scheme.Equals("about", StringComparison.OrdinalIgnoreCase) ||
            uri.Scheme.Equals("blob", StringComparison.OrdinalIgnoreCase) ||
            uri.Scheme.Equals("data", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var host = uri.Host;
        foreach (var suffix in AllowedHostSuffixes)
        {
            if (host.Equals(suffix, StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static void OpenExternal(string? uriString)
    {
        if (string.IsNullOrWhiteSpace(uriString) ||
            !Uri.TryCreate(uriString, UriKind.Absolute, out var uri))
        {
            return;
        }

        if (!uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = uri.AbsoluteUri,
                UseShellExecute = true
            });
        }
        catch (Exception)
        {
            // The default browser may be unavailable; ignore and keep Kea running.
        }
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (IsAllowedInApp(e.Uri))
        {
            return;
        }

        e.Cancel = true;
        OpenExternal(e.Uri);
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;

        if (IsAllowedInApp(e.Uri))
        {
            if (sender is CoreWebView2 core && !string.IsNullOrWhiteSpace(e.Uri) &&
                !e.Uri.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
            {
                core.Navigate(e.Uri);
            }

            return;
        }

        OpenExternal(e.Uri);
    }
}
