#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#ifndef _WIN32_WINNT
#define _WIN32_WINNT 0x0600
#endif
#include <windows.h>
#include <objbase.h>
#include <shellapi.h>
#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cwchar>
#include <iterator>
#include <mutex>
#include <string>
#include <vector>

#include "vendor/PluginInterface.h"
#if __has_include("mark.h")
#include "mark.h"
#define BM_HAS_AGENT_MARK 1
#else
#define BM_HAS_AGENT_MARK 0
#endif

namespace {
constexpr std::uint32_t kMagic = 0x424D3033;
constexpr std::size_t kMappingSize = 128;
constexpr wchar_t kItemQuotaId[] = L"bm_agents_quota";
constexpr wchar_t kItemActiveId[] = L"bm_agents_active";
constexpr wchar_t kItemStatusId[] = L"bm_agents_status";

enum class ItemKind { Quota, Active, Status };

struct SharedState {
    std::uint32_t magic;              // 0
    std::uint32_t parentPid;           // 4
    volatile LONG shutdown;            // 8
    volatile LONG optionsRequests;     // 12
    volatile LONG clickRequests;       // 16
    std::uint8_t reserved[12];         // 20..31
    LONG quotaLeft, quotaTop, quotaRight, quotaBottom; // 32..47
    volatile LONG quotaStamp;          // 48
    std::uint8_t reserved2[12];        // 52..63
    LONG activeLeft, activeTop, activeRight, activeBottom; // 64..79
    volatile LONG activeStamp;         // 80
    std::uint8_t reserved3[12];        // 84..95
    volatile LONG primaryRemaining;    // 96, -1 unknown
    volatile LONG activeCount;         // 100, -1 unknown
    volatile LONG paddingDips;         // 104
    volatile LONG gapDips;             // 108
    volatile LONG fontPt;              // 112, 0 inherit
    volatile LONG animations;          // 116
    std::uint8_t reserved4[8];         // 120..127
};
static_assert(sizeof(SharedState) == kMappingSize, "mapping ABI must stay 128 bytes");
static_assert(offsetof(SharedState, magic) == 0 && offsetof(SharedState, parentPid) == 4, "mapping header ABI changed");
static_assert(offsetof(SharedState, shutdown) == 8 && offsetof(SharedState, optionsRequests) == 12 && offsetof(SharedState, clickRequests) == 16, "mapping request ABI changed");
static_assert(offsetof(SharedState, quotaLeft) == 32 && offsetof(SharedState, quotaStamp) == 48, "quota rect ABI changed");
static_assert(offsetof(SharedState, activeLeft) == 64 && offsetof(SharedState, activeStamp) == 80, "active rect ABI changed");
static_assert(offsetof(SharedState, primaryRemaining) == 96 && offsetof(SharedState, animations) == 116, "companion settings ABI changed");

std::atomic<bool> g_stop{false};
HMODULE g_module{};

int clamp_setting(LONG value, int lo, int hi, int fallback) {
    if (value < lo || value > hi) return fallback;
    return static_cast<int>(value);
}

COLORREF dim_color(COLORREF color, unsigned factor) {
    return RGB(GetRValue(color) * factor / 100,
               GetGValue(color) * factor / 100,
               GetBValue(color) * factor / 100);
}

double linear_channel(BYTE value) {
    const double c = value / 255.0;
    return c <= 0.04045 ? c / 12.92 : std::pow((c + 0.055) / 1.055, 2.4);
}

double relative_luminance(COLORREF color) {
    return 0.2126 * linear_channel(GetRValue(color)) +
           0.7152 * linear_channel(GetGValue(color)) +
           0.0722 * linear_channel(GetBValue(color));
}

COLORREF readable_blue_accent(bool darkMode) {
    const COLORREF background = darkMode ? RGB(48, 48, 48) : RGB(245, 245, 245);
    const COLORREF system = GetSysColor(COLOR_HOTLIGHT);
    const bool blueHue = GetBValue(system) > GetRValue(system) &&
                         GetBValue(system) * 10 >= GetGValue(system) * 9;
    const double systemLuminance = relative_luminance(system);
    const double backgroundLuminance = relative_luminance(background);
    const double systemContrast = (std::max(systemLuminance, backgroundLuminance) + 0.05) /
                                  (std::min(systemLuminance, backgroundLuminance) + 0.05);
    if (blueHue && systemContrast >= 3.0) return system;
    return darkMode ? RGB(88, 164, 255) : RGB(0, 88, 184);
}

struct SelectedFont {
    HDC dc{};
    HGDIOBJ old{};
    HFONT owned{};
    explicit SelectedFont(HDC target = nullptr) : dc(target) {}
    SelectedFont(const SelectedFont&) = delete;
    SelectedFont& operator=(const SelectedFont&) = delete;
    SelectedFont(SelectedFont&& other) noexcept : dc(other.dc), old(other.old), owned(other.owned) {
        other.dc = nullptr;
        other.old = nullptr;
        other.owned = nullptr;
    }
    ~SelectedFont() {
        if (dc && old) SelectObject(dc, old);
        if (owned) DeleteObject(owned);
    }
};

SelectedFont select_plugin_font(HDC dc, int fontPt, int hostDpi, int maxTextHeight = 0) {
    SelectedFont result{dc};
    if (fontPt <= 0 || !dc) return result;
    auto current = static_cast<HFONT>(GetCurrentObject(dc, OBJ_FONT));
    LOGFONTW lf{};
    if (!current || GetObjectW(current, sizeof(lf), &lf) != sizeof(lf)) return result;
    const int dpi = hostDpi > 0 ? hostDpi : std::max(1, GetDeviceCaps(dc, LOGPIXELSY));
    lf.lfHeight = -MulDiv(fontPt, dpi, 72);
    result.owned = CreateFontIndirectW(&lf);
    if (!result.owned) return result;
    result.old = SelectObject(dc, result.owned);
    if (!result.old || maxTextHeight <= 0) return result;
    TEXTMETRICW tm{};
    GetTextMetricsW(dc, &tm);
    if (tm.tmHeight - tm.tmInternalLeading <= maxTextHeight) return result;

    SelectObject(dc, result.old);
    DeleteObject(result.owned);
    result.owned = nullptr;
    result.old = nullptr;
    for (int candidate = maxTextHeight; candidate > 0; --candidate) {
        lf.lfHeight = -candidate;
        HFONT smaller = CreateFontIndirectW(&lf);
        if (!smaller) continue;
        HGDIOBJ old = SelectObject(dc, smaller);
        TEXTMETRICW smallerTm{};
        GetTextMetricsW(dc, &smallerTm);
        if (smallerTm.tmHeight - smallerTm.tmInternalLeading <= maxTextHeight) {
            result.owned = smaller;
            result.old = old;
            break;
        }
        SelectObject(dc, old);
        DeleteObject(smaller);
    }
    return result;
}

std::wstring executable_directory() {
    std::wstring path(32768, L'\0');
    const DWORD n = GetModuleFileNameW(g_module, path.data(), static_cast<DWORD>(path.size()));
    if (!n || n >= path.size()) return {};
    path.resize(n);
    const auto slash = path.find_last_of(L"\\/");
    if (slash == std::wstring::npos) return {};
    path.resize(slash + 1);
    return path;
}

std::wstring make_mapping_name(DWORD pid) {
    GUID guid{};
    if (FAILED(CoCreateGuid(&guid))) return {};
    wchar_t text[64]{};
    const int written = StringFromGUID2(guid, text, static_cast<int>(std::size(text)));
    if (written <= 1) return {};
    std::wstring name = L"Local\\BetterMonitorTM-" + std::to_wstring(pid) + L"-";
    for (int i = 0; i < written - 1; ++i) {
        const wchar_t ch = text[i];
        if (ch != L'{' && ch != L'}') name.push_back(ch);
    }
    return name;
}

class Plugin;

class Item final : public IPluginItem {
public:
    explicit Item(Plugin& owner, ItemKind kind) : owner_(owner), kind_(kind) {}
    const wchar_t* GetItemName() const override;
    const wchar_t* GetItemId() const override {
        switch (kind_) {
        case ItemKind::Quota: return kItemQuotaId;
        case ItemKind::Active: return kItemActiveId;
        case ItemKind::Status: return kItemStatusId;
        }
        return kItemStatusId;
    }
    const wchar_t* GetItemLableText() const override { return L""; }
    const wchar_t* GetItemValueText() const override { return L""; }
    const wchar_t* GetItemValueSampleText() const override {
        return kind_ == ItemKind::Quota ? L"100%" : (kind_ == ItemKind::Active ? L"999 agents" : L"100% / 999 active");
    }
    bool IsCustomDraw() const override { return true; }
    int GetItemWidth() const override { return 64; }
    int GetItemWidthEx(void* hdc) const override;
    void DrawItem(void* hdc, int x, int y, int w, int h, bool darkMode) override;
    int OnMouseEvent(MouseEventType type, int, int, void*, int) override;
private:
    friend class Plugin;
    Plugin& owner_;
    ItemKind kind_;
};

class Plugin final : public ITMPlugin {
public:
    Plugin() : quota_(*this, ItemKind::Quota), active_(*this, ItemKind::Active), status_(*this, ItemKind::Status) {}
    ~Plugin() {
        if (state_) InterlockedExchange(&state_->shutdown, 1);
        if (childProcess_) CloseHandle(childProcess_);
        if (state_) { UnmapViewOfFile(state_); state_ = nullptr; }
        if (mapping_) { CloseHandle(mapping_); mapping_ = nullptr; }
    }

