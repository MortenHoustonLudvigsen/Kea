using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace Kea;

public partial class AuthPopupWindow : Window
{
    public AuthPopupWindow()
    {
        InitializeComponent();
    }

    public CoreWebView2? Core => Browser.CoreWebView2;

    public async Task InitializeAsync(CoreWebView2Environment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);

        await Browser.EnsureCoreWebView2Async(environment).ConfigureAwait(true);
        if (Browser.CoreWebView2 is null)
        {
            throw new InvalidOperationException("WebView2 popup failed to initialize.");
        }

        Browser.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
        Browser.CoreWebView2.Settings.AreDevToolsEnabled = true;
        Browser.CoreWebView2.Settings.IsStatusBarEnabled = false;
        Browser.CoreWebView2.WindowCloseRequested += OnWindowCloseRequested;
        Browser.CoreWebView2.DocumentTitleChanged += OnDocumentTitleChanged;
    }

    protected override void OnClosed(EventArgs e)
    {
        if (Browser.CoreWebView2 is not null)
        {
            Browser.CoreWebView2.WindowCloseRequested -= OnWindowCloseRequested;
            Browser.CoreWebView2.DocumentTitleChanged -= OnDocumentTitleChanged;
        }

        Browser.Dispose();
        base.OnClosed(e);
    }

    private void OnWindowCloseRequested(object? sender, object e) => Close();

    private void OnDocumentTitleChanged(object? sender, object e)
    {
        if (Browser.CoreWebView2 is null)
        {
            return;
        }

        var title = Browser.CoreWebView2.DocumentTitle;
        Title = string.IsNullOrWhiteSpace(title) ? "Kea" : title;
    }
}
