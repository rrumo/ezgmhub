using System.Diagnostics;
using System.Runtime.InteropServices;
using EzgmHub.Services;

namespace EzgmHub.Native;

/// <summary>
/// Shows / hides the Windows touch keyboard.
/// On Windows 10 1903+ and 11, TabTip.exe is always running, so starting it again does nothing
/// (that is why v2.1's keyboard button never showed a keyboard). The supported way is the
/// ITipInvocation COM interface exposed by the running TabTip, falling back to the classic osk.exe.
/// </summary>
public static class TouchKeyboard
{
    [ComImport, Guid("4ce576fa-83dc-4F88-951c-9d0782b4e376")]
    private class UIHostNoLaunch { }

    [ComImport, Guid("37c994e7-432b-4834-a2f7-dce1f13b834b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITipInvocation
    {
        void Toggle(IntPtr hwnd);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDesktopWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private static string TabTipPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), "microsoft shared", "ink", "TabTip.exe");

    public static string Toggle()
    {
        // The classic keyboard is a normal window: close it if it is the one showing.
        var osk = FindWindow("OSKMainClass", null);
        if (osk != IntPtr.Zero)
        {
            PostMessage(osk, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
            return "closed_osk";
        }

        if (TryToggleTip()) return "toggled";

        // TabTip not running yet (first boot after sign-in): start it de-elevated through Explorer, then retry.
        if (File.Exists(TabTipPath) && !IsTabTipRunning())
        {
            try
            {
                using (Process.Start(new ProcessStartInfo("explorer.exe", $"\"{TabTipPath}\"") { UseShellExecute = true })) { }
                for (int i = 0; i < 15; i++)
                {
                    Thread.Sleep(100);
                    if (TryToggleTip()) return "toggled";
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Keyboard", $"TabTip start failed: {ex.Message}");
            }
        }

        try
        {
            using (Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "osk.exe")) { UseShellExecute = true })) { }
            return "opened_osk";
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Keyboard", $"osk.exe failed: {ex.Message}");
            return "failed";
        }
    }

    private static bool IsTabTipRunning()
    {
        var procs = Process.GetProcessesByName("TabTip");
        foreach (var p in procs) p.Dispose(); // the array's Process objects each hold a handle
        return procs.Length > 0;
    }

    private static bool TryToggleTip()
    {
        object? obj = null;
        try
        {
            obj = new UIHostNoLaunch();
            ((ITipInvocation)obj).Toggle(GetDesktopWindow());
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Keyboard", $"ITipInvocation failed: {ex.Message}");
            return false;
        }
        finally
        {
            if (obj != null) Marshal.ReleaseComObject(obj);
        }
    }
}
