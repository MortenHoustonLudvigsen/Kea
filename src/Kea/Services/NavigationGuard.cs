using System.Collections.Concurrent;
using System.Diagnostics;
using Kea.Models;
using Microsoft.Web.WebView2.Core;

namespace Kea.Services;

/// <summary>
/// Keeps Gmail, Google Calendar, and Google sign-in hops inside the account WebView.
/// Teams meeting links open in the Microsoft Teams app when that app is installed.
/// Other http/https links, including Docs, Drive, Chat, and Meet, open in the default browser.
/// </summary>
public sealed class NavigationGuard
{
    private static readonly string[] AllowedExactHosts =
    [
        "mail.google.com",
        "calendar.google.com",
        "accounts.google.com",
        "accounts.youtube.com",
        "myaccount.google.com",
        "apis.google.com",
        "ogs.google.com",
        "consent.google.com",
        "signin.google.com",
        "gds.google.com",
        "www.google.com",
        "google.com",
        "recaptcha.google.com",
        "www.recaptcha.net",
        "recaptcha.net"
    ];

    private static readonly string[] AllowedHostSuffixes =
    [
        "googleusercontent.com",
        "gstatic.com",
        "googleapis.com",
        "google.com"
    ];

    private static readonly string[] ExternalGoogleAppHosts =
    [
        "docs.google.com",
        "drive.google.com",
        "sheets.google.com",
        "slides.google.com",
        "forms.google.com",
        "chat.google.com",
        "meet.google.com",
        "mail.google.com",
        "calendar.google.com",
        "keep.google.com",
        "contacts.google.com",
        "photos.google.com",
        "maps.google.com",
        "news.google.com",
        "play.google.com",
        "admin.google.com",
        "groups.google.com",
        "sites.google.com",
        "classroom.google.com",
        "voice.google.com",
        "pay.google.com",
        "store.google.com",
        "gemini.google.com",
        "notebooklm.google.com",
        "vids.google.com",
        "blog.google",
        "developers.google.com",
        "cloud.google.com",
        "console.cloud.google.com",
        "workspace.google.com",
        "support.google.com",
        "policies.google.com",
        "safety.google",
        "families.google.com"
    ];

    private readonly ConcurrentDictionary<CoreWebView2, PendingExternalNavigation> _pendingExternal = new();
    private readonly ConcurrentDictionary<CoreWebView2, byte> _downloadCores = new();
    private readonly ConcurrentDictionary<CoreWebView2, byte> _websiteCores = new();

    public event EventHandler<WorkspaceNavigationEventArgs>? WorkspaceSwitchRequested;

    public event EventHandler<PopupRequestedEventArgs>? PopupRequested;

    public event EventHandler<ExternalNavigationEventArgs>? ExternalNavigationRequested;

    public event EventHandler<ExternalNavigationEventArgs>? LaunchLinkRequested;

    public void Attach(CoreWebView2 core, bool isWebsite = false)
    {
        ArgumentNullException.ThrowIfNull(core);

        if (isWebsite)
        {
            _websiteCores[core] = 0;
        }
        else
        {
            _websiteCores.TryRemove(core, out _);
        }

        core.NavigationStarting -= OnNavigationStarting;
        core.NewWindowRequested -= OnNewWindowRequested;
        core.NavigationCompleted -= OnNavigationCompleted;
        core.NavigationStarting += OnNavigationStarting;
        core.NewWindowRequested += OnNewWindowRequested;
        core.NavigationCompleted += OnNavigationCompleted;
    }

    public void Detach(CoreWebView2 core)
    {
        ArgumentNullException.ThrowIfNull(core);
        try
        {
            core.NavigationStarting -= OnNavigationStarting;
            core.NewWindowRequested -= OnNewWindowRequested;
            core.NavigationCompleted -= OnNavigationCompleted;
        }
        catch (Exception)
        {
            // The popup WebView can already be disposed when its window closes.
        }

        _pendingExternal.TryRemove(core, out _);
        _downloadCores.TryRemove(core, out _);
        _websiteCores.TryRemove(core, out _);
    }

    public bool IsWebsite(CoreWebView2 core) => _websiteCores.ContainsKey(core);

    public static bool IsAllowedInWebsite(string? uriString)
    {
        if (IsBlankNavigationUri(uriString))
        {
            return true;
        }

        return Uri.TryCreate(uriString, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp ||
                uri.Scheme == Uri.UriSchemeHttps ||
                uri.Scheme == "blob" ||
                uri.Scheme == "data");
    }

