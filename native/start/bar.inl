// Praca na pasku zadań - deklaracje w bar.h, dostęp do elementów przez Menu.

// Zdarzenie z paska przekazane do Bars: przeliczony układ albo kursor nad obrazem. Trzyma je element, który je zgłasza.
class BarEvent final : public PropertyChanged
{
public:
    BarEvent(int kind, int picture) : _kind(kind), _picture(picture) {}
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** out) override
    {
        if (!out) return E_POINTER;
        if (iid == IID_IUnknown || iid == IidAgile || iid == IidLayoutHandler || iid == IidPointerHandler || iid == IidTappedHandler) { *out = this; AddRef(); return S_OK; }
        *out = nullptr;
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return ++_refs; }
    ULONG STDMETHODCALLTYPE Release() override { ULONG n = --_refs; if (n == 0) delete this; return n; }
    HRESULT STDMETHODCALLTYPE Invoke(IUnknown* sender, IUnknown* args) override
    {
        if (Bars* bars = Menu::OwnBars()) { if (_kind == 0) bars->Changed(); else bars->Touched(_kind, _picture, sender, args); }
        return S_OK;
    }
    static void On(IUnknown* element, int slot, int kind, int picture)
    {
        INT64 token = 0;
        auto* e = new BarEvent(kind, picture);
        (void)Call(element, slot, (IUnknown*)e, &token);
        e->Release();
    }

private:
    std::atomic<ULONG> _refs{ 1 };
    int _kind, _picture;
};

static constexpr const wchar_t *MarginName = L"Windows.UI.Xaml.FrameworkElement.Margin", *OpacityName = L"Windows.UI.Xaml.UIElement.Opacity",
    *VisibilityName = L"Windows.UI.Xaml.UIElement.Visibility", *VisibilityType = L"Windows.UI.Xaml.Visibility",
    *RadiusXName = L"Windows.UI.Xaml.Shapes.Rectangle.RadiusX", *RadiusYName = L"Windows.UI.Xaml.Shapes.Rectangle.RadiusY",
    *FillName = L"Windows.UI.Xaml.Shapes.Shape.Fill", *EdgeName = L"Windows.UI.Xaml.Shapes.Shape.Stroke", *EdgeSizeName = L"Windows.UI.Xaml.Shapes.Shape.StrokeThickness",
    *LeadType = L"Taskbar.AugmentedEntryPointButton";     // Widżety Windows: stoją z lewej strony paska, osobno od ikon

static IWeakReference* Life(IUnknown* element)
{
    Ref<IWeakReferenceSource> source;
    IWeakReference* life = nullptr;
    if (SUCCEEDED(element->QueryInterface(__uuidof(IWeakReferenceSource), (void**)&source.p))) (void)source->GetWeakReference(&life);
    return life;
}

static bool Alive(IWeakReference* life, REFIID iid, IUnknown** out)
{
    Ref<IInspectable> object;
    return life && SUCCEEDED(life->Resolve(__uuidof(IInspectable), &object.p)) && object && SUCCEEDED(object->QueryInterface(iid, (void**)out)) && *out;
}

// ------------------------------------------------------------------ elementy

void Bars::Added(InstanceHandle handle, InstanceHandle parent, const std::wstring& type, const std::wstring& name)
{
    // drugie podłączenie zgłasza te same elementy jeszcze raz
    if (type == L"Taskbar.TaskbarFrame" && std::none_of(_bars.begin(), _bars.end(), [&](const auto& b) { return b->frame == handle; }))
    {
        auto b = std::make_unique<Bar>();
        b->frame = handle;
        _bars.push_back(std::move(b));
        if (Ref<IUnknown> e; _menu.Get(handle, IidFrameworkElement, &e.p)) BarEvent::On(e.p, FrameworkElement::AddLayoutUpdated, 0, 0);
    }
    const bool ours = type.starts_with(L"Taskbar.") || type.starts_with(L"SystemTray.") || !name.empty();
    double dx = 0;
    for (auto& b : _bars)
    {
        if (ours) b->stale = true;
        // nowa ikona od razu na swoim miejscu, zanim Windows pierwszy raz ją narysuje; pozycja z zasobnikiem czeka na pomiar
        if (b->aimed && parent == b->row && type != L"Taskbar.TaskbarExtensionElement") dx = b->now[type == LeadType ? Lead : Icons];
    }
    // Windows używa przycisków ponownie - ten mógł zostać z przesunięciem z innego układu
    if (dx != 0 || _shifts.count(handle)) Move(handle, dx);
}

void Bars::Removed(InstanceHandle handle)
{
    for (size_t i = _bars.size(); i-- > 0;)
    {
        Bar& b = *_bars[i];
        if (b.frame == handle)
        {
            // cały pasek znika (np. odłączony monitor) - Windows zabiera go razem z naszymi obrazami
            for (auto& h : b.hung) Release(h, false);
            Release(b.plate, false);
            Release(b.stack, false);
            _bars.erase(_bars.begin() + i);
            continue;
        }
        for (InstanceHandle h : { b.grid, b.back, b.fill, b.stroke, b.row, b.tray, b.trayRow, b.host, b.control, b.bell, b.corner, b.apps, b.more, b.face, b.logo }) if (h == handle) b.stale = true;
        if (std::find(b.items.begin(), b.items.end(), handle) != b.items.end()) b.stale = true;
    }
}

