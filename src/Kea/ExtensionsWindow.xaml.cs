using System.Windows;
using System.Windows.Data;
using Kea.Models;
using Kea.Services;
using Microsoft.Win32;
using Microsoft.Web.WebView2.Core;

namespace Kea;

public partial class ExtensionsWindow : Window
{
    private readonly ExtensionLoader _loader;
    private readonly CoreWebView2? _profileView;

    public ExtensionsWindow(ExtensionLoader loader, CoreWebView2? profileView)
    {
        _loader = loader ?? throw new ArgumentNullException(nameof(loader));
        _profileView = profileView;

        if (!Resources.Contains("EnabledLabelConverter"))
        {
            Resources.Add("EnabledLabelConverter", new EnabledLabelConverter());
        }

        InitializeComponent();
        Loaded += OnLoaded;
        _loader.Changed += OnLoaderChanged;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        RefreshList();
        await RefreshInstalledAsync().ConfigureAwait(true);
    }

    protected override void OnClosed(EventArgs e)
    {
        _loader.Changed -= OnLoaderChanged;
        base.OnClosed(e);
    }

    private void OnLoaderChanged(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(RefreshList);
    }

    private void RefreshList()
    {
        var selectedId = (ExtensionList.SelectedItem as ExtensionEntry)?.Id;
        ExtensionList.ItemsSource = null;
        ExtensionList.ItemsSource = _loader.Extensions;
        if (selectedId is Guid id)
        {
            ExtensionList.SelectedItem = _loader.Extensions.FirstOrDefault(entry => entry.Id == id);
        }

        UpdateButtons();
    }

    private async Task RefreshInstalledAsync()
    {
        var installed = await _loader.GetInstalledAsync(_profileView).ConfigureAwait(true);
        if (installed.Count == 0)
        {
            InstalledText.Text = "Installed in the current account profile: none.";
            return;
        }

        var names = installed.Select(item =>
            item.IsEnabled ? item.Name : $"{item.Name} (disabled)");
        InstalledText.Text = "Installed in the current account profile: " + string.Join(", ", names);
    }

    private void OnSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var selected = ExtensionList.SelectedItem as ExtensionEntry;
        EnableButton.IsEnabled = selected is { Enabled: false };
        DisableButton.IsEnabled = selected is { Enabled: true };
        RemoveButton.IsEnabled = selected is not null;
    }

    private async void OnAddPackageClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose a ZIP or CRX extension",
            Filter = "Extension packages (*.zip;*.crx)|*.zip;*.crx|ZIP files (*.zip)|*.zip|CRX files (*.crx)|*.crx",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FileName))
        {
            return;
        }

        await AddFromPathAsync(dialog.FileName).ConfigureAwait(true);
    }

    private async void OnAddFolderClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose an unpacked extension folder"
        };

        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            return;
        }

        await AddFromPathAsync(dialog.FolderName).ConfigureAwait(true);
    }

    private async Task AddFromPathAsync(string path)
    {
        try
        {
            var entry = await _loader.AddFromPathAsync(path).ConfigureAwait(true);
            StatusText.Text = $"Added {entry.Name}.";
            RefreshList();
            await RefreshInstalledAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private async void OnEnableClick(object sender, RoutedEventArgs e)
    {
        if (ExtensionList.SelectedItem is not ExtensionEntry entry)
        {
            return;
        }

        await _loader.SetEnabledAsync(entry.Id, true).ConfigureAwait(true);
        StatusText.Text = $"Enabled {entry.Name}.";
        await RefreshInstalledAsync().ConfigureAwait(true);
    }

    private async void OnDisableClick(object sender, RoutedEventArgs e)
    {
        if (ExtensionList.SelectedItem is not ExtensionEntry entry)
        {
            return;
        }

        await _loader.SetEnabledAsync(entry.Id, false).ConfigureAwait(true);
        StatusText.Text = $"Disabled {entry.Name}.";
        await RefreshInstalledAsync().ConfigureAwait(true);
    }

    private async void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        if (ExtensionList.SelectedItem is not ExtensionEntry entry)
        {
            return;
        }

        var removePrompt = entry.OwnedByKea
            ? $"Remove {entry.Name} from Kea? Kea will delete the copy it unpacked into its data folder."
            : $"Remove {entry.Name} from Kea? The unpacked folder on disk is left in place.";
        var result = MessageBox.Show(
            this,
            removePrompt,
            "Remove extension",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        await _loader.RemoveAsync(entry.Id).ConfigureAwait(true);
        StatusText.Text = $"Removed {entry.Name}.";
        await RefreshInstalledAsync().ConfigureAwait(true);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private sealed class EnabledLabelConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            value is true ? "Enabled" : "Disabled";

        public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
