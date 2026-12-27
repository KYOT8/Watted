// Widżety z plikami na pulpicie: półka (ta sama, co nad paskiem zadań), dowolne foldery i przypięte rzeczy.
//
// Należą do tego programu, bo przeciąganie plików w obie strony działa tylko między programami o tych samych uprawnieniach.
// Które są, gdzie stoją i jak wyglądają, mówi Watted; on też układa je razem z resztą widżetów i pokazuje ich menu.

enum class BoardKind { Shelf, Folder, Pins };
static constexpr const wchar_t* BoardClass = L"WattedBoard";
static constexpr UINT MsgList = WM_APP + 10, MsgFolder = WM_APP + 11, MsgPick = WM_APP + 12;
enum BoardTimer { BoardAnim = 1, BoardReload, BoardRetry, BoardAgain };
static constexpr int Columns = 4;
static constexpr float BoardW = 268, SideRoom = 18, TopRoom = 15, BottomRoom = 16, Cell = 58, Tall = 76, HeadH = 25, EmptyH = 38, BoardIcon = 32;
static constexpr size_t FolderMax = 60;

struct Board;

// Program potrafi stać na pulpicie tygodniami, więc każdy cel upuszczania żyje dokładnie tyle, co jego widżet.
class BoardTarget final : public IDropTarget
{
public:
    explicit BoardTarget(Board& board) : _b(board) {}
    ~BoardTarget() { Forget(); if (_helper) _helper->Release(); }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** out) override { if (iid == IID_IUnknown || iid == IID_IDropTarget) { *out = this; return S_OK; } *out = nullptr; return E_NOINTERFACE; }
    ULONG STDMETHODCALLTYPE AddRef() override { return 2; }
    ULONG STDMETHODCALLTYPE Release() override { return 1; }
    HRESULT STDMETHODCALLTYPE DragEnter(IDataObject* data, DWORD keys, POINTL at, DWORD* effect) override;
    HRESULT STDMETHODCALLTYPE DragOver(DWORD keys, POINTL at, DWORD* effect) override;
    HRESULT STDMETHODCALLTYPE DragLeave() override;
    HRESULT STDMETHODCALLTYPE Drop(IDataObject* data, DWORD keys, POINTL at, DWORD* effect) override;

private:
    enum class To { Nowhere, List, Order, Folder };
    void Aim(DWORD keys, POINTL at, DWORD* effect);
    void Forget();
    void Mark(bool over, int tile);

    Board& _b;
    IDataObject* _data = nullptr;
    IDropTarget* _inner = nullptr;          // folder, który przyjmie pliki: robi to sam Windows, jak w Eksploratorze
    std::wstring _innerPath;
    std::vector<std::wstring> _paths;
    IDropTargetHelper* _helper = nullptr;
    To _to = To::Nowhere;
    bool _files = false;
    DWORD _own = 0;                         // powłoka odmówiła, a to zwykłe pliki: kopiuje albo przenosi je ten program
};

struct Board
{
    std::wstring id, path, title;
    BoardKind kind = BoardKind::Folder;
    HWND window = nullptr;
    std::vector<Item> own;
    double scale = 1;
    HDC dc = nullptr;
    HBITMAP dib = nullptr;
    BYTE* bits = nullptr;
    SIZE size{};
    int hot = -1, press = -1, mark = -1;        // mark: folder pod przeciąganym plikiem
    bool hotClose = false, pressClose = false, hotHead = false, pressHead = false, pressed = false, moving = false, tracking = false, over = false, animating = false;
    POINT pressAt{}, grab{};
    Spring scroll;
    ULONGLONG last = 0, shown = 0, due = 0;     // due: kiedy odświeżyć listę
    HANDLE change = INVALID_HANDLE_VALUE, wait = nullptr;
    bool listing = false, again = false, missing = false, listed = false, dead = false;
    int busy = 0;                               // upuszczanie w toku: okno nie może zniknąć
    BoardTarget target{ *this };

    std::vector<Item>& Items() { return kind == BoardKind::Shelf ? g_items : own; }
    int Rows() { return ((int)Items().size() + Columns - 1) / Columns; }
    int Shown() const { return kind == BoardKind::Folder ? 2 : kind == BoardKind::Shelf ? 3 : 8; }
    float Head() const { return kind == BoardKind::Pins ? 0 : HeadH; }
    float Grid() { const int n = Rows(); return n ? (float)min(n, Shown()) * Tall : EmptyH; }
    float Height() { return TopRoom + Head() + Grid() + BottomRoom; }
    float MostScroll() { return (float)max(0, Rows() - Shown()) * Tall; }
};

struct Wanted { std::wstring id, title, path; BoardKind kind; };

static std::vector<Wanted> g_wanted;    // widżety, o które prosi Watted
static std::vector<std::wstring> g_pins;
static std::vector<std::unique_ptr<Board>> g_boards;
static bool g_late;                     // zmiana listy czeka na koniec przeciągania
static HWND g_owner;                    // okno Watted, do którego idą wiadomości
static constexpr UINT MsgPressed = WM_APP + 1;      // do Watted: ktoś kliknął w widżet (zamyka otwarte menu)
static Board* g_from;                   // widżet, z którego plik właśnie jest wyciągany
static std::wstring g_fromPath;
static bool g_sorted;                   // plik wrócił na swój widżet: zmiana kolejności, nie wyciągnięcie

static void BoardPaint(Board& b);
static void Boards();

// Wiadomość do Watted: wiersze, pola rozdzielone tabulatorem.
static bool Tell(const std::wstring& text)
{
    if (!g_owner) return false;
    COPYDATASTRUCT c{ Magic, (DWORD)(text.size() * sizeof(wchar_t)), (void*)text.data() };
    DWORD_PTR r = 0;
    return SendMessageTimeoutW(g_owner, WM_COPYDATA, (WPARAM)g_window, (LPARAM)&c, SMTO_ABORTIFHUNG, 1500, &r) && r;
}

static bool Same(const std::wstring& a, const std::wstring& b) { return CompareStringOrdinal(a.c_str(), -1, b.c_str(), -1, TRUE) == CSTR_EQUAL; }

// Nazwa bez końcówek, które na pulpicie też nie są pokazywane.
static std::wstring ShortName(const std::wstring& path)
{
    std::wstring n = NameOf(path);
    for (const wchar_t* end : { L".lnk", L".url", L".exe" }) if (n.size() > 4 && Same(n.substr(n.size() - 4), end)) return n.substr(0, n.size() - 4);
    return n;
}