// Części paska po nazwach. Nazwy i budowa: wydania 22621-26300.
void Bars::Scan(Bar& b)
{
    b.stale = false;
    const Parts was = b;
    static_cast<Parts&>(b) = {};
    b.items.clear();
    b.above = _menu.Chain(b.frame);
    std::vector<std::pair<InstanceHandle, std::vector<InstanceHandle>>> trays;
    std::vector<InstanceHandle> toggles;
    const DWORD me = GetCurrentThreadId();
    auto& nodes = _menu._nodes;
    auto up = [&](InstanceHandle h) { auto n = nodes.find(h); return n == nodes.end() ? (InstanceHandle)0 : n->second.parent; };
    auto under = [&](InstanceHandle h, InstanceHandle top) { for (int i = 0; i < 40 && h; i++, h = up(h)) if (h == top) return true; return false; };
    {
        Lock l(_menu._lock);
        for (const auto& [h, n] : nodes)
        {
            if (n.thread != me) continue;
            if (n.name == L"RootGrid" && n.parent == b.frame) b.grid = h;
            else if (n.name == L"TaskbarFrameRepeater" && under(h, b.frame)) b.row = h;
            else if (n.type == L"Taskbar.TaskbarBackground" && up(n.parent) == b.frame) b.back = h;
        }
        for (const auto& [h, n] : nodes)
        {
            if (n.thread != me) continue;
            if (b.back && n.name == L"BackgroundFill" && under(h, b.back)) b.fill = h;
            else if (b.back && n.name == L"BackgroundStroke" && under(h, b.back)) b.stroke = h;
            else if (n.type == L"SystemTray.SystemTrayFrame")
            {
                // w nowszych wydaniach pod ramką, w starszych obok niej - należy do paska, z którym ma najbliższego wspólnego rodzica
                std::vector<InstanceHandle> chain;
                for (InstanceHandle at = h; at && chain.size() < 40; at = up(at)) chain.push_back(at);
                trays.push_back({ h, std::move(chain) });
            }
            if (b.row && n.parent == b.row)
            {
                b.items.push_back(h);
                if (n.type == L"Taskbar.ExperienceToggleButton") toggles.push_back(h);
            }
        }
        size_t best = b.above.size();
        for (auto& [h, chain] : trays)
            for (size_t i = 0; i < best; i++)
                if (std::find(chain.begin(), chain.end(), b.above[i]) != chain.end()) { best = i; b.tray = h; }
        for (InstanceHandle h : b.items) if (b.tray && under(b.tray, h)) b.host = h;
        for (const auto& [h, n] : nodes) if (b.tray && n.thread == me && n.name == L"SystemTrayFrameGrid" && under(h, b.tray)) b.trayRow = h;
        for (const auto& [h, n] : nodes)
        {
            if (!b.trayRow || n.parent != b.trayRow) continue;
            if (n.name == L"ControlCenterButton") b.control = h;
            else if (n.name == L"NotificationCenterButton") b.bell = h;
            else if (n.name == L"ShowDesktopStack") b.corner = h;
            else if (n.name == L"NotificationAreaIcons") b.apps = h;
            else if (n.name == L"NotifyIconStack") b.more = h;
        }
    }
    InstanceHandle start = toggles.size() == 1 ? toggles[0] : 0;
    if (!start) for (InstanceHandle h : toggles) if (_menu.AutomationId(h) == L"StartButton") start = h;
    if (start)
    {
        Lock l(_menu._lock);
        for (const auto& [h, n] : nodes)
        {
            if (n.thread != me || (n.name != L"BackgroundElement" && n.name != L"Icon") || !under(h, start)) continue;
            (n.name == L"Icon" ? b.logo : b.face) = h;
        }
    }
    if (was != static_cast<const Parts&>(b)) b.dirty = true;
}

Size2 Bars::Size(InstanceHandle handle)
{
    Ref<IUnknown> e;
    return _menu.Get(handle, IidUIElement, &e.p) ? UIElement::Size(e.p) : Size2{};
}

// Miejsce w rodzicu według układu, bez trwających animacji.
double Bars::Offset(InstanceHandle handle)
{
    struct { float x, y, z; } at{};
    Ref<IUnknown> e;
    if (_menu.Get(handle, IidUIElement10, &e.p)) (void)Call(e.p, 6, &at);
    return at.x;
}

double Bars::X(InstanceHandle handle)
{
    double x = 0;
    for (InstanceHandle h : _menu.Chain(handle)) x += Offset(h);
    return x;
}

// ------------------------------------------------------------------ układ

