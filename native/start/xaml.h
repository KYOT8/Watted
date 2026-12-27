// Windows.UI.Xaml widziane z zewnątrz: potrzebne interfejsy i małe typy pomocnicze. Numery metod i identyfikatory pochodzą
// z metadanych Windows (Windows.winmd).
#pragma once

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <oleauto.h>
#include <ocidl.h>
#include <inspectable.h>
#include <weakreference.h>
#include <winstring.h>
#include <xamlom.h>

#include <algorithm>
#include <atomic>
#include <cmath>
#include <memory>
#include <string>
#include <string_view>
#include <unordered_map>
#include <unordered_set>
#include <utility>
#include <vector>

// ------------------------------------------------------------------ drobiazgi

struct Lock
{
    SRWLOCK& l;
    explicit Lock(SRWLOCK& x) : l(x) { AcquireSRWLockExclusive(&l); }
    ~Lock() { ReleaseSRWLockExclusive(&l); }
    Lock(const Lock&) = delete;
    Lock& operator=(const Lock&) = delete;
};

template <class T> struct Ref
{
    T* p = nullptr;
    Ref() = default;
    ~Ref() { if (p) p->Release(); }
    Ref(const Ref&) = delete;
    Ref& operator=(const Ref&) = delete;
    T* operator->() const { return p; }
    explicit operator bool() const { return p != nullptr; }
};

struct Bstr
{
    BSTR s;
    explicit Bstr(const std::wstring& t) : s(SysAllocStringLen(t.data(), (UINT)t.size())) {}
    ~Bstr() { SysFreeString(s); }
    Bstr(const Bstr&) = delete;
    Bstr& operator=(const Bstr&) = delete;
};

static std::wstring_view View(BSTR s) { return s ? std::wstring_view(s, SysStringLen(s)) : std::wstring_view(); }

static std::wstring_view Trim(std::wstring_view t)
{
    while (!t.empty() && (t.front() == L' ' || t.front() == L'\r')) t.remove_prefix(1);
    while (!t.empty() && (t.back() == L' ' || t.back() == L'\r')) t.remove_suffix(1);
    return t;
}

static std::vector<std::wstring_view> Split(std::wstring_view t, wchar_t by)
{
    std::vector<std::wstring_view> r;
    size_t from = 0;
    for (;;)
    {
        size_t at = t.find(by, from);
        r.push_back(t.substr(from, at == t.npos ? t.npos : at - from));
        if (at == t.npos) return r;
        from = at + 1;
    }
}

// ------------------------------------------------------------------ interfejsy

