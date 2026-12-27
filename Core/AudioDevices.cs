using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Watted.Core
{
    public sealed class AudioOutput
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public bool IsDefault { get; init; }
    }

    /// <summary>
    /// Wyjścia dźwięku (głośniki, słuchawki, monitor) i wybór domyślnego - jak lista urządzeń w szybkich
    /// ustawieniach Windows. Core Audio + IPolicyConfig (ten sam interfejs, którego używa Windows).
    /// </summary>
    public static class AudioDevices
    {
        public static List<AudioOutput> Outputs()
        {
            var list = new List<AudioOutput>();
            object? en = null, col = null;
            try
            {
                en = new MMDeviceEnumeratorCom();
                var e = (IMMDeviceEnumerator)en;
                string? def = null;
                if (e.GetDefaultAudioEndpoint(0 /*eRender*/, 1 /*eMultimedia*/, out var d) == 0 && d != null)
                {
                    d.GetId(out def);
                    Release(d);
                }
                if (e.EnumAudioEndpoints(0 /*eRender*/, 1 /*ACTIVE*/, out var c) != 0 || c == null) return list;
                col = c;
                c.GetCount(out uint n);
                for (uint i = 0; i < n && i < 32; i++)
                {
                    IMMDevice? dev = null;
                    try
                    {
                        if (c.Item(i, out dev) != 0 || dev == null) continue;
                        if (dev.GetId(out string id) != 0 || string.IsNullOrEmpty(id)) continue;
                        string name = PropString(dev, PKEY_Device_FriendlyName) ?? id;
                        list.Add(new AudioOutput { Id = id, Name = name, IsDefault = id == def });
                    }
                    catch { }
                    finally { Release(dev); }
                }
            }
            catch (Exception ex) { Log.Write("Audio outputs", ex); }
            finally { Release(col); Release(en); }
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
            return list;
        }

        /// <summary>Nazwa domyślnego urządzenia: wyjścia (głośniki) albo wejścia (mikrofon); null, gdy go nie ma.</summary>
        public static string? DefaultName(bool capture)
        {
            object? en = null;
            IMMDevice? d = null;
            try
            {
                en = new MMDeviceEnumeratorCom();
                var e = (IMMDeviceEnumerator)en;
                if (e.GetDefaultAudioEndpoint(capture ? 1 /*eCapture*/ : 0 /*eRender*/, 1 /*eMultimedia*/, out d) != 0 || d == null) return null;
                return PropString(d, PKEY_Device_FriendlyName);
            }
            catch (Exception ex)
            {
                Log.Write("Audio default", ex);
                return null;
            }
            finally { Release(d); Release(en); }
        }

        /// <summary>Domyślne wyjście dźwięku (dla wszystkich ról: multimedia, gry, komunikacja).</summary>
        public static bool SetDefault(string id)
        {
            object? pc = null;
            try
            {
                pc = new PolicyConfigCom();
                var cfg = (IPolicyConfig)pc;
                bool ok = true;
                for (int role = 0; role < 3; role++) ok &= cfg.SetDefaultEndpoint(id, role) == 0;
                SystemControls.ResetEndpoint();
                return ok;
            }
            catch (Exception ex)
            {
                Log.Write("Audio default", ex);
                return false;
            }
            finally { Release(pc); }
        }

        // ------------------------------------------------------------------ wspólne (też dla Bluetooth)

        internal static readonly PROPERTYKEY PKEY_Device_FriendlyName = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);
        internal static readonly PROPERTYKEY PKEY_Device_ContainerId = new(new Guid("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C"), 2);

        internal static string? PropString(IMMDevice dev, PROPERTYKEY key)
        {
            IPropertyStore? ps = null;
            try
            {
                if (dev.OpenPropertyStore(0 /*STGM_READ*/, out ps) != 0 || ps == null) return null;
                var k = key;
                if (ps.GetValue(ref k, out var pv) != 0) return null;
                try { return pv.vt == 31 /*VT_LPWSTR*/ && pv.p != IntPtr.Zero ? Marshal.PtrToStringUni(pv.p) : null; }
                finally { PropVariantClear(ref pv); }
            }
            catch { return null; }
            finally { Release(ps); }
        }

        internal static Guid? PropGuid(IMMDevice dev, PROPERTYKEY key)
        {
            IPropertyStore? ps = null;
            try
            {
                if (dev.OpenPropertyStore(0, out ps) != 0 || ps == null) return null;
                var k = key;
                if (ps.GetValue(ref k, out var pv) != 0) return null;
                try { return pv.vt == 72 /*VT_CLSID*/ && pv.p != IntPtr.Zero ? Marshal.PtrToStructure<Guid>(pv.p) : null; }
                finally { PropVariantClear(ref pv); }
            }
            catch { return null; }
            finally { Release(ps); }
        }

        internal static void Release(object? o)
        {
            try { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); } catch { }
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct PROPERTYKEY
        {
            public Guid fmtid;
            public uint pid;
            public PROPERTYKEY(Guid g, uint p) { fmtid = g; pid = p; }
        }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        internal struct PROPVARIANT
        {
            [FieldOffset(0)] public ushort vt;
            [FieldOffset(8)] public IntPtr p;
        }

        [DllImport("ole32.dll")] internal static extern int PropVariantClear(ref PROPVARIANT pv);

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        internal class MMDeviceEnumeratorCom { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int Item(uint index, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
            [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out int state);
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
            [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        }

        [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
        private class PolicyConfigCom { }

        /// <summary>Konfiguracja urządzeń audio (Windows 7+) - kolejność metod jak w systemie, używamy tylko SetDefaultEndpoint.</summary>
        [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPolicyConfig
        {
            [PreserveSig] int GetMixFormat(IntPtr id, IntPtr format);
            [PreserveSig] int GetDeviceFormat(IntPtr id, int def, IntPtr format);
            [PreserveSig] int ResetDeviceFormat(IntPtr id);
            [PreserveSig] int SetDeviceFormat(IntPtr id, IntPtr endpointFormat, IntPtr mixFormat);
            [PreserveSig] int GetProcessingPeriod(IntPtr id, int def, IntPtr defaultPeriod, IntPtr minimumPeriod);
            [PreserveSig] int SetProcessingPeriod(IntPtr id, IntPtr period);
            [PreserveSig] int GetShareMode(IntPtr id, IntPtr mode);
            [PreserveSig] int SetShareMode(IntPtr id, IntPtr mode);
            [PreserveSig] int GetPropertyValue(IntPtr id, IntPtr key, IntPtr value);
            [PreserveSig] int SetPropertyValue(IntPtr id, IntPtr key, IntPtr value);
            [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
            [PreserveSig] int SetEndpointVisibility(IntPtr id, int visible);
        }
    }
}