// Gdzie co ma stać. true: cele się zmieniły.
bool Bars::Aim(Bar& b)
{
    if (b.stale) Scan(b);
    if (!b.row) return false;
    const bool shaped = Shaped(b), side = Uses(PictureWidget) && _look.widget != BarLook::AtTray && b.primary();
    if (!shaped && !side && !_look.drift && !b.aimed) return false;

    const double height = Size(b.frame).h;
    double width = 0;
    for (InstanceHandle h : b.above) { const Size2 s = Size(h); if (s.h <= height * 2 + 1) width = std::max<double>(width, s.w); }
    if (width < 200 || height < 20 || height > width) return false;     // pasek pionowy albo jeszcze pusty
    b.width = width;
    if (std::fabs(b.height - height) > 0.4) { b.height = height; b.dirty = true; }     // rogi zależą od wysokości

    double iconL = 1e9, iconR = -1e9, leadL = 1e9, leadR = -1e9;
    const double row = X(b.row);
    for (InstanceHandle h : b.items)
    {
        if (h == b.host) continue;
        Ref<IUnknown> e;
        if (!_menu.Get(h, IidUIElement, &e.p) || !UIElement::Visible(e.p)) continue;
        const double w = UIElement::Size(e.p).w, at = row + Offset(h) - Laid(h);
        if (w <= 0 || at < -width / 2 || at > 2 * width) continue;      // przyciski odłożone na zapas leżą daleko poza paskiem
        const bool lead = _menu.TypeOf(h) == LeadType;
        (lead ? leadL : iconL) = std::min(lead ? leadL : iconL, at);
        (lead ? leadR : iconR) = std::max(lead ? leadR : iconR, at + w);
    }
    if (iconR <= iconL) return false;
    double trayL = width, trayW = 0;
    if (b.tray && _look.tray != BarLook::TrayGone)
    {
        trayW = Size(b.tray).w;
        trayL = X(b.tray) - Laid(b.host ? b.host : b.tray);
    }

    // Miejsce w połowie piksela Windows zaokrągla raz w górę, raz w dół, zależnie od samego przesunięcia. Bez tego Watted poprawiałby
    // ten piksel w kółko, a zegar i ikony drgałyby na boki.
    const double read[] = { iconL, iconR, leadL, leadR, trayL, trayW, width };
    for (int i = 0; i < 7; i++) if (std::fabs(read[i] - b.measured[i]) * _scale > 1.3) b.measured[i] = read[i];
    iconL = b.measured[0], iconR = b.measured[1], leadL = b.measured[2], leadR = b.measured[3], trayL = b.measured[4], trayW = b.measured[5], width = b.measured[6];

    // na pełnym pasku odstępy maleją, żeby zasobnik nie wszedł na ikony
    auto room = [&](double free, double want) { return want <= 0 ? 1.0 : std::clamp(free / want, 0.0, 1.0); };
    const double m = shaped ? _look.margin : 0, wide = side ? Wide(PictureWidget) : 0;
    double to[Count]{};
    if (!shaped)
    {
        if (side) to[Side] = _look.widget == BarLook::AtEdge ? Gap : iconR + Gap;
    }
    else if (_look.kind == BarLook::Dock)
    {
        // jeden prostokąt: ikony, po prawej zasobnik z zegarem; całość na środku ekranu
        const double lead = leadR > leadL ? leadR - leadL : 0, icons = iconR - iconL, more = wide > 0 ? wide + Gap : 0;
        const double content = lead + icons + more + trayW, tight = room(width - content, 2 * (m + Pad) + Gap), pad = Pad * tight, gap = trayW > 0 ? Gap * tight : 0;
        const double total = std::min(width, content + gap + 2 * pad), l = Round((width - total) / 2);
        to[Left] = l;
        to[Right] = width - l - total;
        to[Lead] = lead > 0 ? l + pad - leadL : 0;
        to[Icons] = l + pad + lead - iconL;
        to[Side] = l + pad + lead + icons + Gap;
        to[Tray] = l + total - pad - trayW - trayL;
    }
    else
    {
        const double lead = leadR > leadL ? leadR - leadL : 0, more = wide > 0 && _look.widget == BarLook::AtIcons ? wide + Gap : 0;
        const bool pill = _look.kind == BarLook::Pill, first = lead > 0 && leadL < iconL;
        // Widżety Windows: na wyspie razem z ikonami, inaczej na swoim miejscu z lewej albo przy zasobniku
        double& icons = to[Icons];
        to[Tray] = trayW > 0 ? std::min(0.0, width - m - Pad - (trayL + trayW)) : 0;
        if (pill) icons = std::max(m + Pad, iconL - lead / 2) + lead - iconL;
        else
        {
            to[Lead] = first ? std::max(0.0, m + Pad - leadL) : lead > 0 ? to[Tray] : 0;
            icons = std::max({ 0.0, m + Pad - iconL, first ? leadR + to[Lead] - iconL : 0.0 });
        }
        const double tight = room((lead > 0 && !first && !pill ? leadL : trayL) - iconR, icons - to[Tray]);
        if (icons > 0) icons *= tight;
        if (!pill) to[Lead] *= tight;
        to[Tray] *= tight;
        if (pill)
        {
            if (lead > 0) to[Lead] = iconL + icons - lead - leadL;
            to[Left] = std::max(0.0, iconL + icons - lead - Pad);
            to[Right] = std::max(0.0, width - (iconR + icons + more + Pad));
            to[Plate] = trayL + to[Tray] - Pad;
            to[PlateEnd] = m;
        }
        else to[Left] = to[Right] = m;
        to[Side] = _look.widget == BarLook::AtEdge ? m + Pad : iconR + icons + Gap;
    }
    if (const double d = Drift(); d != 0)
    {
        for (int i : { Icons, Lead, Tray, Side, Plate }) to[i] += d;
        to[PlateEnd] = std::max(0.0, to[PlateEnd] - d);
        if (shaped) { to[Left] = std::max(0.0, to[Left] + d); to[Right] = std::max(0.0, to[Right] - d); }
    }
    if (trayW <= 0) to[Tray] = b.to[Tray];      // schowany zasobnik nie ma po co jechać
    for (double& v : to) v = Round(v);
    bool same = b.aimed;
    for (int i = 0; i < Count; i++) same &= std::fabs(to[i] - b.to[i]) < 0.4;
    if (same) return false;
    std::copy(to, to + Count, b.to);
    b.aimed = true;
    return true;
}

void Bars::Ask()
{
    if (_asked) return;
    _asked = true;
    Menu::Post(Menu::MsgPlace, 0);
}

// Windows przeliczył układ paska (nowa ikona, dłuższa godzina). Tu tylko cele - zmiany idą osobną wiadomością, poza przeliczaniem.
void Bars::Changed()
{
    for (auto& [h, s] : _shifts) s.laid = s.dx;
    if (_asked || Off()) return;
    // gdyby zmiany nakręcały się nawzajem, pasek dostaje spokój na chwilę
    const ULONGLONG now = GetTickCount64();
    if (now < _calm) return;
    bool any = false;
    for (auto& b : _bars) { const bool aimed = Aim(*b); any |= aimed || b->dirty; }
    if (!any) return;
    if (now - _since > 1000) { _since = now; _passes = 0; }
    if (++_passes > 60)
    {
        _calm = now + 3000;
        _tired++;
        SetTimer(Menu::OwnWindow(), Menu::TimerRest, 3100, nullptr);
        SetEvent(_menu._changed);
        return;
    }
    Ask();
}

