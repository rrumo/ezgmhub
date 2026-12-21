using System.Runtime.InteropServices;
using EzgmHub.Services;

namespace EzgmHub.Native;

/// <summary>
/// Lists paired Bluetooth audio devices and connects / disconnects them with one tap.
/// Windows has no public "connect this headset" API; the Bluetooth audio driver accepts a
/// one-shot reconnect / disconnect property on its kernel-streaming filter (KSPROPSETID_BtAudio),
/// which is what the open-source ToothTray tool uses. We reach that filter through the render
/// endpoint's device topology.
/// </summary>
public static class BluetoothAudio
{
    public sealed record Device(string Id, string Name, bool Connected);

    private const int eRender = 0;
    private const int DEVICE_STATE_ACTIVE = 0x1;
    private const int DEVICE_STATE_UNPLUGGED = 0x8;
    private const int CLSCTX_ALL = 23;
    private static readonly Guid IID_IDeviceTopology = new("2A07407E-6497-4A18-9787-32F79BD0D98F");
    private static readonly Guid IID_IKsControl = new("28F54685-06FD-11D2-B27A-00A0C9223196");
    private static readonly Guid KSPROPSETID_BtAudio = new("7FA06C40-B8F6-4C7E-8556-E8C33A12E54D");
    private const uint KSPROPERTY_ONESHOT_RECONNECT = 0;
    private const uint KSPROPERTY_ONESHOT_DISCONNECT = 1;
    private const uint KSPROPERTY_TYPE_GET = 1;

    private static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");

    // NAudio wraps the same COM object in its own class; `new` on a second [ComImport] class hands back NAudio's
    // wrapper and the class cast throws. Creating by CLSID and casting to the interface (a QueryInterface) is safe.
    private static IMMDeviceEnumerator CreateEnumerator() =>
        (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator, throwOnError: true)!)!;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore props);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY { public Guid fmtid; public int pid; }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PROPVARIANT { [FieldOffset(0)] public short vt; [FieldOffset(8)] public IntPtr p; }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetAt(int index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
    }

    [ComImport, Guid("2A07407E-6497-4A18-9787-32F79BD0D98F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceTopology
    {
        [PreserveSig] int GetConnectorCount(out uint count);
        [PreserveSig] int GetConnector(uint index, out IConnector connector);
    }

    [ComImport, Guid("9c2c4058-23f5-41de-877a-df3af236a09e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IConnector
    {
        [PreserveSig] int GetType(out int type);
        [PreserveSig] int GetDataFlow(out int flow);
        [PreserveSig] int ConnectTo(IConnector other);
        [PreserveSig] int Disconnect();
        [PreserveSig] int IsConnected([MarshalAs(UnmanagedType.Bool)] out bool connected);
        [PreserveSig] int GetConnectedTo(out IConnector other);
        [PreserveSig] int GetConnectorIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetDeviceIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KSPROPERTY { public Guid Set; public uint Id; public uint Flags; }

    [ComImport, Guid("28F54685-06FD-11D2-B27A-00A0C9223196"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IKsControl
    {
        [PreserveSig] int KsProperty(ref KSPROPERTY prop, int propLen, IntPtr data, int dataLen, out int returned);
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);

    private static readonly PROPERTYKEY PKEY_Device_FriendlyName = new() { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };

    private sealed record Endpoint(string FilterId, string Name, bool Active);

    private static List<Endpoint> Endpoints(IMMDeviceEnumerator en)
    {
        var list = new List<Endpoint>();
        if (en.EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE | DEVICE_STATE_UNPLUGGED, out var col) != 0) return list;
        col.GetCount(out uint n);
        for (uint i = 0; i < n; i++)
        {
            try
            {
                if (col.Item(i, out var dev) != 0) continue;
                dev.GetState(out int state);
                var iid = IID_IDeviceTopology;
                if (dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var topoObj) != 0) continue;
                var topo = (IDeviceTopology)topoObj;
                if (topo.GetConnector(0, out var conn) != 0) continue;
                if (conn.GetDeviceIdConnectedTo(out var filterId) != 0 || string.IsNullOrEmpty(filterId)) continue;
                if (!filterId.Contains("bth", StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new Endpoint(filterId, FriendlyName(dev), (state & DEVICE_STATE_ACTIVE) != 0));
            }
            catch { }
        }
        return list;
    }

    private static string FriendlyName(IMMDevice dev)
    {
        try
        {
            if (dev.OpenPropertyStore(0, out var ps) != 0) return "Bluetooth 오디오";
            var key = PKEY_Device_FriendlyName;
            if (ps.GetValue(ref key, out var pv) != 0) return "Bluetooth 오디오";
            // Only VT_LPWSTR (31) carries a string pointer; VT_EMPTY left p = 0 / garbage.
            string name = pv.vt == 31 && pv.p != IntPtr.Zero ? Marshal.PtrToStringUni(pv.p) ?? "Bluetooth 오디오" : "Bluetooth 오디오";
            PropVariantClear(ref pv);
            // "헤드폰 (WH-1000XM4 Stereo)" → "WH-1000XM4"
            var m = System.Text.RegularExpressions.Regex.Match(name, @"\((.+)\)\s*$");
            string inner = m.Success ? m.Groups[1].Value : name;
            return System.Text.RegularExpressions.Regex.Replace(inner, @"\s+(Stereo|Hands-Free.*|핸즈프리.*|스테레오)$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
        }
        catch { return "Bluetooth 오디오"; }
    }

    /// <summary>Why the last listing failed (null when it worked), so tests can tell "no devices" from "broken".</summary>
    public static string? LastError { get; private set; }

    public static List<Device> List()
    {
        try
        {
            LastError = null;
            var en = CreateEnumerator();
            return Endpoints(en)
                .GroupBy(e => e.Name)
                .Select(g => new Device(g.Key, g.Key, g.Any(x => x.Active)))
                .OrderByDescending(d => d.Connected)
                .ToList();
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            AppLogger.Warn("Bluetooth", $"List failed: {ex.Message}");
            return [];
        }
    }

    public static bool SetConnected(string name, bool connect)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        try
        {
            var en = CreateEnumerator();
            bool any = false;
            foreach (var ep in Endpoints(en).Where(e => e.Name == name).GroupBy(e => e.FilterId).Select(g => g.First()))
            {
                if (en.GetDevice(ep.FilterId, out var filter) != 0) continue;
                var iid = IID_IKsControl;
                if (filter.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var ksObj) != 0) continue;
                var ks = (IKsControl)ksObj;
                var prop = new KSPROPERTY
                {
                    Set = KSPROPSETID_BtAudio,
                    Id = connect ? KSPROPERTY_ONESHOT_RECONNECT : KSPROPERTY_ONESHOT_DISCONNECT,
                    Flags = KSPROPERTY_TYPE_GET
                };
                any |= ks.KsProperty(ref prop, Marshal.SizeOf<KSPROPERTY>(), IntPtr.Zero, 0, out _) >= 0;
            }
            return any;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Bluetooth", $"{(connect ? "Connect" : "Disconnect")} failed: {ex.Message}");
            return false;
        }
    }
}