static bool IsFolder(const std::wstring& path) { const DWORD a = GetFileAttributesW(path.c_str()); return a != INVALID_FILE_ATTRIBUTES && a & FILE_ATTRIBUTE_DIRECTORY; }

// ------------------------------------------------------------------ zawartość

// Ikony i miniatury tylko dla tego, co widać. Reszta folderu dostaje je przy przewijaniu.
static void BoardIcons(Board& b)
{
    if (b.kind == BoardKind::Shelf) return;     // te same, co na półce nad paskiem
    auto* w = new Work{ b.window, {}, (int)std::lround(BoardIcon * b.scale) };
    const int from = (int)(b.scroll.to / Tall) * Columns, to = from + b.Shown() * Columns;
    for (int n = from; n < to && n < (int)b.own.size(); n++) if (Item& i = b.own[(size_t)n]; !i.asked) { i.asked = true; w->list.push_back({ i.id, i.path }); }
    HANDLE t = w->list.empty() ? nullptr : CreateThread(nullptr, 0, LoadPictures, w, 0, nullptr);
    if (t) CloseHandle(t); else delete w;
}

// Rozmiar jest znany: Watted wyznacza miejsce i pokazuje okno. Zajęty czym innym dowie się za chwilę.
static void BoardReady(Board& b)
{
    if (b.kind == BoardKind::Folder && !b.listed) return;       // od razu w dobrej wysokości
    if (Tell(L"size\t" + b.id + L"\t" + std::to_wstring((ULONG_PTR)b.window) + L"\t" + std::to_wstring(b.size.cx) + L"\t" + std::to_wstring(b.size.cy))) KillTimer(b.window, BoardAgain);
    else SetTimer(b.window, BoardAgain, 1000, nullptr);
}

static bool BoardSize(Board& b)
{
    b.scroll.to = std::clamp(b.scroll.to, 0.0, (double)b.MostScroll());
    if (b.scroll.x > b.MostScroll()) b.scroll.Jump(b.MostScroll());
    const int w = (int)std::ceil(BoardW * b.scale), h = (int)std::ceil(b.Height() * b.scale);
    if (b.bits && w == b.size.cx && h == b.size.cy) { BoardPaint(b); return false; }
    if (!b.dc) b.dc = CreateCompatibleDC(nullptr);
    BITMAPINFO bi{};
    bi.bmiHeader = { sizeof(BITMAPINFOHEADER), w, -h, 1, 32, BI_RGB, 0, 0, 0, 0, 0 };
    BYTE* bits = nullptr;
    HBITMAP made = CreateDIBSection(b.dc, &bi, DIB_RGB_COLORS, (void**)&bits, nullptr, 0);
    if (!made) return false;
    SelectObject(b.dc, made);
    if (b.dib) DeleteObject(b.dib);
    b.dib = made;
    b.bits = bits;
    b.size = { w, h };
    BoardPaint(b);
    BoardReady(b);
    return true;
}

struct Entry { std::wstring path, name; ULONGLONG time; bool folder; };
struct Listing { std::vector<Entry> list; bool missing; };
struct ListWork { HWND window; std::wstring path; };