void Bars::Place()
{
    _asked = false;
    if (Off()) return;
    if (HWND bar = FindWindowW(L"Shell_TrayWnd", nullptr)) if (const UINT dpi = GetDpiForWindow(bar)) _scale = dpi / 96.0;
    bool moving = false;
    for (auto& b : _bars)
    {
        if (b->stale) Scan(*b);
        if (b->dirty)
        {
            b->dirty = false;
            Hang(*b);
            Dress(*b);
        }
        (void)Aim(*b);
        if (b->primary()) Tell(*b);
        if (!b->aimed) continue;
        // dopiero wstawiony widżet nie przejeżdża przez ikony ze swojego poprzedniego miejsca
        if (std::exchange(b->landed, false)) b->now[Side] = b->from[Side] = b->to[Side];
        bool there = true;
        for (int i = 0; i < Count; i++) there &= std::fabs(b->now[i] - b->to[i]) < 0.01;
        if (there || b->fresh)
        {
            b->fresh = false;
            std::copy(b->to, b->to + Count, b->now);
            b->moving = false;
            Lay(*b);
            continue;
        }
        std::copy(b->now, b->now + Count, b->from);
        b->began = GetTickCount64();
        b->moving = moving = true;
    }
    if (moving && !_ticking) { _ticking = true; SetTimer(Menu::OwnWindow(), Menu::TimerStep, 10, nullptr); }
}

// Panele otwierane z paska mają stać nad zasobnikiem, a w doku nie jest on w rogu ekranu.
void Bars::Tell(const Bar& b)
{
    HWND bar = FindWindowW(L"Shell_TrayWnd", nullptr);
    if (!_window || !bar || !b.aimed) return;
    const bool plate = _look.kind == BarLook::Pill && _look.tray != BarLook::TrayGone;
    POINT corner{};
    ClientToScreen(bar, &corner);
    auto x = [&](double v) { return corner.x + (int)std::lround(v * _scale); };
    const UINT64 spot = Pack(x(b.to[plate ? Plate : Left]), corner.y, x(b.width - b.to[plate ? PlateEnd : Right]), corner.y + (int)std::lround(b.height * _scale));
    if (spot == _told) return;
    _told = spot;
    PostMessageW(_window, MsgPointer, (WPARAM)PointerBar, (LPARAM)spot);
}

void Bars::Step()
{
    bool moving = false;
    const ULONGLONG now = GetTickCount64();
    for (auto& b : _bars)
    {
        if (!b->moving) continue;
        const double t = std::min(1.0, (now - b->began) / (double)Motion), e = 1 - (1 - t) * (1 - t) * (1 - t);
        for (int i = 0; i < Count; i++) b->now[i] = t >= 1 ? b->to[i] : Round(b->from[i] + (b->to[i] - b->from[i]) * e);
        b->moving = t < 1;
        moving |= b->moving;
        Lay(*b);
    }
    if (!moving) { KillTimer(Menu::OwnWindow(), Menu::TimerStep); _ticking = false; }
}

void Bars::Lay(Bar& b)
{
    for (InstanceHandle h : b.items) if (h != b.host) Move(h, b.now[_menu.TypeOf(h) == LeadType ? Lead : Icons]);
    if (const InstanceHandle mover = b.host ? b.host : b.tray) Move(mover, b.now[Tray]);
    const double m = _look.margin;
    if (b.back && Shaped(b))
    {
        Keep(b.back, MarginName, nullptr, L"");
        if (Ref<IInspectable> e; _menu.Object(b.back, &e.p)) Edges(e.p, b.now[Left], m, b.now[Right], m);
    }
    if (b.plate.image) Edges(b.plate.image, b.now[Plate], m, b.now[PlateEnd], m);
    if (b.hung[PictureWidget].image && b.hung[PictureWidget].spot == b.grid) Edges(b.hung[PictureWidget].image, b.now[Side], 0, 0, 0);
}

void Bars::Move(InstanceHandle handle, double dx)
{
    auto known = _shifts.find(handle);
    Ref<IUnknown> e;
    if (known != _shifts.end() && !Alive(known->second.life, IidFrameworkElement, &e.p))
    {
        // inny element pod starym adresem
        if (known->second.life) known->second.life->Release();
        _shifts.erase(known);
        known = _shifts.end();
    }
    if (dx == 0 && known == _shifts.end()) return;
    if (!e && !_menu.Get(handle, IidFrameworkElement, &e.p)) return;
    IUnknown* dp = _menu.Property(MarginName);
    Ref<IUnknown> target;
    Thick m{};
    if (!dp || FAILED(e->QueryInterface(IidDependencyObject, (void**)&target.p)) || FAILED(Call(e.p, FrameworkElement::GetMargin, &m))) return;
    if (known == _shifts.end())
    {
        Shift s;
        s.life = Life(e.p);
        s.base = m;
        Ref<IInspectable> local;
        s.local = SUCCEEDED(((DependencyObject*)target.p)->ReadLocalValue(dp, &local.p)) && local && !Menu::Unset(local.p);
        known = _shifts.emplace(handle, s).first;
    }
    Shift& s = known->second;
    // Windows sam zmienił margines: to teraz jego wartość
    if (std::fabs(m.l - s.base.l - s.dx) > 0.01 || std::fabs(m.r - s.base.r + s.dx) > 0.01) { s.base = m; s.dx = 0; s.local = true; }
    if (dx == s.dx) return;
    s.dx = dx;
    Menu::Busy busy;
    if (dx == 0 && !s.local) (void)((DependencyObject*)target.p)->ClearValue(dp);
    else (void)Call(e.p, FrameworkElement::PutMargin, Thick{ s.base.l + dx, s.base.t, s.base.r - dx, s.base.b });
}

void Bars::Edges(IInspectable* element, double l, double t, double r, double b)
{
    Ref<IUnknown> e;
    if (FAILED(element->QueryInterface(IidFrameworkElement, (void**)&e.p))) return;
    Menu::Busy busy;
    (void)Call(e.p, FrameworkElement::PutMargin, Thick{ l, t, r, b });
}

// ------------------------------------------------------------------ wygląd

