using System.IO;
using Microsoft.Web.WebView2.Core;

namespace Kea.Services;

/// <summary>
/// Visually reverses an open Gmail conversation so the newest message is first.
/// Message nodes stay in Gmail's original DOM order.
/// </summary>
public sealed class ReverseConversations
{
    private readonly SettingsStore _settings;
    private readonly Dictionary<CoreWebView2, ScriptIds> _scripts = [];
    private string? _script;

    public ReverseConversations(SettingsStore settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    public bool IsEnabled => _settings.ReverseConversations;

    public async Task AttachAsync(CoreWebView2 core)
    {
        ArgumentNullException.ThrowIfNull(core);

        await RegisterScriptsAsync(core).ConfigureAwait(true);
        await ApplyToDocumentAsync(core).ConfigureAwait(true);
    }

    public void Detach(CoreWebView2 core)
    {
        ArgumentNullException.ThrowIfNull(core);
        if (!_scripts.Remove(core, out var ids))
        {
            return;
        }

        RemoveRegisteredScripts(core, ids);
    }

    public async Task SetEnabledAsync(bool enabled, IEnumerable<CoreWebView2> cores)
    {
        ArgumentNullException.ThrowIfNull(cores);
        _settings.SetReverseConversations(enabled);

        foreach (var core in cores)
        {
            if (!_scripts.ContainsKey(core))
            {
                continue;
            }

            await RegisterScriptsAsync(core).ConfigureAwait(true);
            await ApplyToDocumentAsync(core).ConfigureAwait(true);
        }
    }

    public async Task RefreshAsync(IEnumerable<CoreWebView2> cores)
    {
        ArgumentNullException.ThrowIfNull(cores);
        foreach (var core in cores)
        {
            if (_scripts.ContainsKey(core))
            {
                await ApplyToDocumentAsync(core).ConfigureAwait(true);
            }
        }
    }

    private async Task RegisterScriptsAsync(CoreWebView2 core)
    {
        if (_scripts.TryGetValue(core, out var existing))
        {
            RemoveRegisteredScripts(core, existing);
        }

        var bootstrap = $"window.__keaReverseConversations = {(_settings.ReverseConversations ? "true" : "false")};";
        var bootstrapId = await core.AddScriptToExecuteOnDocumentCreatedAsync(bootstrap).ConfigureAwait(true);
        var script = await LoadScriptAsync().ConfigureAwait(true);
        var scriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(script).ConfigureAwait(true);
        _scripts[core] = new ScriptIds(bootstrapId, scriptId);
    }

    private async Task ApplyToDocumentAsync(CoreWebView2 core)
    {
        var enabled = _settings.ReverseConversations ? "true" : "false";
        var script = await LoadScriptAsync().ConfigureAwait(true);
        await core.ExecuteScriptAsync($"window.__keaReverseConversations = {enabled};").ConfigureAwait(true);
        await core.ExecuteScriptAsync(script).ConfigureAwait(true);
        await core.ExecuteScriptAsync(
            $"window.keaReverseConversations && window.keaReverseConversations.set({enabled});").ConfigureAwait(true);
    }

    private static void RemoveRegisteredScripts(CoreWebView2 core, ScriptIds ids)
    {
        try
        {
            core.RemoveScriptToExecuteOnDocumentCreated(ids.BootstrapId);
            core.RemoveScriptToExecuteOnDocumentCreated(ids.ScriptId);
        }
        catch (Exception)
        {
            // The WebView can already be disposed when Kea closes the view.
        }
    }

    private Task<string> LoadScriptAsync()
    {
        if (_script is not null)
        {
            return Task.FromResult(_script);
        }

        var assembly = typeof(ReverseConversations).Assembly;
        using var stream = assembly.GetManifestResourceStream("Kea.Assets.reverse-conversations.js")
            ?? throw new InvalidOperationException("The reverse conversation script is missing from the application.");
        using var reader = new StreamReader(stream);
        _script = reader.ReadToEnd();
        return Task.FromResult(_script);
    }

    private readonly record struct ScriptIds(string BootstrapId, string ScriptId);
}
