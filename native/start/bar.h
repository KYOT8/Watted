// Pasek zadań (explorer.exe): położenie ikon, zasobnika i tła oraz obrazy narysowane przez Watted - zegar z ikonami systemu,
// widżet i ikona przycisku Start. Wszystko staje się częścią samego paska: jedzie z nim, chowa się z nim i leży pod jego
// podświetleniami, bez osobnych okien nad paskiem.
//
// Ikony, menu i miniatury zostają prawdziwe. Elementy są przesuwane marginesem (z lewej +x, z prawej -x), więc ich szerokość
// się nie zmienia, a Windows sam wie, gdzie stoją - tam otwiera listy i podglądy okien.
//
// Pasek ma dwie budowy: w nowszych wydaniach Windows 11 zasobnik jest ostatnią pozycją rzędu z ikonami, w starszych stoi obok ramki.
#pragma once

struct BarLook
{
    enum Kind { Plain, Floating, Pill, Dock };
    int kind = Plain;
    double margin = 0, radius = 0;
    enum { TrayGone, TrayAll, TraySystem };     // schowany; cały; bez ikon aplikacji, sam zegar i ikony systemu
    int tray = TrayAll;
    bool every = true;          // także paski na innych monitorach
    enum { AtTray, AtEdge, AtIcons };
    int widget = AtTray;
    std::wstring edge;          // kolor ramki wokół tła albo pusty
    bool drift = false;         // ochrona OLED: całość co kilka minut stoi o parę punktów dalej (ile - ShareHead::drift)
    unsigned pictures = 0;      // które obrazy są w użyciu (bity Picture)
};

enum Picture { PictureStart, PictureTray, PictureExtra, PictureWidget, Pictures };

// Pamięć wspólna z obrazami. Zapisuje Watted, biblioteka tylko czyta.
struct ShareHead
{
    static constexpr DWORD Magic = 0x44544157, Start = 4096, Room = 2 << 20;    // "WATD"; 2 MB na obraz
    struct Item { volatile LONG turn; INT32 width, height, dpi; };              // nieparzysty turn: Watted właśnie zapisuje
    DWORD magic, size;
    Item item[Pictures];
    INT32 drift;
};

// Co wydarzyło się nad obrazem - wiadomość do okna Watted. PointerBar: gdzie na ekranie jest tło, na którym stoi zasobnik.
enum Pointer { PointerMove = 1, PointerLeave, PointerDown, PointerUp, PointerMenu, PointerWheel, PointerBar };
static constexpr UINT MsgPointer = WM_APP + 0x57;

class Menu;

class Bars
{
public:
    explicit Bars(Menu& menu) : _menu(menu) {}

    void Added(InstanceHandle handle, InstanceHandle parent, const std::wstring& type, const std::wstring& name);
    void Removed(InstanceHandle handle);
    void Use(const BarLook& look, HWND window, const std::wstring& share);  // Plain i brak obrazów: pasek Windows
    void Changed();                         // układ paska się przeliczył
    void Place();                           // nowe cele (poza przeliczaniem układu)
    void Step();                            // kolejna klatka przesuwania
    void Redraw(int picture);               // Watted narysował nowy obraz (Pictures: przesunął całość)
    void Touched(int kind, int picture, IUnknown* sender, IUnknown* args);
    std::wstring Report();

private:
    enum Part { Icons, Lead, Tray, Left, Right, Plate, PlateEnd, Side, Count };     // przesunięcia i krawędzie, które się animują
    static constexpr double Pad = 6, Gap = 8;
    static constexpr int Motion = 180;

    struct Parts
    {
        InstanceHandle grid = 0, back = 0, fill = 0, stroke = 0, row = 0, tray = 0, trayRow = 0, host = 0, control = 0, bell = 0, corner = 0, apps = 0, more = 0, face = 0, logo = 0;
        bool operator==(const Parts&) const = default;
    };