    IPluginItem* GetItem(int index) override {
        if (index == 0) return &quota_;
        if (index == 1) return &active_;
        if (index == 2) return &status_;
        return nullptr;
    }
    void DataRequired() override {
        ensure_mapping();
        poll_and_start_helper();
    }
    const wchar_t* GetInfo(PluginInfoIndex index) override {
        switch (index) {
        case TMI_NAME: return L"BetterMonitor";
        case TMI_DESCRIPTION: return L"Agent quota and activity for BetterMonitor";
        case TMI_AUTHOR: return L"BetterMonitor";
        case TMI_COPYRIGHT: return L"Copyright (c) BetterMonitor";
        case TMI_VERSION: return L"0.3.0";
        case TMI_URL: return L"https://github.com/iceisnicehq/BetterMonitor";
        default: return L"";
        }
    }
    void OnInitialize(ITrafficMonitor* app) override {
        app_ = app;
        ensure_mapping();
    }
    void OnExtenedInfo(ExtendedInfoIndex index, const wchar_t* value) override {
        if (index == EI_DRAW_TASKBAR_WND) {
            taskbarPaint_.store(value && wcscmp(value, L"1") == 0, std::memory_order_relaxed);
        } else if (index == EI_LABEL_TEXT_COLOR || index == EI_VALUE_TEXT_COLOR) {
            if (value) {
                wchar_t* end{};
                const auto parsed = wcstoul(value, &end, 10);
                if (end != value) textColor_.store(static_cast<COLORREF>(parsed), std::memory_order_relaxed);
            }
        }
    }
    OptionReturn ShowOptionsDialog(void*) override {
        ensure_mapping();
        if (state_) InterlockedIncrement(&state_->optionsRequests);
        poll_and_start_helper();
        return OR_OPTION_UNCHANGED;
    }

