using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Toolkit.Uwp.Notifications;
using Microsoft.Web.WebView2.Core;
using Windows.UI.Notifications;

namespace Kea.Services;

/// <summary>
/// Saves WebView2 downloads inside Kea. The save dialog starts in the user's
/// Downloads folder, and a Windows toast reports when the file is written.
/// </summary>
public sealed class DownloadBridge
{
    private readonly Func<Window?> _ownerProvider;
    private readonly SemaphoreSlim _dialogGate = new(1, 1);
    private readonly HashSet<CoreWebView2> _attached = [];

    public DownloadBridge(Func<Window?> ownerProvider)
    {
        _ownerProvider = ownerProvider ?? throw new ArgumentNullException(nameof(ownerProvider));
    }

    public event EventHandler<CoreWebView2>? DownloadStarted;

    public event EventHandler<DownloadFinishedEventArgs>? DownloadFinished;

    public void Attach(CoreWebView2 core)
    {
        ArgumentNullException.ThrowIfNull(core);
        if (!_attached.Add(core))
        {
            return;
        }

        core.DownloadStarting += OnDownloadStarting;
    }

    public void Detach(CoreWebView2 core)
    {
        ArgumentNullException.ThrowIfNull(core);
        if (!_attached.Remove(core))
        {
            return;
        }

        try
        {
            core.DownloadStarting -= OnDownloadStarting;
        }
        catch (Exception)
        {
            // The popup WebView can already be disposed when its window closes.
        }
    }

    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        if (sender is not CoreWebView2 core)
        {
            return;
        }

        DownloadStarted?.Invoke(this, core);

        var deferral = e.GetDeferral();
        var operation = e.DownloadOperation;
        var suggestedPath = e.ResultFilePath;
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            e.Cancel = true;
            deferral.Complete();
            return;
        }

        _ = dispatcher.InvokeAsync(async () =>
        {
            try
            {
                await PromptAndStartAsync(core, e, operation, suggestedPath).ConfigureAwait(true);
            }
            catch (Exception)
            {
                e.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        });
    }

    private async Task PromptAndStartAsync(
        CoreWebView2 core,
        CoreWebView2DownloadStartingEventArgs e,
        CoreWebView2DownloadOperation operation,
        string? suggestedPath)
    {
        await _dialogGate.WaitAsync().ConfigureAwait(true);
        try
        {
            var owner = _ownerProvider();
            if (owner is MainWindow main)
            {
                main.RestoreFromTray();
            }
            else
            {
                owner?.Activate();
            }

            var fileName = SafeFileName(suggestedPath, operation.Uri);
            var downloads = GetDownloadsFolder();
            Directory.CreateDirectory(downloads);

            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Save download",
                FileName = fileName,
                InitialDirectory = downloads,
                OverwritePrompt = true,
                AddExtension = true,
                Filter = BuildFilter(fileName)
            };

            var accepted = owner is { IsVisible: true }
                ? dialog.ShowDialog(owner)
                : dialog.ShowDialog();

            if (accepted != true || string.IsNullOrWhiteSpace(dialog.FileName))
            {
                e.Cancel = true;
                e.Handled = true;
                DownloadFinished?.Invoke(this, new DownloadFinishedEventArgs(core, null, cancelled: true));
                return;
            }

            var destination = Path.GetFullPath(dialog.FileName);
            var directory = Path.GetDirectoryName(destination);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            e.ResultFilePath = destination;
            e.Handled = true;
            WatchDownload(core, operation, destination);
        }
        finally
        {
            _dialogGate.Release();
        }
    }

    private void WatchDownload(CoreWebView2 core, CoreWebView2DownloadOperation operation, string destination)
    {
        void OnStateChanged(object? sender, object e)
        {
            if (operation.State == CoreWebView2DownloadState.InProgress)
            {
                return;
            }

            operation.StateChanged -= OnStateChanged;
            var completed = operation.State == CoreWebView2DownloadState.Completed;
            var cancelled = operation.State == CoreWebView2DownloadState.Interrupted &&
                            operation.InterruptReason == CoreWebView2DownloadInterruptReason.UserCanceled;

            if (completed)
            {
                ShowToast("Download complete", Path.GetFileName(destination), destination);
            }
            else if (!cancelled)
            {
                ShowToast("Download failed", Path.GetFileName(destination), destination: null);
            }

            DownloadFinished?.Invoke(
                this,
                new DownloadFinishedEventArgs(core, completed ? destination : null, cancelled));
        }

        operation.StateChanged += OnStateChanged;
        if (operation.State != CoreWebView2DownloadState.InProgress)
        {
            OnStateChanged(operation, EventArgs.Empty);
        }
    }

    private static void ShowToast(string title, string fileName, string? destination)
    {
        try
        {
            var builder = new ToastContentBuilder()
                .AddText(title)
                .AddText(fileName);

            if (!string.IsNullOrWhiteSpace(destination))
            {
                builder.AddArgument("downloadPath", destination);
            }

            var toast = new ToastNotification(builder.GetToastContent().GetXml())
            {
                Tag = Guid.NewGuid().ToString("N"),
                Group = "KeaDownloads"
            };
            if (!string.IsNullOrWhiteSpace(destination))
            {
                toast.Activated += (_, _) => RevealInExplorer(destination);
            }

            ToastNotificationManagerCompat.CreateToastNotifier().Show(toast);
        }
        catch (Exception)
        {
            // A missing toast host should not cancel a finished download.
        }
    }

    public static void RevealInExplorer(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "/select,\"" + path + "\"",
                    UseShellExecute = true
                });
                return;
            }

            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = directory,
                    UseShellExecute = true
                });
            }
        }
        catch (Exception)
        {
        }
    }

    public static bool TryHandleToast(string argument)
    {
        var args = ToastArguments.Parse(argument);
        if (!args.TryGetValue("downloadPath", out var path) || string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        RevealInExplorer(path);
        return true;
    }

    private static string SafeFileName(string? suggestedPath, string? uri)
    {
        var name = string.IsNullOrWhiteSpace(suggestedPath) ? null : Path.GetFileName(suggestedPath);
        if (string.IsNullOrWhiteSpace(name) &&
            Uri.TryCreate(uri, UriKind.Absolute, out var parsed))
        {
            name = Path.GetFileName(parsed.LocalPath);
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            name = "download";
        }

        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(invalid, '_');
        }

        return name;
    }

    private static string BuildFilter(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        if (string.IsNullOrWhiteSpace(extension) || extension == ".")
        {
            return "All files (*.*)|*.*";
        }

        var trimmed = extension.TrimStart('.');
        return $"{trimmed.ToUpperInvariant()} files (*{extension})|*{extension}|All files (*.*)|*.*";
    }

    private static string GetDownloadsFolder()
    {
        var downloadsId = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        var hr = SHGetKnownFolderPath(downloadsId, 0, IntPtr.Zero, out var pointer);
        try
        {
            if (hr == 0 && pointer != IntPtr.Zero)
            {
                var path = Marshal.PtrToStringUni(pointer);
                if (!string.IsNullOrWhiteSpace(path))
                {
                    return path;
                }
            }
        }
        finally
        {
            if (pointer != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(pointer);
            }
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads");
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(
        [MarshalAs(UnmanagedType.LPStruct)] Guid rfid,
        uint dwFlags,
        IntPtr hToken,
        out IntPtr ppszPath);
}

public sealed class DownloadFinishedEventArgs(CoreWebView2 core, string? path, bool cancelled) : EventArgs
{
    public CoreWebView2 Core { get; } = core;

    public string? Path { get; } = path;

    public bool Cancelled { get; } = cancelled;
}
