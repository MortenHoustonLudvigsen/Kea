using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Kea.Models;
using Kea.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using DrawingIcon = System.Drawing.SystemIcons;
using WinForms = System.Windows.Forms;

namespace Kea;

public partial class MainWindow : Window
{
    private readonly Dictionary<Guid, AccountViews> _views = [];
    private readonly NavigationGuard _navigationGuard = new();
    private readonly NotificationBridge _notificationBridge = new();
    private readonly MarkdownComposer _markdownComposer = new();
    private readonly ExtensionLoader _extensionLoader = new();
    private readonly UpdateChecker _updateChecker = new();
    private readonly WinForms.NotifyIcon _trayIcon;
    private bool _updateCheckInProgress;
    private readonly List<AuthPopupWindow> _popups = [];
    private bool _exitRequested;
    private bool _suppressSelection;
    private Guid? _visibleAccountId;
    private WorkspaceKind _visibleWorkspace = WorkspaceKind.Mail;
    private CoreWebView2? _watchedCore;

    public MainWindow()
        : this(new AccountStore(), new ProfileHost())
    {
    }

    public MainWindow(AccountStore accountStore, ProfileHost profileHost)
    {
        AccountStore = accountStore ?? throw new ArgumentNullException(nameof(accountStore));
        ProfileHost = profileHost ?? throw new ArgumentNullException(nameof(profileHost));
        ProfileHost.AreBrowserExtensionsEnabled = true;

        InitializeComponent();

        _trayIcon = CreateTrayIcon();
        AccountStore.Changed += OnAccountStoreChanged;
        _navigationGuard.WorkspaceSwitchRequested += OnWorkspaceSwitchRequested;
        _navigationGuard.PopupRequested += OnPopupRequested;
        _notificationBridge.Activated += OnNotificationActivated;
        _markdownComposer.StatusChanged += OnMarkdownStatusChanged;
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

    /// <summary>The WebView currently shown for the selected account and workspace, if initialized.</summary>
    public WebView2? ActiveWebView =>
        _visibleAccountId is Guid id ? GetView(id, _visibleWorkspace) : null;

    public async Task ShowAccountAsync(Guid accountId)
    {
        await ShowAccountAsync(accountId, AccountStore.SelectedWorkspace).ConfigureAwait(true);
    }

    public async Task ShowAccountAsync(Guid accountId, WorkspaceKind workspace)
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

        if (AccountStore.SelectedWorkspace != workspace)
        {
            AccountStore.SelectWorkspace(workspace);
        }

        await EnsureVisibleAccountAsync(account, workspace).ConfigureAwait(true);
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
        _navigationGuard.WorkspaceSwitchRequested -= OnWorkspaceSwitchRequested;
        _navigationGuard.PopupRequested -= OnPopupRequested;
        _notificationBridge.Activated -= OnNotificationActivated;
        _markdownComposer.StatusChanged -= OnMarkdownStatusChanged;
        ClosePopups();
        UnwatchVisibleNavigation();
        DisposeWebViews();
        ProfileHost.Dispose();
        _trayIcon.Dispose();
        base.OnClosed(e);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        _notificationBridge.RegisterDesktopNotifications();
        AccountStore.Load();
        _extensionLoader.Load();
        RefreshAccountList();
        UpdateWorkspaceButtons();

        if (AccountStore.SelectedAccount is Account selected)
        {
            await EnsureVisibleAccountAsync(selected, AccountStore.SelectedWorkspace).ConfigureAwait(true);
        }

        _ = CheckForUpdatesAsync(manual: false);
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

        await EnsureVisibleAccountAsync(account, AccountStore.SelectedWorkspace).ConfigureAwait(true);
    }

    private async void OnAddAccountClick(object sender, RoutedEventArgs e)
    {
        var account = AccountStore.Add();
        await EnsureVisibleAccountAsync(account, AccountStore.SelectedWorkspace).ConfigureAwait(true);
    }

    private async void OnRemoveAccountClick(object sender, RoutedEventArgs e)
    {
        if (AccountStore.SelectedAccount is not Account account)
        {
            return;
        }

        var result = MessageBox.Show(
            this,
            $"Remove {account.DisplayName}? The Gmail and Calendar profile folder is kept on disk in this version.",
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
            await EnsureVisibleAccountAsync(next, AccountStore.SelectedWorkspace).ConfigureAwait(true);
        }
    }

    private async void OnMailClick(object sender, RoutedEventArgs e)
    {
        if (AccountStore.SelectedAccount is Account account)
        {
            await ShowAccountAsync(account.Id, WorkspaceKind.Mail).ConfigureAwait(true);
        }
    }

