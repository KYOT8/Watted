// Watted.Start.dll - wygląd menu Start, okna wyszukiwania i paska zadań.
//
// Windows wczytuje tę bibliotekę do procesu menu Start (i osobno do wyszukiwania i Eksploratora, do którego należy pasek zadań)
// na prośbę Watted, przez udokumentowaną diagnostykę XAML (InitializeXamlDiagnosticsEx - z tej samej drogi korzysta "Live Visual
// Tree" w Visual Studio). Biblioteka dostaje listę elementów okna i ustawia im położenie, rozmiar i wygląd z pliku z zasadami
// leżącego obok niej: rules.txt dla menu Start, search.txt dla wyszukiwania, taskbar.txt dla paska zadań (tę część robi bar.h).
// Nie zmienia plików Windows, nie łączy się z siecią i nie czyta zawartości menu poza nazwami elementów układu.
// Zmiana zasad działa od razu, w otwartym menu; właściwość usunięta z pliku wraca do wartości Windows.
// Po ponownym uruchomieniu procesu wszystko wraca do wyglądu Windows, a pasek zadań także od razu po zamknięciu Watted.
//
// Zasady (UTF-8, pola rozdzielone tabulatorem):
//   #host <TAB> StartMenuExperienceHost.exe      proces, w którym biblioteka może działać
//   #id <TAB> <skrót>                            wraca w dzienniku, żeby Watted wiedział, który styl jest nałożony
//   #block <TAB> nazwa <TAB> element              część menu, której położenie trafia do dziennika
//   #count <TAB> nazwa <TAB> element              ile takich elementów jest w menu
//   #library <TAB> ścieżka                        biblioteka z tej wersji Watted; inna oddaje pasek i kończy pracę
//   #owner <TAB> mutex <TAB> pamięć <TAB> okno    zwolniony mutex: Watted się zamknęło, pasek wraca do wyglądu Windows
//   #bar <TAB> kształt <TAB> margines <TAB> rogi <TAB> zasobnik <TAB> wszystkie monitory <TAB> widżet <TAB> obrazy <TAB> ramka <TAB> przesuwanie
//   element <TAB> właściwość <TAB> typ <TAB> wartość [<TAB> keep]
// element: Typ#nazwa, z rodzicem po ">" (np. StartMenu.CategoryControl > Grid > Border); "Grid#" - tylko bez nazwy.
// ">>" - rodzic dowolnie wysoko.
// "keep" - wartość wraca, gdy menu ją zmieni. Wartość pędzla może mieć kilka części: TintColor=#FF202020|TintOpacity=0.6
// "rows:6:84" - wysokość potrzebna na przypięte aplikacje w sześciu kolumnach po 84.
// Typ "Page" - arkusz stylów dla strony w WebView2 (lista wyników wyszukiwania). Watted niczego z tej strony nie odczytuje.

#include "xaml.h"

// {5252785F-5A49-48FE-8755-C0C5301F2510}
static const CLSID ClsidStart = { 0x5252785f, 0x5a49, 0x48fe, { 0x87, 0x55, 0xc0, 0xc5, 0x30, 0x1f, 0x25, 0x10 } };

#include "bar.h"

static HMODULE g_module;

static std::wstring ModulePath(HMODULE m)
{
    std::wstring s(1024, L'\0');
    DWORD n = GetModuleFileNameW(m, s.data(), (DWORD)s.size());
    s.resize(n < s.size() ? n : 0);
    return s;
}

static std::wstring ToWide(const std::string& t)
{
    if (t.empty()) return {};
    int n = MultiByteToWideChar(CP_UTF8, 0, t.data(), (int)t.size(), nullptr, 0);
    std::wstring w(n, L'\0');
    MultiByteToWideChar(CP_UTF8, 0, t.data(), (int)t.size(), w.data(), n);
    return w;
}

static std::string ToUtf8(const std::wstring& t)
{
    if (t.empty()) return {};
    int n = WideCharToMultiByte(CP_UTF8, 0, t.data(), (int)t.size(), nullptr, 0, nullptr, nullptr);
    std::string s(n, '\0');
    WideCharToMultiByte(CP_UTF8, 0, t.data(), (int)t.size(), s.data(), n, nullptr, nullptr);
    return s;
}

// ------------------------------------------------------------------ zasady

struct Step
{
    std::wstring type;
    std::wstring name;
    bool full = false;      // typ podany z przestrzenią nazw
    bool unnamed = false;   // "Grid#" - tylko element bez nazwy
    bool above = false;       // dowolnie wysoko nad poprzednim (">>")
};

struct Rule
{
    std::vector<Step> path; // od elementu w górę: [0] - element, [1] - rodzic...
    std::wstring property, type, value;
    bool keep = false;
    int hits = 0, done = 0;
    HRESULT last = S_OK;
};

struct Block                // część menu, której miejsce trafia do dziennika (podgląd w Watted)
{
    std::wstring name;
    std::vector<Step> path;
};

struct Rules
{
    std::wstring host, id;
    bool full = false;      // pełny opis układu, do dopasowania nowych wydań Windows
    std::vector<Rule> list;
    std::vector<Block> blocks, counts;
    BarLook bar;
    std::wstring owner, share, library;     // znak życia Watted, pamięć z obrazami, biblioteka tej wersji Watted
    HWND window = nullptr;
};

static std::vector<Step> ReadPath(std::wstring_view text)
{
    std::vector<Step> path;
    bool above = false;
    auto steps = Split(text, L'>');
    for (size_t i = steps.size(); i-- > 0;)
    {
        auto t = Trim(steps[i]);
        if (t.empty() && i > 0 && !path.empty()) { above = true; continue; }
        Step s;
        s.above = std::exchange(above, false);
        size_t hash = t.find(L'#');
        if (hash != t.npos) { s.name = t.substr(hash + 1); s.unnamed = s.name.empty(); t = t.substr(0, hash); }
        s.type = t;
        s.full = t.find(L'.') != t.npos;
        path.push_back(std::move(s));
    }
    return path;
}

