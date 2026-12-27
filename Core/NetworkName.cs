using System;
using System.Runtime.InteropServices;

namespace Watted.Core
{
    /// <summary>
    /// Nazwa sieci, z którą połączona jest karta, z listy sieci Windows. Od Windows 11 24H2 pytanie o nią przez Wi-Fi API
    /// liczy się jako użycie lokalizacji i pokazuje jej ikonę na pasku zadań.
    /// </summary>
    public static class NetworkName
    {
        /// <param name="adapter">Identyfikator karty (NetworkInterface.Id).</param>
        public static string? Of(string adapter)
        {
            if (!Guid.TryParse(adapter, out var id)) return null;
            object? list = null;
            try
            {
                list = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"), true)!);
                if (((INetworkListManager)list!).GetNetworkConnections(out var all) != 0 || all == null) return null;
                for (int i = 0; i < 64 && all.Next(1, out var c, out int got) == 0 && got == 1 && c != null; i++)
                    if (c.GetAdapterId(out var of) == 0 && of == id && c.GetNetwork(out var net) == 0 && net != null && net.GetName(out var name) == 0 && !string.IsNullOrWhiteSpace(name)) return name;
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException or TypeLoadException) { }
            finally { if (list != null) Marshal.ReleaseComObject(list); }
            return null;
        }

        [ComImport, Guid("DCB00000-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface INetworkListManager
        {
            [PreserveSig] int GetNetworks(int flags, out IntPtr networks);
            [PreserveSig] int GetNetwork(Guid id, out IntPtr network);
            [PreserveSig] int GetNetworkConnections(out IEnumNetworkConnections? connections);
        }

        [ComImport, Guid("DCB00006-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface IEnumNetworkConnections
        {
            [PreserveSig] int NewEnum(out IntPtr variants);
            [PreserveSig] int Next(int count, out INetworkConnection? connection, out int fetched);
        }

        [ComImport, Guid("DCB00005-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface INetworkConnection
        {
            [PreserveSig] int GetNetwork(out INetwork? network);
            [PreserveSig] int IsConnectedToInternet(out short yes);
            [PreserveSig] int IsConnected(out short yes);
            [PreserveSig] int GetConnectivity(out int connectivity);
            [PreserveSig] int GetConnectionId(out Guid id);
            [PreserveSig] int GetAdapterId(out Guid id);
        }

        [ComImport, Guid("DCB00002-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface INetwork
        {
            [PreserveSig] int GetName([MarshalAs(UnmanagedType.BStr)] out string? name);
        }
    }
}
