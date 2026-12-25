using System.Windows;

namespace Kea;

public partial class PluginInfoWindow : Window
{
    public PluginInfoWindow()
    {
        InitializeComponent();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