// Najnowsze na początku. Ukryte rzeczy i niedokończone pobierania się nie liczą.
static DWORD WINAPI ListFolder(void* p)
{
    auto* w = (ListWork*)p;
    auto* r = new Listing{};
    std::wstring at = w->path;
    if (at.back() != L'\\') at += L'\\';
    WIN32_FIND_DATAW d{};
    HANDLE h = FindFirstFileExW((at + L"*").c_str(), FindExInfoBasic, &d, FindExSearchNameMatch, nullptr, FIND_FIRST_EX_LARGE_FETCH);
    r->missing = h == INVALID_HANDLE_VALUE;
    if (!r->missing)
    {
        do
        {
            const std::wstring name = d.cFileName;
            if (name == L"." || name == L".." || d.dwFileAttributes & (FILE_ATTRIBUTE_HIDDEN | FILE_ATTRIBUTE_SYSTEM)) continue;
            const size_t dot = name.find_last_of(L'.');
            const std::wstring end = dot == name.npos ? L"" : name.substr(dot);
            bool part = false;
            for (const wchar_t* s : { L".crdownload", L".part", L".partial", L".tmp", L".download", L".opdownload" }) part |= Same(end, s);
            if (part) continue;
            auto time = [](const FILETIME& t) { return (ULONGLONG)t.dwHighDateTime << 32 | t.dwLowDateTime; };
            r->list.push_back({ at + name, ShortName(name), max(time(d.ftCreationTime), time(d.ftLastWriteTime)), (d.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0 });
        } while (FindNextFileW(h, &d));
        FindClose(h);
    }
    std::sort(r->list.begin(), r->list.end(), [](const Entry& a, const Entry& b) { return a.time != b.time ? a.time > b.time : CompareStringOrdinal(a.name.c_str(), -1, b.name.c_str(), -1, TRUE) == CSTR_LESS_THAN; });
    if (r->list.size() > FolderMax) r->list.resize(FolderMax);
    if (!PostMessageW(w->window, MsgList, 0, (LPARAM)r)) delete r;
    delete w;
    return 0;
}

static void BoardUnwatch(Board& b)
{
    if (b.wait) UnregisterWaitEx(b.wait, INVALID_HANDLE_VALUE);
    if (b.change != INVALID_HANDLE_VALUE) FindCloseChangeNotification(b.change);
    b.wait = nullptr;
    b.change = INVALID_HANDLE_VALUE;
}

static void BoardWatch(Board& b)
{
    if (b.change != INVALID_HANDLE_VALUE) return;
    b.change = FindFirstChangeNotificationW(b.path.c_str(), FALSE, FILE_NOTIFY_CHANGE_FILE_NAME | FILE_NOTIFY_CHANGE_DIR_NAME);
    if (b.change != INVALID_HANDLE_VALUE)
        RegisterWaitForSingleObject(&b.wait, b.change, [](void* h, BOOLEAN) { PostMessageW((HWND)h, MsgFolder, 0, 0); }, b.window, INFINITE, WT_EXECUTEONLYONCE);
}

static void BoardList(Board& b)
{
    if (b.kind != BoardKind::Folder) return;
    if (b.listing) { b.again = true; return; }
    b.listing = true;
    auto* w = new ListWork{ b.window, b.path };
    HANDLE t = CreateThread(nullptr, 0, ListFolder, w, 0, nullptr);
    if (t) CloseHandle(t); else { delete w; b.listing = false; }
}

static void BoardAnimate(Board& b)
{
    if (!g_look.motion || b.animating) return;
    b.animating = true;
    b.last = GetTickCount64();
    SetTimer(b.window, BoardAnim, 10, nullptr);
}

// Nowa lista: to, co już było, zostaje ze swoją ikoną.
static void BoardFill(Board& b, const std::vector<Entry>& list)
{
    std::vector<Item> next;
    size_t fresh = 0;
    for (auto& e : list)
    {
        const auto old = std::find_if(b.own.begin(), b.own.end(), [&](const Item& i) { return Same(i.path, e.path); });
        if (old != b.own.end())
        {
            next.push_back(*old);
            old->picture = nullptr;
            if (old->time != e.time) next.back().asked = false;     // plik się zmienił: stara ikona, dopóki nie przyjdzie nowa
        }
        else
        {
            Item i{ e.path, e.name, nullptr, g_nextId++, b.listed && g_look.motion ? GetTickCount64() + min<size_t>(fresh, 8) * 35 : 0 };
            next.push_back(std::move(i));
            fresh++;
        }
        Item& i = next.back();
        i.time = e.time;
        i.folder = e.folder;
        i.gone = b.kind == BoardKind::Pins && !Exists(e.path);
    }
    for (auto& i : b.own) if (i.picture) DeleteObject(i.picture);
    b.own = std::move(next);
    b.hot = b.press = -1;
    const bool first = !std::exchange(b.listed, true);
    if (!first && fresh) BoardAnimate(b);
    if (!BoardSize(b) && first) BoardReady(b);      // pusty folder ma od razu tyle miejsca, ile trzeba
    BoardIcons(b);
}

// Najbliższy termin wygrywa: ciągłe zapisy w folderze nie odkładają listy w nieskończoność.
static void BoardLater(Board& b, UINT ms)
{
    const ULONGLONG due = GetTickCount64() + ms;
    if (b.due && b.due <= due) return;
    b.due = due;
    SetTimer(b.window, BoardReload, ms, nullptr);
}

static void BoardPins(Board& b, const std::vector<std::wstring>& paths)
{
    std::vector<Entry> list;
    for (auto& p : paths) list.push_back({ p, ShortName(p), 0, IsFolder(p) });
    BoardFill(b, list);
}

static void PinsChanged(Board& b)
{
    std::wstring t = L"pins";
    for (auto& i : b.own) t += L"\n" + i.path;
    (void)Tell(t);
}

// ------------------------------------------------------------------ rysowanie

// Nazwa pod ikoną: do dwóch wierszy, na środku.
static void Label(gp::Graphics& g, const std::wstring& s, const gp::RectF& at, float size, const gp::Color& c, bool wrap, gp::StringAlignment align)
{
    gp::FontFamily family(g_look.font.c_str()), usual(L"Segoe UI");
    gp::Font font(family.IsAvailable() ? &family : &usual, size, gp::FontStyleRegular, gp::UnitPixel);
    gp::StringFormat f(gp::StringFormat::GenericTypographic());
    f.SetFormatFlags(gp::StringFormatFlagsLineLimit | (wrap ? 0 : gp::StringFormatFlagsNoWrap));
    f.SetAlignment(align);
    f.SetTrimming(gp::StringTrimmingEllipsisCharacter);
    gp::SolidBrush b(c);
    g.DrawString(s.c_str(), (INT)s.size(), &font, at, &f, &b);
}

static void BoardPaint(Board& b)
{
    if (!b.bits) return;
    ZeroMemory(b.bits, (size_t)b.size.cx * b.size.cy * 4);
    {
        gp::Bitmap target(b.size.cx, b.size.cy, b.size.cx * 4, PixelFormat32bppPARGB, b.bits);
        gp::Graphics g(&target);
        g.SetSmoothingMode(gp::SmoothingModeAntiAlias);
        g.SetPixelOffsetMode(gp::PixelOffsetModeHalf);
        g.SetInterpolationMode(gp::InterpolationModeHighQualityBicubic);
        g.SetTextRenderingHint(gp::TextRenderingHintAntiAliasGridFit);
        g.ScaleTransform((float)b.scale, (float)b.scale);
        const float h = b.Height(), line = b.over ? 1.6f : 1;
        gp::GraphicsPath edge;
        Round(edge, line / 2, line / 2, BoardW - line, h - line, 16);
        gp::SolidBrush back(gp::Color(g_look.deskBack));
        gp::Pen pen(b.over ? gp::Color(g_look.accent) : gp::Color(g_look.deskBorder), line);
        g.FillPath(&back, &edge);
        g.DrawPath(&pen, &edge);

        if (b.Head() > 0) Label(g, b.title, gp::RectF(SideRoom, TopRoom - 1, BoardW - 2 * SideRoom, 18), 13, gp::Color(b.hotHead ? g_look.text : g_look.muted), false, gp::StringAlignmentNear);
        const float top = TopRoom + b.Head();
        auto& items = b.Items();
        if (items.empty())
        {
            const bool ready = b.over;
            const std::wstring& say = b.kind == BoardKind::Shelf ? g_look.shelfEmpty : b.kind == BoardKind::Pins ? g_look.pinsEmpty : b.missing ? g_look.folderGone : g_look.folderEmpty;
            if (b.listed || b.kind != BoardKind::Folder)
            {
                const bool icon = b.kind != BoardKind::Folder;
                if (icon && b.kind == BoardKind::Shelf) ShelfIcon(g, SideRoom, top + 6, 24, gp::Color(ready ? g_look.accent : g_look.muted));
                else if (icon) Lines(g, SideRoom, top + 6, 24, gp::Color(g_look.accent), { { { 12, 5 }, { 12, 19 } }, { { 5, 12 }, { 19, 12 } } });
                const float x = SideRoom + (icon ? 36 : 0);
                Label(g, say, gp::RectF(x, top + 1, BoardW - SideRoom - x, 36), 13.5f, gp::Color(ready ? g_look.text : g_look.muted), true, gp::StringAlignmentNear);
            }
        }
        else
        {
            g.SetClip(gp::RectF(0, top, BoardW, b.Grid()));
            const float from = (float)b.scroll.x;
            for (int n = 0; n < (int)items.size(); n++)
            {
                const Item& i = items[(size_t)n];
                const float x = SideRoom + (float)(n % Columns) * Cell, y = top + (float)(n / Columns) * Tall - from;
                if (y + Tall < top || y > top + b.Grid()) continue;
                const bool hot = b.hot == n && !g_from, taken = g_from == &b && Same(i.path, g_fromPath);
                if (hot || b.mark == n)
                {
                    gp::GraphicsPath tile;
                    Round(tile, x + 0.5f, y + 0.5f, Cell - 1, Tall - 1, 10);
                    gp::SolidBrush hover(gp::Color(g_look.hover));
                    g.FillPath(&hover, &tile);
                    if (b.mark == n) { gp::Pen into(gp::Color(g_look.accent), 1.6f); g.DrawPath(&into, &tile); }
                }
                const double fade = i.gone ? 0.4 : taken ? 0.35 : 1;
                const double age = g_look.motion && i.born ? std::clamp(((double)GetTickCount64() - (double)i.born) / 260.0, 0.0, 1.0) : 1, e = 1 + 1.4 * std::pow(age - 1, 3) + 0.4 * std::pow(age - 1, 2);
                const float size = BoardIcon * (float)(0.5 + 0.5 * e), ix = x + (Cell - size) / 2, iy = y + 7 + (BoardIcon - size) / 2;
                if (i.picture) Picture(g, i.picture, ix, iy, size, fade * min(1.0, age * 2));
                else if (i.folder) Lines(g, ix + 4, iy + 4, size - 8, Tint(g_look.muted, fade), { { { 3.5f, 18.5f }, { 3.5f, 5.5f }, { 9.5f, 5.5f }, { 11.5f, 8 }, { 20.5f, 8 }, { 20.5f, 18.5f }, { 3.5f, 18.5f } } });
                else Lines(g, ix + 4, iy + 4, size - 8, Tint(g_look.muted, fade), { { { 6, 3.5f }, { 14, 3.5f }, { 19, 8.5f }, { 19, 20.5f }, { 6, 20.5f }, { 6, 3.5f } }, { { 14, 3.5f }, { 14, 8.5f }, { 19, 8.5f } } });
                Label(g, i.name, gp::RectF(x + 2, y + 43, Cell - 4, 30), 11, Tint(g_look.text, fade), true, gp::StringAlignmentCenter);
                if (hot && b.kind == BoardKind::Shelf)
                {
                    const float cx = x + Cell - 20, cy = y + 3;
                    if (b.hotClose) { gp::SolidBrush c(gp::Color(g_look.accent)); g.FillEllipse(&c, cx, cy, 17.0f, 17.0f); }
                    Lines(g, cx + 3, cy + 3, 11, gp::Color(b.hotClose ? g_look.on : g_look.muted), { { { 5, 5 }, { 19, 19 } }, { { 19, 5 }, { 5, 19 } } }, 3.4f);
                }
            }
            g.ResetClip();
            // ile jest jeszcze niżej
            if (const float most = b.MostScroll(); most > 0)
            {
                const float tall = b.Grid() - 8, part = max(18.0f, tall * (float)b.Shown() / (float)b.Rows()), at = top + 4 + (tall - part) * (float)(b.scroll.x / most);
                gp::GraphicsPath bar;
                Round(bar, BoardW - 9, at, 3, part, 1.5f);
                gp::SolidBrush c(Tint(g_look.muted, b.tracking ? 0.9 : 0.45));
                g.FillPath(&c, &bar);
            }
        }
    }
    GdiFlush();
    POINT zero{};
    const double in = !b.shown ? 0 : g_look.motion ? std::clamp((double)(GetTickCount64() - b.shown) / 240.0, 0.0, 1.0) : 1;
    BLENDFUNCTION blend{ AC_SRC_OVER, 0, (BYTE)std::lround(255 * in), AC_SRC_ALPHA };
    UpdateLayeredWindow(b.window, nullptr, nullptr, &b.size, b.dc, &zero, 0, &blend, ULW_ALPHA);
}

static void BoardFrame(Board& b)
{
    const ULONGLONG now = GetTickCount64();
    if (now == b.last) return;
    b.scroll.Step(min(0.05, (now - b.last) / 1000.0), 420, 38);
    b.last = now;
    bool born = b.shown && now < b.shown + 280;
    for (auto& i : b.Items()) born |= i.born && now < i.born + 280;
    BoardPaint(b);
    if (!b.scroll.Rest() || (born && g_look.motion)) return;
    b.animating = false;
    KillTimer(b.window, BoardAnim);
}

static void BoardScroll(Board& b)
{
    BoardIcons(b);
    if (g_look.motion) { BoardAnimate(b); return; }
    b.scroll.Jump(b.scroll.to);
    BoardPaint(b);
}

// Półka się zmieniła: jej widżet pokazuje to samo.
static void BoardsShelf()
{
    for (auto& b : g_boards) if (b->kind == BoardKind::Shelf && b->window) { b->hot = b->press = -1; Tip(L""); BoardAnimate(*b); BoardSize(*b); }
}

static void BoardsShelfPaint() { for (auto& b : g_boards) if (b->kind == BoardKind::Shelf && b->window && !b->animating) BoardPaint(*b); }

// ------------------------------------------------------------------ mysz

static int BoardTile(Board& b, int px, int py, bool& close)
{
    close = false;
    const float x = (float)(px / b.scale) - SideRoom, y = (float)(py / b.scale) - TopRoom - b.Head();
    if (x < 0 || x >= Columns * Cell || y < 0 || y >= b.Grid()) return -1;
    const float in = y + (float)b.scroll.x;
    const int n = (int)(in / Tall) * Columns + (int)(x / Cell);
    if (n >= (int)b.Items().size()) return -1;
    close = b.kind == BoardKind::Shelf && std::fmod(x, Cell) > Cell - 22 && std::fmod(in, Tall) < 22;
    return n;
}

static bool BoardHead(Board& b, int px, int py) { return b.kind == BoardKind::Folder && py / b.scale < TopRoom + 19 && py / b.scale > TopRoom - 5 && px / b.scale > SideRoom - 4 && px / b.scale < BoardW - SideRoom; }

static void BoardHover(Board& b, int tile, bool close, bool head)
{
    if (tile == b.hot && close == b.hotClose && head == b.hotHead) return;
    const bool other = tile != b.hot;
    b.hot = tile;
    b.hotClose = close;
    b.hotHead = head;
    if (other && !g_from) Tip(tile >= 0 ? b.Items()[(size_t)tile].path : L"");
    if (!b.animating) BoardPaint(b);
}

// Otwieranie w tle: program na dysku sieciowym potrafi długo się zbierać.
static void OpenPath(const std::wstring& path)
{
    AllowSetForegroundWindow(ASFW_ANY);
    auto* p = new std::wstring(path);
    HANDLE t = CreateThread(nullptr, 0, [](void* a) -> DWORD
    {
        auto* p = (std::wstring*)a;
        if (SUCCEEDED(CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED | COINIT_DISABLE_OLE1DDE)))
        {
            const size_t at = p->find_last_of(L'\\');
            const std::wstring folder = at == p->npos ? L"" : p->substr(0, at + 1);
            SHELLEXECUTEINFOW e{};
            e.cbSize = sizeof e;
            e.fMask = SEE_MASK_NOASYNC;
            e.lpFile = p->c_str();
            e.lpDirectory = folder.empty() ? nullptr : folder.c_str();
            e.nShow = SW_SHOWNORMAL;
            ShellExecuteExW(&e);
            CoUninitialize();
        }
        delete p;
        return 0;
    }, p, 0, nullptr);
    if (t) CloseHandle(t); else delete p;
}

