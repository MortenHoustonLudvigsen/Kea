using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Kea.Services;

internal static class WindowChromeHelper
{
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwcpDoNotRound = 1;
    private const int DwmwcpRound = 2;
    private const int DwmwaColorNone = unchecked((int)0xFFFFFFFE);
    private const int WmGetMinMaxInfo = 0x0024;
    private const uint MonitorDefaultToNearest = 2;

    public static bool Apply(Window window, bool squareCorners)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        var corner = squareCorners ? DwmwcpDoNotRound : DwmwcpRound;
        var cornerResult = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));

        var border = DwmwaColorNone;
        _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref border, sizeof(int));
        return cornerResult == 0;
    }

    public static bool IsFilledZone(Window window)
    {
        if (window.WindowState == WindowState.Maximized)
        {
            return true;
        }

        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        if (GetProp(hwnd, "FancyZones_zones") != IntPtr.Zero ||
            GetProp(hwnd, "FancyZones_zones_max128") != IntPtr.Zero ||
            GetProp(hwnd, "FancyZones_CornerPreference") != IntPtr.Zero)
        {
            return true;
        }

        return FillsWorkArea(hwnd);
    }

    public static void ConstrainMaximizedBounds(IntPtr hwnd, IntPtr lParam)
    {
        _ = DefWindowProc(hwnd, WmGetMinMaxInfo, IntPtr.Zero, lParam);

        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
        {
            return;
        }

        var info = new MonitorInfo
        {
            Size = Marshal.SizeOf<MonitorInfo>()
        };
        if (!GetMonitorInfo(monitor, ref info))
        {
            return;
        }

        var minMax = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        var work = info.Work;
        var bounds = info.Monitor;
        minMax.MaxPosition.X = work.Left - bounds.Left;
        minMax.MaxPosition.Y = work.Top - bounds.Top;
        minMax.MaxSize.X = work.Right - work.Left;
        minMax.MaxSize.Y = work.Bottom - work.Top;
        minMax.MaxTrackSize.X = Math.Max(minMax.MaxTrackSize.X, minMax.MaxSize.X);
        minMax.MaxTrackSize.Y = Math.Max(minMax.MaxTrackSize.Y, minMax.MaxSize.Y);
        Marshal.StructureToPtr(minMax, lParam, true);
    }

    private static bool FillsWorkArea(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out var window))
        {
            return false;
        }

        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
        {
            return false;
        }

        var info = new MonitorInfo
        {
            Size = Marshal.SizeOf<MonitorInfo>()
        };
        if (!GetMonitorInfo(monitor, ref info))
        {
            return false;
        }

        const int tolerance = 2;
        var work = info.Work;
        return Math.Abs(window.Left - work.Left) <= tolerance &&
               Math.Abs(window.Top - work.Top) <= tolerance &&
               Math.Abs(window.Right - work.Right) <= tolerance &&
               Math.Abs(window.Bottom - work.Bottom) <= tolerance;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public Point Reserved;
        public Point MaxSize;
        public Point MaxPosition;
        public Point MinTrackSize;
        public Point MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetProp(IntPtr hWnd, string lpString);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect lpRect);
}
