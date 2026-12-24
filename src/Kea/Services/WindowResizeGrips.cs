using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Kea.Services;

/// <summary>
/// WebView2 covers the window with child HWNDs, including ones owned by the
/// browser process, so WindowChrome never sees edge hits below the header.
/// These owned popup grips sit on the resize border and start the parent size
/// loop. They stay above the window, extend a few pixels outside the frame,
/// and use per-pixel opacity so they do not paint over the header or footer.
/// </summary>
internal sealed class WindowResizeGrips : IDisposable
{
    private const int GripInsideDips = 6;
    private const int GripOutsideDips = 6;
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
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsExLayered = 0x00080000;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExTopmost = 0x00000008;
    private const int GwlExStyle = -20;
    private const uint GwHwndPrev = 3;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const uint SwpHideWindow = 0x0080;
    private const uint SwpNoOwnerZOrder = 0x0200;
    private static readonly IntPtr HwndTop = IntPtr.Zero;
    private static readonly IntPtr HwndTopmost = new(-1);

    private readonly Window _window;
    private readonly List<HwndSource> _grips = [];
    private IntPtr _parent;
    private bool _disposed;
    private bool _layingOut;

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
                    WindowStyle = WsPopup,
                    ExtendedWindowStyle = WsExLayered | WsExNoActivate | WsExToolWindow,
                    UsesPerPixelOpacity = true,
                    PositionX = 0,
                    PositionY = 0
                };
                var source = new HwndSource(parameters);
                source.RootVisual = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0))
                };
                source.AddHook(GripHook);
                _grips.Add(source);
            }
        }

        Layout();
    }

    public void Layout()
    {
        if (_disposed || _layingOut)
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

        _layingOut = true;
        try
        {
            if (_window.WindowState == WindowState.Minimized ||
                _window.WindowState == WindowState.Maximized ||
                !_window.IsVisible ||
                _window.ResizeMode is ResizeMode.NoResize or ResizeMode.CanMinimize)
            {
                foreach (var grip in _grips)
                {
                    _ = SetWindowPos(grip.Handle, HwndTop, 0, 0, 0, 0, SwpNoActivate | SwpHideWindow | SwpNoOwnerZOrder);
                }

                return;
            }

            if (!GetWindowRect(_parent, out var rect))
            {
                return;
            }

            var dpi = VisualTreeHelper.GetDpi(_window);
            var insideX = Math.Max(1, (int)Math.Round(GripInsideDips * dpi.DpiScaleX));
            var insideY = Math.Max(1, (int)Math.Round(GripInsideDips * dpi.DpiScaleY));
            var outsideX = Math.Max(1, (int)Math.Round(GripOutsideDips * dpi.DpiScaleX));
            var outsideY = Math.Max(1, (int)Math.Round(GripOutsideDips * dpi.DpiScaleY));
            var width = Math.Max(0, rect.Right - rect.Left);
            var height = Math.Max(0, rect.Bottom - rect.Top);
            var cornerX = Math.Min(outsideX + (insideX * 2), width + (outsideX * 2));
            var cornerY = Math.Min(outsideY + (insideY * 2), height + (outsideY * 2));
            var left = rect.Left - outsideX;
            var top = rect.Top - outsideY;
            var outerWidth = width + (outsideX * 2);
            var outerHeight = height + (outsideY * 2);

            Place(0, left, top, cornerX, cornerY);
            Place(1, left + outerWidth - cornerX, top, cornerX, cornerY);
            Place(2, left, top + outerHeight - cornerY, cornerX, cornerY);
            Place(3, left + outerWidth - cornerX, top + outerHeight - cornerY, cornerX, cornerY);
            Place(4, left + cornerX, top, Math.Max(0, outerWidth - (cornerX * 2)), outsideY + insideY);
            Place(5, left + cornerX, rect.Bottom - insideY, Math.Max(0, outerWidth - (cornerX * 2)), outsideY + insideY);
            Place(6, left, top + cornerY, outsideX + insideX, Math.Max(0, outerHeight - (cornerY * 2)));
            Place(7, rect.Right - insideX, top + cornerY, outsideX + insideX, Math.Max(0, outerHeight - (cornerY * 2)));
        }
        finally
        {
            _layingOut = false;
        }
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
            InsertAfterForGrip(),
            x,
            y,
            width,
            height,
            SwpNoActivate | SwpShowWindow);
    }

    private IntPtr InsertAfterForGrip()
    {
        var above = GetWindow(_parent, GwHwndPrev);
        while (above != IntPtr.Zero && IsGrip(above))
        {
            above = GetWindow(above, GwHwndPrev);
        }

        if (above != IntPtr.Zero)
        {
            return above;
        }

        var exStyle = GetWindowLong(_parent, GwlExStyle);
        return (exStyle & WsExTopmost) != 0 ? HwndTopmost : HwndTop;
    }

    private bool IsGrip(IntPtr hwnd) => _grips.Any(grip => grip.Handle == hwnd);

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
        var insideX = Math.Max(1, (int)Math.Round(GripInsideDips * dpi.DpiScaleX));
        var insideY = Math.Max(1, (int)Math.Round(GripInsideDips * dpi.DpiScaleY));
        var outsideX = Math.Max(1, (int)Math.Round(GripOutsideDips * dpi.DpiScaleX));
        var outsideY = Math.Max(1, (int)Math.Round(GripOutsideDips * dpi.DpiScaleY));
        var left = cursor.X >= rect.Left - outsideX && cursor.X < rect.Left + insideX;
        var right = cursor.X >= rect.Right - insideX && cursor.X < rect.Right + outsideX;
        var top = cursor.Y >= rect.Top - outsideY && cursor.Y < rect.Top + insideY;
        var bottom = cursor.Y >= rect.Bottom - insideY && cursor.Y < rect.Bottom + outsideY;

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
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
}
