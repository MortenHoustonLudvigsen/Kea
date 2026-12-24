using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Kea.Services;

/// <summary>
/// WebView2 covers the window with child HWNDs, including ones owned by the
/// browser process, so WindowChrome never sees edge hits below the header.
/// These child grips sit on the resize border and start the parent size loop.
/// </summary>
internal sealed class WindowResizeGrips : IDisposable
{
    private const int GripThicknessDips = 6;
    private const int WmNcLButtonDown = 0x00A1;
    private const int WmSetCursor = 0x0020;
    private const int WmLButtonDown = 0x0201;
    private const int WmNcHitTest = 0x0084;
    private const int HtClient = 1;
    private const int HtLeft = 10;
    private const int HtRight = 11;
    private const int HtTop = 12;
    private const int HtTopLeft = 13;
    private const int HtTopRight = 14;
    private const int HtBottom = 15;
    private const int HtBottomLeft = 16;
    private const int HtBottomRight = 17;
    private const int WsChild = 0x40000000;
    private const int WsVisible = 0x10000000;
    private const int WsExLayered = 0x00080000;
    private const int WsExNoActivate = 0x08000000;
    private const int LwaAlpha = 0x2;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const uint SwpHideWindow = 0x0080;
    private static readonly IntPtr HwndTop = IntPtr.Zero;

    private readonly Window _window;
    private readonly List<HwndSource> _grips = [];
    private IntPtr _parent;
    private bool _disposed;

    public WindowResizeGrips(Window window)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
    }

    public void Attach()
    {
        var parent = new WindowInteropHelper(_window).Handle;
        if (parent == IntPtr.Zero)
        {
            return;
        }

        if (_parent != parent)
        {
            DestroyGrips();
            _parent = parent;
        }

        if (_grips.Count == 0)
        {
            for (var i = 0; i < 8; i++)
            {
                var parameters = new HwndSourceParameters("KeaResizeGrip", 1, 1)
                {
                    ParentWindow = _parent,
                    WindowStyle = WsChild | WsVisible,
                    ExtendedWindowStyle = WsExLayered | WsExNoActivate,
                    PositionX = 0,
                    PositionY = 0
                };
                var source = new HwndSource(parameters);
                source.AddHook(GripHook);
                _ = SetLayeredWindowAttributes(source.Handle, 0, 1, LwaAlpha);
                _grips.Add(source);
            }
        }

        Layout();
    }

    public void Layout()
    {
        if (_disposed)
        {
            return;
        }

        var parent = new WindowInteropHelper(_window).Handle;
        if (parent == IntPtr.Zero)
        {
            return;
        }

        if (_grips.Count < 8 || _parent != parent || _grips.Any(grip => grip.Handle == IntPtr.Zero || !IsWindow(grip.Handle)))
        {
            return;
        }

        if (_window.WindowState == WindowState.Maximized ||
            _window.ResizeMode is ResizeMode.NoResize or ResizeMode.CanMinimize)
        {
            foreach (var grip in _grips)
            {
                _ = SetWindowPos(grip.Handle, HwndTop, 0, 0, 0, 0, SwpNoActivate | SwpHideWindow);
            }

            return;
        }

        if (!GetClientRect(_parent, out var client))
        {
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(_window);
        var borderX = Math.Max(1, (int)Math.Round(GripThicknessDips * dpi.DpiScaleX));
        var borderY = Math.Max(1, (int)Math.Round(GripThicknessDips * dpi.DpiScaleY));
        var width = Math.Max(0, client.Right - client.Left);
        var height = Math.Max(0, client.Bottom - client.Top);
        var cornerX = Math.Min(borderX * 2, width);
        var cornerY = Math.Min(borderY * 2, height);

        Place(0, 0, 0, cornerX, cornerY);
        Place(1, width - cornerX, 0, cornerX, cornerY);
        Place(2, 0, height - cornerY, cornerX, cornerY);
        Place(3, width - cornerX, height - cornerY, cornerX, cornerY);
        Place(4, cornerX, 0, Math.Max(0, width - (cornerX * 2)), borderY);
        Place(5, cornerX, height - borderY, Math.Max(0, width - (cornerX * 2)), borderY);
        Place(6, 0, cornerY, borderX, Math.Max(0, height - (cornerY * 2)));
        Place(7, width - borderX, cornerY, borderX, Math.Max(0, height - (cornerY * 2)));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DestroyGrips();
    }

    private void DestroyGrips()
    {
        foreach (var grip in _grips)
        {
            grip.Dispose();
        }

        _grips.Clear();
    }

    private void Place(int index, int x, int y, int width, int height)
    {
        _ = SetWindowPos(
            _grips[index].Handle,
            HwndTop,
            x,
            y,
            width,
            height,
            SwpNoActivate | SwpShowWindow);
    }

    private IntPtr GripHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmNcHitTest)
        {
            handled = true;
            return new IntPtr(HtClient);
        }

        if (msg == WmSetCursor)
        {
            var hit = HitTest();
            _ = SetCursor(LoadCursor(IntPtr.Zero, CursorForHit(hit)));
            handled = true;
            return new IntPtr(1);
        }

        if (msg == WmLButtonDown)
        {
            var hit = HitTest();
            _ = ReleaseCapture();
            _ = SendMessage(_parent, WmNcLButtonDown, new IntPtr(hit), ScreenLParam());
            handled = true;
            return IntPtr.Zero;
        }

        return IntPtr.Zero;
    }

    private int HitTest()
    {
        _ = GetCursorPos(out var cursor);
        if (!GetWindowRect(_parent, out var rect))
        {
            return HtLeft;
        }

        var dpi = VisualTreeHelper.GetDpi(_window);
        var borderX = Math.Max(1, (int)Math.Round(GripThicknessDips * dpi.DpiScaleX));
        var borderY = Math.Max(1, (int)Math.Round(GripThicknessDips * dpi.DpiScaleY));
        var left = cursor.X < rect.Left + borderX;
        var right = cursor.X >= rect.Right - borderX;
        var top = cursor.Y < rect.Top + borderY;
        var bottom = cursor.Y >= rect.Bottom - borderY;

        if (top && left)
        {
            return HtTopLeft;
        }

        if (top && right)
        {
            return HtTopRight;
        }

        if (bottom && left)
        {
            return HtBottomLeft;
        }

        if (bottom && right)
        {
            return HtBottomRight;
        }

        if (left)
        {
            return HtLeft;
        }

        if (right)
        {
            return HtRight;
        }

        if (top)
        {
            return HtTop;
        }

        if (bottom)
        {
            return HtBottom;
        }

        return HtLeft;
    }

    private static IntPtr ScreenLParam()
    {
        _ = GetCursorPos(out var cursor);
        var packed = (cursor.Y << 16) | (cursor.X & 0xFFFF);
        return new IntPtr(packed);
    }

    private static IntPtr CursorForHit(int hit) => hit switch
    {
        HtLeft or HtRight => new IntPtr(32644),
        HtTop or HtBottom => new IntPtr(32645),
        HtTopLeft or HtBottomRight => new IntPtr(32642),
        HtTopRight or HtBottomLeft => new IntPtr(32643),
        _ => new IntPtr(32512)
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out Rect lpRect);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect lpRect);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SetCursor(IntPtr hCursor);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadCursor(IntPtr hInstance, IntPtr lpCursorName);

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);
}
