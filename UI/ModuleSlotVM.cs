using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Watted.Core;
using Watted.Core.Modules;

namespace Watted.UI
{
    /// <summary>
    /// Miejsce na moduł w oknie (zakładka): widok modułu, gdy jest zainstalowany, albo karta z propozycją pobrania.
    /// Ten sam obiekt służy liście modułów w Ustawieniach.
    /// </summary>
    public sealed class ModuleSlotVM : ObservableObject
    {
        private readonly IModuleHost _host;
        private CancellationTokenSource? _cts;

        public ModuleSlotVM(ModuleInfo info, IModuleHost host)
        {
            Info = info;
            _host = host;
            DownloadCommand = new RelayCommand(Download, () => !IsBusy && !IsLoaded);
            CancelCommand = new RelayCommand(() => { try { _cts?.Cancel(); } catch { } }, () => IsBusy);
            RemoveCommand = new RelayCommand(Remove, () => !IsBusy && Installed && !PendingRemoval && Module?.IsBusy != true);
            UndoRemoveCommand = new RelayCommand(UndoRemove, () => PendingRemoval);
            // sam stan pliku - moduł wczytuje się dopiero przy pierwszym otwarciu zakładki (lżejszy start)
            Refresh(load: false);
            ModuleManager.Checked += m =>
            {
                if (m.Id == Info.Id) _ui.BeginInvoke(new Action(() => Refresh(load: false)));
            };
        }

        private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;

        public ModuleInfo Info { get; }
        public RelayCommand DownloadCommand { get; }
        public RelayCommand CancelCommand { get; }
        public RelayCommand RemoveCommand { get; }
        public RelayCommand UndoRemoveCommand { get; }

        public IWattedModule? Module { get; private set; }

        private FrameworkElement? _view;
        /// <summary>Widok modułu (null, gdy go nie ma).</summary>
        public FrameworkElement? View { get => _view; private set => Set(ref _view, value); }

        public bool IsLoaded => Module != null;

        private bool _preparing, _active;
        /// <summary>Pierwsze otwarcie zakładki: moduł się wczytuje, a jego widok jeszcze powstaje (pasek wczytywania).</summary>
        public bool IsPreparing { get => _preparing; private set => Set(ref _preparing, value); }

        /// <summary>Zakładka modułu jest teraz otwarta (ustawia okno przy każdej zmianie strony).</summary>
        public bool Active
        {
            get => _active;
            set
            {
                if (_active == value) return;
                _active = value;
                if (value) Show();
            }
        }
        /// <summary>Modułu nie ma albo nie da się go wczytać (moduł gotowy do wczytania się nie liczy).</summary>
        public bool IsMissing => Module == null && ModuleManager.State(Info) != ModuleState.Ready;

        public string Title => Loc.T(Info.TitleKey);
        public string Description => Loc.T(Info.DescKey);
        public string Icon => Info.Icon;

        private bool _busy, _installed, _pending;
        private double _progress;
        private string _status = "", _error = "";

        public bool IsBusy { get => _busy; private set { if (Set(ref _busy, value)) { Raise(nameof(IsIdle)); RefreshCommands(); } } }
        public bool IsIdle => !_busy;
        /// <summary>Postęp pobierania 0..1.</summary>
        public double Progress { get => _progress; private set { if (Set(ref _progress, value)) Raise(nameof(ProgressText)); } }
        public string ProgressText => $"{_progress * 100:0}%";
        public string Status { get => _status; private set => Set(ref _status, value); }
        public string Error { get => _error; private set { if (Set(ref _error, value)) Raise(nameof(HasError)); } }
        public bool HasError => _error.Length > 0;
        /// <summary>Plik modułu jest na dysku (wczytany albo nie).</summary>
        public bool Installed { get => _installed; private set => Set(ref _installed, value); }
        /// <summary>Usunięcie zaplanowane na następne uruchomienie.</summary>
        public bool PendingRemoval { get => _pending; private set => Set(ref _pending, value); }