static bool ReadRules(const std::wstring& path, Rules& out)
{
    HANDLE f = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_EXISTING, 0, nullptr);
    if (f == INVALID_HANDLE_VALUE) return false;
    std::string raw;
    LARGE_INTEGER size{};
    if (GetFileSizeEx(f, &size) && size.QuadPart > 0 && size.QuadPart < 256 * 1024)
    {
        raw.resize((size_t)size.QuadPart);
        DWORD got = 0;
        if (!ReadFile(f, raw.data(), (DWORD)raw.size(), &got, nullptr)) got = 0;
        raw.resize(got);
    }
    CloseHandle(f);

    const std::wstring text = ToWide(raw);
    for (auto line : Split(text, L'\n'))
    {
        line = Trim(line);
        if (line.empty()) continue;
        auto part = Split(line, L'\t');
        if (line.front() == L'#')
        {
            if (part.size() < 2) continue;
            if (part[0] == L"#host") out.host = Trim(part[1]);
            else if (part[0] == L"#id") out.id = Trim(part[1]);
            else if (part[0] == L"#full") out.full = true;
            else if (part[0] == L"#library") out.library = Trim(part[1]);
            else if (part[0] == L"#owner" && part.size() > 3)
            {
                out.owner = Trim(part[1]);
                out.share = Trim(part[2]);
                out.window = (HWND)(LONG_PTR)_wtoi64(std::wstring(Trim(part[3])).c_str());
            }
            else if (part[0] == L"#bar" && part.size() > 8)
            {
                auto number = [&](size_t i) { return _wtof(std::wstring(Trim(part[i])).c_str()); };
                auto& b = out.bar;
                const auto kind = Trim(part[1]);
                b.kind = kind == L"floating" ? BarLook::Floating : kind == L"pill" ? BarLook::Pill : kind == L"dock" ? BarLook::Dock : BarLook::Plain;
                b.margin = std::clamp(number(2), 0.0, 40.0);
                b.radius = std::clamp(number(3), 0.0, 60.0);
                b.tray = std::clamp((int)number(4), 0, 2);
                b.every = number(5) != 0;
                b.widget = std::clamp((int)number(6), 0, 2);
                b.pictures = (unsigned)number(7);
                b.edge = Trim(part[8]);
                b.drift = part.size() > 9 && Trim(part[9]) == L"1";
            }
            else if (part[0] == L"#count" && part.size() > 2) out.counts.push_back({ std::wstring(Trim(part[1])), ReadPath(part[2]) });
            else if (part[0] == L"#block" && part.size() > 2) out.blocks.push_back({ std::wstring(Trim(part[1])), ReadPath(part[2]) });
            continue;
        }
        if (part.size() < 4) continue;
        Rule r;
        r.path = ReadPath(part[0]);
        r.property = Trim(part[1]);
        r.type = Trim(part[2]);
        r.value = Trim(part[3]);
        r.keep = part.size() > 4 && Trim(part[4]) == L"keep";
        if (out.list.size() < 256 && !r.path[0].type.empty() && !r.property.empty()) out.list.push_back(std::move(r));
    }
    return !out.id.empty();
}

// ------------------------------------------------------------------ menu

struct Node
{
    InstanceHandle parent = 0;
    DWORD thread = 0;
    std::wstring type, name;
};

struct Own                  // właściwość ustawiona przez Watted na jednym elemencie
{
    std::wstring property, type, value, raw;    // raw: zapis z zasad, gdy wartość jest z niego liczona
    IInspectable* before = nullptr;     // wartość menu sprzed zmiany; null - żadna
    bool keep = false, watched = false;
};

struct Element
{
    IWeakReference* life = nullptr;     // czy pod tym adresem jest dalej ten sam element
    std::vector<Own> own;
};

class Menu;
static Menu* g_menu;

// Pilnuje jednej właściwości jednego elementu: gdy menu ją zmieni, wraca wartość z zasad. Element trzyma ten obiekt, nie odwrotnie.
class Keeper final : public PropertyChanged
{
public:
    Keeper(InstanceHandle element, const std::wstring& property) : _element(element), _property(property) {}
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** out) override
    {
        if (!out) return E_POINTER;
        if (iid == IID_IUnknown || iid == IidPropertyChanged || iid == IidAgile) { *out = this; AddRef(); return S_OK; }
        *out = nullptr;
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return ++_refs; }
    ULONG STDMETHODCALLTYPE Release() override { ULONG n = --_refs; if (n == 0) delete this; return n; }
    HRESULT STDMETHODCALLTYPE Invoke(IUnknown*, IUnknown*) override;

private:
    std::atomic<ULONG> _refs{ 1 };
    InstanceHandle _element;
    std::wstring _property;
};

// Strona z wynikami wczytała się (także ponownie): dostaje arkusz stylów. Element trzyma ten obiekt.
class Loaded final : public PropertyChanged     // ten sam kształt: nadawca i argumenty
{
public:
    explicit Loaded(InstanceHandle element) : _element(element) {}
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** out) override
    {
        if (!out) return E_POINTER;
        if (iid == IID_IUnknown || iid == IidAgile) { *out = this; AddRef(); return S_OK; }
        *out = nullptr;
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return ++_refs; }
    ULONG STDMETHODCALLTYPE Release() override { ULONG n = --_refs; if (n == 0) delete this; return n; }
    HRESULT STDMETHODCALLTYPE Invoke(IUnknown* sender, IUnknown*) override;

private:
    std::atomic<ULONG> _refs{ 1 };
    InstanceHandle _element;
};

class Menu final : public IVisualTreeServiceCallback2
{
public:
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** out) override
    {
        if (!out) return E_POINTER;
        if (iid == IID_IUnknown || iid == __uuidof(IVisualTreeServiceCallback) || iid == __uuidof(IVisualTreeServiceCallback2))
        {
            *out = static_cast<IVisualTreeServiceCallback2*>(this);
            AddRef();
            return S_OK;
        }
        *out = nullptr;
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return ++_refs; }
    ULONG STDMETHODCALLTYPE Release() override { return --_refs; } // żyje do końca procesu

    // Windows podał dostęp do elementów menu. Drugie podłączenie zastępuje pierwsze - tamto przestaje dostawać zgłoszenia.
    // Przyczyna, dla której biblioteka nie może działać, też trafia do dziennika.
    HRESULT Connect(IUnknown* site)
    {
        HRESULT hr = S_OK;
        if (!_worker)
        {
            const std::wstring self = ModulePath(g_module);
            _folder = self.substr(0, self.find_last_of(L'\\') + 1);
            auto rules = std::make_shared<Rules>();
            std::wstring exe = ModulePath(nullptr);
            exe = exe.substr(exe.find_last_of(L'\\') + 1);
            _kind = _wcsicmp(exe.c_str(), L"SearchHost.exe") == 0 ? Finder : _wcsicmp(exe.c_str(), L"explorer.exe") == 0 ? Taskbar : Start;
            const bool read = ReadRules(_folder + File(), *rules);
            if (read && _wcsicmp(exe.c_str(), rules->host.c_str()) != 0) return E_ACCESSDENIED;
            if (!read) hr = HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND);
            _rules = rules;
        }
        IXamlDiagnostics* diag = nullptr;
        IVisualTreeService2* tree = nullptr;
        if (SUCCEEDED(hr)) hr = site->QueryInterface(__uuidof(IXamlDiagnostics), (void**)&diag);
        if (SUCCEEDED(hr)) hr = site->QueryInterface(__uuidof(IVisualTreeService2), (void**)&tree);
        if (FAILED(hr))
        {
            _advised = hr;
            Save();
            return hr;
        }
        {
            Lock l(_lock);
            _diag = diag;   // poprzednie zostają do końca procesu: inne wątki mogą ich jeszcze używać
            _tree = tree;
        }
        if (!_worker)
        {
            _changed = CreateEventW(nullptr, FALSE, FALSE, nullptr);
            _report = CreateEventW(nullptr, FALSE, FALSE, nullptr);
            _worker = CreateThread(nullptr, 0, [](void* p) -> DWORD { ((Menu*)p)->Work(); return 0; }, this, 0, nullptr);
        }
        // zgłoszenie się po listę elementów czeka na wątek okna, więc musi iść z innego wątku
        HANDLE t = CreateThread(nullptr, 0, [](void* p) -> DWORD
        {
            auto* m = (Menu*)p;
            m->_advised = E_PENDING;
            SetEvent(m->_report);
            m->_advised = m->Tree()->AdviseVisualTreeChange(m);
            SetEvent(m->_report);
            return 0;
        }, this, 0, nullptr);
        if (!t) return E_FAIL;
        CloseHandle(t);
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE OnVisualTreeChange(ParentChildRelation relation, VisualElement element, VisualMutationType change) override
    {
        // w Eksploratorze liczy się tylko wątek paska zadań, a po przejęciu pracy przez nową bibliotekę - nic
        const bool mine = _kind != Taskbar || (!_retired && BarThread());
        if (!mine) {}
        else if (change == Remove)
        {
            {
                Lock l(_lock);
                _nodes.erase(element.Handle);
            }
            if (_kind == Taskbar) _bars.Removed(element.Handle);
        }
        else if (element.Handle)
        {
            Node n;
            n.parent = relation.Parent;
            n.thread = GetCurrentThreadId();
            n.type = View(element.Type);
            n.name = View(element.Name);
            Window();
            Added(element.Handle, std::move(n));
        }
        // napisy należą do odbiorcy
        SysFreeString(element.Type);
        SysFreeString(element.Name);
        SysFreeString(element.SrcInfo.FileName);
        SysFreeString(element.SrcInfo.Hash);
        return S_OK; // błąd przerwałby dalsze zgłoszenia
    }

    HRESULT STDMETHODCALLTYPE OnElementStateChanged(InstanceHandle, VisualElementState, LPCWSTR) override { return S_OK; }

    // Właściwość zmieniona przez menu - z powrotem na wartość z zasad.
    void Restore(InstanceHandle element, const std::wstring& property)
    {
        if (_busy || _restored >= 5000) return;
        std::wstring type, value;
        {
            Lock l(_lock);
            auto e = _elements.find(element);
            if (e == _elements.end()) return;
            const Own* own = Find(e->second.own, property);
            if (!own || !own->keep) return;
            type = own->type;
            value = own->value;
        }
        ++_restored;
        Ref<IInspectable> object;
        Ref<DependencyObject> target;
        if (FAILED(Diag()->GetIInspectableFromHandle(element, &object.p)) || !object ||
            FAILED(object->QueryInterface(IidDependencyObject, (void**)&target.p))) return;
        Busy b;
        Put(target.p, property, type, value);
    }

    // Strona wczytana: arkusz według zasad, które działają teraz.
    void Dress(InstanceHandle element, IUnknown* view)
    {
        std::wstring css;
        {
            Lock l(_lock);
            auto e = _elements.find(element);
            if (e == _elements.end()) return;
            for (const auto& o : e->second.own) if (o.type == L"Page") css = o.value;
        }
        if (!css.empty()) (void)Sheet(view, css);
    }

    // Pasek zadań w tym wątku albo null.
    static Bars* OwnBars() { return g_menu && g_menu->_kind == Taskbar && BarThread() ? &g_menu->_bars : nullptr; }

