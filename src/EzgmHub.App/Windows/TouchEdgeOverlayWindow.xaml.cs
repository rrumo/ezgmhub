using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using EzgmHub.Models;
using EzgmHub.Native;
using Microsoft.Win32;

namespace EzgmHub.Windows;

/// <summary>
/// Thin always-on-top strip on a screen edge that turns an inward swipe into an action.
///
/// v2.1 only listened to WPF Touch events. On a no-activate layered tool window those are unreliable,
/// so the strip now reads raw WM_POINTER messages from the window procedure (works for touch and pen),
/// keeps the WPF Touch/Mouse path as a fallback, and de-duplicates with a shared fire guard.
/// Note that Windows 11 claims swipes that start on the outermost pixels for Widgets / Notification
/// Center; <see cref="EdgeSwipePolicy"/> can switch that off.
/// </summary>
public partial class TouchEdgeOverlayWindow : Window
{
    private const int WM_POINTERUPDATE = 0x0245;
    private const int WM_POINTERDOWN = 0x0246;
    private const int WM_POINTERUP = 0x0247;
    private const int WM_POINTERCAPTURECHANGED = 0x024C;
    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int WM_POINTERACTIVATE = 0x024B;
    private const int MA_NOACTIVATE = 3;
    private const int PA_NOACTIVATE = 3;

    private readonly string _side;
    private double _thresholdDip = 54;
    private double _edgeWidthDip = 24;
    private double _dpiScale = 1.0;

    // pointer tracking in physical screen pixels
    private uint _pointerId;
    private bool _pointerTracking;
    private int _pStartX, _pStartY;

    // WPF fallback tracking in DIPs
    private System.Windows.Point _startPt;
    private bool _tracking;

    private DateTime _lastFireUtc = DateTime.MinValue;
    private volatile bool _closed;

    public event Action<string>? EdgeSwiped;

    public TouchEdgeOverlayWindow(string side)
    {
        _side = side == "left" ? "left" : "right";
        InitializeComponent();

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        Closed += (_, _) =>
        {
            _closed = true;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        };
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Win32Interop.MakeNoActivateToolWindow(hwnd);
            HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
            _dpiScale = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        };
        // Changing Windows scaling (common on the 7" panel) left the pixel threshold at the old scale.
        DpiChanged += (_, e) => _dpiScale = e.NewDpi.DpiScaleX > 0 ? e.NewDpi.DpiScaleX : 1.0;

        HitStrip.TouchDown += (_, e) =>
        {
            _tracking = true;
            _startPt = e.GetTouchPoint(this).Position;
            ShowPill(0.25);
            HitStrip.CaptureTouch(e.TouchDevice);
            e.Handled = true;
        };
        HitStrip.TouchMove += (_, e) =>
        {
            if (!_tracking) return;
            var p = e.GetTouchPoint(this).Position;
            if (Evaluate(p.X - _startPt.X, p.Y - _startPt.Y, _thresholdDip)) StopTracking(e.TouchDevice);
            e.Handled = true;
        };
        HitStrip.TouchUp += (_, e) => StopTracking(e.TouchDevice);
        HitStrip.LostTouchCapture += (_, _) => { _tracking = false; ShowPill(0); };

