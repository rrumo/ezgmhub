using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using EzgmHub.Models;
using EzgmHub.Native;

namespace EzgmHub.Windows;

public partial class HudWindow : Window
{
    private static readonly SolidColorBrush MonochromeBorderBrush = CreateBrush(0xE5, 0xE5, 0xE5);
    private string _lastText = string.Empty;
    private string _lastPos = string.Empty;
    private volatile bool _closed;
    private volatile bool _cachedIsVisible;
    private volatile bool _isTopRightActive;

    /// <summary>Visibility readable from the telemetry thread without a dispatcher hop.</summary>
    public bool CachedIsVisible => _cachedIsVisible;
    public bool IsTopRightActive => _isTopRightActive;

    private static SolidColorBrush CreateBrush(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }

    public HudWindow()
    {
        InitializeComponent();
        Closed += (_, _) => _closed = true;
        IsVisibleChanged += (_, _) => _cachedIsVisible = IsVisible;
        SourceInitialized += (_, _) =>
        {
            Win32Interop.MakeClickThrough(new WindowInteropHelper(this).Handle);
        };
    }

    public void UpdateHud(HardwareSnapshot snap, HudConfig cfg, string activeTheme)
    {
        if (_closed) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_closed) return;
            if (cfg.Style == "off")
            {
                _isTopRightActive = false;
                if (IsVisible) Hide();
                return;
            }

            if (!IsVisible) Show();
            Opacity = Math.Clamp(cfg.Opacity, 0.3, 1.0);
            _isTopRightActive = cfg.Position == "top-right";
            if (!ReferenceEquals(PillBorder.BorderBrush, MonochromeBorderBrush))
                PillBorder.BorderBrush = MonochromeBorderBrush;

            string cpuTemp = snap.CpuTempC > 0 ? $" {snap.CpuTempC:0}°C" : "";
            string gpuInfo = snap.GpuTempC > 0 ? $"GPU {snap.GpuUsagePercent:0}% {snap.GpuTempC:0}°C" : $"GPU {snap.GpuUsagePercent:0}%";
            string pwr = $"{snap.CurrentTdpWatts:0.0}W";
            string fan = snap.FanAuto ? "FAN AUTO" : $"FAN {snap.FanPercent}%";
            string bat = snap.IsPluggedIn ? $"AC {snap.BatteryPercent}%" : $"BAT {snap.BatteryPercent}%";

            string text = cfg.Style switch
            {
                "pill" => $"⚡ {pwr}  ·  CPU {snap.CpuUsagePercent:0}%{cpuTemp}  ·  {bat}",
                // "0.1" is not "one decimal": the trailing 1 is a literal, so 3.5 GB printed as "41G".
                "oneline" => $"⚡ {pwr} | CPU {snap.CpuUsagePercent:0}%{cpuTemp} | {gpuInfo} | {fan} | RAM {snap.RamUsedMb / 1024.0:0.0}G | {bat}",
                _ => $"⚡ {pwr}   CPU {snap.CpuUsagePercent:0}%{cpuTemp}   {gpuInfo}\n{fan}   RAM {snap.RamUsedMb / 1024.0:0.0}/{snap.RamTotalMb / 1024.0:0.0}G   {bat}"
            };

            bool needRelayout = text != _lastText || cfg.Position != _lastPos;
            if (text != _lastText)
            {
                _lastText = text;
                Line1Text.Text = text;
            }
            if (needRelayout)
            {
                _lastPos = cfg.Position;
                PositionWindow(cfg.Position);
            }
        });
    }

    private void PositionWindow(string pos)
    {
        var wa = SystemParameters.WorkArea;
        UpdateLayout();
        switch (pos)
        {
            case "top-right":
                Left = wa.Right - ActualWidth - 6;
                Top = wa.Top + 6;
                break;
            case "bottom-left":
                Left = wa.Left + 6;
                Top = wa.Bottom - ActualHeight - 6;
                break;
            case "bottom-right":
                Left = wa.Right - ActualWidth - 6;
                Top = wa.Bottom - ActualHeight - 6;
                break;
            default:
                Left = wa.Left + 6;
                Top = wa.Top + 6;
                break;
        }
    }
}
