using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Kea.Models;
using Kea.Services;
using Microsoft.Web.WebView2.Wpf;
using DrawingIcon = System.Drawing.SystemIcons;
using WinForms = System.Windows.Forms;

namespace Kea;

public partial class MainWindow : Window
{
    private readonly Dictionary<Guid, WebView2> _webViews = [];
    private readonly NavigationGuard _navigationGuard = new();
    private readonly NotificationBridge _notificationBridge = new();
    private readonly MarkdownComposer _markdownComposer = new();
    private readonly ExtensionLoader _extensionLoader = new();
    private readonly WinForms.NotifyIcon _trayIcon;
    private bool _exitRequested;
    private bool _suppressSelection;
    private Guid? _visibleAccountId;

    public MainWindow()
        : this(new AccountStore(), new ProfileHost())
    {
    }

    public MainWindow(AccountStore accountStore, ProfileHost profileHost)
    {
        AccountStore = accountStore ?? throw new ArgumentNullException(nameof(accountStore));
        ProfileHost = profileHost ?? throw new ArgumentNullException(nameof(profileHost));

        InitializeComponent();

        _trayIcon = CreateTrayIcon();
        AccountStore.Changed += OnAccountStoreChanged;
        Loaded += OnLoaded;
    }

    /// <summary>Persistent account list used by the rail and later phases.</summary>
    public AccountStore AccountStore { get; }

    /// <summary>Creates isolated WebView2 environments per account.</summary>
    public ProfileHost ProfileHost { get; }

    public NavigationGuard NavigationGuard => _navigationGuard;

    public NotificationBridge NotificationBridge => _notificationBridge;

    public MarkdownComposer MarkdownComposer => _markdownComposer;

    public ExtensionLoader ExtensionLoader => _extensionLoader;

    /// <summary>The WebView currently shown for the selected account, if initialized.</summary>
    public WebView2? ActiveWebView =>
        _visibleAccountId is Guid id && _webViews.TryGetValue(id, out var webView)
            ? webView
            : null;

    public async Task ShowAccountAsync(Guid accountId)
    {
        var account = AccountStore.Accounts.FirstOrDefault(item => item.Id == accountId);
        if (account is null)
        {
            return;
        }

        if (AccountStore.SelectedAccountId != accountId)
        {
            AccountStore.Select(accountId);
        }

        await EnsureVisibleAccountAsync(account).ConfigureAwait(true);
        RefreshAccountList();
    }

    public void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public void RequestExit()
    {
        _exitRequested = true;
        _trayIcon.Visible = false;
        Close();
        Application.Current.Shutdown();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_exitRequested)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        AccountStore.Changed -= OnAccountStoreChanged;
        DisposeWebViews();
        ProfileHost.Dispose();
        _trayIcon.Dispose();
        base.OnClosed(e);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        AccountStore.Load();
        RefreshAccountList();

