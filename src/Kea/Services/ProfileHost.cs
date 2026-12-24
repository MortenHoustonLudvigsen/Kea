using System.IO;
using Kea.Models;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Kea.Services;

/// <summary>
/// Creates isolated WebView2 environments, one user-data folder per account.
/// Mail and Calendar for the same account share that profile.
/// </summary>
public sealed class ProfileHost : IDisposable
{
    public const string GmailUrl = "https://mail.google.com/";
    public const string CalendarUrl = "https://calendar.google.com/";

    private readonly Dictionary<Guid, CoreWebView2Environment> _environments = [];
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;

    public ProfileHost(string? profilesRoot = null)
    {
        ProfilesRoot = profilesRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppIdentity.DataFolderName,
            "Profiles");
        AreBrowserExtensionsEnabled = true;
    }

    /// <summary>
    /// Must be true before the first environment is created so unpacked
    /// Chromium extensions can load into each account profile.
    /// </summary>
    public bool AreBrowserExtensionsEnabled { get; set; }

    public string ProfilesRoot { get; }

    public string GetUserDataFolder(Guid accountId) =>
        Path.Combine(ProfilesRoot, accountId.ToString("D"));

    public CoreWebView2Environment? TryGetEnvironment(Guid accountId) =>
        _environments.TryGetValue(accountId, out var environment) ? environment : null;

    public async Task<CoreWebView2Environment> GetOrCreateEnvironmentAsync(
        Guid accountId,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_environments.TryGetValue(accountId, out var existing))
        {
            return existing;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            if (_environments.TryGetValue(accountId, out existing))
            {
                return existing;
            }

            var userDataFolder = GetUserDataFolder(accountId);
            Directory.CreateDirectory(userDataFolder);

            var options = CreateEnvironmentOptions();
            var environment = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: userDataFolder,
                options: options).ConfigureAwait(true);

            _environments[accountId] = environment;
            return environment;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Ensures the WPF WebView2 control is initialized against the account profile.
    /// Does not override the default Edge user agent.
    /// </summary>
    public async Task InitializeWebViewAsync(
        WebView2 webView,
        Guid accountId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(webView);

        var environment = await GetOrCreateEnvironmentAsync(accountId, cancellationToken).ConfigureAwait(true);
        await webView.EnsureCoreWebView2Async(environment).ConfigureAwait(true);

        if (webView.CoreWebView2 is null)
        {
            throw new InvalidOperationException("WebView2 failed to initialize.");
        }

        webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
        webView.CoreWebView2.Settings.AreDevToolsEnabled = true;
        webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
        webView.CoreWebView2.Settings.IsWebMessageEnabled = true;
    }

    public static void NavigateToWorkspace(WebView2 webView, WorkspaceKind workspace)
    {
        ArgumentNullException.ThrowIfNull(webView);
        if (webView.CoreWebView2 is null)
        {
            throw new InvalidOperationException("WebView2 is not initialized.");
        }

        webView.CoreWebView2.Navigate(workspace == WorkspaceKind.Calendar ? CalendarUrl : GmailUrl);
    }

    public static void NavigateToGmail(WebView2 webView) =>
        NavigateToWorkspace(webView, WorkspaceKind.Mail);

    public static void NavigateToCalendar(WebView2 webView) =>
        NavigateToWorkspace(webView, WorkspaceKind.Calendar);

    public CoreWebView2EnvironmentOptions CreateEnvironmentOptions()
    {
        return new CoreWebView2EnvironmentOptions
        {
            AreBrowserExtensionsEnabled = AreBrowserExtensionsEnabled
        };
    }

    public void ForgetEnvironment(Guid accountId)
    {
        _environments.Remove(accountId);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _environments.Clear();
        _gate.Dispose();
    }
}