static void BoardOpen(Board& b, int n)
{
    auto& items = b.Items();
    if (n < 0 || n >= (int)items.size()) return;
    Item& i = items[(size_t)n];
    i.gone = !Exists(i.path);
    if (!i.gone) OpenPath(i.path);
    else if (b.kind == BoardKind::Folder) BoardList(b);
    BoardPaint(b);
}

static void BoardTake(Board& b, int n)
{
    auto& items = b.Items();
    if (n < 0 || n >= (int)items.size()) return;
    Item& i = items[(size_t)n];
    if (!Exists(i.path)) { i.gone = true; BoardPaint(b); return; }
    const int id = i.id;
    const std::wstring path = i.path;
    HBITMAP picture = i.picture ? (HBITMAP)CopyImage(i.picture, IMAGE_BITMAP, 0, 0, LR_CREATEDIBSECTION) : nullptr;
    const std::wstring board = b.id;
    g_from = &b;
    g_fromPath = path;
    g_sorted = false;
    b.hot = -1;
    Tip(L"");
    BoardPaint(b);
    // z półki plik schodzi po wyciągnięciu, z folderu jedzie jak w Eksploratorze, a przypięty zostaje na miejscu
    const bool shelf = b.kind == BoardKind::Shelf;
    if (shelf) { g_out = true; Update(); } else { g_handing = true; DragBegan(); }
    const bool taken = Drag({ path }, picture, DROPEFFECT_COPY | DROPEFFECT_LINK | (b.kind == BoardKind::Pins ? 0 : DROPEFFECT_MOVE));
    g_out = g_handing = false;
    g_from = nullptr;
    if (picture) DeleteObject(picture);
    if (shelf) { if (taken && !g_sorted) Remove({ id }); else Update(); }
    // w trakcie przeciągania Watted mógł ten widżet zamknąć
    for (auto& now : g_boards) if (now->id == board && now->window)
    {
        now->mark = -1;
        now->over = false;
        if (now->kind == BoardKind::Folder) BoardLater(*now, 300);
        BoardPaint(*now);
    }
    if (std::exchange(g_late, false)) Boards();
}