        if (AccountStore.SelectedAccount is Account selected)
        {
            await EnsureVisibleAccountAsync(selected).ConfigureAwait(true);
        }
    }

    private void OnAccountStoreChanged(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(RefreshAccountList);
    }

    private void RefreshAccountList()
    {
        _suppressSelection = true;
        try
        {
            AccountList.ItemsSource = null;
            AccountList.ItemsSource = AccountStore.Accounts;
            AccountList.SelectedItem = AccountStore.SelectedAccount;
        }
        finally
        {
            _suppressSelection = false;
        }
    }

    private async void OnAccountSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection || AccountList.SelectedItem is not Account account)
        {
            return;
        }

        if (AccountStore.SelectedAccountId != account.Id)
        {
            AccountStore.Select(account.Id);
        }

        await EnsureVisibleAccountAsync(account).ConfigureAwait(true);
    }

    private async void OnAddAccountClick(object sender, RoutedEventArgs e)
    {
        var account = AccountStore.Add();
        await EnsureVisibleAccountAsync(account).ConfigureAwait(true);
    }

    private async void OnRemoveAccountClick(object sender, RoutedEventArgs e)
    {
        if (AccountStore.SelectedAccount is not Account account)
        {
            return;
        }

        var result = MessageBox.Show(
            this,
            $"Remove {account.DisplayName}? The Gmail profile folder is kept on disk in this version.",
            "Remove account",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        await DisposeAccountViewAsync(account.Id).ConfigureAwait(true);
        ProfileHost.ForgetEnvironment(account.Id);
        AccountStore.Remove(account.Id);

        if (AccountStore.SelectedAccount is Account next)
        {
            await EnsureVisibleAccountAsync(next).ConfigureAwait(true);
        }
    }

    private async void OnMarkdownClick(object sender, RoutedEventArgs e)
    {
        await _markdownComposer.ToggleAsync(ActiveWebView?.CoreWebView2).ConfigureAwait(true);
    }

    private void OnExtensionsClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ExtensionsPlaceholderWindow
        {
            Owner = this
        };
        dialog.ShowDialog();
    }

    private async Task EnsureVisibleAccountAsync(Account account)
    {
        ShowStatus("Loading Gmail…");

        try
        {
            if (_visibleAccountId is Guid previousId &&
                previousId != account.Id &&
                _webViews.TryGetValue(previousId, out var previous))
            {
                previous.Visibility = Visibility.Collapsed;
            }

            var webView = await GetOrCreateWebViewAsync(account).ConfigureAwait(true);
            webView.Visibility = Visibility.Visible;
            _visibleAccountId = account.Id;
            Title = $"Kea — {account.DisplayName}";
            HideStatus();
        }
        catch (Exception ex)
        {
            ShowStatus("Could not start WebView2. Install the WebView2 Runtime and try again.");
            MessageBox.Show(
                this,
                ex.Message,
                "Kea",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async Task<WebView2> GetOrCreateWebViewAsync(Account account)
    {
        if (_webViews.TryGetValue(account.Id, out var existing))
        {
            return existing;
        }

        var webView = new WebView2
        {
            Visibility = Visibility.Collapsed
        };
        WebViewHost.Children.Add(webView);
        _webViews[account.Id] = webView;

        await ProfileHost.InitializeWebViewAsync(webView, account.Id).ConfigureAwait(true);

        if (webView.CoreWebView2 is null)
        {
            throw new InvalidOperationException("WebView2 failed to initialize.");
        }

        _navigationGuard.Attach(webView.CoreWebView2);
        _notificationBridge.Attach(webView.CoreWebView2, account);
        await _extensionLoader.AttachAsync(webView.CoreWebView2, account).ConfigureAwait(true);
        await _markdownComposer.AttachAsync(webView.CoreWebView2, account).ConfigureAwait(true);
        ProfileHost.NavigateToGmail(webView);

        return webView;
    }

    private async Task DisposeAccountViewAsync(Guid accountId)
    {
        if (!_webViews.Remove(accountId, out var webView))
        {
            return;
        }

        if (webView.CoreWebView2 is not null)
        {
            _navigationGuard.Detach(webView.CoreWebView2);
            _notificationBridge.Detach(webView.CoreWebView2);
        }

        WebViewHost.Children.Remove(webView);
        webView.Dispose();

        if (_visibleAccountId == accountId)
        {
            _visibleAccountId = null;
        }

        await Task.CompletedTask;
    }

    private void DisposeWebViews()
    {
        foreach (var pair in _webViews.ToArray())
        {
            if (pair.Value.CoreWebView2 is not null)
            {
                _navigationGuard.Detach(pair.Value.CoreWebView2);
                _notificationBridge.Detach(pair.Value.CoreWebView2);
            }

            WebViewHost.Children.Remove(pair.Value);
            pair.Value.Dispose();
        }

        _webViews.Clear();
        _visibleAccountId = null;
    }

    private WinForms.NotifyIcon CreateTrayIcon()
    {
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Open", null, (_, _) => Dispatcher.Invoke(RestoreFromTray));
        menu.Items.Add("Exit", null, (_, _) => Dispatcher.Invoke(RequestExit));

        var icon = new WinForms.NotifyIcon
        {
            Text = "Kea",
            Icon = DrawingIcon.Application,
            Visible = true,
            ContextMenuStrip = menu
        };
        icon.DoubleClick += (_, _) => Dispatcher.Invoke(RestoreFromTray);
        return icon;
    }

    private void ShowStatus(string message)
    {
        StatusText.Text = message;
        StatusOverlay.Visibility = Visibility.Visible;
    }

    private void HideStatus()
    {
        StatusOverlay.Visibility = Visibility.Collapsed;
    }
}
