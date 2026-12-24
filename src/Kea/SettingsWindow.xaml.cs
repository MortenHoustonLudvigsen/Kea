using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Kea.Models;
using Kea.Services;

namespace Kea;

public partial class SettingsWindow : Window
{
    private static readonly string[] Palette =
    [
        "#4C8BF5",
        "#E06C75",
        "#98C379",
        "#E5C07B",
        "#C678DD",
        "#56B6C2",
        "#D19A66",
        "#61AFEF"
    ];

    private readonly MainWindow _owner;
    private bool _suppressTheme;

    public SettingsWindow(MainWindow owner)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        InitializeComponent();
        Loaded += OnLoaded;
        owner.AccountStore.Changed += OnAccountsChanged;
    }

    protected override void OnClosed(EventArgs e)
    {
        _owner.AccountStore.Changed -= OnAccountsChanged;
        base.OnClosed(e);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        _suppressTheme = true;
        try
        {
            LightThemeRadio.IsChecked = ThemeManager.Current == AppTheme.Light;
            DarkThemeRadio.IsChecked = ThemeManager.Current != AppTheme.Light;
        }
        finally
        {
            _suppressTheme = false;
        }

        VersionText.Text = $"Kea {new UpdateChecker().CurrentVersion}";
        RefreshAccounts();
        MarkdownButton.IsEnabled = _owner.IsMailWorkspace;
    }

    private void OnAccountsChanged(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(RefreshAccounts);
    }

    private void RefreshAccounts()
    {
        AccountColorList.ItemsSource = _owner.AccountStore.Accounts
            .Select(account => new AccountColorItem(account.Id, account.DisplayName, account.Color, Palette))
            .ToList();
        MarkdownButton.IsEnabled = _owner.IsMailWorkspace;
    }

    private void OnLightThemeChecked(object sender, RoutedEventArgs e)
    {
        if (_suppressTheme)
        {
            return;
        }

        _owner.ApplyTheme(AppTheme.Light);
        StatusText.Text = "Light mode is on.";
    }

    private void OnDarkThemeChecked(object sender, RoutedEventArgs e)
    {
        if (_suppressTheme)
        {
            return;
        }

        _owner.ApplyTheme(AppTheme.Dark);
        StatusText.Text = "Dark mode is on.";
    }

    private void OnColorSwatchClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string color } button)
        {
            return;
        }

        var item = FindAccountItem(button);
        if (item is null)
        {
            return;
        }

        _owner.AccountStore.SetColor(item.Id, color);
        StatusText.Text = $"{item.DisplayName} color updated.";
    }

    private static AccountColorItem? FindAccountItem(DependencyObject start)
    {
        var current = start;
        while (current is not null)
        {
            if (current is FrameworkElement { DataContext: AccountColorItem item })
            {
                return item;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private async void OnMarkdownClick(object sender, RoutedEventArgs e)
    {
        await _owner.ToggleMarkdownAsync().ConfigureAwait(true);
        StatusText.Text = "Markdown toggled.";
    }

    private async void OnRemoveAccountClick(object sender, RoutedEventArgs e)
    {
        await _owner.RemoveSelectedAccountAsync().ConfigureAwait(true);
        RefreshAccounts();
    }

    private void OnExtensionsClick(object sender, RoutedEventArgs e)
    {
        _owner.OpenExtensions();
    }

    private async void OnCheckForUpdatesClick(object sender, RoutedEventArgs e)
    {
        await _owner.CheckForUpdatesFromUiAsync().ConfigureAwait(true);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private sealed record AccountColorItem(Guid Id, string DisplayName, string Color, IReadOnlyList<string> Palette);
}
