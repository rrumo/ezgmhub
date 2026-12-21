using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace EzgmHub.Native;

/// <summary>A program's large (256 px) icon as PNG, the same one Explorer shows. Icon.ExtractAssociatedIcon stops at 32 px.</summary>
public static class ShellIcon
{
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr hbitmap);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int Cx, Cy; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, in Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);

    private const int IconOnly = 0x4, BiggerSizeOk = 0x1;

    /// <summary>path: an exe / lnk, or "shell:AppsFolder\{AppUserModelId}" for Store and Xbox games.</summary>
    public static bool SavePng(string path, string pngFile)
    {
        IntPtr bmp = IntPtr.Zero;
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, in iid, out var factory) != 0) return false;
            try { if (factory.GetImage(new SIZE { Cx = 256, Cy = 256 }, IconOnly | BiggerSizeOk, out bmp) != 0) return false; }
            finally { Marshal.ReleaseComObject(factory); }
            var source = Imaging.CreateBitmapSourceFromHBitmap(bmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(source));
            using var file = File.Create(pngFile);
            png.Save(file);
            return true;
        }
        catch { return false; }
        finally { if (bmp != IntPtr.Zero) DeleteObject(bmp); }
    }
}