private:
    friend class Bars;
    enum Kind { Start, Finder, Taskbar };
    static constexpr size_t MaxNodes = 60000, MaxDump = 2500;
    static constexpr UINT MsgRules = WM_APP + 1, MsgDescribe = WM_APP + 2, MsgPlace = WM_APP + 3, MsgPicture = WM_APP + 4, TimerStep = 1, TimerRest = 2;

    // własne zmiany nie są powodem, żeby cokolwiek przywracać
    struct Busy { bool was; Busy() : was(_busy) { _busy = true; } ~Busy() { _busy = was; } };

    IXamlDiagnostics* Diag() { Lock l(_lock); return _diag; }
    IVisualTreeService2* Tree() { Lock l(_lock); return _tree; }
    std::shared_ptr<Rules> Current() { Lock l(_lock); return _rules; }

    static Own* Find(std::vector<Own>& list, const std::wstring& property)
    {
        for (auto& o : list) if (o.property == property) return &o;
        return nullptr;
    }

    static bool Same(const Step& s, const Node& n)
    {
        if (s.unnamed ? !n.name.empty() : !s.name.empty() && s.name != n.name) return false;
        if (s.full) return s.type == n.type;
        size_t dot = n.type.find_last_of(L'.');
        return std::wstring_view(n.type).substr(dot == n.type.npos ? 0 : dot + 1) == s.type;
    }

    // Wewnątrz blokady.
    bool Fits(const std::vector<Step>& path, const Node& node)
    {
        const Node* at = &node;
        for (size_t k = 0;;)
        {
            if (Same(path[k], *at)) { if (++k == path.size()) return true; }
            else if (!path[k].above) return false;
            auto up = _nodes.find(at->parent);
            if (up == _nodes.end()) return false;
            at = &up->second;
        }
    }

    // Zasady dla elementu; przy dwóch na tę samą właściwość liczy się późniejsza. Wewnątrz blokady.
    std::vector<int> Match(const Rules& rules, const Node& node)
    {
        std::vector<int> r;
        for (size_t i = 0; i < rules.list.size(); i++)
        {
            if (!Fits(rules.list[i].path, node)) continue;
            std::erase_if(r, [&](int k) { return rules.list[k].property == rules.list[i].property; });
            r.push_back((int)i);
        }
        return r;
    }

    // Wywołania przychodzą w wątku okna menu; ustawienie właściwości może od razu wywołać kolejne zgłoszenia, stąd praca poza blokadą.
    void Added(InstanceHandle handle, Node&& node)
    {
        std::vector<int> match;
        auto rules = Current();
        const InstanceHandle parent = node.parent;
        const std::wstring type = node.type, name = node.name;
        {
            Lock l(_lock);
            if (_nodes.size() >= MaxNodes) _nodes.clear();
            auto& kept = _nodes[handle] = std::move(node);
            _order.push_back(handle);
            if (_order.size() > _nodes.size() * 2 + 4000) std::erase_if(_order, [&](InstanceHandle h) { return !_nodes.count(h); });
            match = Match(*rules, kept);
            if (_dump.size() < MaxDump) Dump(kept);
        }
        if (!match.empty()) Style(handle, *rules, match, true);
        if (_kind == Taskbar) _bars.Added(handle, parent, type, name);
        SetEvent(_changed);
    }

    // Nowe zasady: tylko różnice, w elementach tego wątku.
    void Refresh()
    {
        auto rules = Current();
        if (_kind == Taskbar)
        {
            const bool on = _alive && !_retired;
            _bars.Use(on ? rules->bar : BarLook{}, rules->window, rules->share);
            if (!on) rules = std::make_shared<Rules>();
        }
        std::vector<std::pair<InstanceHandle, std::vector<int>>> work;
        const DWORD me = GetCurrentThreadId();
        {
            Lock l(_lock);
            for (const auto& [handle, node] : _nodes)
            {
                if (node.thread != me) continue;
                auto match = Match(*rules, node);
                if (!match.empty() || _elements.count(handle)) work.emplace_back(handle, std::move(match));
            }
        }
        for (const auto& [handle, match] : work) Style(handle, *rules, match, false);
        SetEvent(_changed);
    }

    void Style(InstanceHandle handle, Rules& rules, const std::vector<int>& match, bool fresh)
    {
        Ref<IInspectable> object;
        Ref<DependencyObject> target;
        HRESULT hr = Diag()->GetIInspectableFromHandle(handle, &object.p);
        if (SUCCEEDED(hr) && object) hr = object->QueryInterface(IidDependencyObject, (void**)&target.p);
        if (FAILED(hr) || !target)
        {
            for (int i : match) { rules.list[i].hits++; rules.list[i].last = FAILED(hr) ? hr : E_POINTER; }
            return;
        }

        Element element;
        {
            Lock l(_lock);
            auto e = _elements.find(handle);
            if (e != _elements.end())
            {
                Ref<IInspectable> alive;
                if (e->second.life && SUCCEEDED(e->second.life->Resolve(__uuidof(IInspectable), &alive.p)) && alive) element = e->second;
                else Drop(e->second);   // inny element pod starym adresem
            }
        }
        if (!element.life)
        {
            Ref<IWeakReferenceSource> source;
            if (SUCCEEDED(object->QueryInterface(__uuidof(IWeakReferenceSource), (void**)&source.p))) (void)source->GetWeakReference(&element.life);
        }

        Busy b;
        // czego nie ma już w zasadach, wraca do wartości menu
        std::erase_if(element.own, [&](Own& o)
        {
            for (int i : match) if (rules.list[i].property == o.property) return false;
            if (o.type == L"Page") (void)Sheet(object.p, L"");
            else if (IUnknown* dp = Property(o.property)) { if (o.before) (void)target->SetValue(dp, o.before); else (void)target->ClearValue(dp); }
            if (o.before) o.before->Release();
            return true;
        });
        for (int i : match)
        {
            Rule& r = rules.list[i];
            Own* own = Find(element.own, r.property);
            const bool counted = Counted(r.value);
            const std::wstring value = counted ? Rows(handle, r.value) : r.value;
            const bool same = own && own->value == value && own->type == r.type;
            if (same && !fresh) { r.hits++; r.done++; own->keep = r.keep; own->raw = counted ? r.value : L""; continue; }
            const bool page = r.type == L"Page";
            IUnknown* dp = page ? nullptr : Property(r.property);
            Own add;
            if (!own && dp)
            {
                (void)target->ReadLocalValue(dp, &add.before);
                if (add.before && Unset(add.before)) { add.before->Release(); add.before = nullptr; }
            }
            hr = page ? Sheet(object.p, value) : Put(target.p, r.property, r.type, value);
            r.hits++;
            r.last = hr;
            if (FAILED(hr)) { if (add.before) add.before->Release(); continue; }
            r.done++;
            if (!own)
            {
                add.property = r.property;
                element.own.push_back(std::move(add));
                own = &element.own.back();
            }
            own->type = r.type;
            own->value = value;
            own->raw = counted ? r.value : L"";
            own->keep = r.keep;
            if (page && !own->watched) own->watched = WhenLoaded(object.p, handle);
            else if (r.keep && !own->watched) own->watched = Watch(object.p, handle, dp, r.property);
        }
        Lock l(_lock);
        _elements[handle] = std::move(element);
        if (_elements.size() > _sweep) Sweep();
    }

    static bool Counted(const std::wstring& value) { return value.starts_with(L"rows:"); }

    // Wysokość listy przypiętych: Windows liczy ją dla własnej liczby kolumn, więc przy węższym menu ostatni rząd by się nie zmieścił.
    std::wstring Rows(InstanceHandle list, const std::wstring& raw)
    {
        const auto part = Split(raw, L':');
        const int columns = part.size() > 2 ? std::max(1, _wtoi(std::wstring(part[1]).c_str())) : 1, size = part.size() > 2 ? _wtoi(std::wstring(part[2]).c_str()) : 0;
        int count = 0;
        Lock l(_lock);
        for (const auto& [handle, node] : _nodes)
        {
            if (node.type != L"StartMenu.PinnedListTile") continue;
            InstanceHandle at = node.parent;
            for (int i = 0; i < 40 && at && at != list; i++) { auto up = _nodes.find(at); at = up == _nodes.end() ? 0 : up->second.parent; }
            if (at == list) count++;
        }
        return std::to_wstring(std::max(1, (count + columns - 1) / columns) * size);
    }

    // Przybyło albo ubyło przypiętych aplikacji.
    void Recount()
    {
        struct Item { InstanceHandle handle; std::wstring property, type, value, raw; };
        std::vector<Item> items;
        const DWORD me = GetCurrentThreadId();
        {
            Lock l(_lock);
            for (const auto& [handle, element] : _elements)
                for (const auto& o : element.own)
                    if (!o.raw.empty()) { auto n = _nodes.find(handle); if (n != _nodes.end() && n->second.thread == me) items.push_back({ handle, o.property, o.type, o.value, o.raw }); }
        }
        for (const auto& it : items)
        {
            const std::wstring now = Rows(it.handle, it.raw);
            if (now == it.value) continue;
            Ref<IInspectable> object;
            Ref<DependencyObject> target;
            if (FAILED(Diag()->GetIInspectableFromHandle(it.handle, &object.p)) || !object || FAILED(object->QueryInterface(IidDependencyObject, (void**)&target.p))) continue;
            Busy b;
            if (FAILED(Put(target.p, it.property, it.type, now))) continue;
            Lock l(_lock);
            auto e = _elements.find(it.handle);
            if (e != _elements.end()) if (Own* o = Find(e->second.own, it.property)) o->value = now;
        }
    }

    static void Drop(Element& e)
    {
        for (auto& o : e.own) if (o.before) o.before->Release();
        if (e.life) e.life->Release();
        e = {};
    }

    // Elementy, których menu już nie ma (np. zamknięte menu pod prawym przyciskiem). Wewnątrz blokady.
    void Sweep()
    {
        for (auto e = _elements.begin(); e != _elements.end();)
        {
            Ref<IInspectable> alive;
            if (e->second.life && SUCCEEDED(e->second.life->Resolve(__uuidof(IInspectable), &alive.p)) && alive) { ++e; continue; }
            Drop(e->second);
            e = _elements.erase(e);
        }
        _sweep = std::max<size_t>(2000, _elements.size() * 2);
    }

    bool Watch(IInspectable* object, InstanceHandle handle, IUnknown* dp, const std::wstring& property)
    {
        Ref<DependencyObject2> target;
        if (!dp || FAILED(object->QueryInterface(IidDependencyObject2, (void**)&target.p))) return false;
        INT64 token = 0;
        auto* keeper = new Keeper(handle, property);
        const HRESULT hr = target->RegisterPropertyChangedCallback(dp, keeper, &token);
        keeper->Release();
        return SUCCEEDED(hr);
    }

    // Arkusz stylów dla strony w WebView2; pusty go usuwa. S_FALSE: strony jeszcze nie ma, arkusz dostanie po wczytaniu.
    static HRESULT Sheet(IUnknown* element, const std::wstring& css)
    {
        static const auto create = (decltype(&WindowsCreateString))(void*)GetProcAddress(Com(), "WindowsCreateString");
        static const auto free = (decltype(&WindowsDeleteString))(void*)GetProcAddress(Com(), "WindowsDeleteString");
        Ref<IUnknown> view;
        HRESULT hr = element->QueryInterface(IidWebView2, (void**)&view.p);
        if (FAILED(hr)) return hr;
        if (!create || !free) return E_NOTIMPL;
        if (!WebView2::Ready(view.p)) return S_FALSE;
        std::wstring text;
        for (wchar_t c : css) { if (c == L'\\' || c == L'`' || c == L'$') text += L'\\'; text += c; }
        const std::wstring script = L"(()=>{const c=`" + text + L"`;let s=document.getElementById('watted');if(!c){if(s)s.remove();return}"
            L"if(!s){s=document.createElement('style');s.id='watted';(document.head||document.documentElement).append(s)}if(s.textContent!==c)s.textContent=c})()";
        HSTRING h = nullptr;
        hr = create(script.data(), (UINT32)script.size(), &h);
        if (SUCCEEDED(hr)) hr = WebView2::Run(view.p, h);
        free(h);
        return hr;
    }

    static bool WhenLoaded(IUnknown* element, InstanceHandle handle)
    {
        Ref<IUnknown> view;
        if (FAILED(element->QueryInterface(IidWebView2, (void**)&view.p))) return false;
        auto* loaded = new Loaded(handle);
        const HRESULT hr = WebView2::WhenLoaded(view.p, loaded);
        loaded->Release();
        return SUCCEEDED(hr);
    }

    HRESULT Put(DependencyObject* target, const std::wstring& property, const std::wstring& type, const std::wstring& value)
    {
        IUnknown* dp = Property(property);
        if (!dp) return E_INVALIDARG;
        IInspectable* made = nullptr;
        const HRESULT hr = Value(type, value, &made);
        return FAILED(hr) ? hr : target->SetValue(dp, made);
    }

    // Właściwość po pełnej nazwie; pamiętana, osobno dla każdego wątku okna.
    IUnknown* Property(const std::wstring& name)
    {
        const std::wstring key = std::to_wstring(GetCurrentThreadId()) + L"|" + name;
        {
            Lock l(_lock);
            auto f = _properties.find(key);
            if (f != _properties.end()) return f->second;
        }
        IUnknown* dp = nullptr;
        Ref<IInspectable> made;
        if (SUCCEEDED(Make(L"Windows.UI.Xaml.DependencyProperty", name, &made.p)) && made) (void)made->QueryInterface(IidDependencyProperty, (void**)&dp);
        Lock l(_lock);
        return _properties[key] = dp;
    }

    HRESULT Value(const std::wstring& type, const std::wstring& value, IInspectable** out)
    {
        const std::wstring key = std::to_wstring(GetCurrentThreadId()) + L"|" + type + L"|" + value;
        {
            Lock l(_lock);
            auto f = _values.find(key);
            if (f != _values.end()) { *out = f->second; return S_OK; }
        }
        IInspectable* made = nullptr;
        const HRESULT hr = Make(type, value, &made);
        if (FAILED(hr) || !made) return FAILED(hr) ? hr : E_POINTER;
        Lock l(_lock);
        if (_values.size() > 600)   // przeciąganie w podglądzie robi dużo wartości na chwilę
        {
            for (auto& v : _values) v.second->Release();
            _values.clear();
        }
        *out = _values[key] = made;
        return S_OK;
    }

    HRESULT Make(const std::wstring& type, const std::wstring& value, IInspectable** out)
    {
        if (value.find(L'=') != value.npos) return Parts(type, value, out);
        Bstr t(type), v(value);
        InstanceHandle made = 0;
        const HRESULT hr = Tree()->CreateInstance(t.s, v.s, &made);
        return FAILED(hr) ? hr : Diag()->GetIInspectableFromHandle(made, out);
    }

    // Obiekt z kilku właściwości (rozmyte tło). Gdy to wydanie Windows go nie zna, zostaje jednolity kolor z FallbackColor.
    HRESULT Parts(const std::wstring& type, const std::wstring& value, IInspectable** out)
    {
        Bstr t(type);
        InstanceHandle handle = 0;
        Ref<IInspectable> made;
        Ref<DependencyObject> target;
        std::wstring plain;
        HRESULT hr = Tree()->CreateInstance(t.s, nullptr, &handle);
        if (SUCCEEDED(hr)) hr = Diag()->GetIInspectableFromHandle(handle, &made.p);
        if (SUCCEEDED(hr)) hr = made ? made->QueryInterface(IidDependencyObject, (void**)&target.p) : E_POINTER;
        for (auto part : Split(value, L'|'))
        {
            const size_t eq = part.find(L'=');
            if (eq == part.npos) continue;
            // "?Nazwa": ta część może się nie udać, reszta pędzla i tak ma sens
            const bool extra = part[0] == L'?';
            const std::wstring name(part.substr(extra, eq - extra)), v(part.substr(eq + 1));
            if (name == L"FallbackColor") plain = v;
            if (FAILED(hr)) continue;
            const wchar_t* kind = name.ends_with(L"Color") ? L"Windows.UI.Color" : name.ends_with(L"Source") ? L"Windows.UI.Xaml.Media.AcrylicBackgroundSource" : L"Double";
            const HRESULT put = Put(target.p, type + L"." + name, kind, v);
            if (!extra) hr = put;
        }
        if (SUCCEEDED(hr)) { *out = made.p; made.p = nullptr; return hr; }
        return plain.empty() ? hr : Make(L"Windows.UI.Xaml.Media.SolidColorBrush", plain, out);
    }

    // ReadLocalValue oddaje osobny obiekt "brak wartości".
    static bool Unset(IInspectable* value)
    {
        static IUnknown* unset = []() -> IUnknown*
        {
            Ref<DependencyPropertyStatics> statics;
            Ref<IInspectable> v;
            IUnknown* id = nullptr;
            if (Class(L"Windows.UI.Xaml.DependencyProperty", IidDependencyPropertyStatics, (IUnknown**)&statics.p) && SUCCEEDED(statics->get_UnsetValue(&v.p)) && v) (void)v->QueryInterface(IID_IUnknown, (void**)&id);
            return id;
        }();
        Ref<IUnknown> id;
        return unset && SUCCEEDED(value->QueryInterface(IID_IUnknown, (void**)&id.p)) && id.p == unset;
    }

    // ------------------------------------------------------------------ narzędzia dla paska zadań

    static bool BarThread()
    {
        static thread_local int is = -1;
        if (is < 0)
        {
            DWORD pid = 0;
            HWND bar = FindWindowW(L"Shell_TrayWnd", nullptr);
            is = bar && GetWindowThreadProcessId(bar, &pid) == GetCurrentThreadId() && pid == GetCurrentProcessId();
        }
        return is == 1;
    }

    // Element i jego rodzice, od dołu.
    std::vector<InstanceHandle> Chain(InstanceHandle handle)
    {
        std::vector<InstanceHandle> r;
        Lock l(_lock);
        for (auto n = _nodes.find(handle); n != _nodes.end() && r.size() < 40; n = _nodes.find(n->second.parent)) r.push_back(n->first);
        return r;
    }

    std::wstring TypeOf(InstanceHandle handle)
    {
        Lock l(_lock);
        auto n = _nodes.find(handle);
        return n == _nodes.end() ? L"" : n->second.type;
    }

    bool Object(InstanceHandle handle, IInspectable** out) { return handle && SUCCEEDED(Diag()->GetIInspectableFromHandle(handle, out)) && *out; }

    bool Get(InstanceHandle handle, REFIID iid, IUnknown** out)
    {
        Ref<IInspectable> object;
        return Object(handle, &object.p) && SUCCEEDED(object->QueryInterface(iid, (void**)out)) && *out;
    }

    bool New(const wchar_t* type, IInspectable** out)
    {
        static const auto activate = (HRESULT(WINAPI*)(HSTRING, IInspectable**))GetProcAddress(Com(), "RoActivateInstance");
        HSTRING_HEADER header;
        HSTRING text;
        if (activate && Text(type, &header, &text) && SUCCEEDED(activate(text, out)) && *out) return true;
        Bstr t(type);
        InstanceHandle made = 0;
        return SUCCEEDED(Tree()->CreateInstance(t.s, nullptr, &made)) && Object(made, out);
    }

    static bool Children(IUnknown* element, IUnknown** list)
    {
        Ref<IUnknown> panel, all;
        return SUCCEEDED(element->QueryInterface(IidPanel, (void**)&panel.p)) && SUCCEEDED(Call(panel.p, 6, &all.p)) && all
            && SUCCEEDED(all->QueryInterface(IidElements, (void**)list)) && *list;
    }

    static void TakeOut(IUnknown* panel, IUnknown* element)
    {
        Ref<IUnknown> list, child;
        UINT32 at = 0;
        boolean found = FALSE;
        if (!Children(panel, &list.p) || FAILED(element->QueryInterface(IidUIElement, (void**)&child.p))) return;
        if (SUCCEEDED(Call(list.p, 9, child.p, &at, &found)) && found) { Busy b; (void)Call(list.p, 12, at); }
    }

    static HMODULE Com()
    {
        static const HMODULE com = GetModuleHandleW(L"combase.dll") ? GetModuleHandleW(L"combase.dll") : LoadLibraryExW(L"combase.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
        return com;
    }

    static bool Text(const wchar_t* text, HSTRING_HEADER* header, HSTRING* out)
    {
        static const auto make = (HRESULT(WINAPI*)(PCWSTR, UINT32, HSTRING_HEADER*, HSTRING*))GetProcAddress(Com(), "WindowsCreateStringReference");
        return make && SUCCEEDED(make(text, (UINT32)wcslen(text), header, out));
    }

    // Fabryka klasy z Windows, np. z metodami statycznymi.
    static bool Class(const wchar_t* name, REFIID iid, IUnknown** out)
    {
        static const auto get = (HRESULT(WINAPI*)(HSTRING, REFIID, void**))GetProcAddress(Com(), "RoGetActivationFactory");
        HSTRING_HEADER header;
        HSTRING text;
        return get && Text(name, &header, &text) && SUCCEEDED(get(text, iid, (void**)out)) && *out;
    }

    // To samo miejsce w siatce co podany element.
    void SameCell(InstanceHandle handle, IInspectable* element)
    {
        Ref<IUnknown> from, target;
        if (!Get(handle, IidDependencyObject, &from.p) || FAILED(element->QueryInterface(IidDependencyObject, (void**)&target.p))) return;
        for (const wchar_t* name : { L"Row", L"RowSpan", L"Column", L"ColumnSpan" })
        {
            Ref<IInspectable> value;
            if (IUnknown* dp = Property(std::wstring(L"Windows.UI.Xaml.Controls.Grid.") + name))
                if (SUCCEEDED(((DependencyObject*)from.p)->GetValue(dp, &value.p)) && value) (void)((DependencyObject*)target.p)->SetValue(dp, value.p);
        }
    }

    static bool Bitmap(int width, int height, IUnknown** out)
    {
        Ref<IUnknown> factory;
        return Class(L"Windows.UI.Xaml.Media.Imaging.WriteableBitmap", IidWriteableBitmapFactory, &factory.p) && SUCCEEDED(Call(factory.p, 6, (INT32)width, (INT32)height, out)) && *out;
    }

    std::wstring AutomationId(InstanceHandle handle)
    {
        static const auto buffer = (PCWSTR(WINAPI*)(HSTRING, UINT32*))GetProcAddress(Com(), "WindowsGetStringRawBuffer");
        static const auto free = (HRESULT(WINAPI*)(HSTRING))GetProcAddress(Com(), "WindowsDeleteString");
        Ref<IUnknown> statics, element;
        HSTRING id = nullptr;
        if (!buffer || !free || !Class(L"Windows.UI.Xaml.Automation.AutomationProperties", IidAutomationStatics, &statics.p) || !Get(handle, IidDependencyObject, &element.p)
            || FAILED(Call(statics.p, 13, element.p, &id)) || !id) return {};
        UINT32 n = 0;
        const PCWSTR text = buffer(id, &n);
        std::wstring r(text, n);
        free(id);
        return r;
    }

    // ------------------------------------------------------------------ okno do wiadomości w wątku menu

    static HWND& OwnWindow() { static thread_local HWND own = nullptr; return own; }
    static void Post(UINT message, WPARAM w) { PostMessageW(OwnWindow(), message, w, 0); }

    void Window()
    {
        HWND& own = OwnWindow();
        if (own) return;
        WNDCLASSW c{};
        c.lpfnWndProc = [](HWND h, UINT m, WPARAM w, LPARAM l) -> LRESULT
        {
            if (m == MsgRules) { g_menu->Refresh(); return 0; }
            if (m == MsgDescribe) { g_menu->Describe(); return 0; }
            if (m == MsgPlace) { g_menu->_bars.Place(); return 0; }
            if (m == MsgPicture) { g_menu->_bars.Redraw((int)w); return 0; }
            if (m == WM_TIMER && w == TimerStep) { g_menu->_bars.Step(); return 0; }
            if (m == WM_TIMER && w == TimerRest) { KillTimer(h, w); g_menu->_bars.Place(); return 0; }
            return DefWindowProcW(h, m, w, l);
        };
        c.hInstance = g_module;
        // okno paska znajduje Watted, żeby powiedzieć o nowym obrazie; po zmianie wersji biblioteki stare zostaje pod starą nazwą
        const std::wstring name = _kind == Taskbar ? L"WattedBar5" : L"WattedStart";
        c.lpszClassName = name.c_str();
        RegisterClassW(&c);
        own = CreateWindowExW(0, c.lpszClassName, L"", 0, 0, 0, 0, 0, HWND_MESSAGE, nullptr, g_module, nullptr);
        if (!own) return;
        if (_kind == Taskbar) PostMessageW(own, MsgRules, 0, 0);    // zaraz po pierwszej liście elementów
        Lock l(_lock);
        _windows.push_back(own);
    }

    void Tell(UINT message)
    {
        std::vector<HWND> all;
        { Lock l(_lock); all = _windows; }
        for (HWND h : all) PostMessageW(h, message, 0, 0);
    }

    void Work()
    {
        Save(); // znak życia, zanim odpowie wątek okna
        HANDLE folder = FindFirstChangeNotificationW(_folder.c_str(), FALSE, FILE_NOTIFY_CHANGE_LAST_WRITE | FILE_NOTIFY_CHANGE_FILE_NAME);
        HANDLE wait[4] = { _changed, _report, folder };
        HANDLE owner = nullptr;         // trzyma go Watted, dopóki działa
        std::wstring ownerName;
        auto follow = [&]
        {
            const auto rules = Current();
            if (_kind != Taskbar || rules->owner == ownerName) return;
            if (owner) CloseHandle(owner);
            ownerName = rules->owner;
            owner = ownerName.empty() ? nullptr : OpenMutexW(SYNCHRONIZE, FALSE, ownerName.c_str());
            _alive = owner != nullptr;
        };
        follow();
        if (_kind == Taskbar) Tell(MsgRules);
        // opis układu i dziennik czekają, aż zmiany ucichną; nowe zasady idą do menu od razu
        ULONGLONG describe = 0, save = 0;
        // na pasku elementy przybywają z każdym otwartym oknem: do dziennika wystarczy kilka opisów po zmianie zasad
        int reports = 8;
        for (;;)
        {
            const ULONGLONG now = GetTickCount64();
            if (describe && now >= describe) { describe = 0; Tell(MsgDescribe); }
            if (save && now >= save) { save = 0; Save(); }
            // dopóki menu nie było otwarte, nie ma czego mierzyć - próba co kilka sekund
            if (!describe && !_measured) describe = now + 3000;
            DWORD left = INFINITE;
            for (ULONGLONG at : { describe, save }) if (at) left = std::min<DWORD>(left, at > now ? (DWORD)(at - now) : 0);
            DWORD count = folder == INVALID_HANDLE_VALUE ? 2 : 3;
            if (owner) wait[count++] = owner;
            DWORD what = WaitForMultipleObjects(count, wait, FALSE, left);
            const ULONGLONG then = GetTickCount64();
            if (what >= WAIT_ABANDONED_0 && what < WAIT_ABANDONED_0 + count) what = what - WAIT_ABANDONED_0 + WAIT_OBJECT_0;
            if (owner && what == WAIT_OBJECT_0 + count - 1)
            {
                // Watted się zamknęło
                ReleaseMutex(owner);
                CloseHandle(owner);
                owner = nullptr;
                ownerName.clear();
                _alive = false;
                Tell(MsgRules);
                save = then + 100;
                continue;
            }
            if (what == WAIT_OBJECT_0)
            {
                if (_kind == Taskbar && (reports == 0 || describe)) continue;
                reports--;
                describe = then + 500;
                if (!save) save = then + 1500;
            }
            else if (what == WAIT_OBJECT_0 + 1) save = then + 100;
            else if (what == WAIT_OBJECT_0 + 2)
            {
                Sleep(10);
                FindNextChangeNotification(folder);
                auto next = std::make_shared<Rules>();
                if (!ReadRules(_folder + File(), *next)) continue;
                {
                    Lock l(_lock);
                    if (next->id == _rules->id) continue;
                    _rules = next;
                }
                if (_kind == Taskbar && !next->library.empty() && _wcsicmp(next->library.c_str(), ModulePath(g_module).c_str()) != 0)
                {
                    // nowsza wersja Watted ma własną bibliotekę: ta oddaje pasek i milknie
                    _retired = true;
                    if (owner) CloseHandle(owner);
                    Tell(MsgRules);
                    Sleep(200);
                    (void)Tree()->UnadviseVisualTreeChange(this);
                    Save();
                    FindCloseChangeNotification(folder);
                    return;
                }
                follow();
                reports = 8;
                Tell(MsgRules);
            }
        }
    }

    // ------------------------------------------------------------------ dziennik

    // Położenie części menu; przy "#full" całe drzewo z układem.
    void Describe()
    {
        Recount();
        auto rules = Current();
        const DWORD me = GetCurrentThreadId();
        const std::wstring bars = _kind == Taskbar ? _bars.Report() : L"";
        struct Item { InstanceHandle handle; std::wstring label; int depth; bool block; };
        std::vector<Item> items;
        std::wstring text;
        {
            Lock l(_lock);
            for (const auto& c : rules->counts)
            {
                int count = 0;
                for (const auto& [handle, node] : _nodes) if (node.thread == me && Fits(c.path, node)) count++;
                text += L"count\t" + c.name + L"\t" + std::to_wstring(count) + L"\n";
            }
            for (const auto& [handle, node] : _nodes)
            {
                if (node.thread != me) continue;
                for (const auto& b : rules->blocks)
                    if (Fits(b.path, node)) { items.push_back({ handle, b.name, 0, true }); break; }
            }
            if (rules->full)
            {
                std::unordered_map<InstanceHandle, std::vector<InstanceHandle>> children;
                std::vector<InstanceHandle> roots;
                std::unordered_set<InstanceHandle> seen;
                for (InstanceHandle h : _order)
                {
                    auto n = _nodes.find(h);
                    if (n == _nodes.end() || n->second.thread != me || !seen.insert(h).second) continue;
                    if (n->second.parent && _nodes.count(n->second.parent)) children[n->second.parent].push_back(h);
                    else roots.push_back(h);
                }
                std::vector<std::pair<InstanceHandle, int>> stack;
                for (size_t i = roots.size(); i-- > 0;) stack.push_back({ roots[i], 0 });
                while (!stack.empty() && items.size() < 3000)
                {
                    auto [h, depth] = stack.back();
                    stack.pop_back();
                    const Node& n = _nodes[h];
                    items.push_back({ h, n.type + (depth == 0 ? L"" : Label(n.name)), depth, false });
                    auto& c = children[h];
                    for (size_t i = c.size(); i-- > 0;) stack.push_back({ c[i], depth + 1 });
                }
            }
        }
        bool measured = rules->blocks.empty() && !rules->full;
        for (const auto& it : items)
        {
            Ref<IInspectable> object;
            Ref<IUnknown> e, t;
            Ref<GeneralTransform> to;
            if (FAILED(Diag()->GetIInspectableFromHandle(it.handle, &object.p)) || !object || FAILED(object->QueryInterface(IidUIElement, (void**)&e.p))) continue;
            const Size2 size = UIElement::Size(e.p);
            Size2 at{};
            if (SUCCEEDED(UIElement::ToRoot(e.p, &t.p)) && t && SUCCEEDED(t->QueryInterface(IidGeneralTransform, (void**)&to.p))) (void)to->TransformPoint({}, &at);
            if (size.w > 0 && size.h > 0) measured = true;
            text += it.block ? L"block\t" + it.label : L"tree\t" + std::to_wstring(it.depth) + L"\t" + it.label;
            for (float v : { at.w, at.h, size.w, size.h }) text += L"\t" + std::to_wstring((int)(v + (v < 0 ? -0.5f : 0.5f)));
            text += UIElement::Visible(e.p) ? L"\t1" : L"\t0";
            if (!it.block) text += L"\t" + Layout(it.handle);
            text += L"\n";
        }
        {
            Lock l(_lock);
            _layout[me] = bars + text;
        }
        if (measured) _measured = true;
        SetEvent(_report);
    }

    // Wartości układu, które menu ustawiło samo (tylko przy "#full").
    std::wstring Layout(InstanceHandle handle)
    {
        static constexpr const wchar_t* names[] = { L"Grid.Row", L"Row", L"Grid.Column", L"Column", L"Grid.RowSpan", L"RowSpan", L"Margin", L"Padding", L"Width", L"Height", L"MinWidth", L"MaxWidth", L"MinHeight",
            L"MaxHeight", L"HorizontalAlignment", L"VerticalAlignment", L"Background", L"BorderBrush", L"BorderThickness", L"CornerRadius", L"Orientation", L"RowDefinitions", L"ColumnDefinitions", L"FontSize", L"RowSpacing",
            L"Spacing", L"MaximumRowsOrColumns", L"ItemWidth", L"ItemHeight", L"Text", L"RenderTransform", L"Opacity" };
        unsigned sources = 0, values = 0;
        PropertyChainSource* source = nullptr;
        PropertyChainValue* value = nullptr;
        std::wstring r;
        if (FAILED(Tree()->GetPropertyValuesChain(handle, &sources, &source, &values, &value))) return r;
        for (unsigned i = 0; i < values; i++)
        {
            PropertyChainValue& v = value[i];
            const auto name = View(v.PropertyName);
            const bool set = !v.Overridden && (unsigned)v.PropertyChainIndex < sources && source[v.PropertyChainIndex].Source > BaseValueSourceDefault;
            for (const wchar_t* n : names)
                if (set && name == n && !(name == L"Text")) { r += std::wstring(name) + L"=" + std::wstring(View(v.Value).substr(0, 60)) + L"; "; break; }
            for (BSTR s : { v.Type, v.DeclaringType, v.ValueType, v.ItemType, v.Value, v.PropertyName }) SysFreeString(s);
        }
        for (unsigned i = 0; i < sources; i++)
            for (BSTR s : { source[i].TargetType, source[i].Name, source[i].SrcInfo.FileName, source[i].SrcInfo.Hash }) SysFreeString(s);
        CoTaskMemFree(source);
        CoTaskMemFree(value);
        return r;
    }

    // Nazwa z układu menu. Pozycje w polecanych mają w tym miejscu ścieżkę programu - takich nazw dziennik nie zawiera.
    static std::wstring Label(const std::wstring& name)
    {
        if (name.empty() || name.size() > 60) return {};
        for (wchar_t c : name) if (!(c < 128 && (isalnum(c) || c == L'_'))) return {};
        return L"#" + name;
    }

    // Wewnątrz blokady. Same nazwy elementów układu - po nich dobierane są zasady dla kolejnych wydań Windows.
    void Dump(const Node& n)
    {
        int depth = 0;
        const Node* at = &n;
        while (depth < 60)
        {
            auto up = _nodes.find(at->parent);
            if (up == _nodes.end()) break;
            at = &up->second;
            depth++;
        }
        std::wstring line = std::to_wstring(depth) + L" " + n.type;
        if (depth > 0) line += Label(n.name);   // okno ma w miejscu nazwy swój tytuł
        _dump.push_back(std::move(line));
    }

    void Save()
    {
        auto rules = Current();
        std::wstring text = L"pid\t" + std::to_wstring(GetCurrentProcessId()) + L"\nlib\t5\nid\t" + rules->id;
        const std::wstring self = ModulePath(g_module);
        text += L"\nfile\t" + self.substr(self.find_last_of(L'\\') + 1);
        if (_kind == Taskbar) text += L"\nstate\t" + std::wstring(_retired ? L"retired" : _alive ? L"on" : L"off");
        wchar_t num[48];
        wsprintfW(num, L"\nadvise\t%08X", (unsigned)_advised);
        text += num;
        int applied = 0;
        std::wstring detail;
        {
            Lock l(_lock);
            for (const auto& r : rules->list)
            {
                applied += r.done;
                std::wstring what;
                for (size_t i = r.path.size(); i-- > 0;)
                {
                    what += r.path[i].type;
                    if (!r.path[i].name.empty() || r.path[i].unnamed) what += L"#" + r.path[i].name;
                    if (i > 0) what += r.path[i].above ? L" >> " : L" > ";
                }
                wsprintfW(num, L"\t%d/%d\t%08X", r.done, r.hits, (unsigned)r.last);
                detail += L"\nrule\t" + what + L"\t" + r.property.substr(r.property.find_last_of(L'.') + 1) + num;
            }
            text += L"\napplied\t" + std::to_wstring(applied) + L"\nrestored\t" + std::to_wstring(_restored) + L"\n";
            for (const auto& [thread, layout] : _layout) text += layout;
            text += detail.empty() ? L"" : detail.substr(1) + L"\n";
            for (const auto& d : _dump) text += d + L"\n";
        }
        wchar_t dir[MAX_PATH + 2];
        DWORD n = GetTempPathW(MAX_PATH + 1, dir);
        if (n == 0 || n > MAX_PATH) return;
        HANDLE f = CreateFileW((std::wstring(dir) + (_kind == Finder ? L"watted-search.log" : _kind == Taskbar ? L"watted-taskbar.log" : L"watted-start.log")).c_str(), GENERIC_WRITE, FILE_SHARE_READ, nullptr, CREATE_ALWAYS, 0, nullptr);
        if (f == INVALID_HANDLE_VALUE) return;
        const std::string raw = ToUtf8(text);
        DWORD put = 0;
        WriteFile(f, raw.data(), (DWORD)raw.size(), &put, nullptr);
        CloseHandle(f);
    }

    const wchar_t* File() const { return _kind == Finder ? L"search.txt" : _kind == Taskbar ? L"taskbar.txt" : L"rules.txt"; }

    std::atomic<ULONG> _refs{ 1 };
    std::wstring _folder;
    Kind _kind = Start;
    Bars _bars{ *this };
    std::atomic<bool> _alive{ false };      // Watted działa (tylko pasek zadań)
    std::atomic<bool> _retired{ false };    // pracę przejęła biblioteka z innej wersji Watted
    std::shared_ptr<Rules> _rules;
    IXamlDiagnostics* _diag = nullptr;
    IVisualTreeService2* _tree = nullptr;
    HANDLE _changed = nullptr, _report = nullptr, _worker = nullptr;
    std::atomic<HRESULT> _advised{ E_PENDING };
    std::atomic<bool> _measured{ false };
    std::atomic<int> _restored{ 0 };
    SRWLOCK _lock = SRWLOCK_INIT;
    std::unordered_map<InstanceHandle, Node> _nodes;
    std::vector<InstanceHandle> _order;
    std::unordered_map<InstanceHandle, Element> _elements;
    size_t _sweep = 2000;
    std::unordered_map<std::wstring, IUnknown*> _properties;
    std::unordered_map<std::wstring, IInspectable*> _values;
    std::unordered_map<DWORD, std::wstring> _layout;
    std::vector<HWND> _windows;
    std::vector<std::wstring> _dump;
    static thread_local bool _busy;
};

