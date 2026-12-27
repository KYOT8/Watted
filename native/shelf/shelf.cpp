// Watted.Shelf.exe - pliki poza oknem Watted: półka nad paskiem zadań i widżety z plikami na pulpicie (boards.inl).
//
// Osobny, mały program, bo Watted działa z uprawnieniami administratora, a Windows nie przepuszcza przeciągania plików
// między Eksploratorem a takimi programami. Ten działa ze zwykłymi uprawnieniami, uruchamia go i zamyka Watted.
//
// Plik zostaje w swoim folderze, półka pamięta tylko, gdzie leży. Przenosi albo kopiuje go dopiero program, do którego trafi.
//
// Skąd wiadomo, że ktoś przeciąga plik: Windows zgłasza przejęcie myszy przez okno OLE i pokazanie okienka z ikoną przy kursorze.
// Wtedy, i tylko dopóki trzymany jest przycisk, półka patrzy, czy kursor zbliżył się do dołu ekranu. Poza tym śpi.
// Nie każde wydanie Windows to zgłasza. Dopóki zgłoszenie ani razu nie przyszło, półka co chwilę sprawdza, czy trzymany jest przycisk,
// a gdy ktoś ciągnie coś do dołu ekranu, wystawia na ten czas niewidoczny cel (Scout), który rozpoznaje pliki.
// Przy puszczonym przycisku nic nie leży na krawędzi ekranu, bo to po niej Windows wysuwa chowany pasek zadań.
//
// Wygląd, teksty i lista widżetów przychodzą od Watted (WM_COPYDATA): wiersze "nazwa <TAB> wartość".
#ifndef UNICODE
#define UNICODE
#endif
#define NOMINMAX
#include <windows.h>
#include <windowsx.h>
#include <ole2.h>
#include <shellapi.h>
#include <shellscalingapi.h>
#include <shlobj.h>
#include <shobjidl.h>
#include <algorithm>
#include <cmath>
#include <memory>
#include <string>
#include <utility>
#include <vector>
using std::min;
using std::max;
#include <gdiplus.h>
namespace gp = Gdiplus;

static constexpr const wchar_t *ClassName = L"WattedShelf", *StripClass = L"WattedShelfStrip", *TipClass = L"WattedTip";
static constexpr ULONG_PTR Magic = 0x57534C46;      // "WSLF"
static constexpr UINT MsgIcon = WM_APP + 1, MsgBar = WM_APP + 2, MsgScout = WM_APP + 3, MsgText = WM_APP + 4, MsgBoards = WM_APP + 5;
enum Timer { TimerAnim = 1, TimerWatch, TimerLeave, TimerHover, TimerShow, TimerBar, TimerPoll, TimerTip, TimerBoards, TimerFull };
static constexpr float TileW = 84, TileH = 84, Pad = 10, PanelH = TileH + 2 * Pad, TabW = 62, TabH = 22, EmptyW = 250, Air = 8;
static constexpr size_t MaxItems = 60;

struct Look
{
    gp::ARGB back = 0xFF1B1B1E, border = 0xFF303036, text = 0xFFF4F4F5, muted = 0xFFA6A6AE, accent = 0xFFEC7016, hover = 0xFF313136, on = 0xFF0B0B0C;
    float radius = 16, gap = 0, shift = 0;
    bool motion = true;
    std::wstring font = L"Segoe UI Variable Text", drop = L"Drop here", put = L"Put on the shelf", all = L"All", clear = L"Clear";
    // widżety na pulpicie
    gp::ARGB deskBack = 0xFF161618, deskBorder = 0xFF303036;
    float deskScale = 1;
    bool locked = false;
    std::wstring pin = L"Pin", shelfEmpty = L"Drag files here", pinsEmpty = L"Drag files here", folderEmpty = L"Empty", folderGone = L"Folder not found";
};

struct Item
{
    std::wstring path, name;
    HBITMAP picture = nullptr;
    int id = 0;
    ULONGLONG born = 0, time = 0;
    bool folder = false, gone = false, asked = false;       // gone: pliku już nie ma, asked: ikona jest w drodze
};

struct Spring
{
    double x = 0, v = 0, to = 0;
    void Jump(double p) { x = to = p; v = 0; }
    bool Rest() const { return std::fabs(x - to) < 0.002 && std::fabs(v) < 0.02; }
    void Step(double dt, double k, double c) { for (double left = dt; left > 0; left -= 0.004) { const double h = min(left, 0.004); v += (-k * (x - to) - c * v) * h; x += v * h; } if (Rest()) Jump(to); }
};

enum class Slot { All, File, Clear };
struct Place { Slot kind; int index; };

static HINSTANCE g_module;
static HWND g_window, g_strip, g_tip;
static Look g_look;
static std::vector<Item> g_items;
static int g_nextId = 1;
static Spring g_open, g_seen, g_wide;
static bool g_animating, g_watching, g_near, g_over, g_refused, g_held, g_showing, g_full, g_out, g_proven, g_tracking, g_ready;
static bool g_slide;                // półka nad paskiem włączona (same widżety działają też bez niej)
static bool g_handing;              // trwa przeciąganie z widżetu
static bool g_heard;                // to przeciąganie zgłosił sam Windows
static bool g_pressed, g_scouted;   // sprawdzanie przycisku bez zgłoszeń: trzymany; wiadomo już, co jest ciągnięte
static POINT g_pressedAt;
static int g_hot = -1, g_press = -1;
static bool g_hotClose, g_pressClose;
static POINT g_pressAt;
static float g_scroll;
static ULONGLONG g_last;
static double g_scale = 1;
static RECT g_screen, g_bar;        // ekran z paskiem zadań i sam pasek
static HWND g_barWindow;
static HWINEVENTHOOK g_barHook;
static HDC g_dc;
static HBITMAP g_dib;
static SIZE g_size;
static BYTE* g_bits;
static std::wstring g_file;

static void Update();
static void Paint();
static void BoardsShelf();

// ------------------------------------------------------------------ plik z listą

static std::wstring ToWide(const char* s, int n) { std::wstring w((size_t)MultiByteToWideChar(CP_UTF8, 0, s, n, nullptr, 0), 0); MultiByteToWideChar(CP_UTF8, 0, s, n, w.data(), (int)w.size()); return w; }
static std::string ToUtf8(const std::wstring& s) { std::string u((size_t)WideCharToMultiByte(CP_UTF8, 0, s.data(), (int)s.size(), nullptr, 0, nullptr, nullptr), 0); WideCharToMultiByte(CP_UTF8, 0, s.data(), (int)s.size(), u.data(), (int)u.size(), nullptr, nullptr); return u; }

static void Save()
{
    if (g_file.empty()) return;
    std::string text = g_proven ? "#1\n" : "#0\n";
    for (auto& i : g_items) text += ToUtf8(i.path) + "\n";
    const std::wstring next = g_file + L".new";
    HANDLE f = CreateFileW(next.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, 0, nullptr);
    if (f == INVALID_HANDLE_VALUE) return;
    DWORD done = 0;
    const bool ok = WriteFile(f, text.data(), (DWORD)text.size(), &done, nullptr) && done == text.size();
    CloseHandle(f);
    if (ok) MoveFileExW(next.c_str(), g_file.c_str(), MOVEFILE_REPLACE_EXISTING);
}

// ------------------------------------------------------------------ rzeczy na półce

struct Work { HWND window; std::vector<std::pair<int, std::wstring>> list; int size; };

// Ikony i miniatury w tle: plik na dysku sieciowym potrafi odpowiadać długo.
static DWORD WINAPI LoadPictures(void* p)
{
    auto* w = (Work*)p;
    if (SUCCEEDED(CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED)))
    {
        for (auto& [id, path] : w->list)
        {
            IShellItemImageFactory* f = nullptr;
            HBITMAP b = nullptr;
            if (SUCCEEDED(SHCreateItemFromParsingName(path.c_str(), nullptr, IID_PPV_ARGS(&f))) && f)
            {
                if (SUCCEEDED(f->GetImage({ w->size, w->size }, SIIGBF_RESIZETOFIT, &b)) && b && !PostMessageW(w->window, MsgIcon, (WPARAM)id, (LPARAM)b)) DeleteObject(b);
                f->Release();
            }
        }
        CoUninitialize();
    }
    delete w;
    return 0;
}

static void Load(const std::vector<int>& ids)
{
    auto* w = new Work{ g_window, {}, (int)std::lround(40 * g_scale) };
    for (auto& i : g_items) if (std::find(ids.begin(), ids.end(), i.id) != ids.end()) w->list.push_back({ i.id, i.path });
    HANDLE t = w->list.empty() ? nullptr : CreateThread(nullptr, 0, LoadPictures, w, 0, nullptr);
    if (t) CloseHandle(t); else delete w;
}

static std::wstring NameOf(const std::wstring& path)
{
    std::wstring p = path;
    while (p.size() > 3 && p.back() == L'\\') p.pop_back();
    const size_t at = p.find_last_of(L'\\');
    return at == p.npos || at + 1 == p.size() ? p : p.substr(at + 1);
}

static bool Exists(const std::wstring& path) { return GetFileAttributesW(path.c_str()) != INVALID_FILE_ATTRIBUTES; }

