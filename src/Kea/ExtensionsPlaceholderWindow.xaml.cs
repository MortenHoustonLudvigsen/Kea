using System.Windows;

namespace Kea;

public partial class ExtensionsPlaceholderWindow : Window
{
    public ExtensionsPlaceholderWindow()
    {
        InitializeComponent();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