    SharedState* state() const { return state_; }
    int width(HDC dc, ItemKind kind) const {
        if (!dc) return 64;
        const int font = setting(112, 0, 72, 0);
        const int hostDpi = dpi_taskbar(dc);
        const int cachedHeight = kind == ItemKind::Status ? statusHeight_.load(std::memory_order_relaxed) : 0;
        const bool cacheValid = cachedHeight > 0 && statusDpi_.load(std::memory_order_relaxed) == hostDpi;
        const int cachedQuotaHeight = kind == ItemKind::Quota ? quotaHeight_.load(std::memory_order_relaxed) : 0;
        const bool quotaCacheValid = cachedQuotaHeight > 0 && quotaDpi_.load(std::memory_order_relaxed) == hostDpi;
        auto selected = select_plugin_font(dc, font, hostDpi,
                                           cacheValid ? cachedHeight - dip_px(dc, 1) : 0);
        bool stackedLayout = cacheValid && statusStacked_.load(std::memory_order_relaxed);
        if (kind == ItemKind::Status && stackedLayout) {
            TEXTMETRICW tm{};
            GetTextMetricsW(dc, &tm);
            stackedLayout = cachedHeight >= dip_px(dc, 28) &&
                            tm.tmHeight - tm.tmInternalLeading <= cachedHeight / 2;
        }
        const int pad = dip_px(dc, setting(104, 0, 48, 4));
        const int gap = dip_px(dc, setting(108, 0, 48, 4));
        SIZE text{};
        if (kind == ItemKind::Quota) {
            const std::wstring value = L"100%";
            GetTextExtentPoint32W(dc, value.c_str(), static_cast<int>(value.size()), &text);
            const int diameter = cached_ring_diameter(dc, quotaCacheValid ? cachedQuotaHeight : 0, 20);
            return pad * 2 + diameter + gap + text.cx;
        }
        const int count = read_value(100);
        if (kind == ItemKind::Active) {
            const std::wstring value = active_label(count);
            GetTextExtentPoint32W(dc, value.c_str(), static_cast<int>(value.size()), &text);
            SIZE sample{};
            const std::wstring sampleText = L"999 agents";
            GetTextExtentPoint32W(dc, sampleText.c_str(), static_cast<int>(sampleText.size()), &sample);
            text.cx = std::max(text.cx, sample.cx);
            return pad * 2 + text.cx;
        }
        SIZE percentSize{};
        GetTextExtentPoint32W(dc, L"100%", 4, &percentSize);
        SIZE activeSize{};
        const std::wstring activeValue = status_active_label(count);
        GetTextExtentPoint32W(dc, activeValue.c_str(), static_cast<int>(activeValue.size()), &activeSize);
        SIZE activeSample{};
        GetTextExtentPoint32W(dc, L"999 active", 10, &activeSample);
        const int rightColumn = std::max({static_cast<int>(percentSize.cx), static_cast<int>(activeSize.cx), static_cast<int>(activeSample.cx)});
        int content = rightColumn;
        if (!stackedLayout) {
            SIZE fallbackSize{};
            const std::wstring fallback = L"100% / 999 active";
            GetTextExtentPoint32W(dc, fallback.c_str(), static_cast<int>(fallback.size()), &fallbackSize);
            const std::wstring actualFallback = L"100% / " + status_active_label(count);
            SIZE actualFallbackSize{};
            GetTextExtentPoint32W(dc, actualFallback.c_str(), static_cast<int>(actualFallback.size()), &actualFallbackSize);
            content = std::max({content, static_cast<int>(fallbackSize.cx), static_cast<int>(actualFallbackSize.cx)});
        }
        const int diameter = cached_ring_diameter(dc, cacheValid ? cachedHeight : dip_px(dc, 32), 36);
        return pad * 2 + diameter + gap + content;
    }
    static std::wstring active_label(int count) {
        if (count < 0) return L"-- agents";
        return std::to_wstring(count) + (count == 1 ? L" agent" : L" agents");
    }
    static std::wstring status_active_label(int count) {
        return (count < 0 ? std::wstring(L"--") : std::to_wstring(count)) + L" active";
    }
    int setting(std::size_t offset, int min, int max, int fallback) const {
        if (!state_) return fallback;
        const auto value = *reinterpret_cast<volatile LONG*>(reinterpret_cast<std::uint8_t*>(state_) + offset);
        return clamp_setting(value, min, max, fallback);
    }
    int read_value(std::size_t offset) const {
        if (!state_) return -1;
        return *reinterpret_cast<volatile LONG*>(reinterpret_cast<std::uint8_t*>(state_) + offset);
    }
    int font_pt() const { return setting(112, 0, 72, 0); }
    int dpi_taskbar(HDC dc) const {
        const int hostDpi = app_ ? app_->GetDPI(ITrafficMonitor::DPI_TASKBAR) : 0;
        return hostDpi > 0 ? hostDpi : (dc ? GetDeviceCaps(dc, LOGPIXELSX) : 96);
    }
    int dip_px(HDC dc, int dips) const { return MulDiv(dips, std::max(1, dpi_taskbar(dc)), 96); }
    int cached_ring_diameter(HDC dc, int h, int preferredDips) const {
        const int preferred = dip_px(dc, preferredDips);
        return h > 0 ? std::max(8, std::min(preferred, h - dip_px(dc, 1))) : preferred;
    }
    bool animations() const { return setting(116, 0, 1, 1) != 0; }
    int remaining() const { return read_value(96); }
    int active_count() const { return read_value(100); }
    void draw(Item& item, HDC dc, int x, int y, int w, int h, bool darkMode);
    int click() {
        ensure_mapping();
        if (state_) InterlockedIncrement(&state_->clickRequests);
        poll_and_start_helper();
        return 1;
    }
private:
    void ensure_mapping() {
        std::lock_guard<std::mutex> guard(mappingMutex_);
        if (state_ || g_stop.load(std::memory_order_relaxed)) return;
        const DWORD pid = GetCurrentProcessId();
        mappingName_ = make_mapping_name(pid);
        if (mappingName_.empty()) return;
        mapping_ = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0,
                                      static_cast<DWORD>(kMappingSize), mappingName_.c_str());
        if (!mapping_) return;
        state_ = static_cast<SharedState*>(MapViewOfFile(mapping_, FILE_MAP_ALL_ACCESS, 0, 0, kMappingSize));
        if (!state_) { CloseHandle(mapping_); mapping_ = nullptr; return; }
        ZeroMemory(state_, kMappingSize);
        state_->magic = kMagic;
        state_->parentPid = pid;
        state_->primaryRemaining = -1;
        state_->activeCount = -1;
        state_->paddingDips = 4;
        state_->gapDips = 4;
        state_->fontPt = 0;
        state_->animations = 1;
    }
    void poll_and_start_helper() {
        std::lock_guard<std::mutex> guard(helperMutex_);
        if (g_stop.load(std::memory_order_relaxed) || !state_) return;
        const ULONGLONG now = GetTickCount64();
        if (childProcess_) {
            if (WaitForSingleObject(childProcess_, 0) == WAIT_TIMEOUT) return;
            CloseHandle(childProcess_);
            childProcess_ = nullptr;
            if (now - childLaunchedAt_ > 15000) restartDelayMs_ = 250;
            else restartDelayMs_ = std::min(restartDelayMs_ * 2, 8000u);
            nextLaunchAt_ = now + restartDelayMs_;
        }
        if (now < nextLaunchAt_) return;
        const std::wstring exe = executable_directory() + L"BetterMonitor\\BetterMonitor.exe";
        const std::wstring args = L"\"" + exe + L"\" --trafficmonitor \"" + mappingName_ + L"\" " + std::to_wstring(GetCurrentProcessId());
        STARTUPINFOW si{};
        si.cb = sizeof(si);
        si.dwFlags = STARTF_USESHOWWINDOW;
        si.wShowWindow = SW_HIDE;
        PROCESS_INFORMATION pi{};
        std::vector<wchar_t> cmd(args.begin(), args.end());
        cmd.push_back(L'\0');
        nextLaunchAt_ = now + restartDelayMs_;
        if (CreateProcessW(exe.c_str(), cmd.data(), nullptr, nullptr, FALSE,
                           CREATE_NO_WINDOW, nullptr, nullptr, &si, &pi)) {
            CloseHandle(pi.hThread);
            childProcess_ = pi.hProcess;
            childLaunchedAt_ = now;
        } else {
            restartDelayMs_ = std::min(restartDelayMs_ * 2, 8000u);
            nextLaunchAt_ = now + restartDelayMs_;
        }
    }
    friend class Item;
    Item quota_;
    Item active_;
    Item status_;
    ITrafficMonitor* app_{};
    HANDLE mapping_{};
    SharedState* state_{};
    std::wstring mappingName_;
    HANDLE childProcess_{};
    ULONGLONG childLaunchedAt_{};
    ULONGLONG nextLaunchAt_{};
    unsigned restartDelayMs_{250};
    std::mutex mappingMutex_;
    std::mutex helperMutex_;
    std::atomic<bool> taskbarPaint_{false};
    std::atomic<int> statusHeight_{0};
    std::atomic<bool> statusStacked_{false};
    std::atomic<int> statusDpi_{0};
    std::atomic<int> quotaHeight_{0};
    std::atomic<int> quotaDpi_{0};
    std::atomic<COLORREF> textColor_{RGB(255,255,255)};
};