    public void NoteDownloadStarting(CoreWebView2 core)
    {
        ArgumentNullException.ThrowIfNull(core);
        _downloadCores[core] = 0;
        if (_pendingExternal.TryRemove(core, out var pending))
        {
            RestoreAllowedSource(core, pending.PreviousSource);
        }
    }

    public void NoteDownloadFinished(CoreWebView2 core)
    {
        ArgumentNullException.ThrowIfNull(core);
        _downloadCores.TryRemove(core, out _);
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

    /// <summary>
    /// New windows stay in Kea only for Gmail, Calendar, Google sign-in, and
    /// blank hops that may still become one of those. A Google /url redirect
    /// is judged by its destination, so a wrapped mail link does not open a
    /// Kea window.
    /// </summary>
    public static bool ShouldOpenInKeaWindow(string? uriString)
    {
        if (IsBlankNavigationUri(uriString))
        {
            return true;
        }

        return IsAllowedInApp(ResolveNavigationUri(uriString));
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
        if (IsGoogleSignInHost(host) || IsMailOrCalendarHost(host))
        {
            return true;
        }

        foreach (var exact in AllowedExactHosts)
        {
            if (host.Equals(exact, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        foreach (var suffix in AllowedHostSuffixes)
        {
            if (host.Equals(suffix, StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase))
            {
                return suffix.Equals("google.com", StringComparison.OrdinalIgnoreCase)
                    ? IsAllowedGoogleDotComHost(host)
                    : true;
            }
        }

        return false;
    }

    public static WorkspaceKind? WorkspaceForUri(string? uriString)
    {
        if (string.IsNullOrWhiteSpace(uriString) ||
            !Uri.TryCreate(uriString, UriKind.Absolute, out var uri))
        {
            return null;
        }

        return WorkspaceForUri(uri);
    }

    public static WorkspaceKind? WorkspaceForUri(Uri uri)
    {
        if (IsMailHost(uri.Host))
        {
            return WorkspaceKind.Mail;
        }

        if (IsCalendarHost(uri.Host))
        {
            return WorkspaceKind.Calendar;
        }

        return null;
    }

    public static bool IsGoogleNotificationOrigin(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin) ||
            !Uri.TryCreate(origin, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return WorkspaceForUri(uri) is not null || IsGoogleSignInHost(uri.Host);
    }

    public static void OpenExternal(string? uriString)
    {
        if (string.IsNullOrWhiteSpace(uriString) ||
            !Uri.TryCreate(uriString, UriKind.Absolute, out var uri))
        {
            return;
        }

        if (TryGetTeamsMeetingUri(uri, out var meetingUri) && TryOpenTeamsMeeting(meetingUri))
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

    internal static bool IsTeamsMeetingLink(string? uriString) =>
        Uri.TryCreate(uriString, UriKind.Absolute, out var uri) && TryGetTeamsMeetingUri(uri, out _);

    internal static bool IsTeamsMeetingLink(Uri uri) =>
        TryGetTeamsMeetingUri(uri, out _);

    private static bool TryGetTeamsMeetingUri(Uri uri, out Uri meetingUri)
    {
        if (TryUnwrapGoogleRedirect(uri, out var redirected) &&
            IsDirectTeamsMeetingLink(redirected))
        {
            meetingUri = redirected;
            return true;
        }

        if (IsDirectTeamsMeetingLink(uri))
        {
            meetingUri = uri;
            return true;
        }

        meetingUri = uri;
        return false;
    }

    private static bool TryUnwrapGoogleRedirect(Uri uri, out Uri redirected)
    {
        redirected = uri;
        if (!uri.Host.Equals("google.com", StringComparison.OrdinalIgnoreCase) &&
            !uri.Host.Equals("www.google.com", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!uri.AbsolutePath.Equals("/url", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var query = uri.Query.TrimStart('?');
        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            if (pair.Length != 2)
            {
                continue;
            }

            if (!pair[0].Equals("q", StringComparison.OrdinalIgnoreCase) &&
                !pair[0].Equals("url", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var target = Uri.UnescapeDataString(pair[1].Replace('+', ' '));
            if (Uri.TryCreate(target, UriKind.Absolute, out var parsed))
            {
                redirected = parsed;
                return true;
            }
        }

        return false;
    }

    private static bool IsDirectTeamsMeetingLink(Uri uri)
    {
        if (uri.Scheme.Equals("msteams", StringComparison.OrdinalIgnoreCase) ||
            uri.Scheme.Equals("ms-teams", StringComparison.OrdinalIgnoreCase))
        {
            return IsTeamsMeetingPath(uri.AbsolutePath) || IsTeamsMeetingPath(uri.PathAndQuery);
        }

        if (!uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!IsTeamsHost(uri.Host))
        {
            return false;
        }

        if (IsTeamsMeetingPath(uri.AbsolutePath))
        {
            return true;
        }

        // Launcher pages carry the meeting path in the url query value.
        var query = uri.Query;
        return query.Contains("meetup-join", StringComparison.OrdinalIgnoreCase) ||
               query.Contains("/meet/", StringComparison.OrdinalIgnoreCase) ||
               query.Contains("%2Fmeet%2F", StringComparison.OrdinalIgnoreCase) ||
               query.Contains("meetingjoin", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryOpenTeamsMeeting(Uri uri)
    {
        if (!IsDirectTeamsMeetingLink(uri) || !IsTeamsProtocolRegistered())
        {
            return false;
        }

        var launchUri = ToTeamsAppUri(uri);
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = launchUri,
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string ToTeamsAppUri(Uri uri)
    {
        if (uri.Scheme.Equals("msteams", StringComparison.OrdinalIgnoreCase) ||
            uri.Scheme.Equals("ms-teams", StringComparison.OrdinalIgnoreCase))
        {
            return uri.AbsoluteUri;
        }

        return "msteams:" + uri.PathAndQuery;
    }

    private static bool IsTeamsProtocolRegistered()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"msteams\shell\open\command");
            return key?.GetValue(null) is string command && command.Length > 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool IsTeamsHost(string host) =>
        host.Equals("teams.microsoft.com", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".teams.microsoft.com", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("teams.live.com", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".teams.live.com", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("teams.microsoft.us", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".teams.microsoft.us", StringComparison.OrdinalIgnoreCase);

    private static bool IsTeamsMeetingPath(string path) =>
        path.Contains("/l/meetup-join", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("/meet/", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("/l/meeting", StringComparison.OrdinalIgnoreCase);

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (sender is CoreWebView2 website && IsWebsite(website))
        {
            if (TryRequestLaunchLink(sender, e.Uri))
            {
                e.Cancel = true;
                return;
            }

            // User-chosen websites may redirect to other domains, including
            // sign-in providers. Keep those web pages in the same account.
            if (!IsAllowedInWebsite(e.Uri))
            {
                e.Cancel = true;
                if (IsTeamsMeetingLink(e.Uri))
                {
                    OpenExternal(e.Uri);
                }
            }

            return;
        }

        if (TryRequestWorkspaceSwitch(sender, e.Uri))
        {
            e.Cancel = true;
            return;
        }

        if (TryRequestLaunchLink(sender, e.Uri))
        {
            e.Cancel = true;
            return;
        }

        if (IsTeamsMeetingLink(e.Uri))
        {
            e.Cancel = true;
            if (sender is CoreWebView2 meetingCore && ExternalNavigationRequested is not null)
            {
                ExternalNavigationRequested.Invoke(
                    this,
                    new ExternalNavigationEventArgs(meetingCore, e.Uri));
            }
            else
            {
                OpenExternal(e.Uri);
            }

            return;
        }

        if (IsAllowedInApp(e.Uri))
        {
            if (sender is CoreWebView2 allowedCore)
            {
                _pendingExternal.TryRemove(allowedCore, out _);
            }

            return;
        }

        // Keep the navigation in WebView2 long enough for DownloadStarting.
        // A real page is handed to the default browser after it loads.
        if (sender is CoreWebView2 core)
        {
            _pendingExternal[core] = new PendingExternalNavigation(core.Source, e.Uri);
            return;
        }

        e.Cancel = true;
        OpenExternal(e.Uri);
    }

    private async void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        var deferral = e.GetDeferral();
        try
        {
            if (sender is CoreWebView2 website && IsWebsite(website))
            {
                e.Handled = true;
                if (TryRequestLaunchLink(sender, e.Uri))
                {
                    return;
                }

                if (IsAllowedInWebsite(e.Uri))
                {
                    var websitePopup = await RequestPopupAsync(website, e).ConfigureAwait(true);
                    if (websitePopup is not null)
                    {
                        e.NewWindow = websitePopup;
                    }
                    else if (!IsBlankNavigationUri(e.Uri))
                    {
                        website.Navigate(e.Uri);
                    }
                }
                else if (IsTeamsMeetingLink(e.Uri))
                {
                    OpenExternal(e.Uri);
                }

                return;
            }

            // New-tab Gmail, Calendar, and Google sign-in links stay in a new
            // Kea window on the same account profile. A same-tab Calendar hop
            // from Gmail opens Calendar in that new Kea window. Other http(s)
            // links, including Gmail message links, cancel the popup and open
            // only in the default browser.
            if (IsTeamsMeetingLink(e.Uri))
            {
                e.Handled = true;
                OpenExternal(e.Uri);
                return;
            }

            if (TryRequestLaunchLink(sender, e.Uri))
            {
                e.Handled = true;
                return;
            }

            if (sender is CoreWebView2 opener && ShouldOpenInKeaWindow(e.Uri))
            {
                var popup = await RequestPopupAsync(opener, e).ConfigureAwait(true);
                if (popup is not null)
                {
                    e.NewWindow = popup;
                    e.Handled = true;
                    return;
                }

                if (!string.IsNullOrWhiteSpace(e.Uri) &&
                    !e.Uri.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase) &&
                    IsAllowedInApp(ResolveNavigationUri(e.Uri)))
                {
                    opener.Navigate(e.Uri);
                }

                e.Handled = true;
                return;
            }

            e.Handled = true;
            OpenExternal(e.Uri);
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async Task<CoreWebView2?> RequestPopupAsync(
        CoreWebView2 opener,
        CoreWebView2NewWindowRequestedEventArgs args)
    {
        if (PopupRequested is null)
        {
            return null;
        }

        var request = new PopupRequestedEventArgs(opener, args);
        PopupRequested.Invoke(this, request);
        return await request.PopupTask.ConfigureAwait(true);
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (sender is not CoreWebView2 core ||
            !_pendingExternal.TryGetValue(core, out var pending))
        {
            return;
        }

        if (_downloadCores.ContainsKey(core))
        {
            _pendingExternal.TryRemove(core, out _);
            RestoreAllowedSource(core, pending.PreviousSource);
            return;
        }

        if (!e.IsSuccess)
        {
            _ = ResolveFailedExternalAsync(core);
            return;
        }

        if (IsAllowedInApp(core.Source))
        {
            _pendingExternal.TryRemove(core, out _);
            return;
        }

        _ = ConfirmExternalPageAsync(core, pending);
    }

    private async Task ConfirmExternalPageAsync(CoreWebView2 core, PendingExternalNavigation pending)
    {
        await Task.Delay(400).ConfigureAwait(true);
        if (_downloadCores.ContainsKey(core) ||
            !_pendingExternal.TryRemove(core, out _))
        {
            return;
        }

        if (IsAllowedInApp(core.Source))
        {
            return;
        }

        RestoreAllowedSource(core, pending.PreviousSource);
        ExternalNavigationRequested?.Invoke(
            this,
            new ExternalNavigationEventArgs(core, pending.TargetUri ?? core.Source));
    }

    private async Task ResolveFailedExternalAsync(CoreWebView2 core)
    {
        await Task.Delay(1500).ConfigureAwait(true);
        if (_downloadCores.ContainsKey(core) ||
            !_pendingExternal.TryRemove(core, out var pending))
        {
            return;
        }

        RestoreAllowedSource(core, pending.PreviousSource);
    }

    private static void RestoreAllowedSource(CoreWebView2 core, string? previousSource)
    {
        if (string.IsNullOrWhiteSpace(previousSource) ||
            previousSource.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
            !IsAllowedInApp(previousSource) ||
            string.Equals(core.Source, previousSource, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            core.Navigate(previousSource);
        }
        catch (Exception)
        {
        }
    }

    private static bool IsBlankNavigationUri(string? uriString) =>
        string.IsNullOrWhiteSpace(uriString) ||
        uriString.StartsWith("about:", StringComparison.OrdinalIgnoreCase);

    private static string? ResolveNavigationUri(string? uriString)
    {
        if (string.IsNullOrWhiteSpace(uriString) ||
            !Uri.TryCreate(uriString, UriKind.Absolute, out var uri))
        {
            return uriString;
        }

        return TryUnwrapGoogleRedirect(uri, out var redirected)
            ? redirected.AbsoluteUri
            : uriString;
    }

    private bool TryRequestLaunchLink(object? sender, string? uriString)
    {
        if (sender is not CoreWebView2 core ||
            (!LaunchRequest.IsMailto(uriString) && !LaunchRequest.IsCalendarLink(uriString)))
        {
            return false;
        }

        LaunchLinkRequested?.Invoke(this, new ExternalNavigationEventArgs(core, uriString));
        return true;
    }

    private bool TryRequestWorkspaceSwitch(object? sender, string? uriString)
    {
        if (sender is not CoreWebView2 core)
        {
            return false;
        }

        var target = WorkspaceForUri(uriString);
        if (target is null)
        {
            return false;
        }

        var current = WorkspaceForUri(core.Source);
        if (current is null || current == target)
        {
            return false;
        }

        WorkspaceSwitchRequested?.Invoke(
            this,
            new WorkspaceNavigationEventArgs(core, target.Value, uriString));
        return true;
    }

    private static bool IsMailOrCalendarHost(string host) =>
        IsMailHost(host) || IsCalendarHost(host);

    private static bool IsMailHost(string host) =>
        host.Equals("mail.google.com", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".mail.google.com", StringComparison.OrdinalIgnoreCase);

    private static bool IsCalendarHost(string host) =>
        host.Equals("calendar.google.com", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".calendar.google.com", StringComparison.OrdinalIgnoreCase);

    private static bool IsGoogleSignInHost(string host)
    {
        if (host.Equals("accounts.youtube.com", StringComparison.OrdinalIgnoreCase) ||
            host.Equals("accounts.google.com", StringComparison.OrdinalIgnoreCase) ||
            host.Equals("myaccount.google.com", StringComparison.OrdinalIgnoreCase) ||
            host.Equals("consent.google.com", StringComparison.OrdinalIgnoreCase) ||
            host.Equals("signin.google.com", StringComparison.OrdinalIgnoreCase) ||
            host.Equals("gds.google.com", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IsAccountsGoogleCountryHost(host);
    }

    private static bool IsAccountsGoogleCountryHost(string host)
    {
        const string prefix = "accounts.google.";
        if (!host.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var rest = host[prefix.Length..];
        if (rest.Equals("com", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var parts = rest.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 1)
        {
            return parts[0].Length is >= 2 and <= 3;
        }

        return parts.Length == 2 &&
               parts[0].Length is >= 2 and <= 3 &&
               parts[1].Length is >= 2 and <= 3;
    }

    private static bool IsAllowedGoogleDotComHost(string host)
    {
        if (IsMailOrCalendarHost(host) || IsGoogleSignInHost(host))
        {
            return true;
        }

        foreach (var blocked in ExternalGoogleAppHosts)
        {
            if (host.Equals(blocked, StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith("." + blocked, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        // Keep remaining Google first-party hops used by sign-in, captcha, and
        // session setup in-app, while product hosts above stay external.
        return host.Equals("google.com", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".google.com", StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class WorkspaceNavigationEventArgs : EventArgs
{
    public WorkspaceNavigationEventArgs(CoreWebView2 core, WorkspaceKind workspace, string? uri)
    {
        Core = core;
        Workspace = workspace;
        Uri = uri;
    }

    public CoreWebView2 Core { get; }

    public WorkspaceKind Workspace { get; }

    public string? Uri { get; }
}

public sealed class ExternalNavigationEventArgs(CoreWebView2 core, string? uri) : EventArgs
{
    public CoreWebView2 Core { get; } = core;

    public string? Uri { get; } = uri;
}

public sealed class PendingExternalNavigation(string? previousSource, string? targetUri)
{
    public string? PreviousSource { get; } = previousSource;

    public string? TargetUri { get; } = targetUri;
}

public sealed class PopupRequestedEventArgs : EventArgs
{
    private readonly TaskCompletionSource<CoreWebView2?> _completion = new();

    public PopupRequestedEventArgs(CoreWebView2 opener, CoreWebView2NewWindowRequestedEventArgs request)
    {
        Opener = opener;
        Request = request;
    }

    public CoreWebView2 Opener { get; }

    public CoreWebView2NewWindowRequestedEventArgs Request { get; }

    public Task<CoreWebView2?> PopupTask => _completion.Task;

    public void SetPopup(CoreWebView2? popup) => _completion.TrySetResult(popup);
}
