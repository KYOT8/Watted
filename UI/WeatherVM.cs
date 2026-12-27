using System;
using System.Collections.ObjectModel;
using System.Net.Http;
using System.Threading.Tasks;
using Watted.Core;

namespace Watted.UI
{
    public sealed class WeatherPlaceVM
    {
        public WeatherPlaceVM(WeatherPlace p, Action pick) { Place = p; PickCommand = new RelayCommand(pick); }
        public WeatherPlace Place { get; }
        public string Name => Place.Name;
        public string Region => Place.Region;
        public RelayCommand PickCommand { get; }
    }

    /// <summary>
    /// Miejsce do pogody: wpisane miasto albo wykryte na życzenie. Nic nie jest wysyłane, dopóki użytkownik sam nie wybierze.
    /// </summary>
    public sealed class WeatherVM : ObservableObject
    {
        private readonly AppSettings _s;
        private readonly Action _changed;
        private string _query = "", _status = "";
        private bool _busy;

        public WeatherVM(AppSettings s, Action changed)
        {
            _s = s;
            _changed = changed;
            SearchCommand = new RelayCommand(() => _ = Search(), () => !IsBusy);
            DetectCommand = new RelayCommand(() => _ = Detect(), () => !IsBusy);
            ClearCommand = new RelayCommand(() => Pick("", null, null));
        }

        public string Query { get => _query; set => Set(ref _query, value ?? ""); }
        public ObservableCollection<WeatherPlaceVM> Results { get; } = new();
        public RelayCommand SearchCommand { get; }
        public RelayCommand DetectCommand { get; }
        public RelayCommand ClearCommand { get; }

        public bool IsBusy { get => _busy; private set { if (Set(ref _busy, value)) { SearchCommand.Refresh(); DetectCommand.Refresh(); } } }
        public string Status { get => _status; private set { if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
        public bool HasStatus => _status.Length > 0;
        public bool HasResults => Results.Count > 0;
        public bool HasPlace => _s.WeatherLat != null;
        public string PlaceText => HasPlace ? _s.WeatherCity : Loc.T("WxNoPlace");

        private async Task Search()
        {
            if (Query.Trim().Length < 2 || IsBusy) return;
            IsBusy = true;
            Status = "";
            Results.Clear();
            try
            {
                foreach (var p in await Weather.Search(Query, Loc.Culture.TwoLetterISOLanguageName))
                    Results.Add(new WeatherPlaceVM(p, () => Pick(p.Name, p.Lat, p.Lon)));
                if (Results.Count == 0) Status = Loc.T("WxNotFound");
            }
            catch (Exception ex) { Fail(ex); }
            finally { IsBusy = false; Raise(nameof(HasResults)); }
        }

        private async Task Detect()
        {
            if (IsBusy) return;
            IsBusy = true;
            Results.Clear();
            Raise(nameof(HasResults));
            Status = Loc.T("WxDetecting");
            try
            {
                if (await Weather.Detect() is { } p) Pick(Loc.T("WxMyArea"), p.Lat, p.Lon);
                else Status = Loc.T("WxDetectOff");
            }
            catch (Exception ex) { Fail(ex); }
            finally { IsBusy = false; }
        }

        private void Fail(Exception ex)
        {
            Log.Write("Weather place", ex);
            Status = Loc.T(ex is HttpRequestException or TaskCanceledException ? "WxOffline" : "WxNotFound");
        }

        private void Pick(string city, double? lat, double? lon)
        {
            _s.WeatherCity = city;
            _s.WeatherLat = lat is { } a ? Weather.Round(a) : null;
            _s.WeatherLon = lon is { } o ? Weather.Round(o) : null;
            _s.Save();
            Results.Clear();
            Query = "";
            Status = "";
            Raise(nameof(HasResults));
            Relocalize();
            _changed();
        }

        public void Relocalize() { Raise(nameof(PlaceText)); Raise(nameof(HasPlace)); }
    }
}
