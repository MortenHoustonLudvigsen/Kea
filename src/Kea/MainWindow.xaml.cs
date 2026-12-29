using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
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
    private readonly SemaphoreSlim _viewGate = new(1, 1);
    private readonly NavigationGuard _navigationGuard = new();
    internal WebsiteAvatar WebsiteAvatars { get; } = new();
    private readonly Dictionary<Guid, Uri> _initialWebsitePages = [];
    private readonly NotificationBridge _notificationBridge = new();
    private readonly DownloadBridge _downloadBridge;
    private readonly MarkdownComposer _markdownComposer = new();
    private readonly ReverseConversations _reverseConversations;
    private readonly ExtensionLoader _extensionLoader = new();
    private readonly UpdateChecker _updateChecker = new();
    private readonly WinForms.NotifyIcon _trayIcon;
    private readonly DispatcherTimer _updateTimer;
    private bool _updateCheckInProgress;
    private Version? _installPromptVersion;
    private string? _pendingUpdatePath;
    private bool _updateOfferReady;
    private readonly DispatcherTimer _shapeTimer;
    private readonly DispatcherTimer _footerTimer;
    private readonly List<AuthPopupWindow> _popups = [];
    private bool _exitRequested;
    private bool _suppressSelection;
    private Guid? _visibleAccountId;
    private WorkspaceKind _visibleWorkspace = WorkspaceKind.Mail;
    private CoreWebView2? _watchedCore;
    private readonly HashSet<Guid> _avatarCaptures = [];
    private readonly WindowResizeGrips _resizeGrips;
    private readonly SettingsStore _settings;
    private readonly ZoomSync _zoomSync;
    private readonly DispatcherTimer _placementTimer;
    private readonly Dictionary<Guid, int> _unreadByAccount = [];
    private LaunchRequest? _queuedLaunch;
    private bool _readyForLaunch;
    private int _warmGeneration;
    private bool _closed;

    public MainWindow()
        : this(new AccountStore(), new ProfileHost(), LoadSettings())
    {
    }

    public MainWindow(AccountStore accountStore, ProfileHost profileHost)
        : this(accountStore, profileHost, LoadSettings())
    {
    }

    public MainWindow(AccountStore accountStore, ProfileHost profileHost, SettingsStore settings)
    {
        AccountStore = accountStore ?? throw new ArgumentNullException(nameof(accountStore));
        ProfileHost = profileHost ?? throw new ArgumentNullException(nameof(profileHost));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _reverseConversations = new ReverseConversations(_settings);
        ProfileHost.AreBrowserExtensionsEnabled = true;
        _resizeGrips = new WindowResizeGrips(this);
        _zoomSync = new ZoomSync(_settings);

        InitializeComponent();
        WindowPlacementStore.Restore(this, _settings);

        _downloadBridge = new DownloadBridge(() => this);
        _placementTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(400)
        };
        _placementTimer.Tick += OnPlacementTimerTick;
        _updateTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromHours(1)
        };
        _updateTimer.Tick += OnUpdateTimerTick;
        _shapeTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(200)
        };
        _shapeTimer.Tick += OnShapeTimerTick;
        _footerTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(6)
        };
        _footerTimer.Tick += OnFooterTimerTick;
        ThemeManager.Apply();
        _trayIcon = CreateTrayIcon();
        AccountStore.Changed += OnAccountStoreChanged;
        WebsiteAvatars.Changed += OnWebsiteAvatarsChanged;
        _navigationGuard.WorkspaceSwitchRequested += OnWorkspaceSwitchRequested;
        _navigationGuard.PopupRequested += OnPopupRequested;
        _navigationGuard.ExternalNavigationRequested += OnExternalNavigationRequested;
        _navigationGuard.LaunchLinkRequested += OnLaunchLinkRequested;
        _notificationBridge.Activated += OnNotificationActivated;
        _downloadBridge.DownloadStarted += OnDownloadStarted;
        _downloadBridge.DownloadFinished += OnDownloadFinished;
        _markdownComposer.StatusChanged += OnMarkdownStatusChanged;
        Loaded += OnLoaded;
        SourceInitialized += OnSourceInitialized;
        SizeChanged += (_, _) =>
        {
            QueueWindowShape();
            QueuePlacementSave();
        };
        LocationChanged += (_, _) =>
        {
            QueueWindowShape();
            QueuePlacementSave();
        };
        IsVisibleChanged += (_, _) => _resizeGrips.Layout();
        Activated += (_, _) => _resizeGrips.Layout();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        SourceInitialized -= OnSourceInitialized;
        var hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
        _resizeGrips.Attach();
        ApplyWindowShape();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int wmGetMinMaxInfo = 0x0024;
        const int wmWindowPosChanged = 0x0047;
        if (msg == wmGetMinMaxInfo)
        {
            WindowChromeHelper.ConstrainMaximizedBounds(hwnd, lParam);
            handled = true;
        }
        else if (msg == wmWindowPosChanged)
        {
            _resizeGrips.Layout();
        }

        return IntPtr.Zero;
    }

    private void QueueWindowShape()
    {
        ApplyWindowShape();
        _shapeTimer.Stop();
        _shapeTimer.Start();
    }

    private void OnShapeTimerTick(object? sender, EventArgs e)
    {
        _shapeTimer.Stop();
        ApplyWindowShape();
    }

    /// <summary>Persistent account list used by the rail and later phases.</summary>
    public AccountStore AccountStore { get; }

    /// <summary>Creates isolated WebView2 environments per account.</summary>
    public ProfileHost ProfileHost { get; }

    public SettingsStore Settings => _settings;

    public NavigationGuard NavigationGuard => _navigationGuard;

    public NotificationBridge NotificationBridge => _notificationBridge;

    public MarkdownComposer MarkdownComposer => _markdownComposer;

    public ReverseConversations ReverseConversations => _reverseConversations;

    public ExtensionLoader ExtensionLoader => _extensionLoader;

    public bool IsMailWorkspace => true;

    /// <summary>The WebView currently shown for the selected account and workspace, if initialized.</summary>
    public WebView2? ActiveWebView =>
        _visibleAccountId is Guid id ? GetView(id, _visibleWorkspace) : null;

    public async Task ShowAccountAsync(Guid accountId)
    {
        await ShowAccountAsync(accountId, WorkspaceKind.Mail).ConfigureAwait(true);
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

        if (AccountStore.SelectedWorkspace != WorkspaceKind.Mail)
        {
            AccountStore.SelectWorkspace(WorkspaceKind.Mail);
        }

        await EnsureVisibleAccountAsync(account, WorkspaceKind.Mail).ConfigureAwait(true);
        RefreshAccountList();
        if (workspace == WorkspaceKind.Calendar)
        {
            await OpenCalendarWindowAsync(account.Id, ProfileHost.CalendarUrl).ConfigureAwait(true);
        }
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
        _resizeGrips.Layout();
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
            WindowPlacementStore.Save(this, _settings);
            Hide();
            return;
        }

        WindowPlacementStore.Save(this, _settings);
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _warmGeneration++;
        AccountStore.Changed -= OnAccountStoreChanged;
        WebsiteAvatars.Changed -= OnWebsiteAvatarsChanged;
        WebsiteAvatars.Dispose();
        _navigationGuard.WorkspaceSwitchRequested -= OnWorkspaceSwitchRequested;
        _navigationGuard.PopupRequested -= OnPopupRequested;
        _navigationGuard.ExternalNavigationRequested -= OnExternalNavigationRequested;
        _navigationGuard.LaunchLinkRequested -= OnLaunchLinkRequested;
        _notificationBridge.Activated -= OnNotificationActivated;
        _downloadBridge.DownloadStarted -= OnDownloadStarted;
        _downloadBridge.DownloadFinished -= OnDownloadFinished;
        _markdownComposer.StatusChanged -= OnMarkdownStatusChanged;
        ClosePopups();
        UnwatchVisibleNavigation();
        DisposeWebViews();
        ProfileHost.Dispose();
        _updateTimer.Stop();
        _updateTimer.Tick -= OnUpdateTimerTick;
        _shapeTimer.Stop();
        _shapeTimer.Tick -= OnShapeTimerTick;
        _footerTimer.Stop();
        _footerTimer.Tick -= OnFooterTimerTick;
        _placementTimer.Stop();
        _placementTimer.Tick -= OnPlacementTimerTick;
        _trayIcon.Dispose();
        _resizeGrips.Dispose();
        base.OnClosed(e);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        _notificationBridge.RegisterDesktopNotifications();
        AccountStore.Load();
        _extensionLoader.Load();
        RefreshAccountList();
        ApplyHeaderChrome();
        if (AccountStore.SelectedAccount is Account selected)
        {
            await EnsureVisibleAccountAsync(selected, WorkspaceKind.Mail).ConfigureAwait(true);
        }

        _readyForLaunch = true;
        if (_queuedLaunch is null)
        {
            HandlePendingLaunch();
        }

        if (_queuedLaunch is LaunchRequest queued)
        {
            await HandleLaunchAsync(queued).ConfigureAwait(true);
        }

        QueueWarmInactiveAccounts();
        _ = CheckForUpdatesAsync(manual: false);
        _updateTimer.Start();
    }

    private async void OnUpdateTimerTick(object? sender, EventArgs e)
    {
        await CheckForUpdatesAsync(manual: false).ConfigureAwait(true);
    }

    private void OnAccountStoreChanged(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(RefreshAccountList);
    }

    private void OnWebsiteAvatarsChanged(object? sender, EventArgs e)
    {
        if (!_closed)
        {
            RefreshAccountList();
        }
    }

    private void RefreshAccountList()
    {
        _suppressSelection = true;
        try
        {
            if (IsLoaded && !_closed)
            {
                foreach (var website in AccountStore.Accounts.Where(account => account.IsWebsite))
                {
                    _ = WebsiteAvatars.RefreshAsync(website);
                }
            }

            AccountStrip.ItemsSource = AccountStore.Accounts
                .Select(account => new AccountHeaderItem(
                    account.Id,
                    account.AccountName,
                    account.Color,
                    account.Id == AccountStore.SelectedAccountId,
                    account.IsWebsite
                        ? WebsiteAvatars.Get(account)
                        : AccountAvatarReader.TryLoadCached(account.Id),
                    account.IsWebsite ? account.Url ?? account.AccountName : account.AccountName))
                .ToList();
            ApplyHeaderChrome();
        }
        finally
        {
            _suppressSelection = false;
        }
    }

    private async void OnAccountAvatarClick(object sender, RoutedEventArgs e)
    {
        if (_suppressSelection || sender is not Button { Tag: Guid accountId })
        {
            return;
        }

        var account = AccountStore.Accounts.FirstOrDefault(item => item.Id == accountId);
        if (account is null)
        {
            return;
        }

        if (AccountStore.SelectedAccountId != account.Id)
        {
            AccountStore.Select(account.Id);
        }

        await EnsureVisibleAccountAsync(account, WorkspaceKind.Mail).ConfigureAwait(true);
    }

    public void OpenExtensions()
    {
        var dialog = new ExtensionsWindow(_extensionLoader, ActiveWebView?.CoreWebView2)
        {
            Owner = this
        };
        dialog.ShowDialog();
    }

    public Task CheckForUpdatesFromUiAsync() => CheckForUpdatesAsync(manual: true);

    public Task ToggleMarkdownAsync() => ToggleMarkdownCoreAsync();

    public Task SetReverseConversationsAsync(bool enabled) =>
        _reverseConversations.SetEnabledAsync(enabled, MailCores());

    public Task RemoveSelectedAccountAsync() => RemoveSelectedAccountCoreAsync();

    public async Task<Account?> AddAccountFromUiAsync(Window? dialogOwner = null)
    {
        var dialog = new AddAccountWindow(AccountStore)
        {
            Owner = dialogOwner ?? this
        };
        if (dialog.ShowDialog() != true)
        {
            return null;
        }

        var account = dialog.WebsiteAddress is string url
            ? AccountStore.AddWebsite(url)
            : AccountStore.Add();
        await EnsureVisibleAccountAsync(account, WorkspaceKind.Mail).ConfigureAwait(true);
        return account;
    }

    public async Task RemoveAccountFromUiAsync(Guid accountId)
    {
        AccountStore.Select(accountId);
        await RemoveSelectedAccountCoreAsync().ConfigureAwait(true);
    }

    private async void OnAddAccountClick(object sender, RoutedEventArgs e)
    {
        await AddAccountFromUiAsync().ConfigureAwait(true);
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow(this)
        {
            Owner = this
        };
        dialog.ShowDialog();
        RefreshAccountList();
        ApplyHeaderChrome();
    }

    private async Task RemoveSelectedAccountCoreAsync()
    {
        if (AccountStore.SelectedAccount is not Account account)
        {
            return;
        }

        var result = MessageBox.Show(
            this,
            $"Remove {account.AccountName}? The {(account.IsWebsite ? "website" : "Gmail and Calendar")} profile folder is kept on disk in this version.",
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
            await EnsureVisibleAccountAsync(next, WorkspaceKind.Mail).ConfigureAwait(true);
        }

        QueueWarmInactiveAccounts();
    }

    private bool IsWebsiteVisible =>
        _visibleAccountId is Guid id &&
        AccountStore.Accounts.Any(account => account.Id == id && account.IsWebsite);

    private async Task ToggleMarkdownCoreAsync()
    {
        if (_visibleWorkspace != WorkspaceKind.Mail || IsWebsiteVisible)
        {
            SetHint("Markdown compose is available in Gmail.");
            return;
        }

        await _markdownComposer.ToggleAsync(ActiveWebView?.CoreWebView2).ConfigureAwait(true);
    }

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.M &&
            Keyboard.Modifiers == (ModifierKeys.Alt | ModifierKeys.Shift) &&
            _visibleWorkspace == WorkspaceKind.Mail &&
            !IsWebsiteVisible)
        {
            e.Handled = true;
            await _markdownComposer.ToggleAsync(ActiveWebView?.CoreWebView2).ConfigureAwait(true);
        }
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
                SetUpdateFooter("Checking for updates…", clickable: false);
            }

            var result = await _updateChecker.CheckAsync().ConfigureAwait(true);
            switch (result.Status)
            {
                case UpdateCheckStatus.Available when result.Update is UpdateInfo update:
                    await PrepareAndOfferUpdateAsync(update, manual).ConfigureAwait(true);
                    break;
                case UpdateCheckStatus.Current:
                    _updateChecker.PruneDownloadedUpdates();
                    if (manual)
                    {
                        SetUpdateFooter($"Kea {_updateChecker.CurrentVersion} is up to date.", clickable: false, sticky: false);
                    }
                    break;
                default:
                    if (manual)
                    {
                        SetUpdateFooter(result.Message ?? "Kea could not check for updates.", clickable: false, sticky: false);
                    }
                    break;
            }
        }
        catch (Exception)
        {
            if (manual)
            {
                SetUpdateFooter("Kea could not check for updates.", clickable: false, sticky: false);
            }
        }
        finally
        {
            _updateCheckInProgress = false;
        }
    }

    private async Task PrepareAndOfferUpdateAsync(UpdateInfo update, bool manual)
    {
        if (string.IsNullOrWhiteSpace(update.DownloadUrl))
        {
            if (manual)
            {
                SetUpdateFooter("The latest release does not include Kea.exe.", clickable: false, sticky: false);
            }

            return;
        }

        var downloadedPath = _updateChecker.TryGetDownloadedUpdate(update);
        if (downloadedPath is null)
        {
            SetUpdateFooter("Downloading update…", clickable: false);
            try
            {
                downloadedPath = await _updateChecker.DownloadUpdateAsync(update).ConfigureAwait(true);
            }
            catch (Exception)
            {
                SetUpdateFooter("The update could not be downloaded.", clickable: false, sticky: false);
                return;
            }
        }

        if (!manual && _installPromptVersion == update.Version && _updateOfferReady)
        {
            return;
        }

        OfferInstall(update, downloadedPath);
    }

    private void OfferInstall(UpdateInfo update, string downloadedPath)
    {
        _installPromptVersion = update.Version;
        _pendingUpdatePath = downloadedPath;
        RestoreFromTray();
        SetUpdateFooter($"Kea {update.Version} is ready to install.", clickable: true);
    }

    private void OnUpdateFooterClick(object sender, MouseButtonEventArgs e)
    {
        if (!_updateOfferReady || string.IsNullOrWhiteSpace(_pendingUpdatePath))
        {
            return;
        }

        try
        {
            SetUpdateFooter("Installing update…", clickable: false);
            UpdateChecker.StartReplaceAndRestart(_pendingUpdatePath);
            RequestExit();
        }
        catch (Exception)
        {
            SetUpdateFooter("The update could not be installed.", clickable: false, sticky: false);
        }
    }

    private void SetUpdateFooter(string message, bool clickable, bool sticky = true)
    {
        _footerTimer.Stop();
        _updateOfferReady = clickable;
        UpdateFooterText.Text = message;
        UpdateFooter.Cursor = clickable ? Cursors.Hand : Cursors.Arrow;
        UpdateFooter.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
        UpdateFooter.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, message);
        if (!sticky && UpdateFooter.Visibility == Visibility.Visible)
        {
            _footerTimer.Start();
        }

        QueueWindowShape();
    }

    private void HideUpdateFooter()
    {
        _footerTimer.Stop();
        if (!string.IsNullOrWhiteSpace(_pendingUpdatePath) && _installPromptVersion is not null)
        {
            SetUpdateFooter($"Kea {_installPromptVersion} is ready to install.", clickable: true);
            return;
        }

        _updateOfferReady = false;
        UpdateFooterText.Text = string.Empty;
        UpdateFooter.Visibility = Visibility.Collapsed;
        UpdateFooter.Cursor = Cursors.Arrow;
        QueueWindowShape();
    }

    private void OnFooterTimerTick(object? sender, EventArgs e) => HideUpdateFooter();

    private async void OnPopupRequested(object? sender, PopupRequestedEventArgs e)
    {
        try
        {
            var popup = new AuthPopupWindow
            {
                Owner = this
            };
            ApplyPopupFeatures(popup, e.Request.WindowFeatures);
            var isWebsite = _navigationGuard.IsWebsite(e.Opener);
            if (!isWebsite && NavigationGuard.WorkspaceForUri(e.Request.Uri) == WorkspaceKind.Calendar)
            {
                popup.Width = 1100;
                popup.Height = 800;
                popup.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }

            // A blank new window can still become a Teams meeting or an
            // external page. Keep it hidden until the first real navigation
            // is known to stay in Kea.
            var deferReveal = IsBlankPopupUri(e.Request.Uri);
            if (deferReveal)
            {
                popup.Opacity = 0;
                popup.ShowInTaskbar = false;
                popup.ShowActivated = false;
            }

            popup.Show();
            await popup.InitializeAsync(e.Opener.Environment).ConfigureAwait(true);

            if (popup.Core is null)
            {
                popup.Close();
                e.SetPopup(null);
                return;
            }

            var popupCore = popup.Core;
            _navigationGuard.Attach(popupCore, isWebsite);
            _downloadBridge.Attach(popupCore);
            if (!isWebsite && FindAccount(e.Opener) is Account account)
            {
                _notificationBridge.Attach(popupCore, account);
            }

            _zoomSync.Attach(popup.BrowserView);
            popup.Closing += (_, _) => DetachPopup(popup);
            popup.Closed += (_, _) => _popups.Remove(popup);
            _popups.Add(popup);
            if (deferReveal)
            {
                RevealPopupWhenSafe(popup, popupCore);
            }

            e.SetPopup(popup.Core);
        }
        catch (Exception)
        {
            e.SetPopup(null);
        }
    }

    private async Task OpenCalendarWindowAsync(Guid accountId, string? uri)
    {
        var account = AccountStore.Accounts.FirstOrDefault(item => item.Id == accountId)
            ?? AccountStore.SelectedAccount;
        if (account is null || account.IsWebsite)
        {
            return;
        }

        var url = string.IsNullOrWhiteSpace(uri) ||
                  !Uri.TryCreate(uri, UriKind.Absolute, out _)
            ? ProfileHost.CalendarUrl
            : uri;

        foreach (var existing in _popups)
        {
            if (existing.Core is not CoreWebView2 existingCore ||
                ProfileHost.TryGetEnvironment(account.Id) != existingCore.Environment ||
                NavigationGuard.WorkspaceForUri(existingCore.Source) != WorkspaceKind.Calendar)
            {
                continue;
            }

            if (!string.Equals(existingCore.Source, url, StringComparison.OrdinalIgnoreCase))
            {
                existingCore.Navigate(url);
            }

            existing.Activate();
            return;
        }

        var popup = new AuthPopupWindow
        {
            Owner = this,
            Width = 1100,
            Height = 800,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        popup.Show();

        try
        {
            var environment = await ProfileHost.GetOrCreateEnvironmentAsync(account.Id).ConfigureAwait(true);
            await popup.InitializeAsync(environment).ConfigureAwait(true);
            if (popup.Core is null)
            {
                popup.Close();
                return;
            }

            var popupCore = popup.Core;
            _navigationGuard.Attach(popupCore);
            _downloadBridge.Attach(popupCore);
            _notificationBridge.Attach(popupCore, account);
            _zoomSync.Attach(popup.BrowserView);
            popup.Closing += (_, _) => DetachPopup(popup);
            popup.Closed += (_, _) => _popups.Remove(popup);
            _popups.Add(popup);
            popupCore.Navigate(url);
        }
        catch (Exception)
        {
            popup.Close();
        }
    }

    private static void ApplyPopupFeatures(Window popup, CoreWebView2WindowFeatures features)
    {
        if (!features.HasSize)
        {
            popup.Width = 1100;
            popup.Height = 800;
            popup.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }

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
        if (sender is CoreWebView2 failed && !e.IsSuccess && _navigationGuard.IsWebsite(failed))
        {
            HideStatus();
            UpdateWebsiteNavigation();
            return;
        }

        if (sender is CoreWebView2 core && IsLoadedSource(core.Source))
        {
            HideStatus();
            _ = CaptureAccountIdentityAsync(core);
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

        if (e.Workspace == WorkspaceKind.Calendar)
        {
            await Dispatcher.InvokeAsync(() => OpenCalendarWindowAsync(accountId.Value, e.Uri)).Task.Unwrap().ConfigureAwait(true);
            return;
        }

        if (_popups.Any(popup => popup.Core == e.Core))
        {
            if (!string.IsNullOrWhiteSpace(e.Uri) &&
                !string.Equals(e.Core.Source, e.Uri, StringComparison.OrdinalIgnoreCase))
            {
                e.Core.Navigate(e.Uri);
            }

            return;
        }

        await Dispatcher.InvokeAsync(() => ShowAccountAsync(accountId.Value, WorkspaceKind.Mail)).Task.Unwrap().ConfigureAwait(true);

        if (!string.IsNullOrWhiteSpace(e.Uri) &&
            GetView(accountId.Value, WorkspaceKind.Mail)?.CoreWebView2 is CoreWebView2 target &&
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
            await ShowAccountAsync(e.AccountId, WorkspaceKind.Mail).ConfigureAwait(true);
            if (e.Workspace == WorkspaceKind.Calendar)
            {
                await OpenCalendarWindowAsync(e.AccountId, ProfileHost.CalendarUrl).ConfigureAwait(true);
            }
        });
    }

    private void OnDownloadStarted(object? sender, CoreWebView2 core)
    {
        _navigationGuard.NoteDownloadStarting(core);
        SetHint("Choose where to save the download.");
    }

    private void OnDownloadFinished(object? sender, DownloadFinishedEventArgs e)
    {
        _navigationGuard.NoteDownloadFinished(e.Core);
        if (e.Cancelled)
        {
            SetHint("Download cancelled.");
        }
        else if (!string.IsNullOrWhiteSpace(e.Path))
        {
            SetHint($"Saved {Path.GetFileName(e.Path)}.");
        }
        else
        {
            SetHint("The download did not finish.");
        }

        try
        {
            var popup = _popups.FirstOrDefault(item => item.Core == e.Core);
            if (popup is not null &&
                !(_navigationGuard.IsWebsite(e.Core)
                    ? NavigationGuard.IsAllowedInWebsite(e.Core.Source)
                    : NavigationGuard.IsAllowedInApp(e.Core.Source)))
            {
                popup.Close();
            }
        }
        catch (Exception)
        {
        }
    }

    private void OnExternalNavigationRequested(object? sender, ExternalNavigationEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            NavigationGuard.OpenExternal(e.Uri);
            var popup = _popups.FirstOrDefault(item => item.Core == e.Core);
            popup?.Close();
        });
    }

    private void OnLaunchLinkRequested(object? sender, ExternalNavigationEventArgs e)
    {
        var request = LaunchRequest.FromArgument(e.Uri);
        if (request is null)
        {
            return;
        }

        Dispatcher.BeginInvoke(async () =>
        {
            await HandleLaunchAsync(request).ConfigureAwait(true);
        });
    }

    private void OnMarkdownStatusChanged(object? sender, string message)
    {
        Dispatcher.BeginInvoke(() => SetHint(message));
    }

    private async Task EnsureVisibleAccountAsync(Account account, WorkspaceKind workspace)
    {
        workspace = WorkspaceKind.Mail;
        var mailAlreadyLoaded =
            _views.TryGetValue(account.Id, out var readyViews) &&
            readyViews.Mail.CoreWebView2 is CoreWebView2 readyCore &&
            IsLoadedSource(readyCore.Source);

        if (!mailAlreadyLoaded)
        {
            ShowStatus(account.IsWebsite ? $"Loading {account.AccountName}…" : "Loading Gmail…");
        }

        try
        {
            if (_visibleAccountId is Guid previousId &&
                previousId != account.Id &&
                _views.TryGetValue(previousId, out var previous))
            {
                previous.Mail.Visibility = Visibility.Collapsed;
                if (previous.Calendar is not null)
                {
                    previous.Calendar.Visibility = Visibility.Collapsed;
                }
            }

            var views = await GetOrCreateViewsAsync(account).ConfigureAwait(true);
            var webView = workspace == WorkspaceKind.Calendar && views.Calendar is not null
                ? views.Calendar
                : views.Mail;
            webView.Visibility = Visibility.Visible;
            _visibleAccountId = account.Id;
            _visibleWorkspace = workspace;
            UpdateWebsiteNavigation();
            ApplyWindowTitle();
            ApplyHeaderChrome();
            WatchVisibleNavigation(webView);
            _zoomSync.Apply(webView);
            if (webView.CoreWebView2 is CoreWebView2 core)
            {
                _ = CaptureAccountIdentityAsync(core);
            }

            QueueWarmInactiveAccounts();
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
        await _viewGate.WaitAsync().ConfigureAwait(true);
        try
        {
            if (_closed)
            {
                throw new ObjectDisposedException(nameof(MainWindow));
            }

            if (_views.TryGetValue(account.Id, out var existing))
            {
                return existing;
            }

            var mail = CreateHostedWebView();
            var calendar = account.IsWebsite ? null : CreateHostedWebView();
            var views = new AccountViews(mail, calendar);
            _views[account.Id] = views;

            try
            {
                await InitializeViewAsync(mail, account, WorkspaceKind.Mail, attachExtensions: true).ConfigureAwait(true);
                if (calendar is not null)
                {
                    await InitializeViewAsync(calendar, account, WorkspaceKind.Calendar, attachExtensions: false).ConfigureAwait(true);
                }

                return views;
            }
            catch
            {
                _views.Remove(account.Id);
                DisposeView(mail, detachMarkdown: true);
                if (calendar is not null)
                {
                    DisposeView(calendar, detachMarkdown: false);
                }

                throw;
            }
        }
        finally
        {
            _viewGate.Release();
        }
    }

    private void QueueWarmInactiveAccounts()
    {
        if (_closed)
        {
            return;
        }

        var generation = ++_warmGeneration;
        _ = WarmInactiveAccountsAsync(generation);
    }

    private async Task WarmInactiveAccountsAsync(int generation)
    {
        try
        {
            await WaitForVisibleMailAsync(generation).ConfigureAwait(true);
            foreach (var account in AccountStore.Accounts.ToArray())
            {
                if (_closed || generation != _warmGeneration)
                {
                    return;
                }

                if (account.Id == _visibleAccountId && _views.ContainsKey(account.Id))
                {
                    continue;
                }

                try
                {
                    await GetOrCreateViewsAsync(account).ConfigureAwait(true);
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (Exception)
                {
                    // A later switch can retry this account. Keep warming the rest.
                }
            }
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception)
        {
        }
    }

    private async Task WaitForVisibleMailAsync(int generation)
    {
        for (var attempt = 0; attempt < 40; attempt++)
        {
            if (_closed || generation != _warmGeneration)
            {
                return;
            }

            if (_visibleAccountId is Guid id &&
                GetView(id, WorkspaceKind.Mail)?.CoreWebView2 is CoreWebView2 core &&
                IsLoadedSource(core.Source))
            {
                return;
            }

            await Task.Delay(250).ConfigureAwait(true);
        }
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

        _navigationGuard.Attach(webView.CoreWebView2, account.IsWebsite);
        _downloadBridge.Attach(webView.CoreWebView2);
        if (!account.IsWebsite)
        {
            _notificationBridge.Attach(webView.CoreWebView2, account);
        }

        if (attachExtensions)
        {
            await _extensionLoader.AttachAsync(webView.CoreWebView2, account).ConfigureAwait(true);
        }

        if (account.IsWebsite)
        {
            if (!WebsiteUrl.TryNormalize(account.Url, out var url))
            {
                throw new InvalidOperationException("This website account does not have a valid URL.");
            }

            webView.CoreWebView2.NavigationCompleted += OnAccountViewNavigationCompleted;
            webView.CoreWebView2.HistoryChanged += OnWebsiteHistoryChanged;
            webView.CoreWebView2.SourceChanged += OnWebsiteSourceChanged;
            webView.CoreWebView2.FaviconChanged += OnWebsiteFaviconChanged;
            _zoomSync.Attach(webView);
            webView.CoreWebView2.Navigate(url);
            _resizeGrips.Layout();
            return;
        }

        if (workspace == WorkspaceKind.Mail)
        {
            await _markdownComposer.AttachAsync(webView.CoreWebView2, account).ConfigureAwait(true);
            await _reverseConversations.AttachAsync(webView.CoreWebView2).ConfigureAwait(true);
        }

        webView.CoreWebView2.NavigationCompleted += OnAccountViewNavigationCompleted;
        if (workspace == WorkspaceKind.Mail)
        {
            webView.CoreWebView2.DocumentTitleChanged += OnMailTitleChanged;
        }

        _zoomSync.Attach(webView);
        ProfileHost.NavigateToWorkspace(webView, workspace);
        _resizeGrips.Layout();
    }

    private async void OnAccountViewNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (sender is not CoreWebView2 core)
        {
            return;
        }

        if (FindView(core) is WebView2 view)
        {
            _zoomSync.Apply(view);
        }

        if (IsLoadedSource(core.Source))
        {
            if (e.IsSuccess && _navigationGuard.IsWebsite(core))
            {
                CaptureWebsiteFavicon(core);
            }

            await CaptureAccountIdentityAsync(core).ConfigureAwait(true);
        }
    }

    private async Task CaptureAccountIdentityAsync(CoreWebView2 core)
    {
        if (_navigationGuard.IsWebsite(core))
        {
            return;
        }

        await CaptureAccountEmailAsync(core).ConfigureAwait(true);
        await CaptureAccountAvatarAsync(core).ConfigureAwait(true);
    }

    private async Task CaptureAccountEmailAsync(CoreWebView2 core)
    {
        var accountId = FindAccountId(core);
        if (accountId is null)
        {
            return;
        }

        var account = AccountStore.Accounts.FirstOrDefault(item => item.Id == accountId.Value);
        if (account is null || !string.IsNullOrWhiteSpace(account.Email))
        {
            return;
        }

        var email = await AccountEmailReader.TryReadAsync(core).ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(email))
        {
            return;
        }

        AccountStore.SetEmail(account.Id, email);
        if (AccountStore.SelectedAccountId == account.Id)
        {
            ApplyWindowTitle();
        }
    }

    private async Task CaptureAccountAvatarAsync(CoreWebView2 core)
    {
        var accountId = FindAccountId(core);
        if (accountId is null || !_avatarCaptures.Add(accountId.Value))
        {
            return;
        }

        try
        {
            for (var attempt = 0; attempt < 60; attempt++)
            {
                if (FindAccountId(core) is null)
                {
                    return;
                }

                if (await AccountAvatarReader.TryCaptureAsync(core, accountId.Value).ConfigureAwait(true))
                {
                    RefreshAccountList();
                    // Gmail can show a letter placeholder before the photo. Keep
                    // looking briefly so the header ends on the chip picture.
                    for (var settle = 0; settle < 8; settle++)
                    {
                        await Task.Delay(500).ConfigureAwait(true);
                        if (FindAccountId(core) is null)
                        {
                            return;
                        }

                        if (await AccountAvatarReader.TryCaptureAsync(core, accountId.Value).ConfigureAwait(true))
                        {
                            RefreshAccountList();
                        }
                    }

                    return;
                }

                await Task.Delay(500).ConfigureAwait(true);
            }
        }
        finally
        {
            _avatarCaptures.Remove(accountId.Value);
        }
    }

    private async Task DisposeAccountViewAsync(Guid accountId)
    {
        if (!_views.Remove(accountId, out var views))
        {
            return;
        }

        DisposeView(views.Mail, detachMarkdown: true);
        if (views.Calendar is not null)
        {
            DisposeView(views.Calendar, detachMarkdown: false);
        }
        _extensionLoader.ForgetAccount(accountId);
        _unreadByAccount.Remove(accountId);
        ApplyUnreadChrome();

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
            if (pair.Value.Calendar is not null)
            {
                DisposeView(pair.Value.Calendar, detachMarkdown: false);
            }
            _extensionLoader.ForgetAccount(pair.Key);
        }

        _views.Clear();
        _visibleAccountId = null;
    }

    private void DetachPopup(AuthPopupWindow popup)
    {
        _zoomSync.Detach(popup.BrowserView);
        if (popup.Core is not CoreWebView2 popupCore)
        {
            return;
        }

        _navigationGuard.Detach(popupCore);
        _downloadBridge.Detach(popupCore);
        _notificationBridge.Detach(popupCore);
    }

    private static bool IsBlankPopupUri(string? uri) =>
        string.IsNullOrWhiteSpace(uri) ||
        uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase);

    private void RevealPopupWhenSafe(AuthPopupWindow popup, CoreWebView2 popupCore)
    {
        void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs args)
        {
            if (IsBlankPopupUri(args.Uri))
            {
                return;
            }

            if (_navigationGuard.IsWebsite(popupCore))
            {
                if (!NavigationGuard.IsAllowedInWebsite(args.Uri))
                {
                    return;
                }
            }
            else if (NavigationGuard.IsTeamsMeetingLink(args.Uri) ||
                     !NavigationGuard.ShouldOpenInKeaWindow(args.Uri))
            {
                return;
            }

            popupCore.NavigationStarting -= OnNavigationStarting;
            RevealPopup(popup);
        }

        popupCore.NavigationStarting += OnNavigationStarting;
        popup.Closing += (_, _) =>
        {
            try
            {
                popupCore.NavigationStarting -= OnNavigationStarting;
            }
            catch (Exception)
            {
                // The popup WebView can already be disposed when its window closes.
            }
        };
    }

    private static void RevealPopup(AuthPopupWindow popup)
    {
        if (!popup.IsVisible)
        {
            return;
        }

        popup.Opacity = 1;
        popup.ShowInTaskbar = true;
        popup.Activate();
    }

    private void DisposeView(WebView2 webView, bool detachMarkdown)
    {
        _zoomSync.Detach(webView);
        if (webView.CoreWebView2 is not null)
        {
            webView.CoreWebView2.NavigationCompleted -= OnAccountViewNavigationCompleted;
            webView.CoreWebView2.DocumentTitleChanged -= OnMailTitleChanged;
            webView.CoreWebView2.HistoryChanged -= OnWebsiteHistoryChanged;
            webView.CoreWebView2.SourceChanged -= OnWebsiteSourceChanged;
            webView.CoreWebView2.FaviconChanged -= OnWebsiteFaviconChanged;
            _navigationGuard.Detach(webView.CoreWebView2);
            _downloadBridge.Detach(webView.CoreWebView2);
            _notificationBridge.Detach(webView.CoreWebView2);
            if (detachMarkdown)
            {
                _markdownComposer.Detach(webView.CoreWebView2);
                _reverseConversations.Detach(webView.CoreWebView2);
            }
        }

        WebViewHost.Children.Remove(webView);
        webView.Dispose();
    }

    private IEnumerable<CoreWebView2> MailCores()
    {
        foreach (var views in _views.Values)
        {
            if (views.Mail.CoreWebView2 is CoreWebView2 core)
            {
                yield return core;
            }
        }
    }

    private WebView2? GetView(Guid accountId, WorkspaceKind workspace)
    {
        if (!_views.TryGetValue(accountId, out var views))
        {
            return null;
        }

        return workspace == WorkspaceKind.Calendar ? views.Calendar : views.Mail;
    }

    private Guid? FindAccountId(CoreWebView2 core) =>
        FindAccount(core)?.Id ?? AccountStore.SelectedAccountId;

    private Account? FindAccount(CoreWebView2 core)
    {
        foreach (var pair in _views)
        {
            if (pair.Value.Mail.CoreWebView2 == core || (pair.Value.Calendar is not null && pair.Value.Calendar.CoreWebView2 == core))
            {
                return AccountStore.Accounts.FirstOrDefault(account => account.Id == pair.Key);
            }
        }

        foreach (var account in AccountStore.Accounts)
        {
            if (ProfileHost.TryGetEnvironment(account.Id) == core.Environment)
            {
                return account;
            }
        }

        return AccountStore.SelectedAccount;
    }

    private void ApplyHeaderChrome()
    {
        var color = ThemeManager.ParseColor(AccountStore.SelectedAccount?.Color);
        HeaderBar.Background = new SolidColorBrush(color);
        var foreground = ThemeManager.ForegroundFor(color);
        WebsiteHomeButton.Foreground = foreground;
        WebsiteBackButton.Foreground = foreground;
        WebsiteForwardButton.Foreground = foreground;
        WebsiteReloadButton.Foreground = foreground;
        SettingsButton.Foreground = foreground;
        MinimizeButton.Foreground = foreground;
        MaximizeButton.Foreground = foreground;
        CloseButton.Foreground = foreground;
        UpdateFooter.Background = new SolidColorBrush(color);
        UpdateFooterText.Foreground = foreground;
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        var maximized = WindowState == WindowState.Maximized;
        MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
        MaximizeButton.ToolTip = maximized ? "Restore" : "Maximize";
        MaximizeButton.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, maximized ? "Restore" : "Maximize");
        ApplyWindowShape();
        QueuePlacementSave();
    }

    private void ApplyWindowShape()
    {
        var filled = WindowChromeHelper.IsFilledZone(this);
        var radius = filled ? 0 : 8;
        var dwmCorners = WindowChromeHelper.Apply(this, filled);
        var clip = !filled && !dwmCorners;
        WindowFrame.CornerRadius = new CornerRadius(clip ? radius : 0);
        WindowFrame.BorderThickness = new Thickness(0);
        WindowFrame.Padding = new Thickness(0);
        if (clip && WindowFrame.ActualWidth > 0 && WindowFrame.ActualHeight > 0)
        {
            var chrome = new SolidColorBrush(ThemeManager.ParseColor(AccountStore.SelectedAccount?.Color));
            Background = chrome;
            WindowFrame.Background = chrome;
            WindowFrame.Clip = new RectangleGeometry(
                new Rect(0, 0, WindowFrame.ActualWidth, WindowFrame.ActualHeight),
                radius,
                radius);
        }
        else
        {
            SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
            WindowFrame.SetResourceReference(Border.BackgroundProperty, "WindowBackgroundBrush");
            WindowFrame.Clip = null;
        }

        if (PresentationSource.FromVisual(this) is not null)
        {
            var chrome = WindowChrome.GetWindowChrome(this);
            if (chrome is not null)
            {
                chrome.CornerRadius = new CornerRadius(radius);
                chrome.ResizeBorderThickness = WindowState == WindowState.Maximized
                    ? new Thickness(0)
                    : new Thickness(6);
            }
        }

        _resizeGrips.Layout();
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnHeaderIconMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2)
        {
            return;
        }

        e.Handled = true;
        Close();
    }

    private void SetHint(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            HideUpdateFooter();
            return;
        }

        SetUpdateFooter(message, clickable: false, sticky: false);
    }

    private sealed class AccountHeaderItem(
        Guid id,
        string displayName,
        string color,
        bool isSelected,
        ImageSource? avatar,
        string toolTip)
    {
        public Guid Id { get; } = id;

        public string ToolTip { get; } = toolTip;

        public string DisplayName { get; } = displayName;

        public string Color { get; } = color;

        public bool IsSelected { get; } = isSelected;

        public ImageSource? Avatar { get; } = avatar;

        public Visibility AvatarVisibility => Avatar is null ? Visibility.Collapsed : Visibility.Visible;

        public Visibility InitialVisibility => Avatar is null ? Visibility.Visible : Visibility.Collapsed;

        public string Initial =>
            string.IsNullOrWhiteSpace(DisplayName) ? "?" : DisplayName.Trim()[0].ToString().ToUpperInvariant();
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

    public void QueueLaunch(LaunchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        _queuedLaunch = request;
        if (_readyForLaunch)
        {
            _ = HandleLaunchAsync(request);
        }
    }

    public void HandlePendingLaunch()
    {
        var pending = LaunchRequest.TakePending();
        if (pending is not null)
        {
            QueueLaunch(pending);
        }
    }

    private async Task HandleLaunchAsync(LaunchRequest request)
    {
        RestoreFromTray();
        if (!_readyForLaunch)
        {
            _queuedLaunch = request;
            return;
        }

        _queuedLaunch = null;
        if (request.Kind == LaunchRequestKind.Mailto)
        {
            await OpenMailtoAsync(request.Value).ConfigureAwait(true);
            return;
        }

        await OpenCalendarLaunchAsync(request.Value).ConfigureAwait(true);
    }

    private Account? GmailAccountForLaunch()
    {
        var selected = AccountStore.SelectedAccount;
        if (selected is { IsWebsite: false })
        {
            return selected;
        }

        var gmail = AccountStore.Accounts.FirstOrDefault(account => !account.IsWebsite);
        if (gmail is null)
        {
            SetHint("Add a Gmail account to open email or calendar links.");
        }

        return gmail;
    }

    private async Task OpenMailtoAsync(string mailtoUri)
    {
        var account = GmailAccountForLaunch();
        if (account is null)
        {
            return;
        }

        await ShowAccountAsync(account.Id, WorkspaceKind.Mail).ConfigureAwait(true);
        if (GetView(account.Id, WorkspaceKind.Mail)?.CoreWebView2 is not CoreWebView2 core)
        {
            SetHint("Kea could not open a new message.");
            return;
        }

        core.Navigate(MailtoCompose.ToGmailComposeUrl(mailtoUri, account.Email));
    }

    private async Task OpenCalendarLaunchAsync(string calendarValue)
    {
        var account = GmailAccountForLaunch();
        if (account is null)
        {
            return;
        }

        RestoreFromTray();
        if (File.Exists(calendarValue))
        {
            await OpenCalendarWindowAsync(account.Id, ProfileHost.CalendarUrl).ConfigureAwait(true);
            SetHint("Import this calendar file from Google Calendar settings.");
            return;
        }

        var feed = calendarValue;
        if (feed.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase))
        {
            feed = "https://" + feed["webcal://".Length..];
        }
        else if (feed.StartsWith("webcals://", StringComparison.OrdinalIgnoreCase))
        {
            feed = "https://" + feed["webcals://".Length..];
        }

        var addUrl = "https://calendar.google.com/calendar/render?cid=" + Uri.EscapeDataString(feed);
        await OpenCalendarWindowAsync(account.Id, addUrl).ConfigureAwait(true);
    }

    private void OnWebsiteFaviconChanged(object? sender, object e)
    {
        if (sender is CoreWebView2 core)
        {
            CaptureWebsiteFavicon(core);
        }
    }

    private void CaptureWebsiteFavicon(CoreWebView2 core)
    {
        if (_closed)
        {
            return;
        }

        // Only use the main view of this website account, and keep its icon
        // stable if the user follows a link to another website.
        foreach (var pair in _views)
        {
            if (pair.Value.Mail.CoreWebView2 != core)
            {
                continue;
            }

            var account = AccountStore.Accounts.FirstOrDefault(item => item.Id == pair.Key);
            if (account is { IsWebsite: true } && !WebsiteAvatars.HasFetched(account))
            {
                if (Uri.TryCreate(core.Source, UriKind.Absolute, out var current) &&
                    Uri.TryCreate(account.Url, UriKind.Absolute, out var saved))
                {
                    if (!_initialWebsitePages.ContainsKey(account.Id) && IsLoadedSource(core.Source))
                    {
                        _initialWebsitePages[account.Id] = current;
                    }

                    if (SameSite(current, saved) ||
                        (_initialWebsitePages.TryGetValue(account.Id, out var initial) && SameSite(current, initial)))
                    {
                        _ = WebsiteAvatars.CaptureFromBrowserAsync(account, core);
                    }
                }
            }

            return;
        }
    }

    private static bool SameSite(Uri first, Uri second)
    {
        static string Host(Uri uri) =>
            uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
        return string.Equals(Host(first), Host(second), StringComparison.OrdinalIgnoreCase);
    }

    private void OnWebsiteHistoryChanged(object? sender, object e) => UpdateWebsiteNavigation();

    private void OnWebsiteSourceChanged(object? sender, CoreWebView2SourceChangedEventArgs e) =>
        UpdateWebsiteNavigation();

    private void UpdateWebsiteNavigation()
    {
        if (_closed)
        {
            return;
        }

        var account = _visibleAccountId is Guid id
            ? AccountStore.Accounts.FirstOrDefault(item => item.Id == id)
            : null;
        if (account is not { IsWebsite: true } || _visibleWorkspace == WorkspaceKind.Calendar)
        {
            WebsiteNavigationButtons.Visibility = Visibility.Collapsed;
            WebsiteBackButton.IsEnabled = false;
            WebsiteForwardButton.IsEnabled = false;
            return;
        }

        WebsiteNavigationButtons.Visibility = Visibility.Visible;
        var core = ActiveWebView?.CoreWebView2;
        WebsiteBackButton.IsEnabled = core?.CanGoBack == true;
        WebsiteForwardButton.IsEnabled = core?.CanGoForward == true;
    }

    private void OnWebsiteBackClick(object sender, RoutedEventArgs e)
    {
        if (IsWebsiteVisible && ActiveWebView?.CoreWebView2 is { CanGoBack: true } core)
        {
            core.GoBack();
        }
    }

    private void OnWebsiteForwardClick(object sender, RoutedEventArgs e)
    {
        if (IsWebsiteVisible && ActiveWebView?.CoreWebView2 is { CanGoForward: true } core)
        {
            core.GoForward();
        }
    }

    private void OnWebsiteReloadClick(object sender, RoutedEventArgs e)
    {
        if (IsWebsiteVisible)
        {
            ActiveWebView?.CoreWebView2?.Reload();
        }
    }

    private void OnWebsiteHomeClick(object sender, RoutedEventArgs e)
    {
        if (IsWebsiteVisible &&
            _visibleAccountId is Guid id &&
            AccountStore.Accounts.FirstOrDefault(account => account.Id == id) is Account account &&
            WebsiteUrl.TryNormalize(account.Url, out var url))
        {
            ActiveWebView?.CoreWebView2?.Navigate(url);
        }
    }

    private void OnMailTitleChanged(object? sender, object e)
    {
        if (sender is not CoreWebView2 core || FindAccountId(core) is not Guid accountId)
        {
            return;
        }

        _unreadByAccount[accountId] = UnreadMail.FromTitle(core.DocumentTitle) ?? 0;
        ApplyUnreadChrome();
        if (_visibleAccountId == accountId)
        {
            ApplyWindowTitle();
        }
    }

    private void ApplyWindowTitle()
    {
        var account = AccountStore.SelectedAccount;
        if (account is null)
        {
            Title = "Kea";
            return;
        }

        var unread = _visibleAccountId is Guid id && _unreadByAccount.TryGetValue(id, out var count)
            ? count
            : 0;
        if (account.IsWebsite)
        {
            Title = $"Kea — {account.AccountName}";
            return;
        }

        var workspace = _visibleWorkspace == WorkspaceKind.Calendar ? "Calendar" : "Gmail";
        Title = unread > 0
            ? $"Kea — {account.AccountName} — {workspace} ({unread})"
            : $"Kea — {account.AccountName} — {workspace}";
    }

    private void ApplyUnreadChrome()
    {
        var unread = _unreadByAccount.Values.Sum();
        _trayIcon.Text = unread > 0
            ? unread == 1 ? "Kea — 1 unread" : $"Kea — {unread} unread"
            : "Kea";
        TaskbarInfo.Overlay = unread > 0 ? CreateUnreadBadge(unread) : null;
        TaskbarInfo.Description = unread > 0
            ? unread == 1 ? "1 unread message" : $"{unread} unread messages"
            : "Kea";
    }

    private static ImageSource CreateUnreadBadge(int count)
    {
        var label = count > 99 ? "99+" : count.ToString();
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xD9, 0x30, 0x25)), null, new Point(8, 8), 8, 8);
            var text = new FormattedText(
                label,
                System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface("Segoe UI"),
                label.Length > 2 ? 7 : 9,
                Brushes.White,
                1.0);
            context.DrawText(text, new Point((16 - text.Width) / 2, (16 - text.Height) / 2));
        }

        var bitmap = new RenderTargetBitmap(16, 16, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private void QueuePlacementSave()
    {
        if (!IsLoaded)
        {
            return;
        }

        _placementTimer.Stop();
        _placementTimer.Start();
    }

    private void OnPlacementTimerTick(object? sender, EventArgs e)
    {
        _placementTimer.Stop();
        if (IsVisible)
        {
            WindowPlacementStore.Save(this, _settings);
        }
    }

    private WebView2? FindView(CoreWebView2 core)
    {
        foreach (var views in _views.Values)
        {
            if (views.Mail.CoreWebView2 == core)
            {
                return views.Mail;
            }

            if (views.Calendar is not null && views.Calendar.CoreWebView2 == core)
            {
                return views.Calendar;
            }
        }

        return _popups.FirstOrDefault(popup => popup.Core == core)?.BrowserView;
    }

    private static SettingsStore LoadSettings()
    {
        var settings = new SettingsStore();
        settings.Load();
        return settings;
    }

    private sealed class AccountViews(WebView2 mail, WebView2? calendar)
    {
        public WebView2 Mail { get; } = mail;

        public WebView2? Calendar { get; } = calendar;
    }
}
