using System;
using System.IO;
using System.Threading;

namespace Watted.Core
{
    /// <summary>
    /// Pasek zadań Windows 11 w wyglądzie Watted. Eksplorator na prośbę Watted wczytuje tę samą bibliotekę co menu Start
    /// (źródło paska: native/start/bar.h), a ona przesuwa ikony, zaokrągla tło i wstawia w pasek obrazy z <see cref="BarBoard"/>.
    /// Kolejne zmiany to nowy plik z zasadami.
    ///
    /// Watted nie zamyka Eksploratora. Pasek wraca do wyglądu Windows, gdy opcje są wyłączone, gdy Watted się kończy (także nagle -
    /// biblioteka pilnuje jego znaku życia) i gdy pracę przejmuje biblioteka z nowszej wersji.
    ///
    /// Obciążenie: po podłączeniu jeden wątek śpi i czeka na koniec Eksploratora. Zabezpieczenie: gdy Eksplorator dwa razy zamknie
    /// się z błędem zaraz po podłączeniu, Watted przestaje go ruszać (<see cref="State.Crashed"/>).
    /// </summary>
    public sealed class TaskbarLink : IDisposable
    {
        public enum State { Off, Working, On, Failed, Crashed }

        private const int NotFound = unchecked((int)0x80070490);    // HRESULT_FROM_WIN32(ERROR_NOT_FOUND): pasek jeszcze nie istnieje
        private const int Infinite = Timeout.Infinite;

        private readonly IStartHost _host;
        private readonly double _pace;
        private readonly Func<DateTime> _now;
        private readonly object _gate = new();
        private readonly AutoResetEvent _signal = new(false);
        private Thread? _thread;
        private string? _want;
        private bool _closed;

        // tylko wątek roboczy
        private int _pid, _crashes, _missing, _errors;
        private string? _sent;
        private string _path = "";
        private DateTime _at;       // podłączenie albo pierwsze spojrzenie na ten proces
        private bool _asked, _read;

        /// <param name="pace">Mnożnik czekania (testy).</param>
        public TaskbarLink(IStartHost host, double pace = 1, Func<DateTime>? now = null) => (_host, _pace, _now) = (host, pace, now ?? (() => DateTime.Now));

        public State Current { get; private set; }

        /// <summary>Ostatni dziennik biblioteki z paska.</summary>
        public string Report { get; private set; } = "";

        /// <summary>Z wątku roboczego.</summary>
        public event Action<State>? Changed;

        /// <summary>Zasady (<see cref="BarRules"/>) albo null - pasek Windows. Po błędzie czeka na <see cref="Retry"/>.</summary>
        public void Apply(string? rules)
        {
            lock (_gate)
            {
                if (_closed || rules == _want || (rules != null && Current is State.Failed or State.Crashed)) return;
                _want = rules;
                if (_thread == null)
                {
                    if (rules == null) return;
                    _thread = new Thread(Run) { IsBackground = true, Name = "Taskbar" };
                    _thread.Start();
                }
                _signal.Set();
            }
        }

        /// <summary>Kolejna próba po błędzie, z czystym licznikiem.</summary>
        public void Retry()
        {
            lock (_gate)
            {
                if (_thread != null) return;
                (_pid, _crashes, _missing, _asked, _sent) = (0, 0, 0, false, null);
                Current = State.Off;
            }
        }

        /// <summary>Zamknięcie Watted. Pasek oddaje już samo zwolnienie znaku życia (<see cref="BarBoard.Dispose"/>), tu znikają pliki.</summary>
        public void Dispose()
        {
            Thread? t;
            lock (_gate)
            {
                if (_closed) return;
                _closed = true;
                _want = null;
                t = _thread;
                _signal.Set();
            }
            t?.Join((int)(1500 * Math.Max(_pace, 0.1)));
            try { _host.Cleanup(); } catch (Exception ex) { Log.Write("Taskbar", ex); }
        }