    struct Bar : Parts
    {
        InstanceHandle frame = 0;
        std::vector<InstanceHandle> above, items;   // ramka i jej rodzice; rząd z ikonami
        bool stale = true, dirty = true, fresh = true, aimed = false, moving = false, landed = false;
        double from[Count]{}, to[Count]{}, now[Count]{};
        ULONGLONG began = 0;
        double width = 0, height = 0;
        double measured[7]{};                   // miejsca i szerokości według układu Windows, bez drżenia o piksel (Aim)
        struct Hung { IInspectable *image = nullptr, *parent = nullptr; InstanceHandle spot = 0; };
        Hung hung[Pictures], plate, stack;      // obrazy; tło pod zasobnikiem; miejsce na obrazy w starszych wydaniach
        bool primary() const { return control != 0; }
    };

    // Element poza listą: pod tym samym adresem może stać już inny.
    struct Shift { IWeakReference* life = nullptr; Thick base{}; double dx = 0, laid = 0; bool local = false; };
    struct Kept { IWeakReference* life; InstanceHandle handle; std::wstring property, value; IInspectable* before; };
    struct Drawn { IUnknown* bitmap = nullptr; int width = 0, height = 0, dpi = 96; LONG turn = 0; };

    void Scan(Bar& b);
    bool Aim(Bar& b);
    void Lay(Bar& b);
    void Dress(Bar& b);
    void Under(Bar& b, bool wanted);
    void Hang(Bar& b);
    void Unhang(Bar& b, int picture);
    static void Release(Bar::Hung& h, bool takeOut);
    bool Insert(Bar& b, int picture, IInspectable* host, IInspectable* image);
    IInspectable* Stack(Bar& b);
    void Clear(Bar& b);
    void Move(InstanceHandle handle, double dx);
    static void Edges(IInspectable* element, double l, double t, double r, double b);
    void Keep(InstanceHandle handle, const wchar_t* property, const wchar_t* type, const std::wstring& value);
    void Narrow(InstanceHandle handle, bool on);
    void Return(InstanceHandle handle, const wchar_t* property = nullptr);
    void Forget();
    bool Open();
    bool Load(int picture);
    double Drift();
    bool Renew(int picture);
    void Fit(IInspectable* image, int picture);
    IInspectable* Draw(int picture);
    double Wide(int picture) const { return _drawn[picture].dpi > 0 ? _drawn[picture].width * 96.0 / _drawn[picture].dpi : 0; }
    double X(InstanceHandle handle);
    Size2 Size(InstanceHandle handle);
    double Offset(InstanceHandle handle);
    double Laid(InstanceHandle handle) const { auto s = _shifts.find(handle); return s == _shifts.end() ? 0 : s->second.laid; }
    double Round(double v) const { return std::floor(v * _scale + 0.5) / _scale; }
    bool Shaped(const Bar& b) const { return _look.kind != BarLook::Plain && (_look.every || b.primary()); }
    bool Uses(int picture) const { return _look.pictures >> picture & 1; }
    bool Off() const { return _look.kind == BarLook::Plain && _look.pictures == 0 && !_look.drift; }
    void Ask();
    void Tell(const Bar& b);
    static UINT64 Pack(int a, int b, int c, int d) { return (UINT64)(UINT16)a | (UINT64)(UINT16)b << 16 | (UINT64)(UINT16)c << 32 | (UINT64)(UINT16)d << 48; }

    Menu& _menu;
    std::vector<std::unique_ptr<Bar>> _bars;
    std::unordered_map<InstanceHandle, Shift> _shifts;
    std::vector<Kept> _kept;
    BarLook _look;
    Drawn _drawn[Pictures];
    HWND _window = nullptr;
    std::wstring _shareName;
    HANDLE _share = nullptr;
    const BYTE* _view = nullptr;
    double _scale = 1;
    bool _asked = false, _ticking = false;
    ULONGLONG _calm = 0, _since = 0;
    int _passes = 0, _tired = 0;
    POINT _last{ -1, -1 };
    UINT64 _told = 0;
};