// Właściwość ustawiona przez Watted; wartość Windows wraca przez Return. Bez typu: tylko zapamiętanie wartości Windows.
void Bars::Keep(InstanceHandle handle, const wchar_t* property, const wchar_t* type, const std::wstring& value)
{
    if (!handle) return;
    Kept* k = nullptr;
    for (size_t i = _kept.size(); i-- > 0;)
    {
        if (_kept[i].handle != handle || _kept[i].property != property) continue;
        Ref<IUnknown> e;
        if (Alive(_kept[i].life, IID_IUnknown, &e.p)) { k = &_kept[i]; break; }
        if (_kept[i].life) _kept[i].life->Release();
        if (_kept[i].before) _kept[i].before->Release();
        _kept.erase(_kept.begin() + i);
    }
    if (k && k->value == value) return;
    Ref<IUnknown> e;
    IUnknown* dp = _menu.Property(property);
    if (!dp || !_menu.Get(handle, IidDependencyObject, &e.p)) return;
    auto* target = (DependencyObject*)e.p;
    if (!k)
    {
        Kept add{ Life(e.p), handle, property, value, nullptr };
        (void)target->ReadLocalValue(dp, &add.before);
        if (add.before && Menu::Unset(add.before)) { add.before->Release(); add.before = nullptr; }
        _kept.push_back(std::move(add));
        k = &_kept.back();
    }
    k->value = value;
    if (!type) return;
    Menu::Busy busy;
    (void)_menu.Put(target, property, type, value);
}

void Bars::Return(InstanceHandle handle, const wchar_t* property)
{
    std::erase_if(_kept, [&](Kept& k)
    {
        if (k.handle != handle || (property && k.property != property)) return false;
        Ref<IUnknown> e;
        IUnknown* dp = _menu.Property(k.property);
        if (dp && Alive(k.life, IidDependencyObject, &e.p))
        {
            Menu::Busy busy;
            auto* target = (DependencyObject*)e.p;
            if (k.before) (void)target->SetValue(dp, k.before); else (void)target->ClearValue(dp);
        }
        if (k.before) k.before->Release();
        if (k.life) k.life->Release();
        return true;
    });
}

// Element bez szerokości: dla paska dalej istnieje, ale nic nie zajmuje. Ukrycie całych części potrafi zamknąć Eksploratora.
void Bars::Narrow(InstanceHandle handle, bool on)
{
    for (const wchar_t* name : { L"Windows.UI.Xaml.FrameworkElement.MaxWidth", L"Windows.UI.Xaml.FrameworkElement.MinWidth", OpacityName })
        if (on) Keep(handle, name, L"Double", L"0"); else Return(handle, name);
}

void Bars::Dress(Bar& b)
{
    const bool shaped = Shaped(b), own = b.hung[PictureTray].image != nullptr;
    // zegar i ikony systemu Windows ustępują dopiero, gdy na ich miejscu stoi obraz
    Narrow(b.control, own);
    Narrow(b.bell, own);
    for (InstanceHandle h : { b.apps, b.more }) if (h) Narrow(h, b.primary() && _look.tray == BarLook::TraySystem);
    if (b.tray) Narrow(b.tray, (shaped || b.primary()) && _look.tray == BarLook::TrayGone);
    if (!shaped)
    {
        for (InstanceHandle h : { b.fill, b.stroke, b.back, b.corner }) if (h) Return(h);
        Under(b, false);
        return;
    }
    const std::wstring radius = std::to_wstring((int)std::min(_look.radius, std::max(0.0, (Size(b.frame).h - 2 * _look.margin) / 2)));
    Keep(b.fill, RadiusXName, L"Double", radius);
    Keep(b.fill, RadiusYName, L"Double", radius);
    Keep(b.stroke, VisibilityName, VisibilityType, L"Collapsed");
    if (!_look.edge.empty())
    {
        Keep(b.fill, EdgeName, L"Windows.UI.Xaml.Media.SolidColorBrush", _look.edge);
        Keep(b.fill, EdgeSizeName, L"Double", L"1");
    }
    else for (const wchar_t* name : { EdgeName, EdgeSizeName }) Return(b.fill, name);
    // "Pokaż pulpit" to pasek przy krawędzi ekranu - w doku nie ma tej krawędzi
    if (_look.kind == BarLook::Dock) Keep(b.corner, VisibilityName, VisibilityType, L"Collapsed"); else if (b.corner) Return(b.corner);
    Under(b, _look.kind == BarLook::Pill && _look.tray != BarLook::TrayGone && b.tray);
}

// Drugie tło, pod zasobnikiem: takie samo jak pod ikonami.
void Bars::Under(Bar& b, bool wanted)
{
    if (b.plate.image && (!wanted || b.plate.spot != b.grid)) Release(b.plate, true);
    if (!wanted) return;
    if (!b.plate.image)
    {
        Ref<IInspectable> grid, plate;
        Ref<IUnknown> list, made, back;
        UINT32 at = 0;
        boolean found = FALSE;
        if (!_menu.Object(b.grid, &grid.p) || !Menu::Children(grid.p, &list.p) || !_menu.New(L"Windows.UI.Xaml.Shapes.Rectangle", &plate.p)
            || FAILED(plate->QueryInterface(IidUIElement, (void**)&made.p))) return;
        if (_menu.Get(b.back, IidUIElement, &back.p)) (void)Call(list.p, 9, back.p, &at, &found);
        Menu::Busy busy;
        (void)Call(made.p, UIElement::PutHitTest, (boolean)FALSE);
        _menu.SameCell(b.back, plate.p);
        if (FAILED(Call(list.p, 11, found ? at + 1 : 0u, made.p))) return;     // zaraz nad tłem paska, pod ikonami
        b.plate = { std::exchange(plate.p, nullptr), std::exchange(grid.p, nullptr), b.grid };
    }
    Ref<IUnknown> from, target;
    if (!_menu.Get(b.fill, IidDependencyObject, &from.p) || FAILED(b.plate.image->QueryInterface(IidDependencyObject, (void**)&target.p))) return;
    Menu::Busy busy;
    for (const wchar_t* name : { FillName, EdgeName, EdgeSizeName, RadiusXName, RadiusYName })
    {
        Ref<IInspectable> value;
        if (IUnknown* dp = _menu.Property(name)) if (SUCCEEDED(((DependencyObject*)from.p)->GetValue(dp, &value.p))) (void)((DependencyObject*)target.p)->SetValue(dp, value.p);
    }
}