thread_local bool Menu::_busy = false;

HRESULT STDMETHODCALLTYPE Keeper::Invoke(IUnknown*, IUnknown*)
{
    g_menu->Restore(_element, _property);
    return S_OK;
}

HRESULT STDMETHODCALLTYPE Loaded::Invoke(IUnknown* sender, IUnknown*)
{
    if (sender) g_menu->Dress(_element, sender);
    return S_OK;
}

#include "bar.inl"

// ------------------------------------------------------------------ wejście

class Site final : public IObjectWithSite
{
public:
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** out) override
    {
        if (!out) return E_POINTER;
        if (iid == IID_IUnknown || iid == __uuidof(IObjectWithSite)) { *out = static_cast<IObjectWithSite*>(this); AddRef(); return S_OK; }
        *out = nullptr;
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return ++_refs; }
    ULONG STDMETHODCALLTYPE Release() override { ULONG n = --_refs; if (n == 0) delete this; return n; }
    HRESULT STDMETHODCALLTYPE SetSite(IUnknown* site) override
    {
        if (!site) return S_OK;
        if (!g_menu) g_menu = new Menu();
        return g_menu->Connect(site);
    }
    HRESULT STDMETHODCALLTYPE GetSite(REFIID, void** out) override { if (out) *out = nullptr; return E_NOTIMPL; }

