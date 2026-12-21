using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using EzgmHub.Native;
using EzgmHub.Services;
using Microsoft.Web.WebView2.Core;

namespace EzgmHub.Windows;

/// <summary>
/// Quick Menu overlay window.
/// Uses Win32 physical-pixel monitor DPI bounds (GetDpiForMonitor + SetWindowPos) so it never slides
/// off-screen on 175% DPI handhelds, and serializes WebView2 Suspend/Resume with SemaphoreSlim so it
/// never races into a blank surface.
/// </summary>
public partial class SidebarWindow : Window
{
    private readonly BridgeRouter _router;
    private readonly ConfigService _config;
    private readonly CoreWebView2Environment _env;
    private readonly TaskCompletionSource<bool> _navTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);

    private IntPtr _cachedHwnd;
    private volatile bool _cachedIsVisible;
    private long _lastHiddenTick = long.MinValue / 2;
    private long _shownTick = long.MinValue / 2;
    private long _lastToggleTick = long.MinValue / 2;
    private CancellationTokenSource? _suspendCts;
    private bool _isSuspended;
    private bool _lowMemory;
    private Task? _initTask;

    public event Action? SidebarOpened;

    public SidebarWindow(BridgeRouter router, ConfigService config, CoreWebView2Environment env)
    {
        _router = router;
        _config = config;
        _env = env;
        InitializeComponent();

        WebView.DefaultBackgroundColor = System.Drawing.Color.Transparent;

        SourceInitialized += (_, _) =>
        {
            _cachedHwnd = new WindowInteropHelper(this).Handle;
            if (HwndSource.FromHwnd(_cachedHwnd) is { CompositionTarget: { } ct })
                ct.BackgroundColor = System.Windows.Media.Colors.Transparent;
            var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(_cachedHwnd, ref margins);
            ApplyDwmTheme();
            Win32Interop.EnableRoundedCorners(_cachedHwnd, darkMode: IsDarkScheme());
            Win32Interop.SetWindowLong(_cachedHwnd, -20, Win32Interop.GetWindowLong(_cachedHwnd, -20) | 0x80); // WS_EX_TOOLWINDOW
        };

        IsVisibleChanged += (_, _) =>
        {
            _cachedIsVisible = IsVisible;
        };

        // Close when the user taps back into the game/desktop, with a 650ms grace window right after opening
        // (AYANEO firmware Win-key chords or fullscreen games briefly bounce focus on open).
        Deactivated += (_, _) =>
        {
            if (Environment.TickCount64 - _shownTick < 650)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (IsVisible)
                    {
                        Win32Interop.ForceForeground(Hwnd);
                        Activate();
                    }
                });
                return;
            }
            HideSidebar();
        };

        Closed += (_, _) => CancelScheduledSuspend();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

    private bool IsDarkScheme() => _config.Current.Theme.ColorScheme != "light";

    public void ApplyDwmTheme()
    {
        if (_cachedHwnd == IntPtr.Zero) return;
        try
        {
            int dark = IsDarkScheme() ? 1 : 0;
            int acrylic = 3; // DWMSBT_TRANSIENTWINDOW
            Win32Interop.DwmSetWindowAttribute(_cachedHwnd, 20, ref dark, sizeof(int));
            Win32Interop.DwmSetWindowAttribute(_cachedHwnd, 38, ref acrylic, sizeof(int));
        }
        catch { }
    }

    /// <summary>Default dock is right for the monochrome hub; user may explicitly choose bottom.</summary>
    public bool DockBottom => _config.Current.Theme.QuickMenuDock == "bottom";

    public IntPtr CachedHwnd => _cachedHwnd;
    public bool CachedIsVisible => _cachedIsVisible;
    public IntPtr Hwnd => _cachedHwnd != IntPtr.Zero ? _cachedHwnd : new WindowInteropHelper(this).Handle;

    private void CancelScheduledSuspend()
    {
        try { _suspendCts?.Cancel(); } catch { }
        try { _suspendCts?.Dispose(); } catch { }
        _suspendCts = null;
    }

    private void ScheduleSuspendWhenHidden()
    {
        CancelScheduledSuspend();
        var cts = _suspendCts = new CancellationTokenSource();
        PostLifecycle(active: false);

        _ = Task.Run(async () =>
        {
            try
            {
                // Keep warm for 30s so repeated Quick Menu opens stay instant and flicker-free.
                await Task.Delay(TimeSpan.FromSeconds(30), cts.Token);
                if (Dispatcher.HasShutdownStarted) return;
                await Dispatcher.InvokeAsync(async () =>
                {
                    if (cts.IsCancellationRequested || IsVisible || WebView.CoreWebView2 == null) return;
                    await _lifecycleGate.WaitAsync();
                    try
                    {
                        if (cts.IsCancellationRequested || IsVisible || WebView.CoreWebView2 is not { } core) return;
                        WebView.Visibility = Visibility.Hidden;
                        try { core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low; _lowMemory = true; } catch { }
                        _isSuspended = await core.TrySuspendAsync();
                    }
                    catch (Exception ex) { AppLogger.Warn("Sidebar", $"Suspend skipped: {ex.Message}"); }
                    finally { _lifecycleGate.Release(); }
                }).Task.Unwrap();
            }
            catch (OperationCanceledException) { }
            catch { }
        }, cts.Token);
    }

    private async Task EnsureResumedBeforeShowAsync()
    {
        CancelScheduledSuspend();
        await _lifecycleGate.WaitAsync();
        try
        {
            if (WebView.Visibility != Visibility.Visible)
                WebView.Visibility = Visibility.Visible;
            if (WebView.CoreWebView2 is { } core)
            {
                if (_isSuspended || core.IsSuspended)
                {
                    core.Resume();
                    _isSuspended = false;
                }
                if (_lowMemory)
                {
                    core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
                    _lowMemory = false;
                }
            }
        }
        catch (Exception ex) { AppLogger.Warn("Sidebar", $"WebView resume warning: {ex.Message}"); }
        finally { _lifecycleGate.Release(); }
    }

    private void PostLifecycle(bool active)
    {
        try
        {
            if (WebView.CoreWebView2 == null) return;
            var msg = JsonSerializer.Serialize(new { @event = "window:lifecycle", data = new { active } }, ConfigService.JsonOptions);
            WebView.CoreWebView2.PostWebMessageAsString(msg);
        }
        catch { }
    }

    private Task EnsureWebViewAsync()
    {
        if (_initTask is { IsFaulted: true } or { IsCanceled: true } && WebView.CoreWebView2 == null)
            _initTask = null;
        return _initTask ??= InitWebViewCoreAsync();
    }

    private async Task InitWebViewCoreAsync()
    {
        await WebView.EnsureCoreWebView2Async(_env);
        var core = WebView.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsPinchZoomEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.IsSwipeNavigationEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;

        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (!string.IsNullOrEmpty(e.Uri) &&
                (e.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                 e.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
            {
                try { Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true }); } catch { }
            }
        };

        core.NavigationCompleted += (_, _) =>
        {
            _navTcs.TrySetResult(true);
            if (_cachedIsVisible)
            {
                PostLifecycle(active: true);
                WebView.Focus();
            }
        };

        var wwwRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        Directory.CreateDirectory(wwwRoot);
        core.SetVirtualHostNameToFolderMapping("ezgmhub.local", wwwRoot, CoreWebView2HostResourceAccessKind.Allow);

        try
        {
            var mediaDir = _config.Current.Recorder.SaveDirectory;
            Directory.CreateDirectory(mediaDir);
            core.SetVirtualHostNameToFolderMapping("media.local", mediaDir, CoreWebView2HostResourceAccessKind.Allow);
        }
        catch (Exception ex) { AppLogger.Warn("Sidebar", $"Media folder mapping skipped: {ex.Message}"); }

        Directory.CreateDirectory(GameLibraryService.ArtDirectory);
        core.SetVirtualHostNameToFolderMapping("art.local", GameLibraryService.ArtDirectory, CoreWebView2HostResourceAccessKind.Allow);
        if (GameLibraryService.SteamLibraryCacheDir is { } steamCache)
            core.SetVirtualHostNameToFolderMapping("steamcache.local", steamCache, CoreWebView2HostResourceAccessKind.Allow);

        core.WebMessageReceived += async (_, args) =>
        {
            var req = args.TryGetWebMessageAsString();
            if (string.IsNullOrEmpty(req)) return;
            var resp = await _router.HandleRequestAsync(req);
            try { WebView.CoreWebView2?.PostWebMessageAsString(resp); }
            catch (Exception ex) { AppLogger.Warn("Sidebar", $"RPC reply dropped: {ex.Message}"); }
        };

        core.Navigate("https://ezgmhub.local/index.html?view=sidebar");
    }

    private double ComputeTargetWidthDip(double screenWDip) =>
        _config.Current.Theme.SidebarLayout == "compact-grid"
            ? Math.Round(Math.Clamp(screenWDip * 0.44, 380, 460))
            : Math.Round(Math.Clamp(screenWDip * 0.36, 320, 400));

    /// <summary>
    /// Computes target bounds in physical pixels directly from Win32 monitor info + GetDpiForMonitor,
    /// avoiding stale VisualTreeHelper.GetDpi values on hidden windows at 175% DPI.
    /// </summary>
    private (int PhysX, int PhysY, int PhysW, int PhysH, double DipL, double DipT, double DipW, double DipH) ComputePlacement()
    {
        IntPtr fg = Win32Interop.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == _cachedHwnd) fg = _cachedHwnd;
        var (rc, sx, sy) = Win32Interop.GetMonitorPhysicalBoundsAndScale(fg);

        int monW = Math.Max(640, rc.Right - rc.Left);
        int monH = Math.Max(480, rc.Bottom - rc.Top);
        double dipMonW = monW / sx;
        double dipMonH = monH / sy;

        if (DockBottom)
        {
            double dipH = Math.Round(Math.Clamp(dipMonH * 0.58, 360, 600));
            int physH = Math.Clamp((int)Math.Round(dipH * sy), 300, monH);
            int physX = rc.Left;
            int physY = rc.Bottom - physH;
            return (physX, physY, monW, physH, physX / sx, physY / sy, dipMonW, physH / sy);
        }
        else
        {
            double dipW = ComputeTargetWidthDip(dipMonW);
            int physW = Math.Clamp((int)Math.Round(dipW * sx), 320, monW);
            int physX = rc.Right - physW;
            int physY = rc.Top;
            return (physX, physY, physW, monH, physX / sx, physY / sy, physW / sx, dipMonH);
        }
    }

    private void ApplyPlacement()
    {
        var (px, py, pw, ph, dl, dt, dw, dh) = ComputePlacement();
        // Keep WPF layout bounds in sync and enforce exact physical position via Win32 SetWindowPos.
        Left = dl;
        Top = dt;
        Width = dw;
        Height = dh;
        if (_cachedHwnd != IntPtr.Zero)
        {
            Win32Interop.SetWindowPos(_cachedHwnd, Win32Interop.HWND_TOPMOST, px, py, pw, ph, Win32Interop.SWP_NOACTIVATE);
        }
        // Force WebView2 HwndHost to resize CoreWebView2Controller.Bounds when switching between right and bottom docks.
        WebView.Width = dw;
        WebView.Height = dh;
        WebView.InvalidateMeasure();
        WebView.InvalidateArrange();
        UpdateLayout();
        WebView.Width = double.NaN;
        WebView.Height = double.NaN;
        WebView.InvalidateMeasure();
        WebView.InvalidateArrange();
        UpdateLayout();
    }

    public void RefreshLayoutWidth()
    {
        ApplyDwmTheme();
        if (!IsVisible) return;
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (!IsVisible) return;
            ApplyPlacement();
            UpdateLayout();
        });
    }

    public async void ShowSidebar()
    {
        try
        {
            await EnsureResumedBeforeShowAsync();
            ApplyPlacement();
            _cachedIsVisible = true;
            _shownTick = Environment.TickCount64;
            Show();
            ApplyDwmTheme();
            ApplyPlacement();
            UpdateLayout();
            Win32Interop.ForceForeground(Hwnd);
            Activate();

            await EnsureWebViewAsync();
            if (!IsVisible) return;

            PostLifecycle(active: true);
            SidebarOpened?.Invoke();
            WebView.Focus();
        }
        catch (Exception ex)
        {
            AppLogger.Error("Sidebar", "ShowSidebar failed", ex);
        }
    }

    public void HideSidebar()
    {
        if (!IsVisible) return;
        _cachedIsVisible = false;
        _lastHiddenTick = Environment.TickCount64;
        // Keep WebView.Visibility = Visible while simply hiding the WPF window; ScheduleSuspendWhenHidden
        // handles low-memory/suspend cleanly after 30s without breaking HwndHost bounds on quick reopen.
        Hide();
        ScheduleSuspendWhenHidden();
    }

    public void ToggleSidebar()
    {
        long now = Environment.TickCount64;
        if (now - _lastToggleTick < 200) return;
        _lastToggleTick = now;

        if (IsVisible)
        {
            HideSidebar();
            return;
        }
        if (now - _lastHiddenTick < 300) return;
        ShowSidebar();
    }

    public async Task EnsureLoadedForQaAsync()
    {
        await Dispatcher.InvokeAsync(EnsureWebViewAsync).Task.Unwrap();
        await Task.WhenAny(_navTcs.Task, Task.Delay(8000));
    }

    public async Task<string> EvalScriptAsync(string js)
    {
        return await Dispatcher.InvokeAsync(async () =>
        {
            if (WebView.CoreWebView2 == null) return "null";
            return await WebView.CoreWebView2.ExecuteScriptAsync(js);
        }).Task.Unwrap();
    }

    public void PushEvent(string eventName, object payload)
    {
        if (!_cachedIsVisible) return;
        try
        {
            var msg = JsonSerializer.Serialize(new { @event = eventName, data = payload }, ConfigService.JsonOptions);
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    if (WebView.CoreWebView2 != null && IsVisible)
                        WebView.CoreWebView2.PostWebMessageAsString(msg);
                }
                catch { }
            });
        }
        catch { }
    }
}