// ------------------------------------------------------------------ obrazy

bool Bars::Open()
{
    if (!_view)
    {
        if (_shareName.empty()) return false;
        if (!_share) _share = OpenFileMappingW(FILE_MAP_READ, FALSE, _shareName.c_str());
        if (_share) _view = (const BYTE*)MapViewOfFile(_share, FILE_MAP_READ, 0, 0, 0);
    }
    return _view && ((const ShareHead*)_view)->magic == ShareHead::Magic;
}

double Bars::Drift() { return _look.drift && Open() ? std::clamp<double>(((const ShareHead*)_view)->drift, -8, 8) : 0; }

bool Bars::Load(int picture)
{
    if (!Open()) return false;
    const auto* head = (const ShareHead*)_view;
    Drawn& d = _drawn[picture];
    for (int tries = 0; tries < 20; tries++)
    {
        const auto& item = head->item[picture];
        const LONG turn = item.turn;
        const int w = item.width, h = item.height, dpi = item.dpi;
        if (turn == 0) return false;
        if (turn & 1) { Sleep(1); continue; }
        if (d.bitmap && d.turn == turn) return true;
        if (w <= 0 || h <= 0 || w > 8192 || h > 1024 || dpi < 48 || (size_t)w * h * 4 > ShareHead::Room) return false;

        Ref<IUnknown> bitmap;
        if (d.bitmap && d.width == w && d.height == h) { bitmap.p = d.bitmap; bitmap.p->AddRef(); }
        else if (!Menu::Bitmap(w, h, &bitmap.p)) return false;
        Ref<IUnknown> buffer, access;
        BYTE* to = nullptr;
        if (FAILED(Call(bitmap.p, 6, &buffer.p)) || !buffer || FAILED(buffer->QueryInterface(IidBufferByteAccess, (void**)&access.p)) || FAILED(Call(access.p, 3, &to)) || !to) return false;
        memcpy(to, _view + ShareHead::Start + (size_t)picture * ShareHead::Room, (size_t)w * h * 4);
        MemoryBarrier();
        if (item.turn != turn) continue;    // Watted zaczął rysować następny
        (void)Call(bitmap.p, 7);
        if (d.bitmap != bitmap.p)
        {
            if (d.bitmap) d.bitmap->Release();
            d.bitmap = bitmap.p;
            bitmap.p = nullptr;
        }
        d.width = w;
        d.height = h;
        d.dpi = dpi;
        d.turn = turn;
        return true;
    }
    return d.bitmap != nullptr;
}

void Bars::Fit(IInspectable* image, int picture)
{
    const Drawn& d = _drawn[picture];
    Ref<IUnknown> element, view, source;
    if (!d.bitmap || FAILED(image->QueryInterface(IidFrameworkElement, (void**)&element.p)) || FAILED(image->QueryInterface(IidImage, (void**)&view.p))
        || FAILED(d.bitmap->QueryInterface(IidImageSource, (void**)&source.p))) return;
    Menu::Busy busy;
    (void)Call(element.p, FrameworkElement::PutWidth, d.width * 96.0 / d.dpi);
    (void)Call(element.p, FrameworkElement::PutHeight, d.height * 96.0 / d.dpi);
    (void)Call(view.p, 7, source.p);
}

IInspectable* Bars::Draw(int picture)
{
    IInspectable* image = nullptr;
    if (!Load(picture) || !_menu.New(L"Windows.UI.Xaml.Controls.Image", &image)) return nullptr;
    Ref<IUnknown> element, view, ui;
    if (FAILED(image->QueryInterface(IidFrameworkElement, (void**)&element.p)) || FAILED(image->QueryInterface(IidImage, (void**)&view.p)) || FAILED(image->QueryInterface(IidUIElement, (void**)&ui.p)))
    {
        image->Release();
        return nullptr;
    }
    (void)Call(view.p, 9, (INT32)1);                                    // Stretch.Fill
    (void)Call(element.p, FrameworkElement::PutVertical, (INT32)1);     // na środku
    if (picture == PictureStart) (void)Call(ui.p, UIElement::PutHitTest, (boolean)FALSE);
    else
    {
        if (picture == PictureWidget && _look.widget != BarLook::AtTray) (void)Call(element.p, FrameworkElement::PutHorizontal, (INT32)0);
        const std::pair<int, int> events[] = { { UIElement::PointerMoved, PointerMove }, { UIElement::PointerExited, PointerLeave }, { UIElement::PointerCanceled, PointerLeave },
            { UIElement::PointerPressed, PointerDown }, { UIElement::PointerReleased, PointerUp }, { UIElement::PointerWheel, PointerWheel }, { UIElement::RightTapped, PointerMenu } };
        for (auto [slot, kind] : events) BarEvent::On(ui.p, slot, kind, picture);
    }
    Fit(image, picture);
    return image;
}

// W starszych wydaniach zasobnik to siatka z kolumnami: obrazy stoją razem na miejscu ikon systemu.
IInspectable* Bars::Stack(Bar& b)
{
    if (b.stack.image && b.stack.spot != b.trayRow) Release(b.stack, true);
    if (b.stack.image) return b.stack.image;
    Ref<IUnknown> panel, list, element;
    Ref<IInspectable> host, stack;
    if (!_menu.Object(b.trayRow, &host.p) || !Menu::Children(host.p, &list.p) || !_menu.New(L"Windows.UI.Xaml.Controls.StackPanel", &stack.p)
        || FAILED(stack->QueryInterface(IidStackPanel, (void**)&panel.p)) || FAILED(stack->QueryInterface(IidUIElement, (void**)&element.p))) return nullptr;
    Menu::Busy busy;
    (void)Call(panel.p, 9, (INT32)1);     // poziomo
    _menu.SameCell(b.control, stack.p);
    if (FAILED(Call(list.p, 13, element.p))) return nullptr;
    b.stack = { std::exchange(stack.p, nullptr), std::exchange(host.p, nullptr), b.trayRow };
    return b.stack.image;
}

