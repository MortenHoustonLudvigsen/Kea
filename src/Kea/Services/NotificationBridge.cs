using System.Collections.Concurrent;
using Kea.Models;
using Microsoft.Toolkit.Uwp.Notifications;
using Microsoft.Web.WebView2.Core;
using Windows.UI.Notifications;

namespace Kea.Services;

/// <summary>
/// Grants WebView2 notification permission and forwards Gmail and Calendar
/// web notifications to native Windows toasts.
/// </summary>
public sealed class NotificationBridge
{
    private readonly ConcurrentDictionary<CoreWebView2, Account> _accounts = new();
    private readonly ConcurrentDictionary<string, PendingToast> _pending = new();
    private bool _desktopRegistered;

    public event EventHandler<NotificationActivatedEventArgs>? Activated;

    public static void RegisterDesktopActivation(OnActivated handler)
    {
        ToastNotificationManagerCompat.OnActivated += handler;
    }

    public void RegisterDesktopNotifications()
    {
        if (_desktopRegistered)
        {
            return;
        }

        _desktopRegistered = true;
        ToastNotificationManagerCompat.OnActivated += OnDesktopActivated;
    }

    public void Attach(CoreWebView2 core, Account account)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(account);

        Detach(core);
        _accounts[core] = account;
        core.PermissionRequested += OnPermissionRequested;
        core.NotificationReceived += OnNotificationReceived;
        _ = GrantNotificationPermissionAsync(core);
    }

    public void Detach(CoreWebView2 core)
    {
        ArgumentNullException.ThrowIfNull(core);

        try
        {
            core.PermissionRequested -= OnPermissionRequested;
            core.NotificationReceived -= OnNotificationReceived;
        }
        catch (Exception)
        {
            // The popup WebView can already be disposed when its window closes.
        }

        _accounts.TryRemove(core, out _);
    }

    private static async Task GrantNotificationPermissionAsync(CoreWebView2 core)
    {
        try
        {
            await core.Profile.SetPermissionStateAsync(
                CoreWebView2PermissionKind.Notifications,
                "https://mail.google.com",
                CoreWebView2PermissionState.Allow).ConfigureAwait(true);
            await core.Profile.SetPermissionStateAsync(
                CoreWebView2PermissionKind.Notifications,
                "https://calendar.google.com",
                CoreWebView2PermissionState.Allow).ConfigureAwait(true);
        }
        catch (Exception)
        {
            // Permission can still be granted from PermissionRequested.
        }
    }

    private void OnPermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        if (e.PermissionKind != CoreWebView2PermissionKind.Notifications)
        {
            return;
        }

        if (NavigationGuard.IsGoogleNotificationOrigin(e.Uri) ||
            NavigationGuard.IsAllowedInApp(e.Uri))
        {
            e.State = CoreWebView2PermissionState.Allow;
            e.Handled = true;
        }
    }

    private void OnNotificationReceived(object? sender, CoreWebView2NotificationReceivedEventArgs e)
    {
        if (sender is not CoreWebView2 core || !_accounts.TryGetValue(core, out var account))
        {
            return;
        }

        e.Handled = true;
        var notification = e.Notification;
        var toastId = Guid.NewGuid().ToString("N");
        var workspace = NavigationGuard.WorkspaceForUri(e.SenderOrigin) ?? WorkspaceKind.Mail;

        var pending = new PendingToast(toastId, account.Id, workspace, notification);
        _pending[toastId] = pending;
        notification.CloseRequested += (_, _) => CloseToast(pending, reportClosed: false);

        try
        {
            var title = string.IsNullOrWhiteSpace(notification.Title)
                ? account.DisplayName
                : notification.Title;
            var body = notification.Body ?? string.Empty;
            var builder = new ToastContentBuilder()
                .AddArgument("toastId", toastId)
                .AddArgument("accountId", account.Id.ToString("D"))
                .AddArgument("workspace", workspace.ToString())
                .AddText(title);

            if (!string.IsNullOrWhiteSpace(body))
            {
                builder.AddText(body);
            }

            if (notification.IsSilent)
            {
                builder.AddAudio(new ToastAudio { Silent = true });
            }

            var toast = new ToastNotification(builder.GetToastContent().GetXml())
            {
                Tag = toastId,
                Group = "Kea"
            };
            toast.Activated += (_, _) => HandleToastActivated(toastId);
            toast.Dismissed += (_, _) => HandleToastDismissed(toastId);
            toast.Failed += (_, _) => HandleToastDismissed(toastId);

            ToastNotificationManagerCompat.CreateToastNotifier().Show(toast);
            pending.Toast = toast;
            notification.ReportShown();
        }
        catch (Exception)
        {
            try
            {
                notification.ReportShown();
                notification.ReportClosed();
            }
            catch (Exception)
            {
            }

            _pending.TryRemove(toastId, out _);
        }
    }

    private void OnDesktopActivated(ToastNotificationActivatedEventArgsCompat e)
    {
        var args = ToastArguments.Parse(e.Argument);
        if (!args.TryGetValue("toastId", out var toastId))
        {
            return;
        }

        HandleToastActivated(toastId);
    }

    private void HandleToastActivated(string toastId)
    {
        if (!_pending.TryRemove(toastId, out var pending))
        {
            return;
        }

        try
        {
            pending.Notification.ReportClicked();
            pending.Notification.ReportClosed();
        }
        catch (Exception)
        {
        }

        Activated?.Invoke(
            this,
            new NotificationActivatedEventArgs(pending.AccountId, pending.Workspace));
    }

    private void HandleToastDismissed(string toastId)
    {
        if (!_pending.TryRemove(toastId, out var pending))
        {
            return;
        }

        try
        {
            pending.Notification.ReportClosed();
        }
        catch (Exception)
        {
        }
    }

    private void CloseToast(PendingToast pending, bool reportClosed)
    {
        _pending.TryRemove(pending.ToastId, out _);
        try
        {
            if (pending.Toast is not null)
            {
                ToastNotificationManagerCompat.History.Remove(pending.Toast.Tag, pending.Toast.Group);
            }
        }
        catch (Exception)
        {
        }

        if (reportClosed)
        {
            try
            {
                pending.Notification.ReportClosed();
            }
            catch (Exception)
            {
            }
        }
    }

    private sealed class PendingToast(
        string toastId,
        Guid accountId,
        WorkspaceKind workspace,
        CoreWebView2Notification notification)
    {
        public string ToastId { get; } = toastId;

        public Guid AccountId { get; } = accountId;

        public WorkspaceKind Workspace { get; } = workspace;

        public CoreWebView2Notification Notification { get; } = notification;

        public ToastNotification? Toast { get; set; }
    }
}

public sealed class NotificationActivatedEventArgs(Guid accountId, WorkspaceKind workspace) : EventArgs
{
    public Guid AccountId { get; } = accountId;

    public WorkspaceKind Workspace { get; } = workspace;
}
