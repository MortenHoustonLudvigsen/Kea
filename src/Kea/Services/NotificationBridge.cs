using Microsoft.Web.WebView2.Core;
using Kea.Models;

namespace Kea.Services;

/// <summary>
/// Stub for Gmail notification bridging. Later phases will subscribe to
/// <see cref="CoreWebView2"/> notifications and raise Windows toasts.
/// </summary>
public sealed class NotificationBridge
{
    public void Attach(CoreWebView2 core, Account account)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(account);
        // Phase 1: intentionally empty. Do not handle NotificationReceived yet.
    }

    public void Detach(CoreWebView2 core)
    {
        ArgumentNullException.ThrowIfNull(core);
    }
}