// ------------------------------------------------------------------ upuszczanie

static std::wstring FolderOf(const std::wstring& path)
{
    const size_t at = path.find_last_not_of(L'\\', path.find_last_of(L'\\'));
    return at == path.npos ? L"" : path.substr(0, at + 1);
}

// To samo, co robi Eksplorator: na tym samym dysku przenosi, między dyskami kopiuje, Ctrl i Shift wybierają.
static DWORD Usual(const std::vector<std::wstring>& paths, const std::wstring& to, DWORD keys, DWORD allowed)
{
    if (paths.empty() || !IsFolder(to)) return 0;
    for (auto& p : paths) if (p.size() < 3 || p.size() >= MAX_PATH || Same(p, to) || Same(to.substr(0, p.size() + 1), p + L"\\")) return 0;      // folder nie wejdzie sam w siebie
    const bool move = !(keys & MK_CONTROL) && (keys & MK_SHIFT || Same(paths[0].substr(0, 3), to.substr(0, 3)));
    return move && allowed & DROPEFFECT_MOVE ? DROPEFFECT_MOVE : allowed & DROPEFFECT_COPY;
}

struct Errand { std::wstring from, to; bool move; };

static void Carry(const std::vector<std::wstring>& paths, const std::wstring& to, bool move)
{
    auto* e = new Errand{ {}, to + L'\0', move };
    for (auto& p : paths) { e->from += p; e->from += L'\0'; }
    e->from += L'\0';
    HANDLE t = CreateThread(nullptr, 0, [](void* p) -> DWORD
    {
        auto* e = (Errand*)p;
        SHFILEOPSTRUCTW op{};
        op.wFunc = e->move ? FO_MOVE : FO_COPY;
        op.pFrom = e->from.c_str();
        op.pTo = e->to.c_str();
        op.fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMMKDIR;
        (void)SHFileOperationW(&op);
        delete e;
        return 0;
    }, e, 0, nullptr);
    if (t) CloseHandle(t); else delete e;
}

// Wynik dla programu, z którego przyszły pliki. Przeniesione zostały już tutaj - on nie ma niczego kasować.
static void Result(IDataObject* data, const wchar_t* format, DWORD effect)
{
    HGLOBAL h = GlobalAlloc(GHND, sizeof(DWORD));
    if (!h) return;
    *(DWORD*)GlobalLock(h) = effect;
    GlobalUnlock(h);
    FORMATETC f{ (CLIPFORMAT)RegisterClipboardFormatW(format), nullptr, DVASPECT_CONTENT, -1, TYMED_HGLOBAL };
    STGMEDIUM m{};
    m.tymed = TYMED_HGLOBAL;
    m.hGlobal = h;
    if (FAILED(data->SetData(&f, &m, TRUE))) GlobalFree(h);
}

static IDropTarget* TargetOf(const std::wstring& path)
{
    IShellItem* item = nullptr;
    IDropTarget* t = nullptr;
    if (SUCCEEDED(SHCreateItemFromParsingName(path.c_str(), nullptr, IID_PPV_ARGS(&item))) && item)
    {
        if (FAILED(item->BindToHandler(nullptr, BHID_SFViewObject, IID_PPV_ARGS(&t))) || !t) (void)item->BindToHandler(nullptr, BHID_SFUIObject, IID_PPV_ARGS(&t));
        item->Release();
    }
    return t;
}

