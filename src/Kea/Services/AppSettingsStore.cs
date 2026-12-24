using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kea.Models;

namespace Kea.Services;

public sealed class AppSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private readonly string _filePath;

    public AppSettingsStore(string? filePath = null)
    {
        _filePath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Kea",
            "settings.json");
    }

    public AppTheme Theme { get; private set; } = AppTheme.Dark;

    public void Load()
    {
        Theme = AppTheme.Dark;
        if (!File.Exists(_filePath))
        {
            return;
        }

        try
        {
            var json = File.ReadAllText(_filePath);
            var document = JsonSerializer.Deserialize<SettingsDocument>(json, JsonOptions);
            if (document is not null)
            {
                Theme = document.Theme;
            }
        }
        catch (JsonException)
        {
            Theme = AppTheme.Dark;
        }
    }

    public void SetTheme(AppTheme theme)
    {
        Theme = theme;
        Save();
    }

    public void Save()
    {
        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(new SettingsDocument { Theme = Theme }, JsonOptions);
        var tempPath = _filePath + ".tmp";
        File.WriteAllText(tempPath, json);
        File.Copy(tempPath, _filePath, overwrite: true);
        File.Delete(tempPath);
    }

    private sealed class SettingsDocument
    {
        public AppTheme Theme { get; set; } = AppTheme.Dark;
    }
}
