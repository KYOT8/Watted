using System;

namespace Watted.Core
{
    /// <summary>
    /// Połączenie z domyślnym urządzeniem Windows (wyjściem dźwięku). Po podłączeniu słuchawek albo monitora domyślne jest
    /// inne, a poprzednie dalej odpowiada bez błędu - dlatego przy każdym użyciu sprawdzane jest, które jest domyślne teraz.
    /// </summary>
    internal sealed class DefaultDevice<T> where T : class
    {
        private const int CheckMs = 300;   // przeciąganie suwaka to kilkadziesiąt zmian na sekundę

        private readonly Func<(string Id, Func<T?> Open)?> _find;
        private T? _open;
        private string _id = "";
        private long _checkedAt;

        /// <param name="find">Domyślne urządzenie: identyfikator i sposób otwarcia; null, gdy żadnego nie ma.</param>
        public DefaultDevice(Func<(string Id, Func<T?> Open)?> find) => _find = find;

        public T? Get()
        {
            long now = Environment.TickCount64;
            if (_open != null && now - _checkedAt < CheckMs) return _open;
            try
            {
                if (_find() is not { } device) return _open = null;
                if (_open == null || device.Id != _id)
                {
                    _open = device.Open();
                    _id = device.Id;
                }
                _checkedAt = now;
            }
            catch { _open = null; }
            return _open;
        }

        /// <summary>Następnym razem otwiera urządzenie od nowa.</summary>
        public void Drop() => _open = null;

        /// <summary>Wykonuje polecenie (wynik poniżej zera to błąd); gdy urządzenie zniknęło w trakcie, próbuje jeszcze raz na nowym.</summary>
        public bool Use(Func<T, int> act)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (Get() is not { } device) return false;
                try { if (act(device) >= 0) return true; }
                catch { }
                Drop();
            }
            return false;
        }
    }
}
