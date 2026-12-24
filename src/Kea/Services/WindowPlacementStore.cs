using System.Windows;

namespace Kea.Services;

internal static class WindowPlacementStore
{
    public static void Restore(Window window, SettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(settings);

        if (settings.Window is not WindowPlacement placement)
        {
            return;
        }

        var width = Math.Max(window.MinWidth, placement.Width);
        var height = Math.Max(window.MinHeight, placement.Height);
        if (width < 100 || height < 100)
        {
            return;
        }

        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Width = width;
        window.Height = height;
        window.Left = placement.Left;
        window.Top = placement.Top;
        ClampToVisibleArea(window);

        if (placement.Maximized)
        {
            window.WindowState = WindowState.Maximized;
        }
    }

    public static void Save(Window window, SettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(settings);

        var bounds = window.WindowState == WindowState.Normal
            ? new Rect(window.Left, window.Top, window.Width, window.Height)
            : window.RestoreBounds;

        if (bounds.Width < 100 || bounds.Height < 100)
        {
            return;
        }

        settings.SetWindow(new WindowPlacement
        {
            Left = bounds.Left,
            Top = bounds.Top,
            Width = bounds.Width,
            Height = bounds.Height,
            Maximized = window.WindowState == WindowState.Maximized
        });
    }

    private static void ClampToVisibleArea(Window window)
    {
        var left = SystemParameters.VirtualScreenLeft;
        var top = SystemParameters.VirtualScreenTop;
        var right = left + SystemParameters.VirtualScreenWidth;
        var bottom = top + SystemParameters.VirtualScreenHeight;
        if (window.Left + window.Width < left + 80)
        {
            window.Left = left;
        }

        if (window.Top + 40 < top)
        {
            window.Top = top;
        }

        if (window.Left > right - 80)
        {
            window.Left = Math.Max(left, right - window.Width);
        }

        if (window.Top > bottom - 40)
        {
            window.Top = Math.Max(top, bottom - window.Height);
        }
    }
}
