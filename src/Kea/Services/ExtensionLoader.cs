using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kea.Models;
using Microsoft.Web.WebView2.Core;

namespace Kea.Services;

/// <summary>
/// Loads Chromium extensions into every account profile from an unpacked folder
/// or from a local ZIP or CRX the user already has.
/// WebView2 cannot install from the Chrome Web Store and has no extension toolbar.
/// </summary>
public sealed class ExtensionLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly string _storePath;
    private readonly Dictionary<Guid, CoreWebView2> _profiles = [];
    private readonly List<ExtensionEntry> _extensions = [];

    public ExtensionLoader(string? extensionsRoot = null, string? storePath = null)
    {
        ExtensionsRoot = extensionsRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppIdentity.DataFolderName,
            "Extensions");
        _storePath = storePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppIdentity.DataFolderName,
            "extensions.json");
    }

    public event EventHandler? Changed;

    public string ExtensionsRoot { get; }

    public IReadOnlyList<ExtensionEntry> Extensions => _extensions;

    public void Load()
    {
        Directory.CreateDirectory(ExtensionsRoot);
        _extensions.Clear();

        if (!File.Exists(_storePath))
        {
            return;
        }

        try
        {
            var json = File.ReadAllText(_storePath);
            var document = JsonSerializer.Deserialize<ExtensionStoreDocument>(json, JsonOptions);
            if (document?.Extensions is null)
            {
                return;
            }

            foreach (var entry in document.Extensions)
            {
                if (entry.Id == Guid.Empty)
                {
                    entry.Id = Guid.NewGuid();
                }

                if (string.IsNullOrWhiteSpace(entry.FolderPath))
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(entry.Name))
                {
                    entry.Name = Path.GetFileName(entry.FolderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                }

                _extensions.Add(entry);
            }
        }
        catch (JsonException)
        {
            _extensions.Clear();
        }
    }

    public async Task AttachAsync(CoreWebView2 core, Account account)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(account);
        Directory.CreateDirectory(ExtensionsRoot);
        _profiles[account.Id] = core;
        await ApplyToProfileAsync(core).ConfigureAwait(true);
    }

    public void ForgetAccount(Guid accountId)
    {
        _profiles.Remove(accountId);
    }

    public async Task<ExtensionEntry> AddFromPathAsync(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        if (Directory.Exists(fullPath))
        {
            return await AddFromFolderAsync(fullPath).ConfigureAwait(true);
        }

        if (File.Exists(fullPath))
        {
            return await AddFromPackageAsync(fullPath).ConfigureAwait(true);
        }

        throw new InvalidOperationException("Choose a ZIP or CRX file, or an unpacked folder.");
    }

    public async Task<ExtensionEntry> AddFromPackageAsync(string packagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        Directory.CreateDirectory(ExtensionsRoot);

        var unpackDirectory = Path.Combine(ExtensionsRoot, Guid.NewGuid().ToString("N"));
        try
        {
            var folderPath = ExtensionPackage.UnpackTo(packagePath, unpackDirectory);
            var entry = await AddFromFolderAsync(folderPath, ownedByKea: true).ConfigureAwait(true);
            return entry;
        }
        catch
        {
            TryDeleteDirectory(unpackDirectory);
            throw;
        }
    }

    public async Task<ExtensionEntry> AddFromFolderAsync(string folderPath, bool ownedByKea = false)
    {
        var fullPath = Path.GetFullPath(folderPath);
        var manifestPath = Path.Combine(fullPath, "manifest.json");
        if (!File.Exists(manifestPath))
        {
            throw new InvalidOperationException("The selected folder does not contain manifest.json.");
        }

        var existing = _extensions.FirstOrDefault(entry =>
            string.Equals(entry.FolderPath, fullPath, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            existing.Enabled = true;
            Save();
            await ApplyToAllProfilesAsync().ConfigureAwait(true);
            RaiseChanged();
            return existing;
        }

        var entry = new ExtensionEntry
        {
            Id = Guid.NewGuid(),
            Name = ReadManifestName(manifestPath) ?? Path.GetFileName(fullPath),
            FolderPath = fullPath,
            Enabled = true,
            OwnedByKea = ownedByKea
        };
        _extensions.Add(entry);
        Save();
        await ApplyToAllProfilesAsync().ConfigureAwait(true);
        RaiseChanged();
        return entry;
    }

    public async Task SetEnabledAsync(Guid id, bool enabled)
    {
        var entry = _extensions.FirstOrDefault(item => item.Id == id);
        if (entry is null || entry.Enabled == enabled)
        {
            return;
        }

        entry.Enabled = enabled;
        Save();
        await ApplyToAllProfilesAsync().ConfigureAwait(true);
        RaiseChanged();
    }

    public async Task RemoveAsync(Guid id)
    {
        var entry = _extensions.FirstOrDefault(item => item.Id == id);
        if (entry is null)
        {
            return;
        }

        _extensions.Remove(entry);
        Save();

        foreach (var core in _profiles.Values.ToArray())
        {
            await RemoveFromProfileAsync(core, entry).ConfigureAwait(true);
        }

        if (entry.OwnedByKea)
        {
            DeleteOwnedUnpackDirectory(entry.FolderPath);
        }

        RaiseChanged();
    }

    public async Task<IReadOnlyList<InstalledExtensionInfo>> GetInstalledAsync(CoreWebView2? core)
    {
        if (core is null)
        {
            return [];
        }

        try
        {
            var installed = await core.Profile.GetBrowserExtensionsAsync().ConfigureAwait(true);
            return installed
                .Select(extension => new InstalledExtensionInfo(extension.Id, extension.Name, extension.IsEnabled))
                .ToList();
        }
        catch (Exception)
        {
            return [];
        }
    }

    public void Save()
    {
        var directory = Path.GetDirectoryName(_storePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var document = new ExtensionStoreDocument
        {
            Extensions = [.. _extensions]
        };
        var json = JsonSerializer.Serialize(document, JsonOptions);
        var tempPath = _storePath + ".tmp";
        File.WriteAllText(tempPath, json);
        File.Copy(tempPath, _storePath, overwrite: true);
        File.Delete(tempPath);
    }

    private async Task ApplyToAllProfilesAsync()
    {
        foreach (var core in _profiles.Values.ToArray())
        {
            await ApplyToProfileAsync(core).ConfigureAwait(true);
        }
    }

    private async Task ApplyToProfileAsync(CoreWebView2 core)
    {
        IReadOnlyList<CoreWebView2BrowserExtension> installed;
        try
        {
            installed = await core.Profile.GetBrowserExtensionsAsync().ConfigureAwait(true);
        }
        catch (Exception)
        {
            return;
        }

        foreach (var entry in _extensions)
        {
            var match = FindInstalled(installed, entry);
            if (!entry.Enabled)
            {
                if (match is not null && match.IsEnabled)
                {
                    await match.EnableAsync(false).ConfigureAwait(true);
                }

                continue;
            }

            if (!Directory.Exists(entry.FolderPath) ||
                !File.Exists(Path.Combine(entry.FolderPath, "manifest.json")))
            {
                continue;
            }

            try
            {
                if (match is null)
                {
                    match = await core.Profile.AddBrowserExtensionAsync(entry.FolderPath).ConfigureAwait(true);
                    entry.BrowserExtensionId = match.Id;
                    if (!string.IsNullOrWhiteSpace(match.Name))
                    {
                        entry.Name = match.Name;
                    }
                }

                if (!match.IsEnabled)
                {
                    await match.EnableAsync(true).ConfigureAwait(true);
                }
            }
            catch (Exception)
            {
                // Keep the saved folder even if this profile rejects the extension.
            }
        }

        Save();
    }

    private static async Task RemoveFromProfileAsync(CoreWebView2 core, ExtensionEntry entry)
    {
        try
        {
            var installed = await core.Profile.GetBrowserExtensionsAsync().ConfigureAwait(true);
            var match = FindInstalled(installed, entry);
            if (match is not null)
            {
                await match.RemoveAsync().ConfigureAwait(true);
            }
        }
        catch (Exception)
        {
        }
    }

    private static CoreWebView2BrowserExtension? FindInstalled(
        IReadOnlyList<CoreWebView2BrowserExtension> installed,
        ExtensionEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.BrowserExtensionId))
        {
            var byId = installed.FirstOrDefault(extension =>
                string.Equals(extension.Id, entry.BrowserExtensionId, StringComparison.OrdinalIgnoreCase));
            if (byId is not null)
            {
                return byId;
            }
        }

        return installed.FirstOrDefault(extension =>
            string.Equals(extension.Name, entry.Name, StringComparison.OrdinalIgnoreCase));
    }

    private void DeleteOwnedUnpackDirectory(string folderPath)
    {
        try
        {
            var root = Path.GetFullPath(ExtensionsRoot)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var fullPath = Path.GetFullPath(folderPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var prefix = root + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var relative = Path.GetRelativePath(root, fullPath);
            var firstSegment = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
            if (string.IsNullOrWhiteSpace(firstSegment) || firstSegment is "." or "..")
            {
                return;
            }

            TryDeleteDirectory(Path.Combine(root, firstSegment));
        }
        catch (Exception)
        {
        }
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception)
        {
        }
    }

    private static string? ReadManifestName(string manifestPath)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
            if (document.RootElement.TryGetProperty("name", out var name) &&
                name.ValueKind == JsonValueKind.String)
            {
                var value = name.GetString();
                if (!string.IsNullOrWhiteSpace(value) && !value.StartsWith("__MSG_", StringComparison.Ordinal))
                {
                    return value;
                }
            }
        }
        catch (Exception)
        {
        }

        return null;
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    private sealed class ExtensionStoreDocument
    {
        public List<ExtensionEntry> Extensions { get; set; } = [];
    }
}

public sealed record InstalledExtensionInfo(string Id, string Name, bool IsEnabled);