    private async void OnCalendarClick(object sender, RoutedEventArgs e)
    {
        if (AccountStore.SelectedAccount is Account account)
        {
            await ShowAccountAsync(account.Id, WorkspaceKind.Calendar).ConfigureAwait(true);
        }
    }

    private async void OnMarkdownClick(object sender, RoutedEventArgs e)
    {
        if (_visibleWorkspace != WorkspaceKind.Mail)
        {
            HintText.Text = "Markdown compose is available in Gmail.";
            return;
        }

        await _markdownComposer.ToggleAsync(ActiveWebView?.CoreWebView2).ConfigureAwait(true);
    }

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.M &&
            Keyboard.Modifiers == (ModifierKeys.Alt | ModifierKeys.Shift) &&
            _visibleWorkspace == WorkspaceKind.Mail)
        {
            e.Handled = true;
            await _markdownComposer.ToggleAsync(ActiveWebView?.CoreWebView2).ConfigureAwait(true);
        }
    }

    private void OnExtensionsClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ExtensionsWindow(_extensionLoader, ActiveWebView?.CoreWebView2)
        {
            Owner = this
        };
        dialog.ShowDialog();
    }

    private async void OnCheckForUpdatesClick(object sender, RoutedEventArgs e)
    {
        await CheckForUpdatesAsync(manual: true).ConfigureAwait(true);
    }

    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (_updateCheckInProgress)
        {
            return;
        }

        _updateCheckInProgress = true;
        try
        {
            if (manual)
            {
                HintText.Text = "Checking for updates…";
            }

            var result = await _updateChecker.CheckAsync().ConfigureAwait(true);
            switch (result.Status)
            {
                case UpdateCheckStatus.Available when result.Update is UpdateInfo update:
                    await OfferUpdateAsync(update).ConfigureAwait(true);
                    break;
                case UpdateCheckStatus.Current:
                    if (manual)
                    {
                        HintText.Text = $"Kea {_updateChecker.CurrentVersion} is up to date.";
                        MessageBox.Show(
                            this,
                            $"Kea {_updateChecker.CurrentVersion} is up to date.",
                            "Kea",
                            MessageBoxButton.OK,
                            MessageBoxImage.Information);
                    }
                    break;
                default:
                    if (manual)
                    {
                        var message = result.Message ?? "Kea could not check for updates.";
                        HintText.Text = message;
                        MessageBox.Show(
                            this,
                            message,
                            "Kea",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            if (manual)
            {
                HintText.Text = "Kea could not check for updates.";
                MessageBox.Show(
                    this,
                    ex.Message,
                    "Kea",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        finally
        {
            _updateCheckInProgress = false;
        }
    }

    private async Task OfferUpdateAsync(UpdateInfo update)
    {
        RestoreFromTray();
        var choice = MessageBox.Show(
            this,
            $"Kea {update.Version} is available. You are running {_updateChecker.CurrentVersion}. Download and install the update now?",
            "Kea update",
            MessageBoxButton.YesNo,
            MessageBoxImage.Information);

        if (choice != MessageBoxResult.Yes)
        {
            HintText.Text = $"Kea {update.Version} is available.";
            return;
        }

        if (string.IsNullOrWhiteSpace(update.DownloadUrl))
        {
            var open = MessageBox.Show(
                this,
                "The latest release does not include Kea.exe. Open the GitHub Releases page?",
                "Kea update",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (open == MessageBoxResult.Yes)
            {
                UpdateChecker.OpenReleasePage(update.ReleaseUrl);
            }

            return;
        }

        try
        {
            HintText.Text = "Downloading update…";
            var downloadedPath = await _updateChecker.DownloadUpdateAsync(update).ConfigureAwait(true);
            HintText.Text = "Installing update…";
            UpdateChecker.StartReplaceAndRestart(downloadedPath);
            RequestExit();
        }
        catch (Exception ex)
        {
            HintText.Text = "The update could not be installed.";
            MessageBox.Show(
                this,
                ex.Message,
                "Kea",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async void OnPopupRequested(object? sender, PopupRequestedEventArgs e)
    {
        try
        {
            var popup = new AuthPopupWindow
            {
                Owner = this
            };
            ApplyPopupFeatures(popup, e.Request.WindowFeatures);
            popup.Show();
            await popup.InitializeAsync(e.Opener.Environment).ConfigureAwait(true);

            if (popup.Core is null)
            {
                popup.Close();
                e.SetPopup(null);
                return;
            }

            _navigationGuard.Attach(popup.Core);
            popup.Closed += (_, _) =>
            {
                if (popup.Core is not null)
                {
                    _navigationGuard.Detach(popup.Core);
                }

                _popups.Remove(popup);
            };
            _popups.Add(popup);
            e.SetPopup(popup.Core);
        }
        catch (Exception)
        {
            e.SetPopup(null);
        }
    }

    private static void ApplyPopupFeatures(Window popup, CoreWebView2WindowFeatures features)
    {
        if (features.HasSize)
        {
            if (features.Width > 0)
            {
                popup.Width = features.Width;
            }

            if (features.Height > 0)
            {
                popup.Height = features.Height;
            }
        }

        if (features.HasPosition)
        {
            popup.WindowStartupLocation = WindowStartupLocation.Manual;
            popup.Left = features.Left;
            popup.Top = features.Top;
        }
    }

    private void ClosePopups()
    {
        foreach (var popup in _popups.ToArray())
        {
            popup.Close();
        }

        _popups.Clear();
    }

    private void WatchVisibleNavigation(WebView2 webView)
    {
        UnwatchVisibleNavigation();
        if (webView.CoreWebView2 is not CoreWebView2 core)
        {
            HideStatus();
            return;
        }

        _watchedCore = core;
        core.NavigationCompleted += OnVisibleNavigationCompleted;
        if (IsLoadedSource(core.Source))
        {
            HideStatus();
        }
    }

    private void UnwatchVisibleNavigation()
    {
        if (_watchedCore is null)
        {
            return;
        }

        _watchedCore.NavigationCompleted -= OnVisibleNavigationCompleted;
        _watchedCore = null;
    }

    private void OnVisibleNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (sender is CoreWebView2 core && IsLoadedSource(core.Source))
        {
            HideStatus();
        }
    }

    private static bool IsLoadedSource(string? source) =>
        !string.IsNullOrWhiteSpace(source) &&
        !source.StartsWith("about:", StringComparison.OrdinalIgnoreCase);

    private async void OnWorkspaceSwitchRequested(object? sender, WorkspaceNavigationEventArgs e)
    {
        var accountId = FindAccountId(e.Core);
        if (accountId is null)
        {
            return;
        }

        await Dispatcher.InvokeAsync(() => ShowAccountAsync(accountId.Value, e.Workspace)).Task.Unwrap().ConfigureAwait(true);

        if (!string.IsNullOrWhiteSpace(e.Uri) &&
            GetView(accountId.Value, e.Workspace)?.CoreWebView2 is CoreWebView2 target &&
            !string.Equals(target.Source, e.Uri, StringComparison.OrdinalIgnoreCase))
        {
            target.Navigate(e.Uri);
        }
    }

    private void OnNotificationActivated(object? sender, NotificationActivatedEventArgs e)
    {
        Dispatcher.BeginInvoke(async () =>
        {
            RestoreFromTray();
            await ShowAccountAsync(e.AccountId, e.Workspace).ConfigureAwait(true);
        });
    }

    private void OnMarkdownStatusChanged(object? sender, string message)
    {
        Dispatcher.BeginInvoke(() => HintText.Text = message);
    }

    private async Task EnsureVisibleAccountAsync(Account account, WorkspaceKind workspace)
    {
        ShowStatus(workspace == WorkspaceKind.Calendar ? "Loading Calendar…" : "Loading Gmail…");

        try
        {
            if (_visibleAccountId is Guid previousId &&
                _views.TryGetValue(previousId, out var previous))
            {
                previous.Mail.Visibility = Visibility.Collapsed;
                previous.Calendar.Visibility = Visibility.Collapsed;
            }

            var views = await GetOrCreateViewsAsync(account).ConfigureAwait(true);
            var webView = workspace == WorkspaceKind.Calendar ? views.Calendar : views.Mail;
            webView.Visibility = Visibility.Visible;
            _visibleAccountId = account.Id;
            _visibleWorkspace = workspace;
            Title = workspace == WorkspaceKind.Calendar
                ? $"Kea — {account.DisplayName} — Calendar"
                : $"Kea — {account.DisplayName} — Gmail";
            MarkdownButton.IsEnabled = workspace == WorkspaceKind.Mail;
            UpdateWorkspaceButtons();
            WatchVisibleNavigation(webView);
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

    private async Task<AccountViews> GetOrCreateViewsAsync(Account account)
    {
        if (_views.TryGetValue(account.Id, out var existing))
        {
            return existing;
        }

        var mail = CreateHostedWebView();
        var calendar = CreateHostedWebView();
        var views = new AccountViews(mail, calendar);
        _views[account.Id] = views;

        await InitializeViewAsync(mail, account, WorkspaceKind.Mail, attachExtensions: true).ConfigureAwait(true);
        await InitializeViewAsync(calendar, account, WorkspaceKind.Calendar, attachExtensions: false).ConfigureAwait(true);
        return views;
    }

    private WebView2 CreateHostedWebView()
    {
        var webView = new WebView2
        {
            Visibility = Visibility.Collapsed
        };
        WebViewHost.Children.Add(webView);
        return webView;
    }

    private async Task InitializeViewAsync(
        WebView2 webView,
        Account account,
        WorkspaceKind workspace,
        bool attachExtensions)
    {
        await ProfileHost.InitializeWebViewAsync(webView, account.Id).ConfigureAwait(true);

        if (webView.CoreWebView2 is null)
        {
            throw new InvalidOperationException("WebView2 failed to initialize.");
        }

        _navigationGuard.Attach(webView.CoreWebView2);
        _notificationBridge.Attach(webView.CoreWebView2, account);

        if (attachExtensions)
        {
            await _extensionLoader.AttachAsync(webView.CoreWebView2, account).ConfigureAwait(true);
        }

        if (workspace == WorkspaceKind.Mail)
        {
            await _markdownComposer.AttachAsync(webView.CoreWebView2, account).ConfigureAwait(true);
        }

        ProfileHost.NavigateToWorkspace(webView, workspace);
    }

    private async Task DisposeAccountViewAsync(Guid accountId)
    {
        if (!_views.Remove(accountId, out var views))
        {
            return;
        }

        DisposeView(views.Mail, detachMarkdown: true);
        DisposeView(views.Calendar, detachMarkdown: false);
        _extensionLoader.ForgetAccount(accountId);

        if (_visibleAccountId == accountId)
        {
            _visibleAccountId = null;
        }

        await Task.CompletedTask;
    }

    private void DisposeWebViews()
    {
        foreach (var pair in _views.ToArray())
        {
            DisposeView(pair.Value.Mail, detachMarkdown: true);
            DisposeView(pair.Value.Calendar, detachMarkdown: false);
            _extensionLoader.ForgetAccount(pair.Key);
        }

        _views.Clear();
        _visibleAccountId = null;
    }

    private void DisposeView(WebView2 webView, bool detachMarkdown)
    {
        if (webView.CoreWebView2 is not null)
        {
            _navigationGuard.Detach(webView.CoreWebView2);
            _notificationBridge.Detach(webView.CoreWebView2);
            if (detachMarkdown)
            {
                _markdownComposer.Detach(webView.CoreWebView2);
            }
        }

        WebViewHost.Children.Remove(webView);
        webView.Dispose();
    }

    private WebView2? GetView(Guid accountId, WorkspaceKind workspace)
    {
        if (!_views.TryGetValue(accountId, out var views))
        {
            return null;
        }

        return workspace == WorkspaceKind.Calendar ? views.Calendar : views.Mail;
    }

    private Guid? FindAccountId(CoreWebView2 core)
    {
        foreach (var pair in _views)
        {
            if (pair.Value.Mail.CoreWebView2 == core || pair.Value.Calendar.CoreWebView2 == core)
            {
                return pair.Key;
            }
        }

        return AccountStore.SelectedAccountId;
    }

    private void UpdateWorkspaceButtons()
    {
        var selected = (Brush)FindResource("SelectedBrush");
        var panel = (Brush)FindResource("PanelBrush");
        MailButton.Background = _visibleWorkspace == WorkspaceKind.Mail ? selected : panel;
        CalendarButton.Background = _visibleWorkspace == WorkspaceKind.Calendar ? selected : panel;
        MarkdownButton.IsEnabled = _visibleWorkspace == WorkspaceKind.Mail;
    }

    private static System.Drawing.Icon LoadAppIcon()
    {
        try
        {
            var processPath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(processPath) && File.Exists(processPath))
            {
                var extracted = System.Drawing.Icon.ExtractAssociatedIcon(processPath);
                if (extracted is not null)
                {
                    return extracted;
                }
            }
        }
        catch (Exception)
        {
        }

        return DrawingIcon.Application;
    }

    private WinForms.NotifyIcon CreateTrayIcon()
    {
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Open", null, (_, _) => Dispatcher.Invoke(RestoreFromTray));
        menu.Items.Add("Check for updates", null, (_, _) => Dispatcher.Invoke(async () =>
        {
            RestoreFromTray();
            await CheckForUpdatesAsync(manual: true).ConfigureAwait(true);
        }));
        menu.Items.Add("Exit", null, (_, _) => Dispatcher.Invoke(RequestExit));

        var icon = new WinForms.NotifyIcon
        {
            Text = "Kea",
            Icon = LoadAppIcon(),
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

    private sealed class AccountViews(WebView2 mail, WebView2 calendar)
    {
        public WebView2 Mail { get; } = mail;

        public WebView2 Calendar { get; } = calendar;
    }
}
