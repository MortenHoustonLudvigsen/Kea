using System.Windows;
using System.Windows.Controls;
using Kea.Services;

namespace Kea;

public partial class AddAccountWindow : Window
{
    private readonly AccountStore _accounts;

    public AddAccountWindow(AccountStore accounts)
    {
        _accounts = accounts;
        InitializeComponent();
    }

    public string? WebsiteAddress { get; private set; }

    private void OnKindChanged(object sender, RoutedEventArgs e)
    {
        if (WebsitePane is null || ErrorText is null)
        {
            return;
        }

        var website = WebsiteOption.IsChecked == true;
        WebsitePane.Visibility = website ? Visibility.Visible : Visibility.Collapsed;
        ErrorText.Visibility = Visibility.Collapsed;
        if (website && IsLoaded)
        {
            UrlBox.Focus();
        }
    }

    private void OnUrlChanged(object sender, TextChangedEventArgs e)
    {
        if (ErrorText is not null)
        {
            ErrorText.Visibility = Visibility.Collapsed;
        }
    }

    private void OnAddClick(object sender, RoutedEventArgs e)
    {
        WebsiteAddress = null;
        if (WebsiteOption.IsChecked == true)
        {
            if (!WebsiteUrl.TryNormalize(UrlBox.Text, out var url))
            {
                ShowError("Enter a valid HTTP or HTTPS website address, such as https://example.com.");
                return;
            }

            if (_accounts.FindWebsite(url) is not null)
            {
                ShowError("This website has already been added.");
                return;
            }

            WebsiteAddress = url;
        }

        DialogResult = true;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
        UrlBox.Focus();
        UrlBox.SelectAll();
    }
}