static void Add(const std::vector<std::wstring>& paths, bool save)
{
    std::vector<int> fresh;
    for (auto& p : paths)
    {
        if (p.empty() || g_items.size() >= MaxItems || std::any_of(g_items.begin(), g_items.end(), [&](const Item& i) { return CompareStringOrdinal(i.path.c_str(), -1, p.c_str(), -1, TRUE) == CSTR_EQUAL; })) continue;
        Item i{ p, NameOf(p), nullptr, g_nextId, GetTickCount64() + fresh.size() * 35 };
        g_items.push_back(std::move(i));
        fresh.push_back(g_nextId++);
    }
    if (fresh.empty()) return;
    Load(fresh);
    if (save) Save();
    BoardsShelf();
}

static void Remove(const std::vector<int>& ids)
{
    std::erase_if(g_items, [&](Item& i)
    {
        if (std::find(ids.begin(), ids.end(), i.id) == ids.end()) return false;
        if (i.picture) DeleteObject(i.picture);
        return true;
    });
    g_hot = g_press = -1;
    if (g_items.empty()) g_held = false;        // pusta półka nie ma po co stać
    Save();
    Update();
    BoardsShelf();
}

// Plik przeniesiony albo usunięty w międzyczasie schodzi z półki. Dysk, którego akurat nie ma, niczego nie zdejmuje.
static void Tidy()
{
    std::vector<int> gone;
    for (auto& i : g_items)
    {
        if (Exists(i.path)) continue;
        const std::wstring root = i.path.substr(0, i.path.size() > 2 && i.path[1] == L':' ? 3 : 0);
        if (!root.empty() && Exists(root)) gone.push_back(i.id);
    }
    if (!gone.empty()) Remove(gone);
}

// ------------------------------------------------------------------ miejsce

static UINT g_edge = ABE_BOTTOM;
static bool g_edgeKnown;            // Windows pytany tylko po zmianie: odpowiada na to Eksplorator, a on bywa zajęty

// Ekran paska. Schowany pasek prawie w całości leży już poza swoim ekranem - na sąsiednim, gdy jakiś tam jest -
// więc rozstrzyga miejsce tuż przed tym brzegiem, którym pasek trzyma się swojego.
static HMONITOR BarScreen(HWND bar)
{
    RECT r{};
    if (!bar || !GetWindowRect(bar, &r)) return MonitorFromPoint({ 0, 0 }, MONITOR_DEFAULTTOPRIMARY);
    if (!g_edgeKnown)
    {
        APPBARDATA d{};
        d.cbSize = sizeof d;
        d.hWnd = bar;
        g_edge = SHAppBarMessage(ABM_GETTASKBARPOS, &d) ? d.uEdge : (UINT)ABE_BOTTOM;
        g_edgeKnown = true;
    }
    const LONG x = (r.left + r.right) / 2, y = (r.top + r.bottom) / 2, before = 4;
    const POINT p = g_edge == ABE_TOP ? POINT{ x, r.bottom + before } : g_edge == ABE_LEFT ? POINT{ r.right + before, y } : g_edge == ABE_RIGHT ? POINT{ r.left - before, y } : POINT{ x, r.top - before };
    return MonitorFromPoint(p, MONITOR_DEFAULTTOPRIMARY);
}

static void Find()
{
    HWND bar = FindWindowW(L"Shell_TrayWnd", nullptr);
    if (bar != g_barWindow)
    {
        if (g_barHook) UnhookWinEvent(g_barHook);
        g_barHook = nullptr;
        g_barWindow = bar;
        g_edgeKnown = false;
        DWORD pid = 0;
        const DWORD thread = bar ? GetWindowThreadProcessId(bar, &pid) : 0;
        // tylko okna z wątku paska: chowany pasek jeździ, a półka razem z nim
        if (thread) g_barHook = SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE, nullptr,
            [](HWINEVENTHOOK, DWORD, HWND h, LONG object, LONG, DWORD, DWORD) { if (h == g_barWindow && object == OBJID_WINDOW && (g_seen.x > 0 || g_seen.to > 0)) Update(); }, pid, thread, WINEVENT_OUTOFCONTEXT);
    }
    const HMONITOR monitor = BarScreen(bar);
    MONITORINFO mi{ sizeof mi, {}, {}, 0 };
    GetMonitorInfoW(monitor, &mi);
    g_screen = mi.rcMonitor;
    if (!bar || !GetWindowRect(bar, &g_bar) || g_bar.right - g_bar.left < g_bar.bottom - g_bar.top) g_bar = { g_screen.left, mi.rcWork.bottom, g_screen.right, g_screen.bottom };
    // skala ekranu, nie okna paska: schowany pasek może dostać ją od ekranu obok
    UINT dpi = 0, same = 0;
    if (FAILED(GetDpiForMonitor(monitor, MDT_EFFECTIVE_DPI, &dpi, &same))) dpi = GetDpiForWindow(bar ? bar : g_window);
    g_scale = dpi ? dpi / 96.0 : 1;
}

// Czy okno na pierwszym planie zajmuje cały ekran z paskiem. Film na drugim ekranie półce nie przeszkadza.
static bool Filled()
{
    RECT r{};
    const HWND h = GetForegroundWindow();
    return h && GetWindowRect(h, &r) && r.left <= g_screen.left && r.top <= g_screen.top && r.right >= g_screen.right && r.bottom >= g_screen.bottom;
}

static void Full(bool on)
{
    if (on == g_full) return;
    g_full = on;
    if (!on && !g_proven && g_slide) SetCoalescableTimer(g_window, TimerPoll, 100, nullptr, 50);
}

// Dolna krawędź półki: góra paska zadań, a gdy jest schowany albo stoi gdzie indziej - dół ekranu.
static int Floor()
{
    const bool below = g_bar.top > (g_screen.top + g_screen.bottom) / 2;
    return below ? min<int>(g_screen.bottom, g_bar.top + (int)std::lround(g_look.gap * g_scale)) : g_screen.bottom;
}

static int Middle() { return (g_screen.left + g_screen.right) / 2 + (int)std::lround(g_look.shift * g_scale); }

static std::vector<Place> Slots()
{
    std::vector<Place> s;
    if (g_items.size() > 1) s.push_back({ Slot::All, 0 });
    for (int i = 0; i < (int)g_items.size(); i++) s.push_back({ Slot::File, i });
    if (!g_items.empty()) s.push_back({ Slot::Clear, 0 });
    return s;
}

static float Most() { return max(EmptyW, min<float>((float)((g_screen.right - g_screen.left) / g_scale) - 160, 12 * TileW + 2 * Pad)); }
static float Content() { return g_items.empty() ? EmptyW : (float)Slots().size() * TileW + 2 * Pad; }

static bool Near(bool already)
{
    POINT p{};
    GetCursorPos(&p);
    const double more = already ? 60 : 0, half = max<double>(g_wide.to / 2, 180) + 110 + more;
    return p.y > Floor() - (PanelH + 70 + more) * g_scale && p.y <= g_screen.bottom && std::fabs(p.x - Middle()) < half * g_scale;
}

// ------------------------------------------------------------------ rysowanie

static gp::Color Tint(gp::ARGB c, double a) { return gp::Color((BYTE)std::lround((c >> 24) * std::clamp(a, 0.0, 1.0)), (BYTE)(c >> 16), (BYTE)(c >> 8), (BYTE)c); }

static void Round(gp::GraphicsPath& p, float x, float y, float w, float h, float r)
{
    r = min({ r, w / 2, h / 2 });
    if (r <= 0.5f) { p.AddRectangle(gp::RectF(x, y, w, h)); return; }
    p.AddArc(x, y, 2 * r, 2 * r, 180, 90);
    p.AddArc(x + w - 2 * r, y, 2 * r, 2 * r, 270, 90);
    p.AddArc(x + w - 2 * r, y + h - 2 * r, 2 * r, 2 * r, 0, 90);
    p.AddArc(x, y + h - 2 * r, 2 * r, 2 * r, 90, 90);
    p.CloseFigure();
}

// Kreski w układzie 24x24, jak ikony w Watted.
static void Lines(gp::Graphics& g, float x, float y, float size, const gp::Color& c, std::initializer_list<std::initializer_list<gp::PointF>> shapes, float width = 1.8f)
{
    const float k = size / 24;
    gp::Pen pen(c, width * k);
    pen.SetLineCap(gp::LineCapRound, gp::LineCapRound, gp::DashCapRound);
    pen.SetLineJoin(gp::LineJoinRound);
    for (auto& s : shapes)
    {
        std::vector<gp::PointF> p;
        for (auto& q : s) p.push_back({ x + q.X * k, y + q.Y * k });
        g.DrawLines(&pen, p.data(), (INT)p.size());
    }
}

static void ShelfIcon(gp::Graphics& g, float x, float y, float size, const gp::Color& c)
{
    Lines(g, x, y, size, c, { { { 4, 14 }, { 4, 18.5f }, { 20, 18.5f }, { 20, 14 } }, { { 7.5f, 14.5f }, { 16.5f, 14.5f } }, { { 8, 4.5f }, { 16, 4.5f }, { 16, 11 }, { 8, 11 }, { 8, 4.5f } } });
}

