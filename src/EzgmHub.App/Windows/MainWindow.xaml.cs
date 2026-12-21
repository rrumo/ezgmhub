using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Shell;
using EzgmHub.Native;
using EzgmHub.Services;
using Microsoft.Web.WebView2.Core;

namespace EzgmHub.Windows;

/// <summary>
/// Primary hub window.
/// Never hides WebView2 or calls TrySuspendAsync while the window is still visible (Deactivated only
/// sends a lifecycle pause event so animations drop to ~0% CPU without black-screening).
/// True suspension happens only after 5s hidden/minimized and is serialized via SemaphoreSlim.
/// </summary>
public partial class MainWindow : Window
{
    private readonly BridgeRouter _router;
    private readonly ConfigService _config;
    private readonly CoreWebView2Environment _env;
    private TaskCompletionSource<bool> _navTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);

    private bool _isInitialized;
    private bool _forceExit;
    private bool _shouldStartMaximized;
    private IntPtr _cachedHwnd;
    private volatile bool _cachedIsVisible;
    private volatile bool _backgroundThrottled;
    private CancellationTokenSource? _suspendCts;
    private bool _isSuspended;
    private bool _lowMemory;
    private bool _clientReady;
    private string? _resumeGame;
    private bool _discarded;
    private bool _spotlightPending;
    private object? _endPending;

    // Commands can arrive before the first React mount (including startup to tray).
    public void OpenSpotlight()
    {
        _spotlightPending = true;
        BringToFront();
    }

    // Queue the notification on the renderer before the host hides the window.
    // A deferred PushEvent would see an invisible window and drop it.
    public void NotifyGameEntered(string id, string title)
    {
        if (!_cachedIsVisible || WebView.CoreWebView2 is not { } core) return;
        try
        {
            core.PostWebMessageAsString(JsonSerializer.Serialize(
                new { @event = "game:entered", data = new { id, title } }, BridgeRouter.WireOptions));
        }
        catch (Exception ex) { AppLogger.Warn("MainWindow", ex.Message); }
    }

    public void GameEnded(object summary)
    {
        if (_cachedIsVisible && _clientReady) PushEvent("game:ended", summary);
        else _endPending = summary;
    }

    private void FlushCommands()
    {
        if (!_clientReady || !_cachedIsVisible) return;
        if (_spotlightPending) PushEvent("ui:openSpotlight", new { });
        if (_endPending is { } summary) PushEvent("game:ended", summary);
        _spotlightPending = false;
        _endPending = null;
    }
    private Rect _restoreBounds;

    public event Action<string[]>? FilesDropped;
    public event Action? Resumed;
    private bool _refreshOnResume;

    public MainWindow(BridgeRouter router, ConfigService config, CoreWebView2Environment env)
    {
        _router = router;
        _config = config;
        _env = env;
        InitializeComponent();

        var (left, top, width, height, max) = ComputeStartupBounds(SystemParameters.WorkArea);
        Left = left;
        Top = top;
        Width = width;
        Height = height;
        _restoreBounds = new Rect(left, top, width, height);
        _shouldStartMaximized = max;

        IsVisibleChanged += (_, _) =>
        {
            _cachedIsVisible = IsVisible && WindowState != WindowState.Minimized;
            if (IsVisible) _ = EnsureResumedBeforeShowAsync();
            else SetBackgroundThrottle(false);
        };
        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closing += OnClosing;
        PreviewKeyDown += OnPreviewKeyDown;

        Activated += (_, _) =>
        {
            _ = EnsureResumedBeforeShowAsync();
            SetBackgroundThrottle(false);
            if (_isInitialized && WebView.CoreWebView2 != null)
                WebView.Focus();
        };

        Deactivated += (_, _) =>
        {
            // Keep WebView visible and painted while another window is focused; only pause JS animations/polling.
            PostLifecycle(active: false);
        };

        StateChanged += (_, _) =>
        {
            _cachedIsVisible = IsVisible && WindowState != WindowState.Minimized;
            if (WindowState == WindowState.Minimized)
            {
                ScheduleSuspendWhenHidden();
            }
            else if (IsVisible)
            {
                _ = EnsureResumedBeforeShowAsync();
            }
        };
    }

    public IntPtr CachedHwnd => _cachedHwnd;
    public bool CachedIsVisible => _cachedIsVisible;
    public bool IsFullscreen { get; private set; }
    public bool IsBackgroundThrottled => _backgroundThrottled;
    public IntPtr Hwnd => _cachedHwnd != IntPtr.Zero ? _cachedHwnd : new WindowInteropHelper(this).Handle;

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.F11)
        {
            e.Handled = true;
            ToggleMaximize();
        }
    }

    public static (double Left, double Top, double Width, double Height, bool Maximize) ComputeStartupBounds(Rect workArea)
    {
        double waW = Math.Max(640, workArea.Width);
        double waH = Math.Max(420, workArea.Height);
        bool compactHandheld = waW <= 1366 || waH <= 820;

        double w = compactHandheld
            ? Math.Max(640, Math.Min(waW - 24, Math.Round(waW * 0.94)))
            : Math.Min(1220, Math.Round(waW * 0.88));
        double h = compactHandheld
            ? Math.Max(420, Math.Min(waH - 24, Math.Round(waH * 0.92)))
            : Math.Min(760, Math.Round(waH * 0.86));

        w = Math.Min(w, waW);
        h = Math.Min(h, waH);

        double left = Math.Max(workArea.Left, Math.Round(workArea.Left + (waW - w) / 2.0));
        double top = Math.Max(workArea.Top, Math.Round(workArea.Top + (waH - h) / 2.0));
        return (left, top, w, h, compactHandheld);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _cachedHwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_cachedHwnd)?.AddHook(WndProc);
        ApplyInitialBounds();
    }

    private void ApplyInitialBounds()
    {
        var wa = SystemParameters.WorkArea;
        var (left, top, width, height, max) = ComputeStartupBounds(wa);
        Left = left;
        Top = top;
        Width = width;
        Height = height;
        _restoreBounds = new Rect(left, top, width, height);
        if (_shouldStartMaximized || max)
        {
            _shouldStartMaximized = false;
            EnterFullscreen();
        }
        else
        {
            Win32Interop.SetWindowCornerPreference(_cachedHwnd, 2, darkMode: _config.Current.Theme.ColorScheme != "light");
        }
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32Interop.WM_GETMINMAXINFO && lParam != IntPtr.Zero)
        {
            var mmi = Marshal.PtrToStructure<Win32Interop.MINMAXINFO>(lParam);
            IntPtr monitor = Win32Interop.MonitorFromWindow(hwnd, Win32Interop.MONITOR_DEFAULTTONEAREST);
            if (monitor != IntPtr.Zero)
            {
                var mi = new Win32Interop.MONITORINFO { cbSize = Marshal.SizeOf<Win32Interop.MONITORINFO>() };
                if (Win32Interop.GetMonitorInfo(monitor, ref mi))
                {
                    mmi.ptMaxPosition.X = 0;
                    mmi.ptMaxPosition.Y = 0;
                    mmi.ptMaxSize.X = Math.Abs(mi.rcMonitor.Right - mi.rcMonitor.Left);
                    mmi.ptMaxSize.Y = Math.Abs(mi.rcMonitor.Bottom - mi.rcMonitor.Top);
                    Marshal.StructureToPtr(mmi, lParam, true);
                    handled = true;
                }
            }
        }
        return IntPtr.Zero;
    }

    public void EnterFullscreen()
    {
        if (!IsFullscreen && WindowState == WindowState.Normal && Width >= MinWidth && Height >= MinHeight)
            _restoreBounds = new Rect(Left, Top, Width, Height);
        IsFullscreen = true;
        if (WindowState == WindowState.Maximized)
            WindowState = WindowState.Normal;
        WindowChrome.SetWindowChrome(this, null);
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.None;
        if (_cachedHwnd != IntPtr.Zero)
        {
            Win32Interop.SetWindowCornerPreference(_cachedHwnd, 1, darkMode: _config.Current.Theme.ColorScheme != "light");
            Win32Interop.SetWindowPos(_cachedHwnd, IntPtr.Zero, 0, 0, 0, 0,
                Win32Interop.SWP_NOMOVE | Win32Interop.SWP_NOSIZE | Win32Interop.SWP_NOZORDER | Win32Interop.SWP_FRAMECHANGED);
        }
        WindowState = WindowState.Maximized;
        PushEvent("window:state", new { isFullscreen = true });
    }

    public void ExitFullscreen(bool restorePosition = true)
    {
        IsFullscreen = false;
        WindowState = WindowState.Normal;
        ResizeMode = ResizeMode.CanResize;
        WindowStyle = WindowStyle.None;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0)
        });
        if (_cachedHwnd != IntPtr.Zero)
        {
            Win32Interop.SetWindowCornerPreference(_cachedHwnd, 2, darkMode: _config.Current.Theme.ColorScheme != "light");
            Win32Interop.SetWindowPos(_cachedHwnd, IntPtr.Zero, 0, 0, 0, 0,
                Win32Interop.SWP_NOMOVE | Win32Interop.SWP_NOSIZE | Win32Interop.SWP_NOZORDER | Win32Interop.SWP_FRAMECHANGED);
        }

        var wa = SystemParameters.WorkArea;
        var rb = _restoreBounds;
        if (rb.Width < MinWidth || rb.Height < MinHeight || rb.Width > wa.Width || rb.Height > wa.Height)
        {
            var (l, t, w, h, _) = ComputeStartupBounds(wa);
            rb = new Rect(l, t, w, h);
        }
        Width = Math.Clamp(rb.Width, MinWidth, Math.Max(MinWidth, wa.Width));
        Height = Math.Clamp(rb.Height, MinHeight, Math.Max(MinHeight, wa.Height));
        if (restorePosition)
        {
            Left = Math.Clamp(rb.Left, wa.Left, Math.Max(wa.Left, wa.Right - Width));
            Top = Math.Clamp(rb.Top, wa.Top, Math.Max(wa.Top, wa.Bottom - Height));
        }
        PushEvent("window:state", new { isFullscreen = false });
    }

    public void StartWindowDrag()
    {
        Dispatcher.Invoke(() =>
        {
            if (_cachedHwnd == IntPtr.Zero) return;
            if ((Win32Interop.GetAsyncKeyState(0x01) & 0x8000) == 0) return;
            try
            {
                if (IsFullscreen || WindowState == WindowState.Maximized)
                {
                    Win32Interop.GetCursorPos(out var pt);
                    var transform = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice;
                    var dipPt = transform.HasValue
                        ? transform.Value.Transform(new System.Windows.Point(pt.X, pt.Y))
                        : new System.Windows.Point(pt.X, pt.Y);
                    double ratio = Math.Clamp((dipPt.X - Left) / Math.Max(1.0, ActualWidth), 0.15, 0.85);
                    ExitFullscreen(restorePosition: false);
                    var wa = SystemParameters.WorkArea;
                    Left = Math.Clamp(dipPt.X - Width * ratio, wa.Left, Math.Max(wa.Left, wa.Right - Width));
                    Top = Math.Clamp(dipPt.Y - 22, wa.Top, Math.Max(wa.Top, wa.Bottom - Height));
                }
                Win32Interop.ReleaseCapture();
                Win32Interop.SendMessage(_cachedHwnd, Win32Interop.WM_NCLBUTTONDOWN, (IntPtr)Win32Interop.HTCAPTION, IntPtr.Zero);
            }
            catch { }
        });
    }

    public void MoveWindowByDelta(double dx, double dy)
    {
        Dispatcher.Invoke(() =>
        {
            try
            {
                var wa = SystemParameters.WorkArea;
                if (IsFullscreen || WindowState == WindowState.Maximized)
                {
                    ExitFullscreen(restorePosition: false);
                    Left = Math.Clamp(wa.Left + (wa.Width - Width) / 2.0 + dx, wa.Left, Math.Max(wa.Left, wa.Right - Width));
                    Top = Math.Clamp(wa.Top + 12 + dy, wa.Top, Math.Max(wa.Top, wa.Bottom - 60));
                    return;
                }
                Left = Math.Clamp(Left + dx, wa.Left - Width + 120, wa.Right - 120);
                Top = Math.Clamp(Top + dy, wa.Top, wa.Bottom - 60);
            }
            catch { }
        });
    }

    public async Task WaitForWebViewReadyAsync(int timeoutMs = 8000)
    {
        await Task.WhenAny(_navTcs.Task, Task.Delay(timeoutMs));
    }

    public async Task CapturePngAsync(string path)
    {
        await Dispatcher.InvokeAsync(async () =>
        {
            if (WebView.CoreWebView2 == null) return;
            await using var fs = File.Create(path);
            await WebView.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
        }).Task.Unwrap();
    }

    public async Task<string> EvalScriptAsync(string js)
    {
        return await Dispatcher.InvokeAsync(async () =>
        {
            if (WebView.CoreWebView2 == null) return "null";
            return await WebView.CoreWebView2.ExecuteScriptAsync(js);
        }).Task.Unwrap();
    }

    private void CancelScheduledSuspend()
    {
        try { _suspendCts?.Cancel(); } catch { }
        try { _suspendCts?.Dispose(); } catch { }
        _suspendCts = null;
    }

    private void ScheduleSuspendWhenHidden()
    {
        CancelScheduledSuspend();
        _refreshOnResume = true;
        var cts = _suspendCts = new CancellationTokenSource();
        PostLifecycle(active: false);

        _ = SuspendWhenIdleAsync(cts.Token);
    }

    private async Task SuspendWhenIdleAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), token);
            if (_cachedIsVisible || WebView.CoreWebView2 is not { } core) return;
            // Read before suspension. Executing script on a suspended page would wake it.
            string? selection = null;
            try
            {
                var result = await core.ExecuteScriptAsync("window.__idleHomeSelection?.() ?? null");
                selection = JsonSerializer.Deserialize<string>(result);
            }
            catch (Exception ex) { AppLogger.Warn("MainWindow", ex.Message); }
            await _lifecycleGate.WaitAsync(token);
            try
            {
                if (token.IsCancellationRequested || _cachedIsVisible || _forceExit) return;
                WebView.Visibility = Visibility.Hidden;
                try { core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low; _lowMemory = true; } catch { }
                _isSuspended = await core.TrySuspendAsync();
            }
            finally { _lifecycleGate.Release(); }

            // Keep settings, searches, open dialogs and pending operations intact.
            if (selection == null || !_isSuspended) return;
            await Task.Delay(TimeSpan.FromSeconds(25), token);
            if (token.IsCancellationRequested || _cachedIsVisible || _forceExit || !core.IsSuspended) return;
            var old = WebView;
            var parent = (System.Windows.Controls.Grid)old.Parent;
            parent.Children.Remove(old);
            old.Dispose();
            WebView = new Microsoft.Web.WebView2.Wpf.WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(16, 17, 22) };
            UnregisterName("WebView");
            RegisterName("WebView", WebView);
            parent.Children.Add(WebView);
            _navTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _clientReady = _isSuspended = _lowMemory = _refreshOnResume = false;
            _resumeGame = selection;
            _discarded = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { AppLogger.Warn("MainWindow", $"Idle release skipped: {ex.Message}"); }
    }

    public async Task EnsureResumedBeforeShowAsync()
    {
        CancelScheduledSuspend();
        await _lifecycleGate.WaitAsync();
        try
        {
            if (_discarded && _cachedIsVisible)
            {
                _discarded = false;
                try { await InitializeWebViewAsync(); }
                catch { _discarded = true; throw; }
                return;
            }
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
                PostLifecycle(active: true);
                if (_refreshOnResume && _cachedIsVisible)
                {
                    _refreshOnResume = false;
                    Resumed?.Invoke();
                    FlushCommands();
                }
            }
        }
        catch (Exception ex) { AppLogger.Warn("MainWindow", $"WebView resume warning: {ex.Message}"); }
        finally { _lifecycleGate.Release(); }
    }

    /// <summary>
    /// Soft throttle when a fullscreen game covers the home window: pause animations &amp; telemetry pushes
    /// without hiding the WebView control (prevents permanent blanking on Alt-Tab).
    /// </summary>
    public void SetBackgroundThrottle(bool on)
    {
        if (_backgroundThrottled == on) return;
        _backgroundThrottled = on;
        PostLifecycle(active: !on);
    }

    private void PostLifecycle(bool active)
    {
        try
        {
            if (WebView.CoreWebView2 == null) return;
            var msg = JsonSerializer.Serialize(new { @event = "window:lifecycle", data = new { active } }, BridgeRouter.WireOptions);
            WebView.CoreWebView2.PostWebMessageAsString(msg);
        }
        catch { }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Win32Interop.SetWindowCornerPreference(Hwnd, IsFullscreen ? 1 : 2, darkMode: _config.Current.Theme.ColorScheme != "light");
        if (_isInitialized) return;
        _isInitialized = true;

        try
        {
            await InitializeWebViewAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow", "WebView2 initialization failed", ex);
            _discarded = true;
            _navTcs.TrySetResult(false);
        }
    }

    private async Task InitializeWebViewAsync()
    {
        await WebView.EnsureCoreWebView2Async(_env);
        var core = WebView.CoreWebView2;
        WebViewPolicy.Apply(core);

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

        var wwwRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        Directory.CreateDirectory(wwwRoot);
        core.SetVirtualHostNameToFolderMapping("ezgmhub.local", wwwRoot, CoreWebView2HostResourceAccessKind.Allow);

        try
        {
            var mediaDir = _config.Current.Recorder.SaveDirectory;
            Directory.CreateDirectory(mediaDir);
            core.SetVirtualHostNameToFolderMapping("media.local", mediaDir, CoreWebView2HostResourceAccessKind.Allow);
        }
        catch (Exception ex) { AppLogger.Warn("MainWindow", $"Media folder mapping skipped: {ex.Message}"); }

        Directory.CreateDirectory(Services.GameLibraryService.ArtDirectory);
        core.SetVirtualHostNameToFolderMapping("art.local", Services.GameLibraryService.ArtDirectory, CoreWebView2HostResourceAccessKind.Allow);
        if (Services.GameLibraryService.SteamLibraryCacheDir is { } steamCache)
            core.SetVirtualHostNameToFolderMapping("steamcache.local", steamCache, CoreWebView2HostResourceAccessKind.Allow);
        UpdateBgmMapping();

        core.WebMessageReceived += async (_, args) =>
        {
            var req = WebViewPolicy.Read(args);
            if (req == "ui_ready")
            {
                _clientReady = true;
                FlushCommands();
                return;
            }
            if (req == "drop_files" && args.AdditionalObjects is { Count: > 0 })
            {
                var paths = args.AdditionalObjects
                    .OfType<CoreWebView2File>()
                    .Select(f => f.Path)
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .ToArray();
                if (paths.Length > 0)
                    FilesDropped?.Invoke(paths);
                return;
            }
            if (string.IsNullOrEmpty(req)) return;
            var resp = await _router.HandleRequestAsync(req);
            try { if (ReferenceEquals(core, WebView.CoreWebView2)) core.PostWebMessageAsString(resp); }
            catch (Exception ex) { AppLogger.Warn("MainWindow", $"RPC reply dropped: {ex.Message}"); }
        };

        core.NavigationStarting += (_, e) => { if (!e.Cancel) _clientReady = false; };
        core.NavigationCompleted += (_, _) =>
        {
            _navTcs.TrySetResult(true);
            PushEvent("window:state", new { isFullscreen = IsFullscreen });
            if (_cachedIsVisible)
            {
                PostLifecycle(active: true);
                WebView.Focus();
            }
        };

        string resume = _resumeGame == null ? "" : "&resume=" + Uri.EscapeDataString(_resumeGame);
        core.Navigate("https://ezgmhub.local/index.html?view=main" + resume);
    }

    public void UpdateBgmMapping()
    {
        try
        {
            if (WebView.CoreWebView2 == null) return;
            var p = _config.Current.Theme.CustomBgmPath;
            if (!string.IsNullOrWhiteSpace(p) && File.Exists(p))
            {
                var dir = Path.GetDirectoryName(p);
                if (!string.IsNullOrEmpty(dir))
                    WebView.CoreWebView2.SetVirtualHostNameToFolderMapping("bgm.local", dir, CoreWebView2HostResourceAccessKind.Allow);
            }
            else
            {
                try { WebView.CoreWebView2.ClearVirtualHostNameToFolderMapping("bgm.local"); } catch { }
            }
        }
        catch { }
    }

    public void PushEvent(string eventName, object payload)
    {
        if (!_cachedIsVisible) return;
        try
        {
            var msg = JsonSerializer.Serialize(new { @event = eventName, data = payload }, BridgeRouter.WireOptions);
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    if (_cachedIsVisible && WebView.CoreWebView2 != null)
                        WebView.CoreWebView2.PostWebMessageAsString(msg);
                }
                catch { }
            });
        }
        catch { }
    }

    public void SendToBackground()
    {
        if (!IsVisible) return;
        Hide();
        ScheduleSuspendWhenHidden();
    }

    public async void BringToFront()
    {
        try
        {
            await EnsureResumedBeforeShowAsync();
            SetBackgroundThrottle(false);
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized)
                WindowState = _shouldStartMaximized || IsFullscreen ? WindowState.Maximized : WindowState.Normal;
            FlushCommands();
            Topmost = true;
            Activate();
            Topmost = false;
            Win32Interop.ForceForeground(Hwnd);
            if (WebView.CoreWebView2 != null) WebView.Focus();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow", $"BringToFront warning: {ex.Message}");
        }
    }

    public void ToggleMaximize()
    {
        if (IsFullscreen || WindowState == WindowState.Maximized)
            ExitFullscreen(restorePosition: true);
        else
            EnterFullscreen();
    }

    public void ForceClose()
    {
        CancelScheduledSuspend();
        _forceExit = true;
        WebView.Dispose();
        Close();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_forceExit)
        {
            e.Cancel = true;
            Hide();
            ScheduleSuspendWhenHidden();
        }
    }
}
