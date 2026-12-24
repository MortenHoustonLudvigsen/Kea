using System.Windows;
using System.Windows.Media;
using Kea.Models;

namespace Kea.Services;

public static class ThemeManager
{
    public static AppTheme Current { get; private set; } = AppTheme.Dark;

    public static void Apply(AppTheme theme)
    {
        Current = theme;
        var resources = Application.Current.Resources;
        if (theme == AppTheme.Light)
        {
            SetBrush(resources, "WindowBackgroundBrush", "#F4F5F7");
            SetBrush(resources, "RailBackgroundBrush", "#FFFFFF");
            SetBrush(resources, "PanelBrush", "#FFFFFF");
            SetBrush(resources, "BorderBrushMuted", "#D0D4DA");
            SetBrush(resources, "TextPrimaryBrush", "#1B1C1F");
            SetBrush(resources, "TextMutedBrush", "#5F6368");
            SetBrush(resources, "AccentBrush", "#1A73E8");
            SetBrush(resources, "DangerBrush", "#D93025");
            SetBrush(resources, "HoverBrush", "#E8EAED");
            SetBrush(resources, "SelectedBrush", "#D2E3FC");
            SetBrush(resources, "OverlayBrush", "#CCF4F5F7");
        }
        else
        {
            SetBrush(resources, "WindowBackgroundBrush", "#1B1C1F");
            SetBrush(resources, "RailBackgroundBrush", "#141518");
            SetBrush(resources, "PanelBrush", "#22242A");
            SetBrush(resources, "BorderBrushMuted", "#2E3138");
            SetBrush(resources, "TextPrimaryBrush", "#E8E8EA");
            SetBrush(resources, "TextMutedBrush", "#9AA0A6");
            SetBrush(resources, "AccentBrush", "#4C8BF5");
            SetBrush(resources, "DangerBrush", "#E06C75");
            SetBrush(resources, "HoverBrush", "#2A2D34");
            SetBrush(resources, "SelectedBrush", "#2F3540");
            SetBrush(resources, "OverlayBrush", "#CC1B1C1F");
        }
    }

    public static Color ParseColor(string? hex)
    {
        if (!string.IsNullOrWhiteSpace(hex))
        {
            try
            {
                var converted = ColorConverter.ConvertFromString(hex);
                if (converted is Color color)
                {
                    return color;
                }
            }
            catch (FormatException)
            {
            }
        }

        return Color.FromRgb(0x4C, 0x8B, 0xF5);
    }

    public static Brush ForegroundFor(Color background)
    {
        var luminance = ((0.299 * background.R) + (0.587 * background.G) + (0.114 * background.B)) / 255.0;
        return luminance > 0.62
            ? new SolidColorBrush(Color.FromRgb(0x1B, 0x1C, 0x1F))
            : Brushes.White;
    }

    private static void SetBrush(ResourceDictionary resources, string key, string hex)
    {
        resources[key] = new SolidColorBrush(ParseColor(hex));
    }
}