        // ------------------------------------------------------------------ wątek roboczy

        private void Run()
        {
            for (;;)
            {
                string? want;
                lock (_gate)
                {
                    want = _want;
                    if (want == null && _sent == null)
                    {
                        if (Current is State.On or State.Working) Set(State.Off);
                        _thread = null;
                        return;
                    }
                }
                try
                {
                    if (want == null) Return();
                    else Step(want);
                    _errors = 0;
                }
                catch (Exception ex)
                {
                    Log.Write("Taskbar", ex);
                    if (want == null) _sent = null;
                    else if (++_errors >= 5) Fail(State.Failed);
                    else Pause(1000);
                }
            }
        }

        /// <summary>Opcje wyłączone: biblioteka zostaje w Eksploratorze, ale oddaje mu pasek.</summary>
        private void Return()
        {
            _sent = null;
            if (!_closed && _pid != 0 && _host.Find()?.Pid == _pid) _host.Install(BarRules.Off);
        }

        /// <summary>Jeden krok: znajdź pasek, podłącz się, pilnuj.</summary>
        private void Step(string want)
        {
            if (_host.Find() is not { } p) { Set(State.Working); Pause(500); return; }
            if (_pid != 0 && p.Pid != _pid)
            {
                // Eksplorator uruchomił się od nowa
                if (_host.Crashed(_pid) && _now() - _at < TimeSpan.FromSeconds(90) && ++_crashes >= 2) { Fail(State.Crashed); return; }
                _pid = 0;
            }
            if (_pid == 0) (_pid, _at, _missing, _asked, _sent) = (p.Pid, _now(), 0, false, null);
            if (!_asked && TimeSpan.FromSeconds(3) - (_now() - p.Started) is var young && young > TimeSpan.Zero && young <= TimeSpan.FromSeconds(3))
            {
                Set(State.Working);
                Pause((int)young.TotalMilliseconds + 1);
                return;
            }
            if (_sent != want)
            {
                _path = _host.Install(want);
                _sent = want;
                _read = false;
            }

            var r = StartReport.Parse(Report = _host.Report(p));
            bool here = r.Pid == p.Pid, ours = here && r.File == Path.GetFileName(_path);
            // biblioteka z innej wersji Watted czyta nowe zasady i sama oddaje pasek - dopiero wtedy czas na naszą
            if (!ours && !_asked && (here ? r.State == "retired" : !_host.Present(p))) { Connect(p); return; }
            if (!ours || !r.Connected)
            {
                if (r.Error != 0 || _now() - _at > TimeSpan.FromSeconds(20)) { Log.Write($"Taskbar: no answer, 0x{r.Error:X8}"); Fail(State.Failed); }
                else { Set(State.Working); Pause(100); }
                return;
            }
            Set(State.On);
            // jeszcze jeden odczyt, gdy pasek już stoi na swoim miejscu - do dziennika
            _host.Wait(p, _signal, _read ? Infinite : (int)(6000 * _pace));
            _read = true;
        }

        private void Connect(StartProcess p)
        {
            Set(State.Working);
            int hr = _host.Connect(p.Pid, _path);
            if (hr >= 0) { (_at, _asked) = (_now(), true); return; }
            if (hr != NotFound || ++_missing > 30) { Log.Write($"Taskbar: connection 0x{hr:X8}"); Fail(State.Failed); }
            else Pause(1000);
        }

        private void Fail(State state)
        {
            lock (_gate) _want = null;
            try { Return(); }
            catch (Exception ex) { Log.Write("Taskbar", ex); }     // np. brak dostępu do folderu, który był powodem błędu
            Set(state);
        }

        private void Pause(int ms) => _signal.WaitOne((int)Math.Ceiling(ms * _pace));

        private void Set(State state)
        {
            if (Current == state) return;
            Current = state;
            Log.Write("Taskbar: " + state);
            Changed?.Invoke(state);
        }
    }
}
