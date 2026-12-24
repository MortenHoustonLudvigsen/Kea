using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kea.Services;

/// <summary>
/// App-wide preferences that are not tied to one Gmail account.
/// </summary>
public sealed class SettingsStore
{
    public const double DefaultZoomFactor = 1.0;
    public const double MinZoomFactor = 0.25;
    public const double MaxZoomFactor = 5.0;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly string _filePath;
    private double _zoomFactor = DefaultZoomFactor;
    private bool _startWithWindows = true;
    private bool _reverseConversations;
    private WindowPlacement? _window;

    public SettingsStore(string? filePath = null)
    {
        _filePath = filePath ?? Path.Combine(AppIdentity.DataDirectory, "settings.json");
    }

    public string FilePath => _filePath;

    public double ZoomFactor => _zoomFactor;

    public bool StartWithWindows => _startWithWindows;

    public bool ReverseConversations => _reverseConversations;

    public WindowPlacement? Window => _window;

    public void Load()
    {
        _zoomFactor = DefaultZoomFactor;
        _startWithWindows = true;
        _reverseConversations = false;
        _window = null;

        if (!File.Exists(_filePath))
        {
            return;
        }

        try
        {
            var json = File.ReadAllText(_filePath);
            var document = JsonSerializer.Deserialize<SettingsDocument>(json, JsonOptions);
            if (document is null)
            {
                return;
            }

            _zoomFactor = NormalizeZoom(document.ZoomFactor ?? DefaultZoomFactor);
            _startWithWindows = document.StartWithWindows ?? true;
            _reverseConversations = document.ReverseConversations ?? false;
            _window = document.Window;
        }
        catch (JsonException)
        {
            _zoomFactor = DefaultZoomFactor;
            _startWithWindows = true;
            _reverseConversations = false;
            _window = null;
        }
    }

    public void SetZoomFactor(double zoomFactor)
    {
        var normalized = NormalizeZoom(zoomFactor);
        if (Math.Abs(_zoomFactor - normalized) < 0.0001)
        {
            return;
        }

        _zoomFactor = normalized;
        Save();
    }

    public void SetStartWithWindows(bool startWithWindows)
    {
        if (_startWithWindows == startWithWindows)
        {
            return;
        }

        _startWithWindows = startWithWindows;
        Save();
    }

    public void SetReverseConversations(bool reverseConversations)
    {
        if (_reverseConversations == reverseConversations)
        {
            return;
        }

        _reverseConversations = reverseConversations;
        Save();
    }

    public void SetWindow(WindowPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        _window = placement;
        Save();
    }

    public static double NormalizeZoom(double zoomFactor)
    {
        if (double.IsNaN(zoomFactor) || double.IsInfinity(zoomFactor) || zoomFactor <= 0)
        {
            return DefaultZoomFactor;
        }

        return Math.Clamp(zoomFactor, MinZoomFactor, MaxZoomFactor);
    }

    private void Save()
    {
        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var document = new SettingsDocument
        {
            ZoomFactor = _zoomFactor,
            StartWithWindows = _startWithWindows,
            ReverseConversations = _reverseConversations,
            Window = _window
        };

        var json = JsonSerializer.Serialize(document, JsonOptions);
        var tempPath = _filePath + ".tmp";
        File.WriteAllText(tempPath, json);
        File.Copy(tempPath, _filePath, overwrite: true);
        File.Delete(tempPath);
    }

    private sealed class SettingsDocument
    {
        public double? ZoomFactor { get; set; }

        public bool? StartWithWindows { get; set; }

        public bool? ReverseConversations { get; set; }

        public WindowPlacement? Window { get; set; }
    }
}

public sealed class WindowPlacement
{
    public double Left { get; set; }

    public double Top { get; set; }

    public double Width { get; set; }

    public double Height { get; set; }

    public bool Maximized { get; set; }
}