static void Text(gp::Graphics& g, const std::wstring& s, const gp::RectF& at, float size, const gp::Color& c, bool bold = false, gp::StringAlignment align = gp::StringAlignmentCenter)
{
    gp::FontFamily family(g_look.font.c_str()), usual(L"Segoe UI");
    gp::Font font(family.IsAvailable() ? &family : &usual, size, bold ? gp::FontStyleBold : gp::FontStyleRegular, gp::UnitPixel);
    gp::StringFormat f(gp::StringFormatFlagsNoWrap);
    f.SetAlignment(align);
    f.SetLineAlignment(gp::StringAlignmentCenter);
    f.SetTrimming(gp::StringTrimmingEllipsisCharacter);
    gp::SolidBrush b(c);
    g.DrawString(s.c_str(), (INT)s.size(), &font, at, &f, &b);
}

// Obraz powłoki ma już kolory pomnożone przez krycie, a miniatury w ogóle nie mają krycia.
static void Picture(gp::Graphics& g, HBITMAP h, float x, float y, float box, double a)
{
    DIBSECTION d{};
    if (GetObjectW(h, sizeof d, &d) < (int)sizeof(BITMAP) || d.dsBm.bmBitsPixel != 32 || !d.dsBm.bmBits) return;
    const int w = d.dsBm.bmWidth, t = d.dsBm.bmHeight;
    const bool flip = d.dsBmih.biHeight > 0;
    const BYTE* bits = (const BYTE*)d.dsBm.bmBits;
    bool clear = false;
    for (int i = 0; i < w * t && !clear; i++) clear = bits[i * 4 + 3] != 0;
    gp::Bitmap b(w, t, flip ? -d.dsBm.bmWidthBytes : d.dsBm.bmWidthBytes, clear ? PixelFormat32bppPARGB : PixelFormat32bppRGB, (BYTE*)bits + (flip ? (size_t)(t - 1) * d.dsBm.bmWidthBytes : 0));
    const float k = min(box / w, box / t), dw = w * k, dh = t * k;
    gp::ColorMatrix m = { { { 1 }, { 0, 1 }, { 0, 0, 1 }, { 0, 0, 0, (float)a }, { 0, 0, 0, 0, 1 } } };
    gp::ImageAttributes how;
    how.SetColorMatrix(&m);
    g.DrawImage(&b, gp::RectF(x + (box - dw) / 2, y + (box - dh) / 2, dw, dh), 0, 0, (float)w, (float)t, gp::UnitPixel, &how);
}

struct Shape { float x, y, w, h; };     // w punktach, od lewego górnego rogu okna

static Shape Now()
{
    const float o = (float)g_open.x, wide = (float)g_size.cx / (float)g_scale, tall = (float)g_size.cy / (float)g_scale;
    const float w = max(20.0f, TabW + ((float)g_wide.x - TabW) * o), h = max(12.0f, TabH + (PanelH - TabH) * o), air = 4 + (Air - 4) * std::clamp(o, 0.0f, 1.0f);
    return { (wide - w) / 2, tall - air - h + (float)(1 - std::clamp(g_seen.x, 0.0, 1.0)) * 26, w, h };
}

static void Tile(gp::Graphics& g, const Place& p, int at, float x, float y, double a)
{
    const bool hot = g_hot == at && !g_out;
    if (hot)
    {
        gp::GraphicsPath back;
        Round(back, x + 2, y, TileW - 4, TileH, 11);
        gp::SolidBrush b(Tint(g_look.hover, a));
        g.FillPath(&b, &back);
    }
    const float icon = 40, ix = x + (TileW - icon) / 2, iy = y + 10;
    std::wstring name;
    if (p.kind == Slot::All)
    {
        const gp::Color c = Tint(g_look.accent, a);
        Lines(g, ix + 6, iy + 6, 28, c, { { { 12, 3.5f }, { 21, 8 }, { 12, 12.5f }, { 3, 8 }, { 12, 3.5f } }, { { 3, 12.2f }, { 12, 16.7f }, { 21, 12.2f } }, { { 3, 16.2f }, { 12, 20.7f }, { 21, 16.2f } } });
        name = g_look.all + L" (" + std::to_wstring(g_items.size()) + L")";
    }
    else if (p.kind == Slot::Clear)
    {
        Lines(g, ix + 8, iy + 8, 24, Tint(g_look.muted, a), { { { 6, 6 }, { 18, 18 } }, { { 18, 6 }, { 6, 18 } } }, 2);
        name = g_look.clear;
    }
    else
    {
        const Item& i = g_items[(size_t)p.index];
        const double age = g_look.motion ? std::clamp(((double)GetTickCount64() - (double)i.born) / 260.0, 0.0, 1.0) : 1, e = 1 + 1.4 * std::pow(age - 1, 3) + 0.4 * std::pow(age - 1, 2);
        const float size = icon * (float)(0.5 + 0.5 * e);
        if (i.picture) Picture(g, i.picture, ix + (icon - size) / 2, iy + (icon - size) / 2, size, a * min(1.0, age * 2));
        else Lines(g, ix + 6, iy + 6, 28, Tint(g_look.muted, a), { { { 6, 3.5f }, { 14, 3.5f }, { 19, 8.5f }, { 19, 20.5f }, { 6, 20.5f }, { 6, 3.5f } }, { { 14, 3.5f }, { 14, 8.5f }, { 19, 8.5f } } });
        name = i.name;
        if (hot)
        {
            // zdjęcie jednej rzeczy z półki
            const float cx = x + TileW - 24, cy = y + 4;
            if (g_hotClose) { gp::SolidBrush b(Tint(g_look.accent, a)); g.FillEllipse(&b, cx, cy, 18.0f, 18.0f); }
            Lines(g, cx + 3, cy + 3, 12, Tint(g_hotClose ? g_look.on : g_look.muted, a), { { { 5, 5 }, { 19, 19 } }, { { 19, 5 }, { 5, 19 } } }, 3.4f);
        }
    }
    Text(g, name, gp::RectF(x + 3, y + 57, TileW - 6, 18), 11.5f, Tint(p.kind == Slot::Clear ? g_look.muted : g_look.text, a));
}

static bool Surface()
{
    const SIZE want = { (LONG)std::ceil((Most() + 40) * g_scale), (LONG)std::ceil((PanelH + Air + 40) * g_scale) };
    if (g_dib && want.cx == g_size.cx && want.cy == g_size.cy) return true;
    if (!g_dc) g_dc = CreateCompatibleDC(nullptr);
    BITMAPINFO bi{};
    bi.bmiHeader = { sizeof(BITMAPINFOHEADER), want.cx, -want.cy, 1, 32, BI_RGB, 0, 0, 0, 0, 0 };
    HBITMAP made = CreateDIBSection(g_dc, &bi, DIB_RGB_COLORS, (void**)&g_bits, nullptr, 0);
    if (!made) return false;
    SelectObject(g_dc, made);
    if (g_dib) DeleteObject(g_dib);
    g_dib = made;
    g_size = want;
    // przezroczyste wiersze przy samej krawędzi ekranu nie należą do okna: tam Windows czeka na kursor, żeby wysunąć pasek
    SetWindowRgn(g_window, CreateRectRgn(0, 0, want.cx, want.cy - (int)std::lround(3 * g_scale)), FALSE);
    return true;
}

static void Drop() { if (g_dib) { SelectObject(g_dc, GetStockObject(21 /*DEFAULT_BITMAP*/)); DeleteDC(g_dc); DeleteObject(g_dib); g_dc = nullptr; g_dib = nullptr; g_bits = nullptr; g_size = {}; } }

