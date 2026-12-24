using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Kea;

public partial class AuthPopupWindow : Window
{
    private CoreWebView2? _core;

    public AuthPopupWindow()
    {
        InitializeComponent();
    }

    public CoreWebView2? Core => _core;

    public WebView2 BrowserView => Browser;

    public async Task InitializeAsync(CoreWebView2Environment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);

        await Browser.EnsureCoreWebView2Async(environment).ConfigureAwait(true);
        if (Browser.CoreWebView2 is null)
        {
            throw new InvalidOperationException("WebView2 popup failed to initialize.");
        }

        _core = Browser.CoreWebView2;
        _core.Settings.AreDefaultContextMenusEnabled = true;
        _core.Settings.AreDevToolsEnabled = true;
        _core.Settings.IsStatusBarEnabled = false;
        _core.WindowCloseRequested += OnWindowCloseRequested;
        _core.DocumentTitleChanged += OnDocumentTitleChanged;
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_core is not null)
        {
            _core.WindowCloseRequested -= OnWindowCloseRequested;
            _core.DocumentTitleChanged -= OnDocumentTitleChanged;
            _core = null;
        }

        Browser.Dispose();
        base.OnClosed(e);
    }

    private void OnWindowCloseRequested(object? sender, object e) => Close();

    private void OnDocumentTitleChanged(object? sender, object e)
    {
        if (_core is null)
        {
            return;
        }

        var title = _core.DocumentTitle;
        Title = string.IsNullOrWhiteSpace(title) ? "Kea" : title;
    }
}