const wchar_t* Item::GetItemName() const {
    switch (kind_) {
    case ItemKind::Quota: return L"Agent quota";
    case ItemKind::Active: return L"Active agents";
    case ItemKind::Status: return L"Agent status";
    }
    return L"Agent status";
}
int Item::GetItemWidthEx(void* hdc) const { return owner_.width(static_cast<HDC>(hdc), kind_); }
int Item::OnMouseEvent(MouseEventType type, int, int, void*, int flags) {
    return type == MT_LCLICKED && (flags & MF_TASKBAR_WND) ? owner_.click() : 0;
}
void Item::DrawItem(void* hdc, int x, int y, int w, int h, bool darkMode) {
    owner_.draw(*this, static_cast<HDC>(hdc), x, y, w, h, darkMode);
}

void publish_rect(SharedState* state, bool quota, int x, int y, int w, int h) {
    if (!state) return;
    volatile LONG* stamp = quota ? &state->quotaStamp : &state->activeStamp;
    LONG* fields = quota ? &state->quotaLeft : &state->activeLeft;
    InterlockedExchange(stamp, 0);
    fields[0] = x; fields[1] = y; fields[2] = x + w; fields[3] = y + h;
    LONG tick = static_cast<LONG>(GetTickCount());
    InterlockedExchange(stamp, tick ? tick : 1);
}

