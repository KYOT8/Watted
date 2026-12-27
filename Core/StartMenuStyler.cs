using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;

namespace Watted.Core
{
    /// <summary>Proces menu Start w tej sesji Windows.</summary>
    public readonly record struct StartProcess(int Pid, DateTime Started);

    public enum StartWait { Signal, Exited, Timeout }

    /// <summary>Część systemowa: znalezienie, ponowne uruchomienie i podłączenie się do menu Start.</summary>
    public interface IStartHost
    {
        StartProcess? Find();
        /// <summary>Zapisuje bibliotekę i zasady; zwraca ścieżkę biblioteki.</summary>
        string Install(string rules);
        /// <summary>Prosi Windows o wczytanie biblioteki do menu Start (HRESULT). Zero znaczy tylko, że menu przyjęło prośbę.</summary>
        int Connect(int pid, string dll);
        /// <summary>Co biblioteka zapisała w tym uruchomieniu menu Start albo pusty tekst.</summary>
        string Report(StartProcess p);
        void Restart(StartProcess p);
        /// <summary>Proces zamknął się przez błąd, a nie przez Windows albo użytkownika.</summary>
        bool Crashed(int pid);
        /// <summary>Menu jest na ekranie.</summary>
        bool IsOpen(int pid);
        /// <summary>Windows wstrzymał proces (zamknięte menu) - nie odpowie, dopóki się nie otworzy.</summary>
        bool IsSuspended(int pid);
        long Memory(int pid);
        StartWait Wait(StartProcess p, WaitHandle signal, int ms);
        TimeSpan Uptime { get; }
        void Cleanup();
        /// <summary>Biblioteka jest już w tym procesie (z poprzedniego uruchomienia Watted), choć jej dziennik mógł zniknąć.</summary>
        bool Present(StartProcess p) => false;
    }

    /// <summary>Dziennik biblioteki z menu Start.</summary>
    /// <param name="Library">Numer biblioteki działającej w menu (zostaje z poprzedniej wersji Watted do końca procesu).</param>
    /// <param name="Parts">Policzone elementy menu (zasady "#count").</param>
    public sealed record StartReport(int Pid, int Library, string Id, bool Connected, int Error, int Applied, IReadOnlyDictionary<string, int> Parts)
    {
        public static readonly StartReport None = new(0, 0, "", false, 0, 0, new Dictionary<string, int>());
        private const int Pending = unchecked((int)0x8000000A);

        /// <summary>Plik biblioteki, która to zapisała.</summary>
        public string File { get; init; } = "";
        /// <summary>Tylko pasek zadań: "on", "off" (Watted nie działa) albo "retired" (biblioteka innej wersji Watted oddała pasek).</summary>
        public string State { get; init; } = "";

