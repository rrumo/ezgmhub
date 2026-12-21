using System.Windows;
using System.Windows.Interop;
using EzgmHub.Models;
using EzgmHub.Native;

namespace EzgmHub.Windows;

public partial class RecIndicatorWindow : Window
{
    private CancellationTokenSource? _toastCts;
    private volatile bool _closed;

    public Func<bool>? TopRightHudActiveProvider { get; set; }

    public RecIndicatorWindow()
    {
        InitializeComponent();
        Closed += (_, _) => { _closed = true; _toastCts?.Cancel(); };
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Win32Interop.MakeClickThrough(hwnd);
            // The REC timer and "saved" toasts were burned into every recording and screenshot (FFmpeg and
            // CopyFromScreen capture the desktop). Windows 10 2004+; older builds simply ignore it.
            SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);
        };
    }

    private const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

    public void UpdateRecorder(RecorderStatus status)
    {
        if (_closed) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_closed) return;
            if (status.IsRecording)
            {
                // mm:ss wrapped to 00:00 after an hour; show total minutes instead.
                int secs = Math.Max(0, status.ElapsedSeconds);
                RecText.Text = $"REC {secs / 60:00}:{secs % 60:00}";
                RecPill.Visibility = Visibility.Visible;
            }
            else
            {
                RecPill.Visibility = Visibility.Collapsed;
            }
            RefreshVisibility();
        });
    }

    public void ShowToast(string message)
    {
        if (_closed) return;
        Dispatcher.BeginInvoke(async () =>
        {
            if (_closed) return;
            var old = _toastCts;
            _toastCts = new CancellationTokenSource();
            var ct = _toastCts.Token;
            old?.Cancel();
            old?.Dispose();

            ToastText.Text = message;
            ToastPill.Visibility = Visibility.Visible;
            RefreshVisibility();

            try
            {
                await Task.Delay(2200, ct);
                if (_closed) return;
                ToastPill.Visibility = Visibility.Collapsed;
                RefreshVisibility();
            }
            catch { }
        });
    }

    private void RefreshVisibility()
    {
        if (_closed) return;
        bool any = RecPill.Visibility == Visibility.Visible || ToastPill.Visibility == Visibility.Visible;
        if (!any)
        {
            Hide();
            return;
        }
        Show();
        UpdateLayout();
        var wa = SystemParameters.WorkArea;
        Left = wa.Right - ActualWidth - 8;
        Top = wa.Top + (TopRightHudActiveProvider?.Invoke() == true ? 48 : 8);
    }
}
