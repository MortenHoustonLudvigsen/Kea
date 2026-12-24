using System.Windows;
using System.Windows.Threading;
using Kea.Services;

namespace Kea;

public partial class App : Application
{
    public const string MutexName = AppIdentity.MutexName;
    public const string ActivateEventName = AppIdentity.ActivateEventName;

    private Mutex? _mutex;
    private EventWaitHandle? _activateEvent;
    private CancellationTokenSource? _activateCts;
    private bool _ownsMutex;
    private LaunchRequest? _startupLaunch;

    public static App CurrentApp => (App)Current;

    protected override void OnStartup(StartupEventArgs e)
    {
        _startupLaunch = LaunchRequest.FromArguments(e.Args);

        if (!TryAcquireSingleInstance())
        {
            if (_startupLaunch is not null)
            {
                LaunchRequest.WritePending(_startupLaunch);
            }

            SignalExistingInstance();
            Shutdown();
            return;
        }

        StartActivationListener();
        NotificationBridge.RegisterDesktopActivation(OnToastActivated);
        ThemeManager.Apply();
        base.OnStartup(e);

        var settings = new SettingsStore();
        settings.Load();
        MailAppRegistration.Apply(settings);

        var window = new MainWindow(new AccountStore(), new ProfileHost(), settings);
        MainWindow = window;
        window.Show();
        if (_startupLaunch is not null)
        {
            window.QueueLaunch(_startupLaunch);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _activateCts?.Cancel();
        _activateEvent?.Dispose();
        _activateCts?.Dispose();

        if (_ownsMutex)
        {
            try
            {
                _mutex?.ReleaseMutex();
            }
            catch (ApplicationException)
            {
            }
        }

        _mutex?.Dispose();
        base.OnExit(e);
    }

    public void RestoreMainWindow()
    {
        if (MainWindow is MainWindow window)
        {
            window.RestoreFromTray();
            window.HandlePendingLaunch();
        }
    }

    private void OnToastActivated(Microsoft.Toolkit.Uwp.Notifications.ToastNotificationActivatedEventArgsCompat e)
    {
        if (DownloadBridge.TryHandleToast(e.Argument))
        {
            return;
        }

        Dispatcher.BeginInvoke(RestoreMainWindow, DispatcherPriority.Normal);
    }

    private bool TryAcquireSingleInstance()
    {
        try
        {
            _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
            _ownsMutex = createdNew;
            return createdNew;
        }
        catch (AbandonedMutexException ex)
        {
            _mutex = ex.Mutex;
            _ownsMutex = true;
            return true;
        }
    }

    private static void SignalExistingInstance()
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                using var activate = EventWaitHandle.OpenExisting(ActivateEventName);
                activate.Set();
                return;
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                Thread.Sleep(50);
            }
        }
    }

    private void StartActivationListener()
    {
        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        _activateCts = new CancellationTokenSource();
        var token = _activateCts.Token;

        _ = Task.Run(() =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (_activateEvent.WaitOne(TimeSpan.FromMilliseconds(400)))
                    {
                        Dispatcher.BeginInvoke(RestoreMainWindow, DispatcherPriority.Normal);
                    }
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
            }
        }, token);
    }
}
