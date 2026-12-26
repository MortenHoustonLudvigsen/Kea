using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kea.Models;
using Kea.Services;

namespace Kea;

public partial class SettingsWindow : Window
{
    private static readonly string[] Palette =
    [
        "#4C8BF5",
        "#578BD3",
        "#E06C75",
        "#D4594F",
        "#98C379",
        "#64B10A",
        "#E5C07B",
        "#E1B008",
        "#C678DD",
        "#857ACC",
        "#56B6C2",
        "#47C4BE",
        "#D19A66",
        "#E38624",
        "#61AFEF",
        "#3B4E7E"
    ];

    private readonly MainWindow _owner;
    private bool _suppressPicker;
    private Guid? _selectedAccountId;
    private double _hue;
    private double _saturation = 1;
    private double _value = 1;
    private bool _draggingSv;

    public SettingsWindow(MainWindow owner)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        InitializeComponent();
        Loaded += OnLoaded;
        owner.AccountStore.Changed += OnAccountsChanged;
        owner.WebsiteAvatars.Changed += OnWebsiteAvatarsChanged;
        PresetSwatchList.ItemsSource = Palette;
        HueTrack.Fill = CreateHueBrush();
    }

    protected override void OnClosed(EventArgs e)
    {
        _owner.AccountStore.Changed -= OnAccountsChanged;
        _owner.WebsiteAvatars.Changed -= OnWebsiteAvatarsChanged;
        base.OnClosed(e);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        var version = $"Kea {new UpdateChecker().CurrentVersion}";
        VersionText.Text = version;
        VersionDetailText.Text = version;
        StartWithWindowsCheck.IsChecked = _owner.Settings.StartWithWindows;
        ReverseConversationsSwitch.IsChecked = _owner.Settings.ReverseConversations;
        RefreshAccounts();
        ShowGeneral();
    }

    private void OnAccountsChanged(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            RefreshAccounts();
            if (_selectedAccountId is Guid id &&
                _owner.AccountStore.Accounts.All(account => account.Id != id))
            {
                ShowGeneral();
            }
            else if (AccountPane.Visibility == Visibility.Visible)
            {
                ShowAccount(_selectedAccountId);
            }
        });
    }

    private void OnWebsiteAvatarsChanged(object? sender, EventArgs e) => RefreshAccounts();

    private void RefreshAccounts()
    {
        var selectedNav = TryFindResource("SelectedBrush") as Brush ?? Brushes.Transparent;
        var accounts = _owner.AccountStore.Accounts;
        AccountNavList.ItemsSource = accounts
            .Select((account, index) => new AccountNavItem(
                account.Id,
                account.AccountName,
                account.Color,
                account.Id == _selectedAccountId ? selectedNav : Brushes.Transparent,
                account.IsWebsite ? _owner.WebsiteAvatars.Get(account) : null,
                account.IsWebsite ? account.Url ?? account.AccountName : account.AccountName,
                index > 0,
                index < accounts.Count - 1))
            .ToList();
        MarkdownButton.IsEnabled = _owner.IsMailWorkspace &&
                                   _owner.AccountStore.SelectedAccount is not { IsWebsite: true };
    }

    private void OnMoveAccountUpClick(object sender, RoutedEventArgs e) => MoveAccount(sender, -1);

    private void OnMoveAccountDownClick(object sender, RoutedEventArgs e) => MoveAccount(sender, 1);

    private void MoveAccount(object sender, int offset)
    {
        if (sender is not Button { Tag: Guid id })
        {
            return;
        }

        var hadFocus = sender is Button { IsKeyboardFocusWithin: true };
        try
        {
            if (!_owner.AccountStore.Move(id, offset))
            {
                return;
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            StatusText.Text = $"Could not save the account order. {ex.Message}";
            return;
        }

        StatusText.Text = "Account order saved.";
        if (hadFocus)
        {
            AccountNavList.UpdateLayout();
            var index = _owner.AccountStore.Accounts.ToList().FindIndex(account => account.Id == id);
            if (index >= 0 &&
                AccountNavList.ItemContainerGenerator.ContainerFromIndex(index) is DependencyObject container)
            {
                var buttons = FindMoveButtons(container).ToList();
                if (buttons.Count == 2)
                {
                    var preferred = buttons[offset < 0 ? 0 : 1];
                    var alternate = buttons[offset < 0 ? 1 : 0];
                    (preferred.IsEnabled ? preferred : alternate).Focus();
                }
            }
        }
    }

    private static IEnumerable<Button> FindMoveButtons(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is Button button &&
                ReferenceEquals(button.Style, button.TryFindResource("AccountMoveButtonStyle")))
            {
                yield return button;
            }

            foreach (var nested in FindMoveButtons(child))
            {
                yield return nested;
            }
        }
    }

    private void OnGeneralNavClick(object sender, RoutedEventArgs e) => ShowGeneral();

    private void OnMailNavClick(object sender, RoutedEventArgs e) => ShowPane(MailPane, MailNavButton);

    private void OnExtensionsNavClick(object sender, RoutedEventArgs e)
    {
        ReverseConversationsSwitch.IsChecked = _owner.Settings.ReverseConversations;
        ShowPane(ExtensionsPane, ExtensionsNavButton);
    }

    private void OnUpdatesNavClick(object sender, RoutedEventArgs e) => ShowPane(UpdatesPane, UpdatesNavButton);

    private void OnAccountNavClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Guid id })
        {
            ShowAccount(id);
        }
    }

    private async void OnAddAccountClick(object sender, RoutedEventArgs e)
    {
        var added = await _owner.AddAccountFromUiAsync(this).ConfigureAwait(true);
        if (added is not null)
        {
            ShowAccount(added.Id);
        }
    }

    private void ShowGeneral()
    {
        _selectedAccountId = null;
        ShowPane(GeneralPane, GeneralNavButton);
        RefreshAccounts();
    }

    private void ShowAccount(Guid? accountId)
    {
        if (accountId is not Guid id)
        {
            ShowGeneral();
            return;
        }

        var account = _owner.AccountStore.Accounts.FirstOrDefault(item => item.Id == id);
        if (account is null)
        {
            ShowGeneral();
            return;
        }

        _selectedAccountId = id;
        AccountEmailText.Text = account.AccountName;
        AccountEmailText.ToolTip = account.AccountName;
        AccountWebsiteText.Text = account.IsWebsite ? $"Website: {account.Url}" : "";
        AccountWebsiteText.Visibility = account.IsWebsite ? Visibility.Visible : Visibility.Collapsed;
        AccountColorLabel.Text = account.IsWebsite ? "Select Header Color:" : "Select Account Color:";
        AccountColorHint.Visibility = account.IsWebsite ? Visibility.Visible : Visibility.Collapsed;
        ShowPane(AccountPane, null);
        LoadPicker(account.Color);
        RefreshAccounts();
    }

    private void ShowPane(UIElement pane, Button? navButton)
    {
        GeneralPane.Visibility = pane == GeneralPane ? Visibility.Visible : Visibility.Collapsed;
        AccountPane.Visibility = pane == AccountPane ? Visibility.Visible : Visibility.Collapsed;
        MailPane.Visibility = pane == MailPane ? Visibility.Visible : Visibility.Collapsed;
        ExtensionsPane.Visibility = pane == ExtensionsPane ? Visibility.Visible : Visibility.Collapsed;
        UpdatesPane.Visibility = pane == UpdatesPane ? Visibility.Visible : Visibility.Collapsed;

        var selected = TryFindResource("SelectedBrush") as Brush ?? Brushes.Transparent;
        foreach (var button in new[] { GeneralNavButton, MailNavButton, ExtensionsNavButton, UpdatesNavButton })
        {
            button.Background = button == navButton ? selected : Brushes.Transparent;
        }
    }

    private void LoadPicker(string hex)
    {
        var color = ThemeManager.ParseColor(hex);
        HsvColor.FromRgb(color, out _hue, out _saturation, out _value);
        _suppressPicker = true;
        try
        {
            HueSlider.Value = _hue;
        }
        finally
        {
            _suppressPicker = false;
        }

        RenderPicker();
    }

    private void RenderPicker()
    {
        var color = HsvColor.ToRgb(_hue, _saturation, _value);
        CurrentColorSwatch.Background = new SolidColorBrush(color);
        HexColorBox.Text = HsvColor.ToHex(color).ToLowerInvariant();
        SaturationBrightnessImage.Source = CreateSvBitmap(_hue);
        Canvas.SetLeft(SvCursor, (_saturation * SaturationBrightnessImage.Width) - 6);
        Canvas.SetTop(SvCursor, ((1 - _value) * SaturationBrightnessImage.Height) - 6);
        Canvas.SetLeft(HueCursor, (_hue / 360.0 * 256) - 7);
    }

    private void ApplyCurrentColor()
    {
        if (_selectedAccountId is not Guid id)
        {
            return;
        }

        var hex = HsvColor.ToHex(HsvColor.ToRgb(_hue, _saturation, _value));
        _owner.AccountStore.SetColor(id, hex);
        RenderPicker();
        StatusText.Text = "Account color updated.";
    }

    private void OnHueSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressPicker)
        {
            return;
        }

        _hue = HueSlider.Value;
        ApplyCurrentColor();
    }

    private void OnSvMouseDown(object sender, MouseButtonEventArgs e)
    {
        _draggingSv = true;
        SaturationBrightnessCanvas.CaptureMouse();
        UpdateSvFromMouse(e.GetPosition(SaturationBrightnessCanvas));
    }

    private void OnSvMouseMove(object sender, MouseEventArgs e)
    {
        if (_draggingSv)
        {
            UpdateSvFromMouse(e.GetPosition(SaturationBrightnessCanvas));
        }
    }

    private void OnSvMouseUp(object sender, MouseButtonEventArgs e)
    {
        _draggingSv = false;
        SaturationBrightnessCanvas.ReleaseMouseCapture();
    }

    private void UpdateSvFromMouse(Point point)
    {
        _saturation = Math.Clamp(point.X / SaturationBrightnessImage.Width, 0, 1);
        _value = 1 - Math.Clamp(point.Y / SaturationBrightnessImage.Height, 0, 1);
        ApplyCurrentColor();
    }

    private void OnHexColorLostFocus(object sender, RoutedEventArgs e) => ApplyHexField();

    private void OnHexColorKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ApplyHexField();
        }
    }

    private void ApplyHexField()
    {
        if (!HsvColor.TryParseHex(HexColorBox.Text, out var color))
        {
            RenderPicker();
            return;
        }

        HsvColor.FromRgb(color, out _hue, out _saturation, out _value);
        _suppressPicker = true;
        try
        {
            HueSlider.Value = _hue;
        }
        finally
        {
            _suppressPicker = false;
        }

        ApplyCurrentColor();
    }

    private void OnPresetSwatchClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string hex })
        {
            LoadPicker(hex);
            ApplyCurrentColor();
        }
    }

    private async void OnMarkdownClick(object sender, RoutedEventArgs e)
    {
        await _owner.ToggleMarkdownAsync().ConfigureAwait(true);
        StatusText.Text = "Markdown toggled.";
    }

    private async void OnRemoveAccountClick(object sender, RoutedEventArgs e)
    {
        if (_selectedAccountId is not Guid id)
        {
            return;
        }

        await _owner.RemoveAccountFromUiAsync(id).ConfigureAwait(true);
        RefreshAccounts();
        if (_owner.AccountStore.SelectedAccountId is Guid next)
        {
            ShowAccount(next);
        }
        else
        {
            ShowGeneral();
        }
    }

    private void OnExtensionsClick(object sender, RoutedEventArgs e) => _owner.OpenExtensions();

    private async void OnCheckForUpdatesClick(object sender, RoutedEventArgs e) =>
        await _owner.CheckForUpdatesFromUiAsync().ConfigureAwait(true);

    private void OnDefaultMailClick(object sender, RoutedEventArgs e)
    {
        MailAppRegistration.Apply(_owner.Settings);
        MailAppRegistration.OpenDefaultAppsSettings();
        StatusText.Text = "Choose Kea as the default email app in Windows Settings.";
    }

    private void OnStartWithWindowsClick(object sender, RoutedEventArgs e)
    {
        var enabled = StartWithWindowsCheck.IsChecked == true;
        _owner.Settings.SetStartWithWindows(enabled);
        MailAppRegistration.SetStartWithWindows(enabled);
    }

    private async void OnReverseConversationsClick(object sender, RoutedEventArgs e)
    {
        var enabled = ReverseConversationsSwitch.IsChecked == true;
        await _owner.SetReverseConversationsAsync(enabled).ConfigureAwait(true);
        StatusText.Text = enabled
            ? "Reverse conversation is on."
            : "Reverse conversation is off.";
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private static WriteableBitmap CreateSvBitmap(double hue)
    {
        const int width = 256;
        const int height = 140;
        var bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            var value = 1 - (y / (double)(height - 1));
            for (var x = 0; x < width; x++)
            {
                var saturation = x / (double)(width - 1);
                var color = HsvColor.ToRgb(hue, saturation, value);
                var index = ((y * width) + x) * 4;
                pixels[index] = color.B;
                pixels[index + 1] = color.G;
                pixels[index + 2] = color.R;
                pixels[index + 3] = 255;
            }
        }

        bitmap.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * 4, 0);
        return bitmap;
    }

    private static LinearGradientBrush CreateHueBrush()
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        brush.GradientStops.Add(new GradientStop(Colors.Red, 0));
        brush.GradientStops.Add(new GradientStop(Colors.Yellow, 0.17));
        brush.GradientStops.Add(new GradientStop(Colors.Lime, 0.33));
        brush.GradientStops.Add(new GradientStop(Colors.Cyan, 0.5));
        brush.GradientStops.Add(new GradientStop(Colors.Blue, 0.67));
        brush.GradientStops.Add(new GradientStop(Colors.Magenta, 0.83));
        brush.GradientStops.Add(new GradientStop(Colors.Red, 1));
        return brush;
    }

    private sealed record AccountNavItem(
        Guid Id,
        string DisplayName,
        string Color,
        Brush NavBrush,
        ImageSource? Avatar,
        string ToolTip,
        bool CanMoveUp,
        bool CanMoveDown)
    {
        public Visibility AvatarVisibility => Avatar is null ? Visibility.Collapsed : Visibility.Visible;

        public string MoveUpName => $"Move {DisplayName} up";

        public string MoveDownName => $"Move {DisplayName} down";
    }
}
