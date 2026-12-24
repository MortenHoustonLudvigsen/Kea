using System.IO;
using Microsoft.Web.WebView2.Core;
using Kea.Models;

namespace Kea.Services;

/// <summary>
/// Stub for unpacked Chromium extension loading. Later phases should:
/// 1. Set <see cref="ProfileHost.AreBrowserExtensionsEnabled"/> to true before environments are created.
/// 2. Call <see cref="AttachAsync"/> after CoreWebView2 is ready.
/// </summary>
public sealed class ExtensionLoader
{
    public ExtensionLoader(string? extensionsRoot = null)
    {
        ExtensionsRoot = extensionsRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Kea",
            "Extensions");
    }

    public string ExtensionsRoot { get; }

    public Task AttachAsync(CoreWebView2 core, Account account)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(account);
        Directory.CreateDirectory(ExtensionsRoot);
        return Task.CompletedTask;
    }
}