void draw_ring(HDC dc, int cx, int cy, int diameter, int percent, COLORREF trackColor, COLORREF progressColor) {
    if (diameter < 8) return;
    const int inset = 1;
    const int left = cx - diameter / 2 + inset;
    const int top = cy - diameter / 2 + inset;
    const int right = cx + diameter / 2 - inset;
    const int bottom = cy + diameter / 2 - inset;
    const int penWidth = std::max(1, diameter / 12);
    HPEN track = CreatePen(PS_SOLID, penWidth, trackColor);
    HGDIOBJ oldPen = SelectObject(dc, track);
    HGDIOBJ oldBrush = SelectObject(dc, GetStockObject(HOLLOW_BRUSH));
    Ellipse(dc, left, top, right, bottom);
    if (percent >= 0) {
        HPEN progress = CreatePen(PS_SOLID, penWidth, progressColor);
        SelectObject(dc, progress);
        if (percent >= 100) {
            Ellipse(dc, left, top, right, bottom);
        } else if (percent > 0) {
            const int mx = (left + right) / 2, my = (top + bottom) / 2;
            const double angle = percent * 3.6 * 3.14159265358979323846 / 180.0;
            // Arc uses its endpoints as radial directions. A pixel-radius endpoint
            // quantizes 1% to the top pixel and can be mistaken for a full circle.
            constexpr double directionRadius = 4096.0;
            const int sx = mx;
            const int sy = my - static_cast<int>(directionRadius);
            const int ex = mx + static_cast<int>(std::lround(directionRadius * sin(angle)));
            const int ey = my - static_cast<int>(std::lround(directionRadius * cos(angle)));
            const int oldDirection = SetArcDirection(dc, AD_CLOCKWISE);
            Arc(dc, left, top, right, bottom, sx, sy, ex, ey);
            SetArcDirection(dc, oldDirection);
        }
        SelectObject(dc, track);
        DeleteObject(progress);
    }
    SelectObject(dc, oldBrush);
    SelectObject(dc, oldPen);
    DeleteObject(track);
}

