using System.IO;
using System.Text.Json;
using ColorCode.Styling;
using Kea.Models;
using Markdown.ColorCode;
using Markdig;
using Microsoft.Web.WebView2.Core;

namespace Kea.Services;

/// <summary>
/// Built-in Markdown compose toggle for Gmail. Converts Markdown with Markdig
/// and inlines CSS with PreMailer.Net so Gmail keeps the formatting.
/// </summary>
public sealed class MarkdownComposer
{
    private const string EmailCss = """
        body { font-family: Arial, Helvetica, sans-serif; font-size: 14px; color: #222222; line-height: 1.45; }
        h1, h2, h3, h4, h5, h6 { font-family: Arial, Helvetica, sans-serif; margin: 0.6em 0 0.3em; }
        p { margin: 0 0 0.7em; }
        ul, ol { margin: 0 0 0.7em 1.4em; padding: 0; }
        blockquote { border-left: 3px solid #cccccc; margin: 0 0 0.7em; padding: 0 0 0 12px; color: #555555; }
        pre { font-family: Consolas, "Courier New", monospace; background: #f4f4f4; padding: 8px; overflow: auto; }
        code { font-family: Consolas, "Courier New", monospace; background: #f4f4f4; padding: 1px 4px; }
        pre code { background: transparent; padding: 0; }
        table { border-collapse: collapse; margin: 0 0 0.7em; }
        th, td { border: 1px solid #cccccc; padding: 4px 8px; }
        a { color: #1a73e8; }
        hr { border: none; border-top: 1px solid #cccccc; }
        """;

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .UseColorCode(HtmlFormatterType.Style, StyleDictionary.DefaultLight)
        .DisableHtml()
        .Build();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly Dictionary<CoreWebView2, CoreWebView2ContextMenuItem> _menuItems = [];
    private string? _script;

    public bool IsAvailable => true;

    public event EventHandler<string>? StatusChanged;

    public async Task AttachAsync(CoreWebView2 core, Account account)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(account);

        core.WebMessageReceived -= OnWebMessageReceived;
        core.WebMessageReceived += OnWebMessageReceived;
        core.ContextMenuRequested -= OnContextMenuRequested;
        core.ContextMenuRequested += OnContextMenuRequested;

        var script = await LoadScriptAsync().ConfigureAwait(true);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(script).ConfigureAwait(true);
        await core.ExecuteScriptAsync(script).ConfigureAwait(true);
    }

    public void Detach(CoreWebView2 core)
    {
        ArgumentNullException.ThrowIfNull(core);
        core.WebMessageReceived -= OnWebMessageReceived;
        core.ContextMenuRequested -= OnContextMenuRequested;

        if (_menuItems.Remove(core, out var item))
        {
            item.CustomItemSelected -= OnMarkdownMenuSelected;
        }
    }

    public async Task ToggleAsync(CoreWebView2? core)
    {
        if (core is null)
        {
            StatusChanged?.Invoke(this, "Open Gmail compose before using Markdown.");
            return;
        }

        await core.ExecuteScriptAsync("window.keaMarkdown && window.keaMarkdown.toggle();").ConfigureAwait(true);
    }

    public string ConvertToEmailHtml(string markdown)
    {
        var body = Markdig.Markdown.ToHtml(markdown ?? string.Empty, Pipeline);
        var document = $"<!DOCTYPE html><html><head><meta charset=\"utf-8\"><style>{EmailCss}</style></head><body>{body}</body></html>";
        var inlined = PreMailer.Net.PreMailer.MoveCssInline(document, removeStyleElements: true);
        return ExtractBody(inlined.Html);
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (sender is not CoreWebView2 core)
        {
            return;
        }

        MarkdownHostMessage? message;
        try
        {
            message = JsonSerializer.Deserialize<MarkdownHostMessage>(e.WebMessageAsJson, JsonOptions);
        }
        catch (JsonException)
        {
            return;
        }

        if (message is null || string.IsNullOrWhiteSpace(message.Type))
        {
            return;
        }

        if (message.Type.Equals("markdown-status", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(message.Message))
            {
                StatusChanged?.Invoke(this, message.Message);
            }

            return;
        }

        if (!message.Type.Equals("markdown-request", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            var html = ConvertToEmailHtml(message.Markdown ?? string.Empty);
            var payload = JsonSerializer.Serialize(
                new
                {
                    type = "markdown-apply",
                    requestId = message.RequestId,
                    html
                },
                JsonOptions);
            core.PostWebMessageAsJson(payload);
        }
        catch (Exception ex)
        {
            var payload = JsonSerializer.Serialize(
                new
                {
                    type = "markdown-error",
                    requestId = message.RequestId,
                    message = ex.Message
                },
                JsonOptions);
            core.PostWebMessageAsJson(payload);
        }

        await Task.CompletedTask;
    }

    private void OnContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        if (sender is not CoreWebView2 core || e.ContextMenuTarget?.IsEditable != true)
        {
            return;
        }

        var item = GetOrCreateMenuItem(core);
        if (!e.MenuItems.Contains(item))
        {
            e.MenuItems.Insert(0, item);
        }
    }

    private CoreWebView2ContextMenuItem GetOrCreateMenuItem(CoreWebView2 core)
    {
        if (_menuItems.TryGetValue(core, out var existing))
        {
            return existing;
        }

        var item = core.Environment.CreateContextMenuItem(
            "Markdown toggle",
            iconStream: null,
            CoreWebView2ContextMenuItemKind.Command);
        item.CustomItemSelected += OnMarkdownMenuSelected;
        _menuItems[core] = item;
        return item;
    }

    private async void OnMarkdownMenuSelected(object? sender, object e)
    {
        if (sender is not CoreWebView2ContextMenuItem item)
        {
            return;
        }

        var core = _menuItems.FirstOrDefault(pair => pair.Value == item).Key;
        await ToggleAsync(core).ConfigureAwait(true);
    }

    private Task<string> LoadScriptAsync()
    {
        if (_script is not null)
        {
            return Task.FromResult(_script);
        }

        var assembly = typeof(MarkdownComposer).Assembly;
        using var stream = assembly.GetManifestResourceStream("Kea.Assets.markdown-toggle.js")
            ?? throw new InvalidOperationException("The Markdown compose script is missing from the application.");
        using var reader = new StreamReader(stream);
        _script = reader.ReadToEnd();
        return Task.FromResult(_script);
    }

    private static string ExtractBody(string html)
    {
        const string open = "<body";
        var start = html.IndexOf(open, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
        {
            return html;
        }

        start = html.IndexOf('>', start);
        if (start < 0)
        {
            return html;
        }

        start++;
        var end = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        if (end < 0 || end < start)
        {
            return html[start..];
        }

        return html[start..end];
    }

    private sealed class MarkdownHostMessage
    {
        public string? Type { get; set; }

        public string? RequestId { get; set; }

        public string? Markdown { get; set; }

        public string? Message { get; set; }
    }
}