static void Paint()
{
    if (!Surface()) return;
    ZeroMemory(g_bits, (size_t)g_size.cx * g_size.cy * 4);
    {
        gp::Bitmap target(g_size.cx, g_size.cy, g_size.cx * 4, PixelFormat32bppPARGB, g_bits);
        gp::Graphics g(&target);
        g.SetSmoothingMode(gp::SmoothingModeAntiAlias);
        g.SetPixelOffsetMode(gp::PixelOffsetModeHalf);
        g.SetInterpolationMode(gp::InterpolationModeHighQualityBicubic);
        g.SetTextRenderingHint(gp::TextRenderingHintAntiAliasGridFit);
        g.ScaleTransform((float)g_scale, (float)g_scale);

        const Shape s = Now();
        const double o = std::clamp(g_open.x, 0.0, 1.0), inside = std::clamp((o - 0.4) / 0.6, 0.0, 1.0), tab = std::clamp(1 - o * 2.6, 0.0, 1.0);
        const bool ready = g_over && !g_out;
        gp::GraphicsPath edge;
        const float line = ready ? 1.6f : 1;
        Round(edge, s.x + line / 2, s.y + line / 2, s.w - line, s.h - line, min(g_look.radius, s.h / 2));
        gp::SolidBrush back(Tint(g_look.back, 1));
        gp::Pen pen(Tint(ready ? g_look.accent : g_look.border, 1), line);
        g.FillPath(&back, &edge);
        g.DrawPath(&pen, &edge);

        if (tab > 0 && !g_items.empty())
        {
            const float ty = s.y + (s.h - 14) / 2, tx = s.x + s.w / 2;
            ShelfIcon(g, tx - 17, ty, 14, Tint(g_look.accent, tab));
            Text(g, std::to_wstring(g_items.size()), gp::RectF(tx + 1, s.y, 22, s.h), 12, Tint(g_look.text, tab), true, gp::StringAlignmentNear);
        }
        if (inside > 0)
        {
            const float lift = (float)(1 - inside) * 8, top = s.y + s.h - PanelH + Pad + lift;
            g.SetClip(&edge);
            if (g_items.empty())
            {
                ShelfIcon(g, s.x + s.w / 2 - 14, top + 10, 28, Tint(ready ? g_look.accent : g_look.muted, inside));
                Text(g, g_look.drop, gp::RectF(s.x, top + 46, s.w, 22), 13.5f, Tint(g_look.text, inside));
            }
            else
            {
                const auto slots = Slots();
                const float x = s.x + (s.w - min((float)g_wide.x, Most())) / 2 + Pad - g_scroll;
                for (int i = 0; i < (int)slots.size(); i++)
                {
                    const float at = x + i * TileW;
                    if (at > s.x + s.w || at + TileW < s.x) continue;
                    Tile(g, slots[(size_t)i], i, at, top, inside);
                }
            }
            g.ResetClip();
        }
    }
    GdiFlush();
    POINT from{}, to{ Middle() - g_size.cx / 2, Floor() - g_size.cy };
    BLENDFUNCTION blend{ AC_SRC_OVER, 0, (BYTE)std::lround(255 * std::clamp(g_seen.x, 0.0, 1.0)), AC_SRC_ALPHA };
    UpdateLayeredWindow(g_window, nullptr, &to, &g_size, g_dc, &from, 0, &blend, ULW_ALPHA);
}

// ------------------------------------------------------------------ stan i ruch

static bool Opened() { return g_near || g_over || g_held || g_showing; }

// Niewidoczny cel w miejscu, gdzie wysuwa się półka; leży tam tylko w trakcie ciągnięcia czegoś myszą.
static void Lay(bool on)
{
    if (!g_strip) return;
    if (!on) { if (IsWindowVisible(g_strip)) ShowWindow(g_strip, SW_HIDE); return; }
    const int half = (int)std::lround((max<double>(g_wide.to / 2, 180) + 110) * g_scale), tall = (int)std::lround((PanelH + 70) * g_scale), floor = Floor();
    SetWindowPos(g_strip, HWND_TOPMOST, Middle() - half, floor - tall, 2 * half, tall, SWP_NOACTIVATE | SWP_SHOWWINDOW);
}

static bool Pressed() { return GetAsyncKeyState(VK_LBUTTON) < 0 || GetAsyncKeyState(VK_RBUTTON) < 0; }

static void PollIn(UINT ms) { SetCoalescableTimer(g_window, TimerPoll, ms, nullptr, ms / 2); }

// Zastępstwo za zgłoszenia Windows. Bez ruchu myszy i klawiatury zagląda rzadziej, a przy pełnym ekranie wcale.
static void Poll()
{
    if (g_proven) { KillTimer(g_window, TimerPoll); Lay(false); if (g_strip) { RevokeDragDrop(g_strip); DestroyWindow(g_strip); g_strip = nullptr; } return; }
    if (g_full) { KillTimer(g_window, TimerPoll); Lay(false); return; }
    const bool down = Pressed();
    POINT p{};
    GetCursorPos(&p);
    if (!down || g_out || g_watching)
    {
        Lay(false);
        g_pressed = g_scouted = false;
        LASTINPUTINFO last{ sizeof last, 0 };
        GetLastInputInfo(&last);
        PollIn(!down && GetTickCount() - last.dwTime > 3000 ? 400 : 100);
        return;
    }
    if (!g_pressed) { g_pressed = true; g_pressedAt = p; Find(); }
    // zwykłe kliknięcie nie odjeżdża tak daleko
    else if (!g_scouted && std::hypot(p.x - g_pressedAt.x, p.y - g_pressedAt.y) > 24 * g_scale) Lay(Near(false));
    PollIn(40);
}