void BoardTarget::Forget()
{
    if (_inner) { _inner->DragLeave(); _inner->Release(); _inner = nullptr; }
    _innerPath.clear();
    if (_data) { _data->Release(); _data = nullptr; }
    _paths.clear();
    _to = To::Nowhere;
}

void BoardTarget::Mark(bool over, int tile)
{
    if (_b.over == over && _b.mark == tile) return;
    _b.over = over;
    _b.mark = tile;
    if (!_b.animating) BoardPaint(_b);
}

// Dokąd trafi plik w tym miejscu: do folderu pod kursorem, do folderu widżetu, na listę albo na nowe miejsce w kolejności.
void BoardTarget::Aim(DWORD keys, POINTL at, DWORD* effect)
{
    const DWORD allowed = *effect;
    POINT p{ at.x, at.y };
    ScreenToClient(_b.window, &p);
    bool close;
    const int n = BoardTile(_b, p.x, p.y, close);
    auto& items = _b.Items();
    const bool own = g_from == &_b, folder = n >= 0 && _b.kind != BoardKind::Shelf && items[(size_t)n].folder && !items[(size_t)n].gone && !(g_from && Same(items[(size_t)n].path, g_fromPath));
    To to = To::Nowhere;
    std::wstring path;
    if (folder) { to = To::Folder; path = items[(size_t)n].path; }
    else if (_b.kind == BoardKind::Folder) { if (!own && !_b.missing) { to = To::Folder; path = _b.path; } }
    else if (own) to = To::Order;
    else if (_files && !(_b.kind == BoardKind::Shelf && g_out)) to = To::List;
    // plik, który już tam leży, nie ma dokąd jechać (chyba że ma powstać kopia)
    if (to == To::Folder && !(keys & MK_CONTROL) && !_paths.empty() && std::all_of(_paths.begin(), _paths.end(), [&](const std::wstring& p) { return Same(FolderOf(p), FolderOf(path + L"\\x")); })) to = To::Nowhere;

    if (to == To::Folder)
    {
        if (_inner && Same(_innerPath, path)) (void)_inner->DragOver(keys, at, effect);
        else
        {
            if (_inner) { _inner->DragLeave(); _inner->Release(); }
            Say(_data, -1, L"");
            _innerPath = path;
            _inner = TargetOf(path);
            if (!_inner || FAILED(_inner->DragEnter(_data, keys, at, effect))) *effect = DROPEFFECT_NONE;
        }
        _own = *effect == DROPEFFECT_NONE ? Usual(_paths, path, keys, allowed) : 0;
        *effect |= _own;
    }
    else
    {
        if (_inner) { _inner->DragLeave(); _inner->Release(); _inner = nullptr; _innerPath.clear(); }
        *effect = to == To::Nowhere ? DROPEFFECT_NONE : allowed & DROPEFFECT_LINK ? DROPEFFECT_LINK : allowed & DROPEFFECT_COPY;
        if (to != _to) Say(_data, to == To::List ? 6 /*DROPIMAGE_LABEL*/ : to == To::Order ? 8 /*DROPIMAGE_NOIMAGE*/ : -1, to == To::List ? (_b.kind == BoardKind::Shelf ? g_look.put : g_look.pin) : L"");
        if (to == To::Order && n >= 0)
        {
            // od razu widać nową kolejność
            const auto from = std::find_if(items.begin(), items.end(), [](const Item& i) { return Same(i.path, g_fromPath); });
            const int was = (int)(from - items.begin());
            if (from != items.end() && was != n)
            {
                Item moved = *from;
                items.erase(from);
                items.insert(items.begin() + n, std::move(moved));
                BoardPaint(_b);
            }
        }
    }
    _to = to;
    Mark(*effect != DROPEFFECT_NONE && !folder && to != To::Order, folder && *effect != DROPEFFECT_NONE ? n : -1);
}

HRESULT BoardTarget::DragEnter(IDataObject* data, DWORD keys, POINTL at, DWORD* effect)
{
    Forget();
    (_data = data)->AddRef();
    FORMATETC f{ CF_HDROP, nullptr, DVASPECT_CONTENT, -1, TYMED_HGLOBAL };
    _files = data->QueryGetData(&f) == S_OK;
    if (_files) _paths = Read(data);
    Aim(keys, at, effect);
    if (!_helper) (void)CoCreateInstance(CLSID_DragDropHelper, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&_helper));
    if (_helper) { POINT p{ at.x, at.y }; _helper->DragEnter(_b.window, data, &p, *effect); }
    return S_OK;
}

HRESULT BoardTarget::DragOver(DWORD keys, POINTL at, DWORD* effect)
{
    if (!_data) { *effect = DROPEFFECT_NONE; return S_OK; }
    Aim(keys, at, effect);
    if (_helper) { POINT p{ at.x, at.y }; _helper->DragOver(&p, *effect); }
    return S_OK;
}

HRESULT BoardTarget::DragLeave()
{
    if (_helper) _helper->DragLeave();
    if (_data) Say(_data, -1, L"");
    Forget();
    Mark(false, -1);
    return S_OK;
}

HRESULT BoardTarget::Drop(IDataObject* data, DWORD keys, POINTL at, DWORD* effect)
{
    if (_helper) { POINT p{ at.x, at.y }; _helper->Drop(data, &p, *effect); }
    if (!_data) { *effect = DROPEFFECT_NONE; return S_OK; }
    Aim(keys, at, effect);
    const To to = _to;
    if (to == To::Folder && _own)
    {
        const bool move = _own == DROPEFFECT_MOVE;
        Carry(_paths, _innerPath, move);
        if (move) { Result(data, L"Performed DropEffect", DROPEFFECT_NONE); Result(data, L"Logical Performed DropEffect", DROPEFFECT_MOVE); }
        *effect = move ? DROPEFFECT_NONE : DROPEFFECT_COPY;
    }
    else if (to == To::Folder && _inner)
    {
        // kopiowanie, przenoszenie, pytanie o zastąpienie pliku i pasek postępu należą do Windows
        IDropTarget* inner = std::exchange(_inner, nullptr);
        _b.busy++;
        (void)inner->Drop(data, keys, at, effect);
        _b.busy--;
        inner->Release();
        if (_b.kind == BoardKind::Folder) BoardLater(_b, 300);
    }
    else if (to == To::Order)
    {
        g_sorted = true;
        if (_b.kind == BoardKind::Shelf) { Save(); Update(); } else PinsChanged(_b);
    }
    else if (to == To::List)
    {
        const auto paths = Read(data);
        if (_b.kind == BoardKind::Shelf) { Add(paths, true); Update(); }
        else
        {
            std::vector<std::wstring> all;
            for (auto& i : _b.own) all.push_back(i.path);
            for (auto& p : paths) if (all.size() < 32 && std::none_of(all.begin(), all.end(), [&](const std::wstring& a) { return Same(a, p); })) all.push_back(p);
            BoardPins(_b, all);
            PinsChanged(_b);
        }
    }
    else *effect = DROPEFFECT_NONE;
    Forget();
    Mark(false, -1);
    if (g_late && !g_from) SetTimer(g_window, TimerBoards, 50, nullptr);
    return S_OK;
}