bool Bars::Insert(Bar& b, int p, IInspectable* host, IInspectable* image)
{
    Ref<IUnknown> element, border, list;
    if (FAILED(image->QueryInterface(IidUIElement, (void**)&element.p))) return false;
    Menu::Busy busy;
    if (p == PictureStart)
    {
        Ref<IUnknown> child;
        return SUCCEEDED(host->QueryInterface(IidBorder, (void**)&border.p)) && SUCCEEDED(Call(border.p, 16, &child.p)) && !child && SUCCEEDED(Call(border.p, 17, element.p));
    }
    if (!Menu::Children(host, &list.p)) return false;
    if (b.hung[p].spot == b.grid) return SUCCEEDED(Call(list.p, 13, element.p));
    // od lewej: widżet, dodatki, ikony aplikacji, a na miejscu ikon systemu i zegara Windows - nasze
    UINT32 at = p == PictureExtra && b.hung[PictureWidget].image && b.hung[PictureWidget].spot == b.trayRow ? 1 : 0;
    if (p == PictureTray)
    {
        if (b.stack.image) return SUCCEEDED(Call(list.p, 13, element.p));
        Ref<IUnknown> control;
        boolean found = FALSE;
        if (_menu.Get(b.control, IidUIElement, &control.p)) (void)Call(list.p, 9, control.p, &at, &found);
        if (!found) return false;
    }
    return SUCCEEDED(Call(list.p, 11, at, element.p));
}

void Bars::Hang(Bar& b)
{
    const bool grid = _menu.TypeOf(b.trayRow) == L"Windows.UI.Xaml.Controls.Grid";
    for (int p = 0; p < Pictures; p++)
    {
        auto& hung = b.hung[p];
        const InstanceHandle spot = !Uses(p) ? 0 : p == PictureStart ? b.face : !b.primary() ? 0 : p == PictureWidget && _look.widget != BarLook::AtTray ? b.grid : b.trayRow;
        if (hung.image && hung.spot != spot) Unhang(b, p);
        if (!spot || hung.image) continue;
        Ref<IInspectable> host;
        if (spot == b.trayRow && grid) { host.p = Stack(b); if (host.p) host.p->AddRef(); }
        else (void)_menu.Object(spot, &host.p);
        IInspectable* image = host ? Draw(p) : nullptr;
        if (!image) continue;
        hung.spot = spot;
        if (!Insert(b, p, host.p, image)) { image->Release(); hung.spot = 0; continue; }
        hung.image = image;
        hung.parent = host.p;
        host.p = nullptr;
        if (p == PictureStart) Keep(b.logo, OpacityName, L"Double", L"0");
        if (p == PictureWidget) b.landed = true;
    }
}

void Bars::Unhang(Bar& b, int p)
{
    auto& hung = b.hung[p];
    if (!hung.image) return;
    Ref<IUnknown> border;
    if (p == PictureStart)
    {
        Menu::Busy busy;
        if (SUCCEEDED(hung.parent->QueryInterface(IidBorder, (void**)&border.p))) (void)Call(border.p, 17, (IUnknown*)nullptr);
        if (b.logo) Return(b.logo, OpacityName);
    }
    Release(hung, !border);
}

void Bars::Release(Bar::Hung& h, bool takeOut)
{
    if (!h.image) return;
    if (takeOut) Menu::TakeOut(h.parent, h.image);
    h.image->Release();
    h.parent->Release();
    h = {};
}

// Nowy obraz w miejsce tego, który już stoi na paskach. true: ma inną szerokość.
bool Bars::Renew(int picture)
{
    const double was = Wide(picture);
    const IUnknown* bitmap = _drawn[picture].bitmap;
    if (!Load(picture)) return false;
    const bool wider = was != Wide(picture);
    if (wider || bitmap != _drawn[picture].bitmap) for (auto& b : _bars) if (b->hung[picture].image) Fit(b->hung[picture].image, picture);
    return wider;
}

void Bars::Redraw(int picture)
{
    if (picture == Pictures && _look.drift) Ask();
    if (picture < 0 || picture >= Pictures || !Uses(picture)) return;
    bool ask = Renew(picture);
    if (!_drawn[picture].bitmap) return;
    for (auto& b : _bars) if (!b->hung[picture].image && (picture == PictureStart || b->primary())) ask = b->dirty = true;
    if (ask) Ask();
}

// ------------------------------------------------------------------ włączanie i wyłączanie

void Bars::Clear(Bar& b)
{
    for (int p = 0; p < Pictures; p++) Unhang(b, p);
    Release(b.plate, true);
    Release(b.stack, true);
}

void Bars::Use(const BarLook& look, HWND window, const std::wstring& share)
{
    const bool moved = look.widget != _look.widget;
    _look = look;
    _window = window;
    _calm = 0;
    _told = 0;
    if (share != _shareName)
    {
        // inne uruchomienie Watted: obrazy od nowa, z jego pamięci
        if (_view) UnmapViewOfFile(_view);
        if (_share) CloseHandle(_share);
        _view = nullptr;
        _share = nullptr;
        _shareName = share;
        for (auto& d : _drawn) d.turn = 0;
    }
    if (Off())
    {
        // wszystko jak w Windows, bez animacji: Watted właśnie się zamyka albo opcje zostały wyłączone
        KillTimer(Menu::OwnWindow(), Menu::TimerStep);
        _ticking = false;
        for (auto& b : _bars)
        {
            Clear(*b);
            b->moving = b->aimed = false;
            b->fresh = b->dirty = true;
            std::fill(b->now, b->now + Count, 0.0);
            std::fill(b->to, b->to + Count, 0.0);
        }
        Forget();
        return;
    }
    for (int p = 0; p < Pictures; p++) if (Uses(p)) (void)Renew(p);
    for (auto& b : _bars)
    {
        if (moved) Unhang(*b, PictureWidget);      // inne miejsce to inny rodzic i wyrównanie
        b->dirty = true;
    }
    Place();
}