        /// <summary>Krótki stan do listy w Ustawieniach.</summary>
        public string StateText => ModuleManager.State(Info) switch
        {
            ModuleState.Loaded or ModuleState.Ready => Loc.T("ModStateLoaded"),
            ModuleState.PendingRemoval => Loc.T("ModStatePending"),
            ModuleState.WrongVersion => Loc.F("ModStateWrongVersion", ModuleManager.FileVersion(Info)?.ToString(3) ?? "?"),
            ModuleState.Failed => Loc.T("ModStateFailed"),
            _ => Loc.T("ModStateMissing"),
        };

        /// <summary>Komunikat na karcie zakładki, gdy modułu nie ma.</summary>
        public string MissingText => ModuleManager.State(Info) switch
        {
            ModuleState.WrongVersion => Loc.F("ModWrongVersion", ModuleManager.FileVersion(Info)?.ToString(3) ?? "?", ModuleManager.AppVersionText),
            ModuleState.Failed => Loc.F("ModFailed", ModuleManager.Error(Info) ?? "?"),
            ModuleState.PendingRemoval => Loc.T("ModPendingText"),
            _ => NeedsDriver ? Loc.T("ModMissingText") + " " + Loc.T("ModNeedsDriver") : Loc.T("ModMissingText"),
        };

        /// <summary>Moduł wymaga sterownika PawnIO, a go nie ma - pobranie zainstaluje oba.</summary>
        public bool NeedsDriver => Info.RequiresPawnIo && !SystemChecks.IsPawnIoInstalled();

        public string DownloadText => Loc.T(NeedsDriver ? "ModDownloadWithDriver" : "ModDownload");
        public string DownloadShortText => Loc.T(NeedsDriver ? "ModDownloadShortWithDriver" : "ModDownloadShort");

        private void RefreshCommands()
        {
            DownloadCommand.Refresh();
            CancelCommand.Refresh();
            RemoveCommand.Refresh();
            UndoRemoveCommand.Refresh();
        }

        /// <summary>Stan modułu; z load = true także jego wczytanie (otwarcie zakładki, po pobraniu).</summary>
        public void Refresh(bool load = true)
        {
            if (load && Module == null && ModuleManager.Get(Info) is { } m) Module = m;
            PendingRemoval = ModuleManager.State(Info) == ModuleState.PendingRemoval;
            Installed = !PendingRemoval && (Module != null || ModuleManager.IsInstalled(Info));
            Raise(nameof(IsLoaded));
            Raise(nameof(IsMissing));
            Raise(nameof(StateText));
            Raise(nameof(MissingText));
            Raise(nameof(NeedsDriver));
            Raise(nameof(DownloadText));
            Raise(nameof(DownloadShortText));
            RefreshCommands();
        }

        /// <summary>
        /// Zakładka otwarta: widok modułu (tworzony raz - szybszy start programu) i powiadomienie modułu.
        /// Za pierwszym razem biblioteka modułu wczytuje się w tle, a widok powstaje dopiero, gdy strona
        /// już się pokazała - okno nie zamiera po kliknięciu, tylko od razu przechodzi na stronę z paskiem wczytywania.
        /// </summary>
        public void Show()
        {
            if (View != null)
            {
                NotifyShown();
                return;
            }
            if (_preparing) return;
            if (Module == null && ModuleManager.State(Info) != ModuleState.Ready) return;
            Prepare();
        }

        /// <summary>
        /// Przygotowanie w tle, zanim ktoś kliknie zakładkę: biblioteka (przy pierwszym razie skanuje ją antywirus, co trwa
        /// nawet kilka sekund) i widok. Kroki w wątku okna czekają na <paramref name="idle"/> - chwilę bez myszy i klawiatury.
        /// </summary>
        public async Task Warm(FrameworkElement page, Func<Task<bool>> idle)
        {
            if (View != null || _preparing || _active || ModuleManager.State(Info) != ModuleState.Ready && Module == null) return;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (Module == null) await Task.Run(() => ModuleManager.Get(Info));
            long load = sw.ElapsedMilliseconds;
            if (!await idle() || View != null || _preparing || _active) return;
            Refresh();
            if (Module == null) return;
            sw.Restart();
            try { View = Module.CreateView(_host); }
            catch (Exception ex) { Log.Write("Module view " + Info.Id, ex); return; }
            long create = sw.ElapsedMilliseconds;
            if (!await idle() || _active || View == null) return;
            // jedno ułożenie strony bez pokazywania: zwinięta strona nic by nie policzyła
            sw.Restart();
            page.SetCurrentValue(UIElement.VisibilityProperty, Visibility.Hidden);
            page.UpdateLayout();
            page.GetBindingExpression(UIElement.VisibilityProperty)?.UpdateTarget();
            Log.Write($"perf module {Info.Id} w tle: load {load} ms, view {create} ms, layout {sw.ElapsedMilliseconds} ms");
        }