// ------------------------------------------------------------------ okno

static double BoardScale(HWND h) { const UINT dpi = GetDpiForWindow(h); return (dpi ? dpi / 96.0 : 1) * g_look.deskScale; }

static LRESULT CALLBACK BoardProc(HWND h, UINT m, WPARAM w, LPARAM l)
{
    auto* b = (Board*)GetWindowLongPtrW(h, GWLP_USERDATA);
    if (!b) return DefWindowProcW(h, m, w, l);
    const int x = GET_X_LPARAM(l), y = GET_Y_LPARAM(l);
    bool close = false;
    switch (m)
    {
    case WM_MOUSEACTIVATE: return MA_NOACTIVATE;
    case WM_WINDOWPOSCHANGING:
        // zawsze pod innymi oknami
        if (auto* p = (WINDOWPOS*)l; !(p->flags & SWP_NOZORDER)) p->hwndInsertAfter = HWND_BOTTOM;
        break;
    case WM_WINDOWPOSCHANGED:
        if (((const WINDOWPOS*)l)->flags & SWP_SHOWWINDOW && !b->shown) { b->shown = GetTickCount64(); BoardPaint(*b); BoardAnimate(*b); }
        break;
    case WM_SETCURSOR:
    {
        POINT p{};
        GetCursorPos(&p);
        ScreenToClient(h, &p);
        const bool hand = b->moving ? false : BoardTile(*b, p.x, p.y, close) >= 0 || BoardHead(*b, p.x, p.y) || (b->Items().empty() && b->kind == BoardKind::Pins && p.y > (TopRoom - 6) * b->scale);
        SetCursor(LoadCursorW(nullptr, hand ? IDC_HAND : g_look.locked ? IDC_ARROW : IDC_SIZEALL));
        return TRUE;
    }
    case WM_MOUSEMOVE:
        if (!b->tracking) { TRACKMOUSEEVENT t{ sizeof t, TME_LEAVE, h, 0 }; b->tracking = TrackMouseEvent(&t); if (b->MostScroll() > 0) BoardPaint(*b); }
        if (b->pressed && w & MK_LBUTTON)
        {
            const bool far_ = std::abs(x - b->pressAt.x) > 4 * b->scale || std::abs(y - b->pressAt.y) > 4 * b->scale;
            if (b->press >= 0)
            {
                if (!far_) return 0;
                const int n = b->press;
                b->press = -1;
                b->pressed = false;
                ReleaseCapture();
                BoardTake(*b, n);
                return 0;
            }
            if (!b->moving && (!far_ || g_look.locked)) return 0;
            b->moving = true;
            POINT p{};
            GetCursorPos(&p);
            // miejsce z przyciąganiem do innych widżetów wyznacza Watted
            (void)Tell(L"move\t" + b->id + L"\t" + std::to_wstring(p.x - b->grab.x) + L"\t" + std::to_wstring(p.y - b->grab.y) + (GetKeyState(VK_MENU) < 0 ? L"\t1" : L"\t0"));
            return 0;
        }
        {
            const int n = BoardTile(*b, x, y, close);
            BoardHover(*b, n, close, n < 0 && BoardHead(*b, x, y));
        }
        return 0;
    case WM_MOUSELEAVE:
        b->tracking = false;
        BoardHover(*b, -1, false, false);
        if (b->MostScroll() > 0) BoardPaint(*b);
        return 0;
    case WM_RBUTTONDOWN:
        Tip(L"");
        PostMessageW(g_owner, MsgPressed, 0, 0);
        return 0;
    case WM_LBUTTONDOWN:
        Tip(L"");
        PostMessageW(g_owner, MsgPressed, 0, 0);
        b->pressed = true;
        b->moving = false;
        b->press = BoardTile(*b, x, y, b->pressClose);
        b->pressHead = b->press < 0 && BoardHead(*b, x, y);
        b->pressAt = { x, y };
        b->grab = { x, y };
        SetCapture(h);
        return 0;
    case WM_LBUTTONUP:
    {
        if (!b->pressed) return 0;
        const bool moved = b->moving, head = b->pressHead && BoardHead(*b, x, y);
        const int was = b->press, n = BoardTile(*b, x, y, close);
        b->pressed = b->moving = false;
        b->press = -1;
        if (GetCapture() == h) ReleaseCapture();
        if (moved) { (void)Tell(L"moved\t" + b->id); return 0; }
        if (was >= 0 && was == n)
        {
            if (b->pressClose && close) Remove({ b->Items()[(size_t)n].id }); else if (!b->pressClose) BoardOpen(*b, n);
        }
        else if (head) OpenPath(b->path);
        else if (was < 0 && b->kind == BoardKind::Pins && b->own.empty()) PostMessageW(h, MsgPick, 0, 0);
        return 0;
    }
    case WM_CAPTURECHANGED:
        if (b->moving) (void)Tell(L"moved\t" + b->id);
        b->pressed = b->moving = false;
        b->press = -1;
        return 0;
    case WM_RBUTTONUP:
    {
        const int n = BoardTile(*b, x, y, close);
        DWORD pid = 0;
        GetWindowThreadProcessId(g_owner, &pid);
        AllowSetForegroundWindow(pid);
        (void)Tell(L"menu\t" + b->id + L"\t" + (n >= 0 ? b->Items()[(size_t)n].path : L""));
        return 0;
    }
    case WM_MOUSEWHEEL:
        if (b->MostScroll() <= 0) return 0;
        b->scroll.to = std::clamp(std::round((b->scroll.to - GET_WHEEL_DELTA_WPARAM(w) / 120.0 * Tall) / Tall) * Tall, 0.0, (double)b->MostScroll());
        BoardHover(*b, -1, false, false);
        BoardScroll(*b);
        return 0;
    case WM_TIMER:
        if (w == BoardAnim) BoardFrame(*b);
        else if (w == BoardReload) { KillTimer(h, w); b->due = 0; BoardList(*b); }
        else if (w == BoardAgain) BoardReady(*b);
        else if (w == BoardRetry) { KillTimer(h, w); BoardWatch(*b); BoardList(*b); }
        return 0;
    case MsgFolder:
        // Windows zgłasza każdy zapis osobno: lista odświeża się, gdy w folderze zrobi się spokojniej
        if (b->wait) { UnregisterWaitEx(b->wait, nullptr); b->wait = nullptr; }
        if (b->change != INVALID_HANDLE_VALUE)
        {
            if (FindNextChangeNotification(b->change)) RegisterWaitForSingleObject(&b->wait, b->change, [](void* to, BOOLEAN) { PostMessageW((HWND)to, MsgFolder, 0, 0); }, h, INFINITE, WT_EXECUTEONLYONCE);
            else BoardUnwatch(*b);
        }
        BoardLater(*b, 500);
        return 0;
    case MsgPick:
        (void)Tell(L"pick\t" + b->id);
        return 0;
    case MsgList:
    {
        auto* r = (Listing*)l;
        b->listing = false;
        b->missing = r->missing;
        // folder na odłączonym dysku: wróci sam
        if (r->missing) { BoardUnwatch(*b); SetTimer(h, BoardRetry, 30000, nullptr); }
        const bool wait = g_from || b->busy;
        if (!wait) BoardFill(*b, r->list);
        // plik, który dopiero się zapisuje: jego miniatura będzie dobra za chwilę
        FILETIME t{};
        GetSystemTimeAsFileTime(&t);
        const ULONGLONG now = (ULONGLONG)t.dwHighDateTime << 32 | t.dwLowDateTime;
        const bool young = !r->list.empty() && r->list[0].time + 100000000ull > now;
        delete r;
        if (std::exchange(b->again, false) || wait) BoardLater(*b, 500); else if (young) BoardLater(*b, 5000);
        return 0;
    }
    case MsgIcon:
    {
        const auto i = std::find_if(b->own.begin(), b->own.end(), [&](const Item& i) { return i.id == (int)w; });
        if (i == b->own.end()) { DeleteObject((HBITMAP)l); return 0; }
        if (i->picture) DeleteObject(i->picture);
        i->picture = (HBITMAP)l;
        if (!b->animating) BoardPaint(*b);
        return 0;
    }
    case WM_DPICHANGED:
        b->scale = BoardScale(h);
        BoardSize(*b);
        return 0;
    case WM_CLOSE: return 0;
    case WM_DESTROY:
        // Eksplorator uruchomił się od nowa i zabrał pulpit razem z widżetami - Watted postawi je jeszcze raz
        RevokeDragDrop(h);
        SetWindowLongPtrW(h, GWLP_USERDATA, 0);
        BoardUnwatch(*b);
        b->window = nullptr;
        if (!std::exchange(b->dead, true)) PostMessageW(g_window, MsgBoards, 0, 0);
        return 0;
    }
    return DefWindowProcW(h, m, w, l);
}