void Bars::Forget()
{
    std::vector<InstanceHandle> all;
    for (auto& [h, s] : _shifts) all.push_back(h);
    for (InstanceHandle h : all) Move(h, 0);
    for (auto& [h, s] : _shifts) if (s.life) s.life->Release();
    _shifts.clear();
    while (!_kept.empty()) Return(_kept.back().handle);
    for (auto& d : _drawn) { if (d.bitmap) d.bitmap->Release(); d = {}; }
}

// ------------------------------------------------------------------ kursor

void Bars::Touched(int kind, int picture, IUnknown* sender, IUnknown* args)
{
    if (!_window || !sender || !args) return;
    Ref<IUnknown> e, pointer, point, more, element;
    if (kind == PointerMenu)
    {
        // bez tego Windows otworzyłby swoje menu paska; menu Watted otwiera puszczenie przycisku
        if (SUCCEEDED(args->QueryInterface(IidRightTappedArgs, (void**)&e.p))) (void)Call(e.p, 8, (boolean)TRUE);
        return;
    }
    if (FAILED(args->QueryInterface(IidPointerArgs, (void**)&pointer.p)) || FAILED(sender->QueryInterface(IidUIElement, (void**)&element.p))) return;
    Size2 at{};
    INT32 wheel = 0, change = 0;
    if (SUCCEEDED(Call(pointer.p, 10, element.p, &point.p)) && point)
    {
        (void)Call(point.p, 7, &at);
        if (SUCCEEDED(Call(point.p, 13, &more.p)) && more) { (void)Call(more.p, 19, &wheel); (void)Call(more.p, 27, &change); }
    }
    if (kind == PointerDown || kind == PointerUp || kind == PointerWheel) (void)Call(pointer.p, 9, (boolean)TRUE);
    // 1 i 2: lewy przycisk (także dotyk), 3 i 4: prawy
    if (kind == PointerDown && change != 1) return;
    if (kind == PointerUp && change == 4) kind = PointerMenu;
    else if (kind == PointerUp && change != 2) return;

    const Drawn& d = _drawn[picture];
    const double scale = d.dpi / 96.0;
    const int x = (int)std::floor(at.w * scale), y = (int)std::floor(at.h * scale);
    if (kind == PointerMove && _last.x == x && _last.y == y) return;
    _last = kind == PointerLeave ? POINT{ -1, -1 } : POINT{ x, y };

    // obraz na ekranie - nad nim Watted stawia swoje panele
    POINT corner{};
    if (HWND bar = FindWindowW(L"Shell_TrayWnd", nullptr)) ClientToScreen(bar, &corner);
    Ref<IUnknown> t;
    Ref<GeneralTransform> to;
    Size2 origin{};
    if (SUCCEEDED(UIElement::ToRoot(element.p, &t.p)) && t && SUCCEEDED(t->QueryInterface(IidGeneralTransform, (void**)&to.p))) (void)to->TransformPoint({}, &origin);
    const int l = corner.x + (int)std::lround(origin.w * scale), top = corner.y + (int)std::lround(origin.h * scale);
    PostMessageW(_window, MsgPointer, (WPARAM)Pack(kind | picture << 8, x, y, wheel), (LPARAM)Pack(l, top, l + d.width, top + d.height));
}

// ------------------------------------------------------------------ dziennik

std::wstring Bars::Report()
{
    std::wstring r;
    for (auto& b : _bars)
    {
        // pierwsza kolumna liczb: ikony, Widżety, zasobnik, lewy i prawy brzeg tła, tło zasobnika, widżet
        r += std::wstring(L"bar\t") + (b->primary() ? L"main" : L"other") + L"\t" + (!b->tray ? L"no-tray" : b->host ? L"in-row" : L"beside") + L"\t" + std::to_wstring((int)b->width) + L"\t";
        for (double v : b->now) r += std::to_wstring((int)std::lround(v)) + L" ";
        r += L"\titems " + std::to_wstring(b->items.size());
        const std::pair<const wchar_t*, InstanceHandle> parts[] = { { L"grid", b->grid }, { L"back", b->back }, { L"fill", b->fill }, { L"stroke", b->stroke }, { L"row", b->row }, { L"trayRow", b->trayRow },
            { L"control", b->control }, { L"bell", b->bell }, { L"apps", b->apps }, { L"more", b->more }, { L"corner", b->corner }, { L"face", b->face }, { L"logo", b->logo } };
        for (auto [name, h] : parts) if (!h) r += std::wstring(L" no-") + name;
        for (int p = 0; p < Pictures; p++) if (Uses(p)) r += (b->hung[p].image ? L" picture" : L" no-picture") + std::to_wstring(p);
        if (_tired) r += L" tired " + std::to_wstring(_tired);
        r += L"\n";
        // co stoi w rzędzie i w zasobniku: typ albo nazwa, miejsce, szerokość - do dopasowania nowych wydań Windows
        std::vector<std::pair<InstanceHandle, std::wstring>> shown;
        for (InstanceHandle h : b->items) if (shown.size() < 40) shown.push_back({ h, _menu.TypeOf(h) });
        {
            Lock l(_menu._lock);
            for (const auto& [h, n] : _menu._nodes) if (b->trayRow && n.parent == b->trayRow && shown.size() < 60) shown.push_back({ h, L"tray " + (n.name.empty() ? n.type : n.name) });
        }
        for (const auto& [h, name] : shown)
        {
            Ref<IUnknown> e;
            if (!_menu.Get(h, IidUIElement, &e.p)) continue;
            r += L"part\t" + name + L"\t" + std::to_wstring((int)std::lround(Offset(h))) + L"\t" + std::to_wstring((int)std::lround(UIElement::Size(e.p).w)) + (UIElement::Visible(e.p) ? L"\n" : L"\thidden\n");
        }
    }
    return r;
}
