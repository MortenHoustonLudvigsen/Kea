using Microsoft.Web.WebView2.Wpf;

namespace Kea.Services;

/// <summary>
/// Keeps one zoom level across every Kea WebView and remembers it.
/// </summary>
public sealed class ZoomSync
{
    private readonly SettingsStore _settings;
    private readonly HashSet<WebView2> _views = [];
    private bool _applying;

    public ZoomSync(SettingsStore settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    public double Factor => _settings.ZoomFactor;

    public void Attach(WebView2 webView)
    {
        ArgumentNullException.ThrowIfNull(webView);
        if (!_views.Add(webView))
        {
            Apply(webView);
            return;
        }

        webView.ZoomFactorChanged += OnZoomFactorChanged;
        Apply(webView);
    }

    public void Detach(WebView2 webView)
    {
        ArgumentNullException.ThrowIfNull(webView);
        if (!_views.Remove(webView))
        {
            return;
        }

        webView.ZoomFactorChanged -= OnZoomFactorChanged;
    }

    public void Apply(WebView2 webView)
    {
        ArgumentNullException.ThrowIfNull(webView);
        if (webView.CoreWebView2 is null)
        {
            return;
        }

        var factor = Factor;
        if (Math.Abs(webView.ZoomFactor - factor) < 0.0001)
        {
            return;
        }

        _applying = true;
        try
        {
            webView.ZoomFactor = factor;
        }
        finally
        {
            _applying = false;
        }
    }

    public void ApplyAll()
    {
        foreach (var view in _views.ToArray())
        {
            Apply(view);
        }
    }

    private void OnZoomFactorChanged(object? sender, EventArgs e)
    {
        if (_applying || sender is not WebView2 source || source.CoreWebView2 is null)
        {
            return;
        }

        var factor = SettingsStore.NormalizeZoom(source.ZoomFactor);
        _settings.SetZoomFactor(factor);

        // User zoom lasts only for the current page unless the app sets ZoomFactor.
        _applying = true;
        try
        {
            source.ZoomFactor = factor;
            foreach (var view in _views)
            {
                if (!ReferenceEquals(view, source) && view.CoreWebView2 is not null)
                {
                    view.ZoomFactor = factor;
                }
            }
        }
        finally
        {
            _applying = false;
        }
    }
}