static const IID IidDependencyObject = { 0x5c526665, 0xf60e, 0x4912, { 0xaf, 0x59, 0x5f, 0xe0, 0x68, 0x0f, 0x08, 0x9d } };
static const IID IidDependencyObject2 = { 0x29fed85d, 0x3d22, 0x43a1, { 0xad, 0xd0, 0x17, 0x02, 0x7c, 0x08, 0xb2, 0x12 } };
static const IID IidDependencyProperty = { 0x85b13970, 0x9bc4, 0x4e96, { 0xac, 0xf1, 0x30, 0xc8, 0xfd, 0x3d, 0x55, 0xc8 } };
static const IID IidDependencyPropertyStatics = { 0x49e5f28f, 0x8259, 0x4d5c, { 0xaa, 0xe0, 0x83, 0xd5, 0x6d, 0xbb, 0x68, 0xd9 } };
static const IID IidPropertyChanged = { 0x45883d16, 0x27bf, 0x4bc1, { 0xac, 0x26, 0x94, 0xc1, 0x60, 0x1f, 0x3a, 0x49 } };
static const IID IidUIElement = { 0x676d0be9, 0xb65c, 0x41c6, { 0xba, 0x40, 0x58, 0xcf, 0x87, 0xf2, 0x01, 0xc1 } };
static const IID IidGeneralTransform = { 0xa06798b7, 0xa2ec, 0x415f, { 0xad, 0xe2, 0xea, 0xde, 0x93, 0x33, 0xf2, 0xc7 } };
static const IID IidUIElement10 = { 0xd531c629, 0xad2c, 0x5f6b, { 0xad, 0xcf, 0xfb, 0x87, 0x28, 0x7d, 0x18, 0xd7 } };
static const IID IidFrameworkElement = { 0xa391d09b, 0x4a99, 0x4b7c, { 0x9d, 0x8d, 0x6f, 0xa5, 0xd0, 0x1f, 0x6f, 0xbf } };
static const IID IidPanel = { 0xa50a4bbd, 0x8361, 0x469c, { 0x90, 0xda, 0xe9, 0xa4, 0x0c, 0x74, 0x74, 0xdf } };
static const IID IidBorder = { 0x797c4539, 0x45bd, 0x4633, { 0xa0, 0x44, 0xbf, 0xb0, 0x2e, 0xf5, 0x17, 0x0f } };
static const IID IidImage = { 0x495b7402, 0x9af3, 0x4e50, { 0xaa, 0x90, 0x03, 0x38, 0x8f, 0x30, 0x86, 0xd2 } };
static const IID IidImageSource = { 0x737ef309, 0xea41, 0x4d96, { 0xa7, 0x1c, 0x98, 0xe9, 0x8e, 0xfc, 0xab, 0x07 } };
static const IID IidWriteableBitmap = { 0xbf0b7e6f, 0xdf7c, 0x4a85, { 0x84, 0x13, 0xa1, 0x21, 0x62, 0x85, 0x83, 0x5c } };
static const IID IidWriteableBitmapFactory = { 0x5563ebb1, 0x3ef2, 0x42c5, { 0x9c, 0x6d, 0x1c, 0xf5, 0xdc, 0xc0, 0x41, 0xff } };
static const IID IidBufferByteAccess = { 0x905a0fef, 0xbc53, 0x11df, { 0x8c, 0x49, 0x00, 0x1e, 0x4f, 0xc6, 0x86, 0xda } };
static const IID IidElements = { 0xb4c1e3ac, 0x8768, 0x5b9d, { 0xa6, 0x61, 0xf6, 0x33, 0x30, 0xb8, 0x50, 0x7b } }; // IVector<UIElement>
static const IID IidPointerArgs = { 0xda628f0a, 0x9752, 0x49e2, { 0xbd, 0xe2, 0x49, 0xec, 0xca, 0xb9, 0x19, 0x4d } };
static const IID IidRightTappedArgs = { 0x6834869d, 0x7bd5, 0x4033, { 0xb2, 0x37, 0x17, 0x2f, 0x79, 0xab, 0xe3, 0x93 } };
static const IID IidAutomationStatics = { 0xb618fd7b, 0x32d0, 0x4970, { 0x9c, 0x42, 0x7c, 0x03, 0x9a, 0xc7, 0xbe, 0x78 } };
static const IID IidStackPanel = { 0xb8ae8fe2, 0xd641, 0x4fd7, { 0x80, 0xb4, 0x74, 0x39, 0x20, 0x7d, 0x27, 0x98 } };
static const IID IidPointerHandler = { 0xe4385929, 0xc004, 0x4bcf, { 0x89, 0x70, 0x35, 0x94, 0x86, 0xe3, 0x9f, 0x88 } };
static const IID IidTappedHandler = { 0x2532a062, 0xf447, 0x4950, { 0x9c, 0x46, 0xf1, 0xe3, 0x4a, 0x2c, 0x22, 0x38 } };
static const IID IidLayoutHandler = { 0xc50898f6, 0xc536, 0x5f47, { 0x85, 0x83, 0x8b, 0x2c, 0x24, 0x38, 0xa1, 0x3b } }; // EventHandler<Object>
static const IID IidAgile = { 0x94ea2b94, 0xe9cc, 0x49e0, { 0xc0, 0xff, 0xee, 0x64, 0xca, 0x8f, 0x5b, 0x90 } };

static const IID IidWebView2 = { 0x59c47e46, 0xcc96, 0x525f, { 0xa1, 0x7c, 0x2c, 0x21, 0x3f, 0x98, 0x84, 0x47 } };

