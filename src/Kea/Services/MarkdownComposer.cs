using Microsoft.Web.WebView2.Core;
using Kea.Models;

namespace Kea.Services;

/// <summary>
/// Stub for Markdown compose. Later phases will inject Assets/markdown-toggle.js
/// and convert Markdown with Markdig + PreMailer.Net.
/// </summary>
public sealed class MarkdownComposer
{
    public bool IsAvailable => false;

    public Task AttachAsync(CoreWebView2 core, Account account)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(account);
        return Task.CompletedTask;
    }

    public Task ToggleAsync(CoreWebView2? core)
    {
        return Task.CompletedTask;
    }
}