void draw_mark(HDC dc, int left, int top, int size, COLORREF color, unsigned opacity = 255) {
#if BM_HAS_AGENT_MARK
    if (size <= 0) return;
    BITMAPINFO bmi{};
    bmi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    bmi.bmiHeader.biWidth = 24;
    bmi.bmiHeader.biHeight = -24;
    bmi.bmiHeader.biPlanes = 1;
    bmi.bmiHeader.biBitCount = 32;
    bmi.bmiHeader.biCompression = BI_RGB;
    void* bits{};
    HBITMAP bitmap = CreateDIBSection(dc, &bmi, DIB_RGB_COLORS, &bits, nullptr, 0);
    if (!bitmap || !bits) { if (bitmap) DeleteObject(bitmap); return; }
    auto* px = static_cast<std::uint32_t*>(bits);
    for (int i = 0; i < 24*24; ++i) {
        const unsigned a = kAgentMarkAlpha[i] * opacity / 255;
        px[i] = (a << 24) | ((GetRValue(color)*a/255) << 16) |
                ((GetGValue(color)*a/255) << 8) | (GetBValue(color)*a/255);
    }
    HDC mem = CreateCompatibleDC(dc);
    HGDIOBJ old = SelectObject(mem, bitmap);
    BLENDFUNCTION blend{AC_SRC_OVER, 0, 255, AC_SRC_ALPHA};
    AlphaBlend(dc, left, top, size, size, mem, 0, 0, 24, 24, blend);
    SelectObject(mem, old);
    DeleteDC(mem);
    DeleteObject(bitmap);
#else
    const int m = std::max(1, size / 3);
    HPEN p = CreatePen(PS_SOLID, std::max(1, size / 8), opacity < 255 ? dim_color(color, opacity * 100 / 255) : color);
    HGDIOBJ old = SelectObject(dc, p);
    MoveToEx(dc, left + m, top + m, nullptr);
    LineTo(dc, left + size - m, top + size - m);
    MoveToEx(dc, left + size - m, top + m, nullptr);
    LineTo(dc, left + m, top + size - m);
    SelectObject(dc, old);
    DeleteObject(p);
#endif
}