private:
    std::atomic<ULONG> _refs{ 1 };
};

class Factory final : public IClassFactory
{
public:
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** out) override
    {
        if (!out) return E_POINTER;
        if (iid == IID_IUnknown || iid == IID_IClassFactory) { *out = static_cast<IClassFactory*>(this); AddRef(); return S_OK; }
        *out = nullptr;
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return ++_refs; }
    ULONG STDMETHODCALLTYPE Release() override { ULONG n = --_refs; if (n == 0) delete this; return n; }
    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* outer, REFIID iid, void** out) override
    {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (outer) return CLASS_E_NOAGGREGATION;
        auto* s = new Site();
        const HRESULT hr = s->QueryInterface(iid, out);
        s->Release();
        return hr;
    }
    HRESULT STDMETHODCALLTYPE LockServer(BOOL) override { return S_OK; }

private:
    std::atomic<ULONG> _refs{ 1 };
};

#pragma clang diagnostic ignored "-Wdll-attribute-on-redeclaration"
extern "C" __declspec(dllexport) HRESULT STDAPICALLTYPE DllGetClassObject(REFCLSID clsid, REFIID iid, void** out)
{
    if (!out) return E_POINTER;
    *out = nullptr;
    if (clsid != ClsidStart) return CLASS_E_CLASSNOTAVAILABLE;
    auto* f = new Factory();
    const HRESULT hr = f->QueryInterface(iid, out);
    f->Release();
    return hr;
}

extern "C" __declspec(dllexport) HRESULT STDAPICALLTYPE DllCanUnloadNow() { return S_FALSE; }

BOOL WINAPI DllMain(HINSTANCE self, DWORD reason, void*)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        g_module = self;
        DisableThreadLibraryCalls(self);
    }
    return TRUE;
}
