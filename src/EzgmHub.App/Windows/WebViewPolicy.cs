using EzgmHub.Services;
using Microsoft.Web.WebView2.Core;

namespace EzgmHub.Windows;

internal static class WebViewPolicy
{
    // The bridge is only available to the packaged application, never to a linked page.
    internal static bool IsAppPage(string source) =>
        Uri.TryCreate(source, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.Host == "ezgmhub.local" &&
        uri.AbsolutePath == "/index.html";

    internal static void Apply(CoreWebView2 core)
    {
        core.NavigationStarting += (_, e) => e.Cancel = !IsAppPage(e.Uri);
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsPinchZoomEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.IsSwipeNavigationEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        long lastRecovery = -60000;
        core.ProcessFailed += (_, args) =>
        {
            AppLogger.Warn("WebView", $"Process failure: {args.ProcessFailedKind}");
            if (args.ProcessFailedKind != CoreWebView2ProcessFailedKind.RenderProcessExited ||
                Environment.TickCount64 - lastRecovery < 30000) return;
            lastRecovery = Environment.TickCount64;
            try { core.Reload(); }
            catch (Exception ex) { AppLogger.Warn("WebView", ex.Message); }
        };
    }

    internal static string? Read(CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (!IsAppPage(args.Source)) return null;
        try { return args.TryGetWebMessageAsString(); }
        catch (ArgumentException) { return null; }
    }
}