static void BoardClose(Board& b)
{
    b.dead = true;
    if (b.window) DestroyWindow(b.window);
    for (auto& i : b.own) if (i.picture) DeleteObject(i.picture);
    b.own.clear();
    if (b.dc) { SelectObject(b.dc, GetStockObject(21 /*DEFAULT_BITMAP*/)); DeleteDC(b.dc); }
    if (b.dib) DeleteObject(b.dib);
    b.dc = nullptr;
    b.dib = nullptr;
    b.bits = nullptr;
}

static bool BoardMake(Board& b)
{
    static bool known = false;
    if (!known)
    {
        WNDCLASSW c{};
        c.lpfnWndProc = BoardProc;
        c.hInstance = g_module;
        c.lpszClassName = BoardClass;
        known = RegisterClassW(&c) != 0;
    }
    // właścicielem jest pulpit: widżet zostaje na miejscu także po "Pokaż pulpit" (Win+D)
    b.window = CreateWindowExW(WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, BoardClass, (L"Watted " + b.id).c_str(), WS_POPUP, 0, 0, 1, 1, FindWindowW(L"Progman", nullptr), nullptr, g_module, nullptr);
    if (!b.window) return false;
    SetWindowLongPtrW(b.window, GWLP_USERDATA, (LONG_PTR)&b);
    b.scale = BoardScale(b.window);
    RegisterDragDrop(b.window, &b.target);
    return true;
}

// Widżety według ostatniej listy od Watted. Zostają te same okna, zmienia się tylko to, co trzeba.
static void Boards()
{
    const HWND desktop = FindWindowW(L"Progman", nullptr);
    std::erase_if(g_boards, [&](auto& b)
    {
        if (!b->dead && GetWindow(b->window, GW_OWNER) == desktop && std::any_of(g_wanted.begin(), g_wanted.end(), [&](const Wanted& w) { return w.id == b->id; })) return false;
        if (g_from == b.get() || b->busy) { g_late = true; return false; }
        BoardClose(*b);
        return true;
    });
    for (auto& w : g_wanted)
    {
        const auto old = std::find_if(g_boards.begin(), g_boards.end(), [&](auto& b) { return b->id == w.id; });
        const bool made = old == g_boards.end();
        if (made)
        {
            auto add = std::make_unique<Board>();
            add->id = w.id;
            add->kind = w.kind;
            add->path = w.path;
            if (!BoardMake(*add)) continue;
            g_boards.push_back(std::move(add));
        }
        else if (!(*old)->window) continue;
        Board& b = made ? *g_boards.back() : **old;
        b.title = w.title;
        const double scale = BoardScale(b.window);
        if (std::fabs(scale - b.scale) > 0.001) for (auto& i : b.own) i.asked = false;
        b.scale = scale;
        if (b.kind == BoardKind::Pins)
        {
            bool same = !made && g_pins.size() == b.own.size();
            for (size_t i = 0; same && i < g_pins.size(); i++) same = Same(g_pins[i], b.own[i].path);
            if (!same) { BoardPins(b, g_pins); continue; }
        }
        if (!BoardSize(b)) BoardReady(b);       // Watted mógł w międzyczasie zacząć od nowa
        BoardIcons(b);
        if (b.kind == BoardKind::Folder && made) { BoardWatch(b); BoardList(b); }
    }
}

static void BoardsClose() { for (auto& b : g_boards) BoardClose(*b); g_boards.clear(); }