struct Size2 { float w, h; };
struct Rect4 { float x, y, w, h; };
struct Thick { double l, t, r, b; };

// Metoda po numerze w tablicy (6 pierwszych to IInspectable). Tak wołane są duże interfejsy, z których potrzeba kilku metod.
template <class... A> static HRESULT Call(IUnknown* o, int slot, A... a)
{
    return ((HRESULT(STDMETHODCALLTYPE*)(IUnknown*, A...))(*(void***)o)[slot])(o, a...);
}

struct DependencyObject : IInspectable
{
    virtual HRESULT STDMETHODCALLTYPE GetValue(IUnknown* property, IInspectable** value) = 0;
    virtual HRESULT STDMETHODCALLTYPE SetValue(IUnknown* property, IInspectable* value) = 0;
    virtual HRESULT STDMETHODCALLTYPE ClearValue(IUnknown* property) = 0;
    virtual HRESULT STDMETHODCALLTYPE ReadLocalValue(IUnknown* property, IInspectable** value) = 0;
};

struct DependencyObject2 : IInspectable
{
    virtual HRESULT STDMETHODCALLTYPE RegisterPropertyChangedCallback(IUnknown* property, IUnknown* callback, INT64* token) = 0;
    virtual HRESULT STDMETHODCALLTYPE UnregisterPropertyChangedCallback(IUnknown* property, INT64 token) = 0;
};

struct DependencyPropertyStatics : IInspectable
{
    virtual HRESULT STDMETHODCALLTYPE get_UnsetValue(IInspectable** value) = 0;
};

struct GeneralTransform : IInspectable
{
    virtual HRESULT STDMETHODCALLTYPE get_Inverse(IUnknown** value) = 0;
    virtual HRESULT STDMETHODCALLTYPE TransformPoint(Size2 point, Size2* result) = 0;
    virtual HRESULT STDMETHODCALLTYPE TryTransform(Size2 point, Size2* result, boolean* done) = 0;
    virtual HRESULT STDMETHODCALLTYPE TransformBounds(Rect4 rect, Rect4* result) = 0;
};

struct UIElement
{
    enum { PutOpacity = 10, PutHitTest = 20, Visibility = 21, RenderSize = 23, PointerPressed = 57, PointerMoved = 59, PointerReleased = 61, PointerExited = 65,
           PointerCanceled = 69, PointerWheel = 71, RightTapped = 79, TransformToVisual = 98 };
    static bool Visible(IUnknown* e) { INT32 v = 1; (void)Call(e, Visibility, &v); return v == 0; }
    static Size2 Size(IUnknown* e) { Size2 s{}; (void)Call(e, RenderSize, &s); return s; }
    static HRESULT ToRoot(IUnknown* e, IUnknown** t) { return Call(e, TransformToVisual, (IUnknown*)nullptr, t); }
};

struct FrameworkElement
{
    enum { PutWidth = 16, PutHeight = 18, PutHorizontal = 28, PutVertical = 30, GetMargin = 31, PutMargin = 32, AddLayoutUpdated = 49 };
};

// WebView2 z wyszukiwarki Windows.
struct WebView2
{
    enum { Core = 6, ExecuteScript = 9, AddNavigationCompleted = 21 };
    static bool Ready(IUnknown* w) { Ref<IUnknown> core; return SUCCEEDED(Call(w, Core, &core.p)) && core; }
    static HRESULT Run(IUnknown* w, HSTRING script) { Ref<IUnknown> pending; return Call(w, ExecuteScript, script, &pending.p); }
    static HRESULT WhenLoaded(IUnknown* w, IUnknown* handler) { INT64 token = 0; return Call(w, AddNavigationCompleted, handler, &token); }
};

// Delegat WinRT: po IUnknown stoi od razu Invoke.
struct PropertyChanged : IUnknown
{
    virtual HRESULT STDMETHODCALLTYPE Invoke(IUnknown* sender, IUnknown* property) = 0;
};
