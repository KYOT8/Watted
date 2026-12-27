using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Watted.Core
{
    /// <summary>
    /// Uruchamianie bez uprawnień administratora: Watted je ma, ale otwierany plik ani program nie powinien ich dostać.
    /// Nowy proces dostaje za rodzica Eksploratora, a razem z nim jego zwykłe uprawnienia.
    /// </summary>
    public static class AsUser
    {
        /// <summary>Plik, folder albo program tak, jak po dwukrotnym kliknięciu na pulpicie.</summary>
        public static bool Open(string path)
        {
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            string args = "\"" + path + "\"";
            try
            {
                if (Start(explorer, args) is { } p) { p.Dispose(); return true; }
                // powłoki nie ma (np. Eksplorator właśnie wraca) - explorer.exe i tak oddaje otwieranie zwykłemu Eksploratorowi
                using var _ = Process.Start(new ProcessStartInfo(explorer, args) { UseShellExecute = false });
                return true;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { Log.Write("Open " + Path.GetFileName(path), ex); return false; }
        }

        public static bool ShowInFolder(string path)
        {
            try
            {
                using var _ = Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = false });
                return true;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { Log.Write("Open folder", ex); return false; }
        }

        /// <summary>Proces z uprawnieniami Eksploratora albo null, gdy się nie udało.</summary>
        public static Process? Start(string exe, string args)
        {
            IntPtr shell = IntPtr.Zero, list = IntPtr.Zero, value = IntPtr.Zero;
            bool ready = false;
            try
            {
                if (GetWindowThreadProcessId(GetShellWindow(), out uint pid) == 0 || pid == 0) return null;
                shell = OpenProcess(0x0080 /*CREATE_PROCESS*/, false, pid);
                if (shell == IntPtr.Zero) return null;
                IntPtr size = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
                list = Marshal.AllocHGlobal(size);
                if (!(ready = InitializeProcThreadAttributeList(list, 1, 0, ref size))) return null;
                value = Marshal.AllocHGlobal(IntPtr.Size);
                Marshal.WriteIntPtr(value, shell);
                if (!UpdateProcThreadAttribute(list, 0, new IntPtr(0x20000) /*PARENT_PROCESS*/, value, new IntPtr(IntPtr.Size), IntPtr.Zero, IntPtr.Zero)) return null;
                var si = new StartupInfoEx { Info = { Size = Marshal.SizeOf<StartupInfoEx>() }, List = list };
                var line = new System.Text.StringBuilder("\"" + exe + "\" " + args);
                if (!CreateProcess(exe, line, IntPtr.Zero, IntPtr.Zero, false, 0x00080000 /*EXTENDED_STARTUPINFO_PRESENT*/, IntPtr.Zero, Path.GetDirectoryName(exe), ref si, out var made))
                {
                    Log.Write("As user: " + Marshal.GetLastWin32Error());
                    return null;
                }
                CloseHandle(made.Thread);
                try { var p = Process.GetProcessById(made.Id); _ = p.Handle; return p; }
                catch (ArgumentException) { return null; }      // już się skończył
                finally { CloseHandle(made.Process); }
            }
            finally
            {
                if (ready) DeleteProcThreadAttributeList(list);
                if (list != IntPtr.Zero) Marshal.FreeHGlobal(list);
                if (value != IntPtr.Zero) Marshal.FreeHGlobal(value);
                if (shell != IntPtr.Zero) CloseHandle(shell);
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct StartupInfo
        {
            public int Size;
            public string? Reserved, Desktop, Title;
            public int X, Y, XSize, YSize, XCount, YCount, Fill, Flags;
            public short Show, Reserved2;
            public IntPtr Reserved3, Input, Output, Error;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct StartupInfoEx { public StartupInfo Info; public IntPtr List; }
        [StructLayout(LayoutKind.Sequential)] private struct ProcessInfo { public IntPtr Process, Thread; public int Id, ThreadId; }

        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr before, IntPtr returned);
        [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(IntPtr list);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcess(string app, System.Text.StringBuilder line, IntPtr process, IntPtr thread, bool inherit, uint flags, IntPtr environment, string? folder, ref StartupInfoEx info, out ProcessInfo made);
    }
}
