using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace Watted.Core
{
    /// <summary>Zmiana wartości w kluczu rejestru użytkownika. Windows sam budzi program - bez odpytywania.</summary>
    internal sealed class KeyWatch : IDisposable
    {
        private readonly RegistryKey? _key;
        private readonly AutoResetEvent _event = new(false);
        private readonly RegisteredWaitHandle? _wait;

        /// <param name="changed">Wywoływane z wątku puli.</param>
        public KeyWatch(string path, Action changed)
        {
            _key = Registry.CurrentUser.OpenSubKey(path);
            if (_key == null || !Arm()) return;
            _wait = ThreadPool.RegisterWaitForSingleObject(_event, (_, _) => { if (Arm()) changed(); }, null, Timeout.Infinite, false);
        }

        private bool Arm()
        {
            try { return RegNotifyChangeKeyValue(_key!.Handle, false, 4 /*REG_NOTIFY_CHANGE_LAST_SET*/ | 0x10000000 /*REG_NOTIFY_THREAD_AGNOSTIC*/, _event.SafeWaitHandle, true) == 0; }
            catch (ObjectDisposedException) { return false; }
        }

        public void Dispose()
        {
            _wait?.Unregister(null);
            _key?.Dispose();
            _event.Dispose();
        }

        [DllImport("advapi32.dll")]
        private static extern int RegNotifyChangeKeyValue(SafeHandle key, bool subtree, int filter, SafeHandle signal, bool async);
    }
}