void Plugin::draw(Item& item, HDC dc, int x, int y, int w, int h, bool darkMode) {
    if (!dc) return;
    if (taskbarPaint_.load(std::memory_order_relaxed)) {
        if (item.kind_ == ItemKind::Quota) publish_rect(state_, true, x, y, w, h);
        else if (item.kind_ == ItemKind::Active) publish_rect(state_, false, x, y, w, h);
        else {
            publish_rect(state_, true, x, y, w, h);
            publish_rect(state_, false, x, y, w, h);
        }
    }
    const int savedDc = SaveDC(dc);
    if (!savedDc) return;
    IntersectClipRect(dc, x, y, x + w, y + h);
    const COLORREF color = GetTextColor(dc) == CLR_INVALID ? textColor_.load(std::memory_order_relaxed) : GetTextColor(dc);
    const int pad = dip_px(dc, setting(104, 0, 48, 4));
    const int gap = dip_px(dc, setting(108, 0, 48, 4));
    const int fontPtValue = font_pt();
    auto selected = select_plugin_font(dc, fontPtValue, dpi_taskbar(dc), std::max(1, h - dip_px(dc, 1)));
    const int savedBk = SetBkMode(dc, TRANSPARENT);
    const COLORREF savedColor = SetTextColor(dc, color);
    const int cy = y + h / 2;
    TEXTMETRICW tm{};
    GetTextMetricsW(dc, &tm);
    const int visibleFontHeight = tm.tmHeight - tm.tmInternalLeading;
    const bool statusCanStack = h >= dip_px(dc, 28) && visibleFontHeight <= h / 2;
    if (item.kind_ == ItemKind::Status && taskbarPaint_.load(std::memory_order_relaxed)) {
        statusHeight_.store(h, std::memory_order_relaxed);
        statusDpi_.store(dpi_taskbar(dc), std::memory_order_relaxed);
        statusStacked_.store(statusCanStack, std::memory_order_relaxed);
    }
    if (item.kind_ == ItemKind::Quota && taskbarPaint_.load(std::memory_order_relaxed)) {
        quotaHeight_.store(h, std::memory_order_relaxed);
        quotaDpi_.store(dpi_taskbar(dc), std::memory_order_relaxed);
    }
    if (item.kind_ != ItemKind::Active) {
        const int diameter = cached_ring_diameter(dc, h, item.kind_ == ItemKind::Status ? 36 : 20);
        const int left = x + pad;
        const int ringCx = left + diameter / 2;
        const int percent = remaining();
        COLORREF progressColor = item.kind_ == ItemKind::Status ? readable_blue_accent(darkMode) : color;
        const bool activeAnimation = animations() && active_count() > 0;
        unsigned markOpacity = 255;
        if (activeAnimation) {
            // Pulse the quota arc during usage; pulse the mark when no arc can show activity.
            const int phase = static_cast<int>((GetTickCount() / 100) % 20);
            const unsigned factor = static_cast<unsigned>(90 + (phase <= 10 ? phase : 20 - phase));
            progressColor = dim_color(progressColor, factor);
            if (percent <= 0) markOpacity = static_cast<unsigned>(220 + (phase <= 10 ? phase : 20 - phase) * 3);
        }
        draw_ring(dc, ringCx, cy, diameter, percent < 0 ? -1 : std::clamp(percent, 0, 100),
                  dim_color(color, darkMode ? 42 : 55), progressColor);
        draw_mark(dc, ringCx - diameter / 4, cy - diameter / 4, diameter / 2, color, markOpacity);
        const std::wstring value = percent < 0 ? L"--%" : std::to_wstring(std::clamp(percent, 0, 100)) + L"%";
        const int textLeft = x + pad + diameter + gap;
        if (item.kind_ == ItemKind::Quota) {
            RECT textRect{textLeft, y, x + w, y + h};
            DrawTextW(dc, value.c_str(), static_cast<int>(value.size()), &textRect,
                      DT_SINGLELINE | DT_VCENTER | DT_LEFT | DT_NOPREFIX | DT_NOCLIP);
        } else {
            const int count = active_count();
            const std::wstring activeValue = status_active_label(count);
            if (statusCanStack) {
                RECT upper{textLeft, y, x + w, y + h / 2};
                RECT lower{textLeft, y + h / 2, x + w, y + h};
                const int upperDc = SaveDC(dc);
                IntersectClipRect(dc, upper.left, upper.top, upper.right, upper.bottom);
                DrawTextW(dc, value.c_str(), static_cast<int>(value.size()), &upper,
                          DT_SINGLELINE | DT_VCENTER | DT_LEFT | DT_NOPREFIX | DT_NOCLIP);
                if (upperDc) RestoreDC(dc, upperDc);
                const int lowerDc = SaveDC(dc);
                IntersectClipRect(dc, lower.left, lower.top, lower.right, lower.bottom);
                DrawTextW(dc, activeValue.c_str(), static_cast<int>(activeValue.size()), &lower,
                          DT_SINGLELINE | DT_VCENTER | DT_LEFT | DT_NOPREFIX | DT_NOCLIP);
                if (lowerDc) RestoreDC(dc, lowerDc);
            } else {
                const std::wstring combined = value + L" / " + activeValue;
                RECT textRect{textLeft, y, x + w, y + h};
                DrawTextW(dc, combined.c_str(), static_cast<int>(combined.size()), &textRect,
                          DT_SINGLELINE | DT_VCENTER | DT_LEFT | DT_NOPREFIX | DT_NOCLIP);
            }
        }
    } else {
        const int count = active_count();
        const std::wstring value = active_label(count);
        RECT textRect{x + pad, y, x + w, y + h};
        DrawTextW(dc, value.c_str(), static_cast<int>(value.size()), &textRect,
                  DT_SINGLELINE | DT_VCENTER | DT_LEFT | DT_NOPREFIX | DT_NOCLIP);
    }
    SetTextColor(dc, savedColor);
    SetBkMode(dc, savedBk);
    RestoreDC(dc, savedDc);
}

Plugin g_plugin;
}

extern "C" __declspec(dllexport) ITMPlugin* TMPluginGetInstance() { return &g_plugin; }

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) { g_module = instance; DisableThreadLibraryCalls(instance); }
    else if (reason == DLL_PROCESS_DETACH) { g_stop.store(true, std::memory_order_relaxed); }
    return TRUE;
}