// Nowe cele: co ma być widać i jak szerokie. Ruch dogania je w Frame.
static void Update()
{
    if (!g_ready) return;
    Find();
    const bool open = g_slide && Opened(), seen = open || (g_slide && !g_items.empty() && !g_full);
    g_wide.to = min(Content(), Most());
    g_scroll = std::clamp(g_scroll, 0.0f, max(0.0f, Content() - Most()));
    if (g_seen.x <= 0 && g_seen.to <= 0) { if (!seen) return; g_open.Jump(open ? 1 : 0); g_wide.Jump(g_wide.to); }
    g_seen.to = seen;
    if (seen) g_open.to = open;
    if (!g_look.motion) { g_seen.Jump(g_seen.to); g_open.Jump(g_open.to); g_wide.Jump(g_wide.to); }
    if (seen && !IsWindowVisible(g_window))
    {
        Paint();
        ShowWindow(g_window, SW_SHOWNOACTIVATE);
        SetWindowPos(g_window, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }
    if (!g_animating) { g_animating = true; g_last = GetTickCount64(); SetTimer(g_window, TimerAnim, 10, nullptr); }
    // gdy Windows nie da zgłoszeń o ruchu paska, widoczna półka sama sprawdza, gdzie on jest
    if (!g_barHook) SetTimer(g_window, TimerBar, 300, nullptr);
}

static void Frame()
{
    const ULONGLONG now = GetTickCount64();
    const double dt = min(0.05, (now - g_last) / 1000.0);
    if (now == g_last) return;
    g_last = now;
    g_open.Step(dt, 420, 31);
    g_wide.Step(dt, 420, 34);
    g_seen.Step(dt, 500, 44);
    bool born = false;
    for (auto& i : g_items) born |= now < i.born + 280;
    Paint();
    if (!g_open.Rest() || !g_wide.Rest() || !g_seen.Rest() || born) return;
    g_animating = false;
    KillTimer(g_window, TimerAnim);
    if (g_seen.x > 0) return;
    ShowWindow(g_window, SW_HIDE);
    KillTimer(g_window, TimerBar);
    Drop();         // schowana półka nie trzyma obrazu w pamięci
    g_scroll = 0;
}

static void CloseSoon(UINT ms) { SetTimer(g_window, TimerLeave, ms, nullptr); }

static void Watch()
{
    // przy oknie administratora na wierzchu Windows nie mówi zwykłym programom, co jest wciśnięte
    const bool down = g_handing || Pressed();
    if (!down || g_out)
    {
        KillTimer(g_window, TimerWatch);
        g_watching = g_near = g_refused = g_heard = false;
        Update();
        return;
    }
    const bool near_ = !g_refused && Near(g_near);
    if (near_ == g_near) return;
    if (near_) Tidy();
    g_near = near_;
    Update();
}

static void DragBegan()
{
    if (!g_slide || g_watching || g_out || g_full || (!g_handing && !Pressed())) return;
    g_watching = true;
    g_refused = false;
    Find();
    SetTimer(g_window, TimerWatch, 40, nullptr);
}

// Co Windows zgłasza w trakcie ciągnięcia, gdy nie zgłasza tego, na co czeka półka. Trafia do shelf.log, żeby dało się ją tego nauczyć.
static std::vector<std::wstring> g_names;
static bool g_noted;

static void Heard(const wchar_t* name, DWORD event)
{
    if (g_noted || g_names.size() >= 40 || wcsncmp(name, L"Watted", 6) == 0 || !Pressed()) return;
    std::wstring n = std::wstring(event == EVENT_OBJECT_SHOW ? L"show " : L"capture ") + name;
    if (std::find(g_names.begin(), g_names.end(), n) == g_names.end()) g_names.push_back(std::move(n));
}

static void Note()
{
    if (g_noted || g_file.empty()) return;
    g_noted = true;
    std::string text = "files dragged, Windows reported:\n";
    for (auto& n : g_names) text += ToUtf8(n) + "\n";
    HANDLE f = CreateFileW((g_file.substr(0, g_file.size() - 3) + L"log").c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, 0, nullptr);
    if (f == INVALID_HANDLE_VALUE) return;
    DWORD done = 0;
    WriteFile(f, text.data(), (DWORD)text.size(), &done, nullptr);
    CloseHandle(f);
}

static void CALLBACK OnEvent(HWINEVENTHOOK, DWORD event, HWND h, LONG object, LONG, DWORD, DWORD)
{
    if ((g_watching && (g_heard || g_proven)) || !h || object != OBJID_WINDOW) return;
    wchar_t name[24]{};
    GetClassNameW(h, name, 24);
    if (wcscmp(name, event == EVENT_OBJECT_SHOW ? L"SysDragImage" : L"CLIPBRDWNDCLASS") == 0) { DragBegan(); g_heard = g_watching && !g_handing; }
    else if (!g_proven) Heard(name, event);
}

// ------------------------------------------------------------------ upuszczanie na półkę

static std::vector<std::wstring> Read(IDataObject* data)
{
    std::vector<std::wstring> list;
    FORMATETC f{ CF_HDROP, nullptr, DVASPECT_CONTENT, -1, TYMED_HGLOBAL };
    STGMEDIUM m{};
    if (FAILED(data->GetData(&f, &m))) return list;
    const HDROP drop = (HDROP)m.hGlobal;
    const UINT n = DragQueryFileW(drop, 0xFFFFFFFF, nullptr, 0);
    for (UINT i = 0; i < n && i < MaxItems; i++)
    {
        std::wstring p((size_t)DragQueryFileW(drop, i, nullptr, 0) + 1, 0);
        p.resize(DragQueryFileW(drop, i, p.data(), (UINT)p.size()));
        if (!p.empty()) list.push_back(std::move(p));
    }
    ReleaseStgMedium(&m);
    return list;
}

// Napis przy kursorze zamiast "Utwórz skrót". Rodzaje jak w DROPIMAGETYPE; -1 oddaje głos Windows.
static void Say(IDataObject* data, int kind, const std::wstring& text)
{
    struct Words { int type; WCHAR message[MAX_PATH], insert[MAX_PATH]; };
    HGLOBAL h = GlobalAlloc(GHND, sizeof(Words));
    if (!h) return;
    auto* w = (Words*)GlobalLock(h);
    w->type = kind;
    lstrcpynW(w->message, text.c_str(), MAX_PATH);
    GlobalUnlock(h);
    FORMATETC f{ (CLIPFORMAT)RegisterClipboardFormatW(L"DropDescription"), nullptr, DVASPECT_CONTENT, -1, TYMED_HGLOBAL };
    STGMEDIUM m{};
    m.tymed = TYMED_HGLOBAL;
    m.hGlobal = h;
    if (FAILED(data->SetData(&f, &m, TRUE))) GlobalFree(h);
}

class Target final : public IDropTarget
{
public:
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** out) override { if (iid == IID_IUnknown || iid == IID_IDropTarget) { *out = this; return S_OK; } *out = nullptr; return E_NOINTERFACE; }
    ULONG STDMETHODCALLTYPE AddRef() override { return 2; }
    ULONG STDMETHODCALLTYPE Release() override { return 1; }

    HRESULT STDMETHODCALLTYPE DragEnter(IDataObject* data, DWORD, POINTL at, DWORD* effect) override
    {
        FORMATETC f{ CF_HDROP, nullptr, DVASPECT_CONTENT, -1, TYMED_HGLOBAL };
        const bool files = !g_out && data->QueryGetData(&f) == S_OK;
        _allowed = files ? (*effect & DROPEFFECT_LINK ? DROPEFFECT_LINK : *effect & DROPEFFECT_COPY) : DROPEFFECT_NONE;
        *effect = _allowed;
        if (_allowed)
        {
            if (g_heard && !g_proven) { g_proven = true; Save(); }
            KillTimer(g_window, TimerLeave);
            g_over = true;
            Say(data, 6 /*DROPIMAGE_LABEL*/, g_look.put);
        }
        else if (!g_out) { g_refused = true; g_near = false; }       // zaznaczony tekst, karta przeglądarki
        Update();
        if (Helper()) { POINT p{ at.x, at.y }; _helper->DragEnter(g_window, data, &p, *effect); }
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE DragOver(DWORD, POINTL at, DWORD* effect) override
    {
        *effect = _allowed;
        if (_helper) { POINT p{ at.x, at.y }; _helper->DragOver(&p, *effect); }
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE DragLeave() override
    {
        g_over = false;
        if (_helper) _helper->DragLeave();
        // bez pilnowania kursora (pasek zastępczy) półka zostaje jeszcze chwilę, żeby dało się wrócić
        if (!g_watching) { g_held = true; CloseSoon(700); }
        Update();
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE Drop(IDataObject* data, DWORD, POINTL at, DWORD* effect) override
    {
        g_over = g_near = false;
        *effect = _allowed;
        if (_helper) { POINT p{ at.x, at.y }; _helper->Drop(data, &p, *effect); }
        if (_allowed)
        {
            Add(Read(data), true);
            g_held = true;
            CloseSoon(1500);
        }
        Update();
        return S_OK;
    }

private:
    bool Helper() { if (!_helper) (void)CoCreateInstance(CLSID_DragDropHelper, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&_helper)); return _helper; }

    IDropTargetHelper* _helper = nullptr;
    DWORD _allowed = 0;
};

static Target g_target;

// Niewidoczny cel na czas ciągnięcia: sam nic nie przyjmuje, tylko sprawdza, czy to pliki. Resztę robi wysunięta półka.
class Scout final : public IDropTarget
{
public:
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** out) override { if (iid == IID_IUnknown || iid == IID_IDropTarget) { *out = this; return S_OK; } *out = nullptr; return E_NOINTERFACE; }
    ULONG STDMETHODCALLTYPE AddRef() override { return 2; }
    ULONG STDMETHODCALLTYPE Release() override { return 1; }
    HRESULT STDMETHODCALLTYPE DragEnter(IDataObject* data, DWORD, POINTL, DWORD* effect) override
    {
        FORMATETC f{ CF_HDROP, nullptr, DVASPECT_CONTENT, -1, TYMED_HGLOBAL };
        PostMessageW(g_window, MsgScout, data->QueryGetData(&f) == S_OK, 0);
        *effect = DROPEFFECT_NONE;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE DragOver(DWORD, POINTL, DWORD* effect) override { *effect = DROPEFFECT_NONE; return S_OK; }
    HRESULT STDMETHODCALLTYPE DragLeave() override { return S_OK; }
    HRESULT STDMETHODCALLTYPE Drop(IDataObject*, DWORD, POINTL, DWORD* effect) override { *effect = DROPEFFECT_NONE; return S_OK; }
};

static Scout g_scout;

// ------------------------------------------------------------------ wyciąganie z półki

// Lista plików dla innego programu; przechowuje też to, co dopisze do niej Windows (obraz przy kursorze, wynik upuszczenia).
class Files final : public IDataObject
{
public:
    explicit Files(std::vector<std::wstring> paths) : _paths(std::move(paths)) {}
    ~Files() { for (auto& e : _more) ReleaseStgMedium(&e.medium); }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** out) override { if (iid == IID_IUnknown || iid == IID_IDataObject) { *out = this; AddRef(); return S_OK; } *out = nullptr; return E_NOINTERFACE; }
    ULONG STDMETHODCALLTYPE AddRef() override { return (ULONG)InterlockedIncrement(&_refs); }
    ULONG STDMETHODCALLTYPE Release() override { const LONG n = InterlockedDecrement(&_refs); if (!n) delete this; return (ULONG)n; }

    HRESULT STDMETHODCALLTYPE GetData(FORMATETC* f, STGMEDIUM* m) override
    {
        *m = {};
        if (f->cfFormat == CF_HDROP && f->tymed & TYMED_HGLOBAL)
        {
            std::wstring all;
            for (auto& p : _paths) { all += p; all += L'\0'; }
            all += L'\0';
            HGLOBAL h = GlobalAlloc(GHND, sizeof(DROPFILES) + all.size() * sizeof(wchar_t));
            if (!h) return E_OUTOFMEMORY;
            auto* d = (DROPFILES*)GlobalLock(h);
            d->pFiles = sizeof(DROPFILES);
            d->fWide = TRUE;
            memcpy(d + 1, all.data(), all.size() * sizeof(wchar_t));
            GlobalUnlock(h);
            m->tymed = TYMED_HGLOBAL;
            m->hGlobal = h;
            return S_OK;
        }
        for (auto& e : _more) if (e.format.cfFormat == f->cfFormat && e.format.tymed & f->tymed) return Copy(e.format.cfFormat, e.medium, *m);
        return DV_E_FORMATETC;
    }
    HRESULT STDMETHODCALLTYPE GetDataHere(FORMATETC*, STGMEDIUM*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE QueryGetData(FORMATETC* f) override
    {
        if (f->cfFormat == CF_HDROP) return f->tymed & TYMED_HGLOBAL ? S_OK : DV_E_TYMED;
        for (auto& e : _more) if (e.format.cfFormat == f->cfFormat && e.format.tymed & f->tymed) return S_OK;
        return DV_E_FORMATETC;
    }
    HRESULT STDMETHODCALLTYPE GetCanonicalFormatEtc(FORMATETC*, FORMATETC* out) override { out->ptd = nullptr; return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE SetData(FORMATETC* f, STGMEDIUM* m, BOOL release) override
    {
        STGMEDIUM mine{};
        if (release) mine = *m; else if (const HRESULT hr = Copy(f->cfFormat, *m, mine); FAILED(hr)) return hr;
        for (auto& e : _more) if (e.format.cfFormat == f->cfFormat) { ReleaseStgMedium(&e.medium); e = { *f, mine }; e.format.ptd = nullptr; return S_OK; }
        _more.push_back({ *f, mine });
        _more.back().format.ptd = nullptr;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE EnumFormatEtc(DWORD direction, IEnumFORMATETC** out) override
    {
        *out = nullptr;
        if (direction != DATADIR_GET) return E_NOTIMPL;
        std::vector<FORMATETC> all{ { CF_HDROP, nullptr, DVASPECT_CONTENT, -1, TYMED_HGLOBAL } };
        for (auto& e : _more) all.push_back(e.format);
        return SHCreateStdEnumFmtEtc((UINT)all.size(), all.data(), out);
    }
    HRESULT STDMETHODCALLTYPE DAdvise(FORMATETC*, DWORD, IAdviseSink*, DWORD*) override { return OLE_E_ADVISENOTSUPPORTED; }
    HRESULT STDMETHODCALLTYPE DUnadvise(DWORD) override { return OLE_E_ADVISENOTSUPPORTED; }
    HRESULT STDMETHODCALLTYPE EnumDAdvise(IEnumSTATDATA**) override { return OLE_E_ADVISENOTSUPPORTED; }

    // Co program docelowy zrobił z plikami. Eksplorator przy przenoszeniu mówi o tym tylko tędy.
    DWORD Result(const wchar_t* format)
    {
        FORMATETC f{ (CLIPFORMAT)RegisterClipboardFormatW(format), nullptr, DVASPECT_CONTENT, -1, TYMED_HGLOBAL };
        STGMEDIUM m{};
        if (FAILED(GetData(&f, &m))) return 0;
        const auto* v = (const DWORD*)GlobalLock(m.hGlobal);
        const DWORD r = v ? *v : 0;
        GlobalUnlock(m.hGlobal);
        ReleaseStgMedium(&m);
        return r;
    }

private:
    struct Extra { FORMATETC format; STGMEDIUM medium; };

    static HRESULT Copy(CLIPFORMAT format, const STGMEDIUM& from, STGMEDIUM& to)
    {
        to = from;
        to.pUnkForRelease = nullptr;
        if (from.tymed == TYMED_HGLOBAL) return (to.hGlobal = (HGLOBAL)OleDuplicateData(from.hGlobal, format, GHND)) ? S_OK : E_OUTOFMEMORY;
        if (from.tymed == TYMED_ISTREAM) { from.pstm->AddRef(); return S_OK; }
        if (from.tymed == TYMED_ISTORAGE) { from.pstg->AddRef(); return S_OK; }
        return DV_E_TYMED;
    }

    LONG _refs = 1;
    std::vector<std::wstring> _paths;
    std::vector<Extra> _more;
};

class Source final : public IDropSource
{
public:
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** out) override { if (iid == IID_IUnknown || iid == IID_IDropSource) { *out = this; return S_OK; } *out = nullptr; return E_NOINTERFACE; }
    ULONG STDMETHODCALLTYPE AddRef() override { return 2; }
    ULONG STDMETHODCALLTYPE Release() override { return 1; }
    HRESULT STDMETHODCALLTYPE QueryContinueDrag(BOOL escape, DWORD keys) override
    {
        if (escape) return DRAGDROP_S_CANCEL;
        // przycisk, który był już widziany jako wciśnięty, a teraz nie jest: puszczony, nawet gdy wiadomość o tym poszła gdzie indziej
        const bool down = GetAsyncKeyState(GetSystemMetrics(SM_SWAPBUTTON) ? VK_RBUTTON : VK_LBUTTON) < 0, gone = _seen && !down;
        _seen |= down;
        return keys & MK_LBUTTON && !gone ? S_OK : DRAGDROP_S_DROP;
    }
    // przeciąganie ma własną pętlę wiadomości - ruch półki nie zależy od tego, czy przepuści ona zegary
    HRESULT STDMETHODCALLTYPE GiveFeedback(DWORD) override { if (g_watching) Watch(); if (g_animating) Frame(); return DRAGDROP_S_USEDEFAULTCURSORS; }

private:
    bool _seen = false;
};

// Przeciąganie aż do puszczenia przycisku. true: ktoś te pliki przyjął.
static bool Drag(std::vector<std::wstring> paths, HBITMAP picture, DWORD allowed)
{
    auto* data = new Files(std::move(paths));
    IDragSourceHelper* helper = nullptr;
    if (picture && SUCCEEDED(CoCreateInstance(CLSID_DragDropHelper, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&helper))) && helper)
    {
        BITMAP b{};
        GetObjectW(picture, sizeof b, &b);
        SHDRAGIMAGE image{ { b.bmWidth, b.bmHeight }, { b.bmWidth / 2, b.bmHeight / 2 }, (HBITMAP)CopyImage(picture, IMAGE_BITMAP, 0, 0, LR_CREATEDIBSECTION), CLR_NONE };
        if (image.hbmpDragImage && FAILED(helper->InitializeFromBitmap(&image, data))) DeleteObject(image.hbmpDragImage);
        helper->Release();
    }
    Source source;
    DWORD effect = 0;
    const HRESULT hr = DoDragDrop(data, &source, allowed, &effect);
    const bool taken = hr == DRAGDROP_S_DROP && (effect || data->Result(L"Performed DropEffect") || data->Result(L"Logical Performed DropEffect"));
    data->Release();
    return taken;
}

static void TakeOut(std::vector<int> ids)
{
    std::vector<std::wstring> paths;
    HBITMAP picture = nullptr;
    for (auto& i : g_items) if (std::find(ids.begin(), ids.end(), i.id) != ids.end()) { paths.push_back(i.path); if (!picture) picture = i.picture; }
    if (paths.empty()) return;
    g_out = true;
    g_held = false;
    KillTimer(g_window, TimerLeave);
    Update();       // półka zwija się, żeby nie zasłaniać miejsca docelowego
    const bool taken = Drag(std::move(paths), picture, DROPEFFECT_COPY | DROPEFFECT_MOVE | DROPEFFECT_LINK);
    g_out = false;
    g_hot = g_press = -1;
    if (taken) Remove(ids); else Update();
}

// ------------------------------------------------------------------ dymek z pełną ścieżką

static std::wstring g_tipText;

static void Tip(const std::wstring& text)
{
    KillTimer(g_window, TimerTip);
    if (g_tip && IsWindowVisible(g_tip)) ShowWindow(g_tip, SW_HIDE);
    g_tipText = text;
    if (!text.empty()) SetTimer(g_window, TimerTip, 700, nullptr);
}

static void TipShow()
{
    if (g_tipText.empty() || g_out || g_handing) return;
    if (!g_tip) g_tip = CreateWindowExW(WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE, TipClass, L"", WS_POPUP, 0, 0, 1, 1, nullptr, nullptr, g_module, nullptr);
    if (!g_tip) return;
    POINT p{};
    GetCursorPos(&p);
    MONITORINFO mi{ sizeof mi, {}, {}, 0 };
    GetMonitorInfoW(MonitorFromPoint(p, MONITOR_DEFAULTTONEAREST), &mi);
    const HWND under = WindowFromPoint(p);
    const UINT dpi = GetDpiForWindow(under ? under : g_window);
    const float k = dpi ? (float)dpi / 96 : 1;
    HDC dc = CreateCompatibleDC(nullptr);
    gp::FontFamily family(g_look.font.c_str()), usual(L"Segoe UI");
    gp::Font font(family.IsAvailable() ? &family : &usual, 12.5f, gp::FontStyleRegular, gp::UnitPixel);
    gp::StringFormat f(gp::StringFormat::GenericTypographic());
    f.SetTrimming(gp::StringTrimmingEllipsisCharacter);
    gp::RectF box;
    {
        gp::Graphics g(dc);
        g.SetPageUnit(gp::UnitPixel);
        g.SetTextRenderingHint(gp::TextRenderingHintAntiAliasGridFit);
        g.MeasureString(g_tipText.c_str(), (INT)g_tipText.size(), &font, gp::RectF(0, 0, 420, 60), &f, &box);
    }
    const SIZE size{ (LONG)std::ceil((box.Width + 22) * k), (LONG)std::ceil((box.Height + 14) * k) };
    BITMAPINFO bi{};
    bi.bmiHeader = { sizeof(BITMAPINFOHEADER), size.cx, -size.cy, 1, 32, BI_RGB, 0, 0, 0, 0, 0 };
    BYTE* bits = nullptr;
    HBITMAP made = CreateDIBSection(dc, &bi, DIB_RGB_COLORS, (void**)&bits, nullptr, 0);
    if (made)
    {
        HGDIOBJ was = SelectObject(dc, made);
        {
            gp::Bitmap target(size.cx, size.cy, size.cx * 4, PixelFormat32bppPARGB, bits);
            gp::Graphics g(&target);
            g.SetSmoothingMode(gp::SmoothingModeAntiAlias);
            g.SetTextRenderingHint(gp::TextRenderingHintAntiAliasGridFit);
            g.ScaleTransform(k, k);
            gp::GraphicsPath edge;
            Round(edge, 0.5f, 0.5f, box.Width + 20, box.Height + 12, 8);
            gp::SolidBrush back(Tint(g_look.back, 1)), text(Tint(g_look.text, 1));
            gp::Pen pen(Tint(g_look.border, 1));
            g.FillPath(&back, &edge);
            g.DrawPath(&pen, &edge);
            g.DrawString(g_tipText.c_str(), (INT)g_tipText.size(), &font, gp::RectF(10, 6, box.Width + 2, box.Height + 2), &f, &text);
        }
        GdiFlush();
        POINT zero{}, at{ min<LONG>(p.x + (LONG)(10 * k), mi.rcWork.right - size.cx - 4), p.y + (LONG)(20 * k) };
        if (at.y + size.cy > mi.rcWork.bottom) at.y = p.y - size.cy - (LONG)(8 * k);
        BLENDFUNCTION blend{ AC_SRC_OVER, 0, 255, AC_SRC_ALPHA };
        UpdateLayeredWindow(g_tip, nullptr, &at, (SIZE*)&size, dc, &zero, 0, &blend, ULW_ALPHA);
        ShowWindow(g_tip, SW_SHOWNOACTIVATE);
        SelectObject(dc, was);
        DeleteObject(made);
    }
    DeleteDC(dc);
}

#include "boards.inl"

// ------------------------------------------------------------------ mysz

static int SlotAt(int px, int py, bool& close)
{
    close = false;
    if (g_open.x < 0.7 || g_items.empty()) return -1;
    const Shape s = Now();
    const float x = (float)(px / g_scale), y = (float)(py / g_scale), left = s.x + (s.w - min((float)g_wide.x, Most())) / 2 + Pad - g_scroll, top = s.y + s.h - PanelH + Pad;
    if (x < s.x || x > s.x + s.w || y < top || y > top + TileH || x < left) return -1;
    const int i = (int)((x - left) / TileW);
    const auto slots = Slots();
    if (i >= (int)slots.size()) return -1;
    close = slots[(size_t)i].kind == Slot::File && x - left - i * TileW > TileW - 28 && y - top < 26;
    return i;
}

static void Hover(int slot, bool close)
{
    if (slot == g_hot && close == g_hotClose) return;
    g_hot = slot;
    g_hotClose = close;
    if (!g_animating) Paint();
}

static void Released(int slot, bool close)
{
    const auto slots = Slots();
    if (slot < 0 || slot >= (int)slots.size()) return;
    const Place p = slots[(size_t)slot];
    std::vector<int> ids;
    if (p.kind == Slot::Clear) for (auto& i : g_items) ids.push_back(i.id);
    else if (p.kind == Slot::File && close) ids.push_back(g_items[(size_t)p.index].id);
    if (!ids.empty()) Remove(ids);
}

static std::vector<std::wstring> g_texts;
static void Slide(bool on);

// Wiadomość od Watted.
static void Told(const std::wstring& text)
{
    static bool first = true;
    bool boards = false, slide = std::exchange(first, false) || g_slide;
    for (size_t at = 0; at < text.size();)
    {
        size_t end = text.find(L'\n', at);
        if (end == text.npos) end = text.size();
        const std::wstring line = text.substr(at, end - at);
        at = end + 1;
        const size_t tab = line.find(L'\t');
        if (tab == line.npos) continue;
        const std::wstring key = line.substr(0, tab), v = line.substr(tab + 1);
        const float number = (float)_wtof(v.c_str());
        const std::pair<const wchar_t*, gp::ARGB*> colors[] = { { L"back", &g_look.back }, { L"border", &g_look.border }, { L"text", &g_look.text }, { L"muted", &g_look.muted }, { L"accent", &g_look.accent }, { L"hover", &g_look.hover }, { L"on", &g_look.on },
            { L"deskback", &g_look.deskBack }, { L"deskborder", &g_look.deskBorder } };
        for (auto [name, to] : colors) if (key == name && v.size() == 9) *to = (gp::ARGB)wcstoul(v.c_str() + 1, nullptr, 16);
        const std::pair<const wchar_t*, std::wstring*> words[] = { { L"drop", &g_look.drop }, { L"put", &g_look.put }, { L"all", &g_look.all }, { L"clear", &g_look.clear }, { L"font", &g_look.font },
            { L"pin", &g_look.pin }, { L"shelfempty", &g_look.shelfEmpty }, { L"pinsempty", &g_look.pinsEmpty }, { L"folderempty", &g_look.folderEmpty }, { L"foldergone", &g_look.folderGone } };
        for (auto [name, to] : words) if (key == name && !v.empty()) *to = v;
        if (key == L"radius") g_look.radius = std::clamp(number, 0.0f, 40.0f);
        else if (key == L"gap") g_look.gap = std::clamp(number, 0.0f, 60.0f);
        else if (key == L"shift") g_look.shift = std::clamp(number, -20.0f, 20.0f);
        else if (key == L"motion") g_look.motion = v == L"1";
        else if (key == L"locked") g_look.locked = v == L"1";
        else if (key == L"deskscale") g_look.deskScale = std::clamp(number, 0.5f, 3.0f);
        else if (key == L"owner") g_owner = (HWND)(ULONG_PTR)_wcstoui64(v.c_str(), nullptr, 10);
        else if (key == L"slide") slide = v == L"1";
        else if (key == L"boards") { boards = true; g_wanted.clear(); g_pins.clear(); }
        else if (key == L"board")
        {
            // rodzaj|folder|tytuł
            const size_t one = v.find(L'|'), two = one == v.npos ? one : v.find(L'|', one + 1);
            if (two == v.npos) continue;
            const std::wstring kind = v.substr(0, one), path = v.substr(one + 1, two - one - 1);
            if (kind == L"folder" && path.empty()) continue;
            g_wanted.push_back({ kind == L"folder" ? L"folder:" + path : kind, v.substr(two + 1), path, kind == L"shelf" ? BoardKind::Shelf : kind == L"pins" ? BoardKind::Pins : BoardKind::Folder });
        }
        else if (key == L"pinned") { if (!v.empty()) g_pins.push_back(v); }
        else if (key == L"remove") { for (auto& i : g_items) if (Same(i.path, v)) { const int id = i.id; Remove({ id }); break; } }
        else if (key == L"show") { g_showing = true; SetTimer(g_window, TimerShow, 2600, nullptr); }
    }
    Slide(slide);
    Update();
    if (g_seen.x > 0 && !g_animating) Paint();
    if (boards) Boards();
}

static LRESULT CALLBACK Proc(HWND h, UINT m, WPARAM w, LPARAM l)
{
    static const UINT taskbarBack = RegisterWindowMessageW(L"TaskbarCreated");
    switch (m)
    {
    case WM_TIMER:
        if (w == TimerAnim) Frame();
        else if (w == TimerWatch) Watch();
        else if (w == TimerHover) { KillTimer(h, w); if (!g_out) { g_held = true; Tidy(); Update(); } }
        else if (w == TimerBar) { RECT was = g_bar; Find(); if (g_barHook) KillTimer(h, w); if (!EqualRect(&was, &g_bar)) Update(); }
        else if (w == TimerPoll) Poll();
        else if (w == TimerTip) { KillTimer(h, w); TipShow(); }
        else if (w == TimerBoards) { KillTimer(h, w); Boards(); }
        else if (w == TimerFull) { KillTimer(h, w); Find(); Full(Filled()); Update(); }
        else if (w == TimerShow) { KillTimer(h, w); g_showing = false; Update(); }
        else if (w == TimerLeave)
        {
            KillTimer(h, w);
            if (g_tracking) return 0;       // kursor wrócił
            g_held = false;
            Update();
        }
        return 0;
    case WM_MOUSEMOVE:
    {
        const int x = GET_X_LPARAM(l), y = GET_Y_LPARAM(l);
        if (!g_tracking)
        {
            TRACKMOUSEEVENT t{ sizeof t, TME_LEAVE, h, 0 };
            g_tracking = TrackMouseEvent(&t);
            KillTimer(h, TimerLeave);
            if (!Opened()) SetTimer(h, TimerHover, 120, nullptr); else g_held = true;
        }
        if (g_press >= 0 && w & MK_LBUTTON && (std::abs(x - g_pressAt.x) > 4 * g_scale || std::abs(y - g_pressAt.y) > 4 * g_scale))
        {
            const auto slots = Slots();
            const Place p = slots[(size_t)min<size_t>((size_t)g_press, slots.size() - 1)];
            g_press = -1;
            std::vector<int> ids;
            if (p.kind == Slot::All) for (auto& i : g_items) ids.push_back(i.id);
            else if (p.kind == Slot::File) ids.push_back(g_items[(size_t)p.index].id);
            ReleaseCapture();
            if (!ids.empty()) TakeOut(ids);
            return 0;
        }
        bool close;
        const int slot = SlotAt(x, y, close);
        Hover(slot, close);
        return 0;
    }
    case WM_MOUSELEAVE:
        g_tracking = false;
        KillTimer(h, TimerHover);
        Hover(-1, false);
        CloseSoon(650);
        return 0;
    case WM_LBUTTONDOWN:
        if (!Opened()) { KillTimer(h, TimerHover); g_held = true; Tidy(); Update(); return 0; }
        g_press = SlotAt(GET_X_LPARAM(l), GET_Y_LPARAM(l), g_pressClose);
        g_pressAt = { GET_X_LPARAM(l), GET_Y_LPARAM(l) };
        if (g_press >= 0) SetCapture(h);
        return 0;
    case WM_LBUTTONUP:
    {
        bool close;
        const int slot = SlotAt(GET_X_LPARAM(l), GET_Y_LPARAM(l), close), was = g_press;
        g_press = -1;
        if (GetCapture() == h) ReleaseCapture();
        if (slot == was) Released(slot, close && g_pressClose);
        return 0;
    }
    case WM_LBUTTONDBLCLK:
    {
        bool close;
        const int slot = SlotAt(GET_X_LPARAM(l), GET_Y_LPARAM(l), close);
        const auto slots = Slots();
        if (slot >= 0 && !close && slots[(size_t)slot].kind == Slot::File) OpenPath(g_items[(size_t)slots[(size_t)slot].index].path);
        return 0;
    }
    case WM_MOUSEWHEEL:
    case WM_MOUSEHWHEEL:
        g_scroll -= (m == WM_MOUSEWHEEL ? 1 : -1) * GET_WHEEL_DELTA_WPARAM(w) / 120.0f * TileW;
        Update();
        return 0;
    case WM_MOUSEACTIVATE: return MA_NOACTIVATE;
    case WM_SETCURSOR: SetCursor(LoadCursorW(nullptr, IDC_ARROW)); return TRUE;
    case WM_DISPLAYCHANGE:
    case WM_DPICHANGED:
    case WM_SETTINGCHANGE:
        g_edgeKnown = false;
        Update();
        return 0;
    case WM_CLOSE: DestroyWindow(h); return 0;
    case WM_DESTROY: PostQuitMessage(0); return 0;
    case WM_COPYDATA:
    {
        // tylko odkłada: wiadomość potrafi przyjść w środku innej pracy, nawet w trakcie przeciągania
        const auto* c = (const COPYDATASTRUCT*)l;
        if (!c || c->dwData != Magic || c->cbData < 2 || c->cbData > 256 * 1024) return FALSE;
        g_texts.emplace_back((const wchar_t*)c->lpData, c->cbData / sizeof(wchar_t));
        PostMessageW(h, MsgText, 0, 0);
        return TRUE;
    }
    case MsgText:
        for (auto& t : std::exchange(g_texts, {})) Told(t);
        return 0;
    case MsgBoards:
        SetTimer(h, TimerBoards, 3000, nullptr);
        return 0;
    case MsgIcon:
    {
        const auto i = std::find_if(g_items.begin(), g_items.end(), [&](const Item& i) { return i.id == (int)w; });
        if (i == g_items.end()) { DeleteObject((HBITMAP)l); return 0; }
        if (i->picture) DeleteObject(i->picture);
        i->picture = (HBITMAP)l;
        if (g_seen.x > 0 && !g_animating) Paint();
        BoardsShelfPaint();
        return 0;
    }
    case MsgScout:
        g_scouted = true;
        Lay(false);
        if (w) { DragBegan(); Note(); Watch(); }
        return 0;
    case MsgBar:
        // Windows mówi, kiedy program zajął cały ekran - półka schodzi grze i filmowi z drogi
        if (w == ABN_FULLSCREENAPP)
        {
            Find();
            KillTimer(h, TimerFull);
            Full(l != 0 && Filled());
            if (l && !g_full) SetTimer(h, TimerFull, 700, nullptr);     // okno może się jeszcze powiększać
        }
        if (w == ABN_POSCHANGED) g_edgeKnown = false;
        Update();
        return 0;
    }
    if (m == taskbarBack) { Update(); if (!g_boards.empty()) SetTimer(h, TimerBoards, 1500, nullptr); return 0; }
    return DefWindowProcW(h, m, w, l);
}

static void Prepare()
{
    PWSTR folder = nullptr;
    if (SUCCEEDED(SHGetKnownFolderPath(FOLDERID_RoamingAppData, 0, nullptr, &folder))) { g_file = std::wstring(folder) + L"\\Watted"; CreateDirectoryW(g_file.c_str(), nullptr); g_file += L"\\shelf.txt"; }
    CoTaskMemFree(folder);
    HANDLE f = CreateFileW(g_file.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr);
    if (f == INVALID_HANDLE_VALUE) return;
    std::string raw(256 * 1024, 0);
    DWORD got = 0;
    if (!ReadFile(f, raw.data(), (DWORD)raw.size(), &got, nullptr)) got = 0;
    CloseHandle(f);
    const std::wstring text = got ? ToWide(raw.data(), (int)got) : L"";
    std::vector<std::wstring> paths;
    for (size_t at = 0; at < text.size();)
    {
        size_t end = text.find(L'\n', at);
        if (end == text.npos) end = text.size();
        std::wstring line = text.substr(at, end - at);
        at = end + 1;
        if (line == L"#1") g_proven = true; else if (!line.empty() && line[0] != L'#') paths.push_back(std::move(line));
    }
    Add(paths, false);
}

static HWINEVENTHOOK g_hooks[2];
static APPBARDATA g_appbar;
static ULONG_PTR g_paint;

static bool Open()
{
    // poprzedni program (np. po nagłym zamknięciu Watted) ustępuje
    if (HWND old = FindWindowW(ClassName, nullptr)) { PostMessageW(old, WM_CLOSE, 0, 0); for (int i = 0; i < 40 && IsWindow(old); i++) Sleep(25); }
    gp::GdiplusStartupInput input;
    if (gp::GdiplusStartup(&g_paint, &input, nullptr) != gp::Ok) return false;

    WNDCLASSW c{};
    c.style = CS_DBLCLKS;
    c.lpfnWndProc = Proc;
    c.hInstance = g_module;
    c.lpszClassName = ClassName;
    RegisterClassW(&c);
    c.lpfnWndProc = [](HWND h, UINT m, WPARAM w, LPARAM l) -> LRESULT { return m == WM_MOUSEACTIVATE ? MA_NOACTIVATE : DefWindowProcW(h, m, w, l); };
    c.lpszClassName = StripClass;
    RegisterClassW(&c);
    c.lpszClassName = TipClass;
    RegisterClassW(&c);
    g_window = CreateWindowExW(WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE, ClassName, L"Watted", WS_POPUP, 0, 0, 1, 1, nullptr, nullptr, g_module, nullptr);
    if (!g_window) return false;
    Find();
    Prepare();
    RegisterDragDrop(g_window, &g_target);
    g_ready = true;
    return true;
}

// Półka nad paskiem: nasłuch i sprawdzanie przycisku działają tylko, gdy jest włączona.
static void Slide(bool on)
{
    if (on == g_slide) return;
    g_slide = on;
    if (on)
    {
        if (!g_proven && (g_strip = CreateWindowExW(WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE, StripClass, L"Watted", WS_POPUP, 0, 0, 1, 1, nullptr, nullptr, g_module, nullptr)))
        {
            SetLayeredWindowAttributes(g_strip, 0, 1, LWA_ALPHA);
            RegisterDragDrop(g_strip, &g_scout);
            PollIn(100);
        }
        g_appbar.cbSize = sizeof g_appbar;
        g_appbar.hWnd = g_window;
        g_appbar.uCallbackMessage = MsgBar;
        SHAppBarMessage(ABM_NEW, &g_appbar);     // bez zajmowania miejsca: tylko wiadomości o pełnym ekranie
        g_hooks[0] = SetWinEventHook(EVENT_SYSTEM_CAPTURESTART, EVENT_SYSTEM_CAPTURESTART, nullptr, OnEvent, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        g_hooks[1] = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, nullptr, OnEvent, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        return;
    }
    for (auto& h : g_hooks) if (h) { UnhookWinEvent(h); h = nullptr; }
    if (g_appbar.hWnd) { SHAppBarMessage(ABM_REMOVE, &g_appbar); g_appbar = {}; }
    if (g_strip) { RevokeDragDrop(g_strip); DestroyWindow(g_strip); g_strip = nullptr; }
    for (UINT_PTR t : { TimerWatch, TimerPoll, TimerHover, TimerLeave, TimerShow, TimerFull }) KillTimer(g_window, t);
    g_watching = g_near = g_over = g_held = g_showing = g_full = g_heard = g_pressed = g_scouted = false;
}

static void Close()
{
    Slide(false);
    BoardsClose();
    if (IsWindow(g_window)) DestroyWindow(g_window);
    if (g_paint) gp::GdiplusShutdown(g_paint);
}

// "<pid Watted>"
int WINAPI wWinMain(HINSTANCE module, HINSTANCE, PWSTR line, int)
{
    g_module = module;
    if (FAILED(OleInitialize(nullptr)) || !Open()) return 1;

    // koniec Watted to koniec półki i widżetów
    HANDLE owner = OpenProcess(SYNCHRONIZE, FALSE, (DWORD)_wtoi(line));
    for (bool run = true; run;)
    {
        if (MsgWaitForMultipleObjects(owner ? 1 : 0, &owner, FALSE, INFINITE, QS_ALLINPUT) == WAIT_OBJECT_0 && owner) break;
        for (MSG m; PeekMessageW(&m, nullptr, 0, 0, PM_REMOVE);)
        {
            if (m.message == WM_QUIT) { run = false; break; }
            TranslateMessage(&m);
            DispatchMessageW(&m);
        }
    }
    Close();
    ExitProcess(0);     // wątek ikon może jeszcze czekać na dysk sieciowy
}