        /// <summary>Okno schowane na dłużej: widok znika z pamięci, a po powrocie powstaje na nowo z tym samym stanem.</summary>
        public void ReleaseView()
        {
            if (View == null || _preparing || Module?.IsBusy == true) return;
            View = null;
        }

        private async void Prepare()
        {
            IsPreparing = true;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                if (Module == null)
                {
                    await Task.Run(() => ModuleManager.Get(Info));
                    Refresh();
                    if (Module == null) return;
                }
                long load = sw.ElapsedMilliseconds;
                // najpierw przejście na stronę (animacja), potem budowa widoku
                await Task.Delay(Anim.Enabled ? 240 : 20);
                await Dispatcher.Yield(DispatcherPriority.Background);
                sw.Restart();
                try
                {
                    View = Module.CreateView(_host);
                }
                catch (Exception ex)
                {
                    Log.Write("Module view " + Info.Id, ex);
                    Error = ex.Message;
                    return;
                }
                long create = sw.ElapsedMilliseconds;
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);   // po pierwszym ułożeniu i narysowaniu
                Log.Write($"perf module {Info.Id}: load {load} ms, view {create} ms, layout {sw.ElapsedMilliseconds - create} ms");
            }
            finally { IsPreparing = false; }
            NotifyShown();
        }

        private void NotifyShown()
        {
            if (!_active || Module == null) return;
            try { Module.OnShown(); }
            catch (Exception ex) { Log.Write("Module shown " + Info.Id, ex); }
        }

        private async void Download()
        {
            if (IsBusy) return;
            _cts = new CancellationTokenSource();
            IsBusy = true;
            Error = "";
            Progress = 0;
            Status = Loc.T("ModDownloading");
            try
            {
                var progress = new Progress<double>(p => Progress = p);
                bool driver = NeedsDriver;
                await ModuleManager.DownloadAsync(Info, progress, _cts.Token);
                Status = "";
                Refresh();
                if (Module != null)
                {
                    _host.AddEvent(Loc.F("EvModuleInstalled", Title));
                    _host.ShowToast(Loc.F("ModInstalledToast", Title));
                    Show();
                    // zależność: sterownik razem z modułem (instalowany tylko, gdy go nie ma)
                    if (driver && !SystemChecks.IsPawnIoInstalled()) _host.InstallPawnIo();
                }
                else Error = Loc.F("ModFailed", ModuleManager.Error(Info) ?? "?");
            }
            catch (OperationCanceledException)
            {
                Status = "";
            }
            catch (ModuleManager.DownloadException ex)
            {
                Status = "";
                Error = Loc.T(ex.Key);
                Log.Write($"Module download {Info.Id}: {ex.Key} {ex.Message}");
            }
            catch (Exception ex)
            {
                Status = "";
                Error = ex.Message;
                Log.Write("Module download " + Info.Id, ex);
            }
            finally
            {
                IsBusy = false;
                Progress = 0;
            }
        }

        private void Remove()
        {
            bool now = ModuleManager.Remove(Info);
            _host.AddEvent(Loc.F("EvModuleRemoved", Title));
            _host.ShowToast(now ? Loc.F("ModRemovedToast", Title) : Loc.T("ModRemoveLaterToast"));
            Refresh();
        }

        private void UndoRemove()
        {
            ModuleManager.CancelRemove(Info);
            Refresh();
        }

        public void Relocalize()
        {
            Raise(nameof(Title));
            Raise(nameof(Description));
            Raise(nameof(StateText));
            Raise(nameof(MissingText));
            Raise(nameof(DownloadText));
            Raise(nameof(DownloadShortText));
            Module?.Relocalize();
        }
    }
}