        HitStrip.MouseLeftButtonDown += (_, e) =>
        {
            if (e.StylusDevice != null) return; // touch-promoted; handled above
            _tracking = true;
            _startPt = e.GetPosition(this);
            ShowPill(0.25);
            HitStrip.CaptureMouse();
        };
        HitStrip.MouseMove += (_, e) =>
        {
            if (e.StylusDevice != null || !_tracking || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(this);
            if (Evaluate(p.X - _startPt.X, p.Y - _startPt.Y, _thresholdDip)) StopTracking(null);
        };
        HitStrip.MouseLeftButtonUp += (_, e) =>
        {
            if (e.StylusDevice != null) return;
            StopTracking(null);
        };
        HitStrip.LostMouseCapture += (_, _) => { _tracking = false; ShowPill(0); };
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WM_MOUSEACTIVATE:
                handled = true;
                return (IntPtr)MA_NOACTIVATE;
            case WM_POINTERACTIVATE:
                handled = true;
                return (IntPtr)PA_NOACTIVATE;
            case WM_POINTERDOWN:
            {
                _pointerId = (uint)(wParam.ToInt64() & 0xFFFF);
                _pointerTracking = true;
                (_pStartX, _pStartY) = Unpack(lParam);
                ShowPill(0.25);
                handled = true; // no mouse promotion, no double handling by the WPF touch path
                return IntPtr.Zero;
            }
            case WM_POINTERUPDATE:
            {
                if (!_pointerTracking || (uint)(wParam.ToInt64() & 0xFFFF) != _pointerId) break;
                var (x, y) = Unpack(lParam);
                if (Evaluate(x - _pStartX, y - _pStartY, _thresholdDip * _dpiScale))
                    _pointerTracking = false;
                handled = true;
                return IntPtr.Zero;
            }
            case WM_POINTERUP:
                // Only the finger that started the swipe ends it.
                if ((uint)(wParam.ToInt64() & 0xFFFF) == _pointerId)
                {
                    _pointerTracking = false;
                    ShowPill(0);
                }
                handled = true;
                return IntPtr.Zero;
            case WM_POINTERCAPTURECHANGED:
                _pointerTracking = false;
                ShowPill(0);
                break;
        }
        return IntPtr.Zero;
    }

    private static (int X, int Y) Unpack(IntPtr lParam)
    {
        long v = lParam.ToInt64();
        return ((short)(v & 0xFFFF), (short)((v >> 16) & 0xFFFF));
    }

    /// <summary>Returns true when the swipe fired.</summary>
    private bool Evaluate(double dx, double dy, double threshold)
    {
        double inward = _side == "right" ? -dx : dx;
        if (inward <= 4)
        {
            ShowPill(0.15);
            return false;
        }
        ShowPill(Math.Min(0.85, 0.2 + inward / threshold * 0.65));

        if (inward < threshold || Math.Abs(inward) <= Math.Abs(dy) * 1.25) return false;
        if ((DateTime.UtcNow - _lastFireUtc).TotalMilliseconds < 450) return true;
        _lastFireUtc = DateTime.UtcNow;
        ShowPill(0);
        EdgeSwiped?.Invoke(_side);
        return true;
    }

    private void ShowPill(double opacity)
    {
        if (Dispatcher.CheckAccess()) PullPill.Opacity = opacity;
        else Dispatcher.BeginInvoke(() => PullPill.Opacity = opacity);
    }

    private void StopTracking(TouchDevice? td)
    {
        _tracking = false;
        ShowPill(0);
        if (td != null)
        {
            try { HitStrip.ReleaseTouchCapture(td); } catch { }
        }
        if (HitStrip.IsMouseCaptured) HitStrip.ReleaseMouseCapture();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_closed) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (!_closed) UpdateBounds();
        });
    }

    public void ApplyConfig(TouchGesturesConfig cfg)
    {
        if (_closed) return;
        _edgeWidthDip = Math.Clamp(cfg.EdgeZoneWidthPx, 12, 48);
        _thresholdDip = Math.Clamp(cfg.SwipeThresholdPx, 28, 120);
        UpdateBounds();
    }

    public void SetActive(bool active)
    {
        if (_closed) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_closed) return;
            if (active)
            {
                UpdateBounds();
                if (!IsVisible) Show();
            }
            else if (IsVisible)
            {
                _tracking = false;
                _pointerTracking = false;
                ShowPill(0);
                Hide();
            }
        });
    }

    public void ForceClose()
    {
        _closed = true;
        Close();
    }

    private void UpdateBounds()
    {
        double screenW = SystemParameters.PrimaryScreenWidth;
        double screenH = SystemParameters.PrimaryScreenHeight;
        Width = _edgeWidthDip;
        // Leave the corners free (window buttons, taskbar) but cover most of the edge.
        Height = Math.Round(screenH * 0.70);
        Top = Math.Round(screenH * 0.15);
        Left = _side == "right" ? Math.Max(0, screenW - Width) : 0;
    }
}

/// <summary>
/// HKLM\SOFTWARE\Policies\Microsoft\Windows\EdgeUI\AllowEdgeSwipe = 0 stops Windows from claiming edge swipes.
/// Needs admin; Explorer picks it up after sign-out (or an Explorer restart).
/// </summary>
public static class EdgeSwipePolicy
{
    private const string KeyPath = @"SOFTWARE\Policies\Microsoft\Windows\EdgeUI";

    public static bool IsSuppressed()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(KeyPath);
            return k?.GetValue("AllowEdgeSwipe") is int v && v == 0;
        }
        catch { return false; }
    }

    public static bool Apply(bool suppress)
    {
        try
        {
            if (suppress)
            {
                using var k = Registry.LocalMachine.CreateSubKey(KeyPath, true);
                k.SetValue("AllowEdgeSwipe", 0, RegistryValueKind.DWord);
            }
            else
            {
                using var k = Registry.LocalMachine.OpenSubKey(KeyPath, true);
                k?.DeleteValue("AllowEdgeSwipe", false);
            }
            return true;
        }
        catch (Exception ex)
        {
            EzgmHub.Services.AppLogger.Warn("EdgeSwipe", $"Policy write failed: {ex.Message}");
            return false;
        }
    }
}
