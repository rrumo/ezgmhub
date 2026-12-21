using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using EzgmHub.Native;

namespace EzgmHub.Windows;

public partial class VirtualTouchWindow : Window
{
    private System.Windows.Point _lastPt;
    private bool _dragging;

    public VirtualTouchWindow()
    {
        InitializeComponent();
        var wa = SystemParameters.WorkArea;
        Left = wa.Right - Width - 20;
        Top = wa.Bottom - Height - 20;
        // Capture lost without a MouseUp (alt-tab, touch cancelled): stop dragging so the next move is not a jump.
        PadSurface.LostMouseCapture += (_, _) => { _dragging = false; _remX = _remY = 0; };
        // The spot was computed once at startup: after the optimizer dropped a game to 1280x800 (or a scaling
        // change) the pad opened off-screen. Pull it back into the work area whenever it is shown.
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) return;
            var area = SystemParameters.WorkArea;
            if (Left < area.Left || Top < area.Top || Left + Width > area.Right || Top + Height > area.Bottom)
            {
                Left = Math.Max(area.Left, area.Right - Width - 20);
                Top = Math.Max(area.Top, area.Bottom - Height - 20);
            }
        };
        // Tapping the pad activated this window, so the game lost focus (paused / minimized) and the injected
        // mouse input went to the pad itself. Never take activation.
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Win32Interop.MakeNoActivateToolWindow(hwnd);
            HwndSource.FromHwnd(hwnd)?.AddHook(NoActivateHook);
        };
    }

    private static IntPtr NoActivateHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_MOUSEACTIVATE = 0x0021, WM_POINTERACTIVATE = 0x024B, MA_NOACTIVATE = 3, PA_NOACTIVATE = 3;
        if (msg == WM_MOUSEACTIVATE) { handled = true; return (IntPtr)MA_NOACTIVATE; }
        if (msg == WM_POINTERACTIVATE) { handled = true; return (IntPtr)PA_NOACTIVATE; }
        return IntPtr.Zero;
    }

    private void Pad_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragging = true;
        _remX = _remY = 0;
        _lastPt = e.GetPosition(PadSurface);
        PadSurface.CaptureMouse();
    }

    private double _remX, _remY;

    private void Pad_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_dragging) return;
        var pt = e.GetPosition(PadSurface);
        // Keep the fractional part: truncating every event made slow, precise drags not move the cursor at all.
        _remX += (pt.X - _lastPt.X) * 2.2;
        _remY += (pt.Y - _lastPt.Y) * 2.2;
        _lastPt = pt;
        int dx = (int)_remX, dy = (int)_remY;
        _remX -= dx;
        _remY -= dy;
        if (dx != 0 || dy != 0)
            Win32Interop.SendMouseMove(dx, dy);
    }

    private void Pad_MouseUp(object sender, MouseButtonEventArgs e)
    {
        _dragging = false;
        _remX = _remY = 0;
        PadSurface.ReleaseMouseCapture();
    }

    private void LeftClick_Click(object sender, RoutedEventArgs e)
    {
        Win32Interop.SendMouseButton(Win32Interop.MOUSEEVENTF_LEFTDOWN);
        Win32Interop.SendMouseButton(Win32Interop.MOUSEEVENTF_LEFTUP);
    }

    private void RightClick_Click(object sender, RoutedEventArgs e)
    {
        Win32Interop.SendMouseButton(Win32Interop.MOUSEEVENTF_RIGHTDOWN);
        Win32Interop.SendMouseButton(Win32Interop.MOUSEEVENTF_RIGHTUP);
    }

    private void OpenOsk_Click(object sender, RoutedEventArgs e)
    {
        Task.Run(TouchKeyboard.Toggle);
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            try { DragMove(); } catch { }
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Hide();
}