        public static StartReport Parse(string text)
        {
            int pid = 0, library = 0, applied = 0, advise = Pending;
            string id = "", file = "", state = "";
            var parts = new Dictionary<string, int>();
            foreach (var line in text.Split('\n'))
            {
                var part = line.TrimEnd('\r').Split('\t');
                if (part.Length < 2) { if (pid != 0 && line.Length > 0) break; continue; }
                switch (part[0])
                {
                    case "pid": int.TryParse(part[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out pid); break;
                    case "lib": int.TryParse(part[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out library); break;
                    case "id": id = part[1]; break;
                    case "file": file = part[1]; break;
                    case "state": state = part[1]; break;
                    case "count" when part.Length > 2 && int.TryParse(part[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n):
                        parts[part[1]] = parts.GetValueOrDefault(part[1]) + n; break;
                    case "advise": if (uint.TryParse(part[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint hr)) advise = unchecked((int)hr); break;
                    case "applied": int.TryParse(part[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out applied); break;
                }
            }
            return pid == 0 ? None : new StartReport(pid, library, id, advise >= 0, advise is >= 0 or Pending ? 0 : advise, applied, parts) { File = file, State = state };
        }
    }

    /// <summary>
    /// Menu Start Windows 11 w stylu Watted. Windows na prośbę Watted wczytuje do procesu menu małą bibliotekę
    /// (Watted.Start.dll, źródło w native/start), a ona układa i koloruje je według <see cref="StartMenuRules"/>.
    /// Kolejne zmiany to już tylko nowy plik z zasadami: działają od razu, bez zamykania menu.
    /// Wygląd trwa tyle, co proces menu: po jego ponownym uruchomieniu wraca sam, a po powrocie do układu Windows
    /// albo zamknięciu Watted menu uruchamia się od nowa bez zmian.
    ///
    /// Obciążenie: gdy styl jest nałożony, jeden wątek śpi i czeka na koniec procesu menu - bez odpytywania.
    /// Zabezpieczenie: gdy menu dwa razy zamknie się z błędem zaraz po nałożeniu stylu, styl wyłącza się sam.
    ///
    /// Okno wyszukiwania to osobny program Windows i ma własny egzemplarz tej klasy - jego kłopoty nie ruszają menu Start.
    /// </summary>
    public sealed class StartMenuStyler : IDisposable
    {
        public enum State { Off, Working, On, Failed, Crashed }

        private const int NotFound = unchecked((int)0x80070490);    // HRESULT_FROM_WIN32(ERROR_NOT_FOUND): okno menu jeszcze nie istnieje
        private const long TooMuchMemory = 700L << 20;

        private readonly IStartHost _host;
        private readonly double _pace;
        private readonly string _name;
        private readonly object _gate = new();
        private readonly AutoResetEvent _signal = new(false);
        private Thread? _thread;
        private string? _want;
        private bool _closed;

        // tylko wątek roboczy
        private bool _ours;             // w menu działa nasza biblioteka (albo dostała prośbę)
        private int _connectedPid;
        private string _connectedId = "";
        private DateTime _connectedAt;
        private int _crashes, _exits, _errors, _restarts, _missing, _silent;

        /// <param name="pace">Mnożnik czekania (testy).</param>
        /// <param name="name">Nazwa w dzienniku.</param>
        public StartMenuStyler(IStartHost host, double pace = 1, string name = "Start menu") { _host = host; _pace = pace; _name = name; }

        public State Current { get; private set; }

        /// <summary>Ostatni dziennik menu z nałożonym stylem.</summary>
        public StartReport Report { get; private set; } = StartReport.None;
        /// <summary>Zmiana stanu; wywoływane z wątku roboczego.</summary>
        public event Action<State>? Changed;

        /// <summary>Zasady do nałożenia (<see cref="StartMenuRules.Build"/>) albo null - wygląd Windows.</summary>
        public void Apply(string? rules)
        {
            lock (_gate)
            {
                if (_closed) return;
                if (rules == _want && (rules == null || Current is not (State.Failed or State.Crashed))) return;
                _want = rules;
                Kick();
            }
        }

        /// <summary>Styl został w menu po poprzednim uruchomieniu Watted (np. po awarii), a jest wyłączony - wraca wygląd Windows.</summary>
        public void ClearLeftovers()
        {
            lock (_gate)
            {
                if (_closed || _want != null) return;
                _ours = true;
                Kick();
            }
        }

        private void Kick()
        {
            if (_thread == null)
            {
                _thread = new Thread(Run) { IsBackground = true, Name = _name };
                _thread.Start();
            }
            _signal.Set();
        }

        /// <summary>Zamknięcie Watted: menu wraca do wyglądu Windows.</summary>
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
            t?.Join((int)(3000 * Math.Max(_pace, 0.1)));
        }

        // ------------------------------------------------------------------ wątek roboczy

        private void Run()
        {
            string? last = null;
            for (;;)
            {
                string? want;
                lock (_gate)
                {
                    want = _want;
                    if (want == null && !_ours) { _thread = null; break; }
                }
                try
                {
                    if (want != last) { _crashes = _exits = _errors = _restarts = _missing = _silent = 0; last = want; }
                    if (want == null) Remove();
                    else if (!Keep(want)) { lock (_gate) { if (_want == want) _want = null; } last = null; }
                }
                catch (Exception ex)
                {
                    Log.Write(_name, ex);
                    if (++_errors >= 5 || want == null) { Drop(want, State.Failed); last = null; }
                    else Pause(2000);
                }
            }
            if (Current is State.On or State.Working) Set(State.Off);
        }

        /// <summary>Menu od nowa z wyglądem Windows.</summary>
        private void Remove()
        {
            _ours = false;
            if (_host.Find() is { } p && (StartReport.Parse(_host.Report(p)).Pid == p.Pid || _connectedPid == p.Pid)) _host.Restart(p);
            _connectedPid = 0;
            try { _host.Cleanup(); } catch { }
            Set(State.Off);
        }

        private void Drop(string? want, State state)
        {
            lock (_gate) { if (_want == want) _want = null; }
            Fail(null, state);
        }

        /// <summary>Jeden krok: znajdź menu, nałóż styl, pilnuj. false - styl trzeba wyłączyć.</summary>
        private bool Keep(string rules)
        {
            // zaraz po starcie Windows menu bywa uruchamiane kilka razy
            var early = TimeSpan.FromSeconds(45) - _host.Uptime;
            if (early > TimeSpan.Zero && !_ours) { Set(State.Working); if (Pause((int)early.TotalMilliseconds)) return true; }

            var found = _host.Find();
            if (_connectedPid != 0 && found?.Pid != _connectedPid) return Exited();
            if (found is not { } p)
            {
                Set(State.Working);
                Search();
                return true;
            }

            string id = StartMenuRules.IdOf(rules);
            var report = StartReport.Parse(_host.Report(p));
            bool loaded = report.Pid == p.Pid, asked = _connectedPid == p.Pid;
            if (loaded && report.Library != StartMenuRules.Library)
            {
                Again(p);    // biblioteka z innej wersji Watted
                return true;
            }
            if (loaded && report.Error != 0)
            {
                Log.Write($"{_name}: brak listy elementów 0x{report.Error:X8}");
                return Fail(p, State.Failed);
            }
            if (loaded && report.Id.Length == 0) return Fail(p, State.Failed);   // biblioteka nie przeczytała zasad
            if (loaded && report.Id != id && !(asked && _connectedId == id))
            {
                // menu jest już podłączone: wystarczy nowy plik z zasadami
                if (_host.IsSuspended(p.Pid)) { Again(p); return true; }
                Write(rules, id, p.Pid);
            }
            else if (asked && _connectedId != id) Write(rules, id, p.Pid);
            if (loaded && report.Connected && report.Applied > 0 && (report.Id == id || _connectedId == id))
            {
                _ours = true;
                if (Current != State.On) Log.Write(_name + ": styl nałożony, elementów " + report.Applied);
                Report = report;
                Set(State.On);
                return Guard(p, id);
            }

            Set(State.Working);
            if (!loaded && !asked)
            {
                if (_host.IsSuspended(p.Pid) && _restarts == 0)
                {
                    _restarts++;
                    Again(p);
                    return true;
                }
                return Connect(p, rules, id);
            }

            // prośba przyjęta - biblioteka zgłasza się po chwili, a przy zamkniętym menu bywa, że dopiero po jego otwarciu
            var since = (DateTime.UtcNow - _connectedAt) / _pace;
            var next = _host.Wait(p, _signal, Scaled(since.TotalSeconds < 10 ? 300 : since.TotalMinutes < 3 ? 2000 : 10000));
            if (next == StartWait.Exited) return Exited();
            if (next == StartWait.Signal || since.TotalSeconds < 6) return true;
            bool open = _host.IsOpen(p.Pid);
            if (!open && (loaded || _restarts > 0)) return true;
            // menu otwarte i dalej bez stylu albo zamknięte bez odpowiedzi po pierwszej próbie: jeszcze raz od nowa
            if (++_silent < 3) return true;
            if (_restarts >= 3)
            {
                Log.Write(_name + ": brak znanych elementów w tym wydaniu Windows");
                return Fail(p, State.Failed);
            }
            _restarts++;
            Log.Write(_name + ": bez odpowiedzi, próba " + (_restarts + 1));
            Again(p);
            return true;
        }

        private bool Connect(StartProcess p, string rules, string id)
        {
            int hr = _host.Connect(p.Pid, _host.Install(rules));
            if (hr == NotFound)
            {
                // okna menu jeszcze nie ma: najpierw często, potem rzadko, a po dłuższym czasie koniec prób
                if (++_missing > 160) return Fail(p, State.Failed);
                Pause(_missing < 40 ? 250 : _missing < 100 ? 2000 : 15000);
                return true;
            }
            if (hr < 0)
            {
                Log.Write($"{_name}: podłączenie 0x{hr:X8}");
                if (++_errors >= 4) return Fail(p, State.Failed);
                Pause(2000);
                return true;
            }
            _ours = true;
            _missing = _silent = 0;
            _connectedPid = p.Pid;
            _connectedId = id;
            _connectedAt = DateTime.UtcNow;
            return true;
        }

        private void Write(string rules, string id, int pid)
        {
            _host.Install(rules);
            if (_connectedPid != pid) { _connectedPid = pid; _connectedAt = DateTime.UtcNow; }
            _connectedId = id;
        }

        /// <summary>Menu od nowa i czekanie na jego proces.</summary>
        private void Again(StartProcess p)
        {
            _host.Restart(p);
            _connectedPid = _silent = 0;
            Search();
        }

        /// <summary>Styl działa: czekanie na zmianę ustawień albo koniec procesu menu.</summary>
        private bool Guard(StartProcess p, string id)
        {
            for (int tries = 0; ;)
            {
                // dziennik przychodzi w dwóch częściach: najpierw nałożone zasady, po chwili policzone elementy
                bool known = Report.Pid == p.Pid && Report.Id == id, sure = known && (Report.Parts.Count > 0 || tries >= 8);
                var r = _host.Wait(p, _signal, Scaled(sure ? 20 * 60 * 1000 : 1500));
                if (r == StartWait.Signal) return true;
                if (r == StartWait.Exited) return Exited();
                if (!sure)
                {
                    // menu potwierdza nowe zasady po chwili; zamknięte i wstrzymane tego nie zrobi - wtedy zaczyna od nowa
                    var now = StartReport.Parse(_host.Report(p));
                    tries++;
                    if (now.Pid == p.Pid && now.Id == id) { Report = now; Set(State.On, force: true); continue; }
                    if (tries < 6 && !_host.IsSuspended(p.Pid)) continue;
                    Again(p);
                    return true;
                }
                // diagnostyka XAML trzyma elementy, których menu już nie używa - przy bardzo długiej pracy proces zaczyna od nowa
                if (_host.Memory(p.Pid) > TooMuchMemory && !_host.IsOpen(p.Pid))
                {
                    Again(p);
                    return true;
                }
            }
        }

        /// <summary>
        /// Menu się zamknęło. Dwa błędy zaraz po podłączeniu to wina stylu - koniec prób. Zwykłe zamknięcia
        /// (restart Eksploratora, porządki Windows) się nie liczą, chyba że następują bez końca jedno po drugim.
        /// </summary>
        private bool Exited()
        {
            bool soon = _connectedPid != 0 && (DateTime.UtcNow - _connectedAt) / _pace < TimeSpan.FromSeconds(40);
            bool error = soon && _host.Crashed(_connectedPid);
            _connectedPid = 0;
            if (!soon) { _crashes = _exits = 0; return true; }
            _exits++;
            if (error) _crashes++;
            if (_crashes < 2 && _exits < 8) return true;
            Log.Write(_name + (_crashes >= 2 ? ": dwa błędy zaraz po nałożeniu stylu" : ": proces zamyka się bez przerwy"));
            return Fail(null, State.Crashed);
        }

        private bool Fail(StartProcess? p, State state)
        {
            if (p is { } now && _connectedPid == now.Pid) _host.Restart(now);
            _ours = false;
            _connectedPid = 0;
            try { _host.Cleanup(); } catch { }
            Set(state);
            return false;
        }

        /// <summary>Czekanie na nowy proces menu: najpierw często, potem rzadziej.</summary>
        private void Search()
        {
            for (int i = 0; _host.Find() == null; i++)
                if (Pause(i < 60 ? 250 : i < 200 ? 1000 : i < 300 ? 3000 : 15000)) return;
        }

        private int Scaled(int ms) => Math.Max(1, (int)(ms * _pace));

        /// <summary>true - przyszła zmiana ustawień.</summary>
        private bool Pause(int ms) => _signal.WaitOne(Scaled(ms));

        private void Set(State s, bool force = false)
        {
            if (Current == s && !force) return;
            Current = s;
            try { Changed?.Invoke(s); } catch (Exception ex) { Log.Write(_name + " state", ex); }
        }
    }
}
