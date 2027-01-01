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
#include "mark.h"
#include "TrayTip.h"
#include "QuietSensors.h"
namespace {
constexpr std::uint32_t kMagic = 0x424D3033;
// Preserve the original 128-byte control block for older companions.
struct IconFrame {
    DWORD color; // COLORREF
    LONG intensity, radius, ring, speed, custom;
    BYTE pixels[64 * 64 * 4]; // premultiplied BGRA
};
static_assert(sizeof(IconFrame) == 16408);
struct HardwareSnapshot {
    volatile LONG sequence;           // 0, odd while publishing; zero before first snapshot
    DWORD tick;                       // 4, GetTickCount
    double values[13];                // 8..111, MI_UP through MI_TODAY_DOWN_TRAFFIC
    ULONGLONG physicalBytes;          // 112
    ULONGLONG availableBytes;         // 120
};
static_assert(sizeof(HardwareSnapshot) == 128);
static_assert(offsetof(HardwareSnapshot, sequence) == 0 && offsetof(HardwareSnapshot, tick) == 4);
static_assert(offsetof(HardwareSnapshot, values) == 8 && offsetof(HardwareSnapshot, physicalBytes) == 112);
static_assert(offsetof(HardwareSnapshot, availableBytes) == 120);
constexpr std::size_t kLegacyMappingSize = 128 + sizeof(IconFrame);
constexpr std::size_t kTrayOffset = kLegacyMappingSize + sizeof(HardwareSnapshot);
// Preserve the legacy header, image, hardware and tray offsets. The combined
// item used to overwrite both individual rectangles on every taskbar paint.
struct PaintedRing { LONG centerX{}, metrics{}; };
struct ItemGeometry {
    RECT bounds;
    DWORD tick;
    PaintedRing ring;
    volatile LONG sequence;
};
struct ItemLayout {
    ItemGeometry rows[3];
    volatile LONG clicked;
};
static_assert(sizeof(ItemGeometry) == 32 && offsetof(ItemGeometry, sequence) == 28);
static_assert(sizeof(ItemLayout) == 100 && offsetof(ItemLayout, clicked) == 96);
constexpr std::size_t kLayoutOffset = kTrayOffset + sizeof(bm_tray::State);
constexpr std::size_t kMappingSize = kLayoutOffset + sizeof(ItemLayout);
constexpr wchar_t kItemQuotaId[] = L"bm_agents_quota";
constexpr wchar_t kItemActiveId[] = L"bm_agents_active";
constexpr wchar_t kItemStatusId[] = L"bm_agents_status";

enum class ItemKind { Quota = 0, Active = 1, Status = 2 };

void publish_hardware_snapshot(HardwareSnapshot* snapshot, ITrafficMonitor* host) {
    // V1.86 exposes ITrafficMonitor revision 0. The plug-in ABI revision
    // (7) is independent of the host's data interface.
    if (!snapshot || !host || host->GetAPIVersion() < 0) return;
    InterlockedIncrement(&snapshot->sequence);
    snapshot->tick = GetTickCount();
    for (int item = ITrafficMonitor::MI_UP; item <= ITrafficMonitor::MI_TODAY_DOWN_TRAFFIC; ++item)
        snapshot->values[item] = host->GetMonitorValue(static_cast<ITrafficMonitor::MonitorItem>(item));
    MEMORYSTATUSEX memory{};
    memory.dwLength = sizeof(memory);
    if (GlobalMemoryStatusEx(&memory)) {
        snapshot->physicalBytes = memory.ullTotalPhys;
        snapshot->availableBytes = memory.ullAvailPhys;
    } else {
        snapshot->physicalBytes = 0;
        snapshot->availableBytes = 0;
    }
    InterlockedIncrement(&snapshot->sequence);
}

struct SharedState {
    std::uint32_t magic;              // 0
    std::uint32_t parentPid;           // 4
    volatile LONG shutdown;            // 8
    volatile LONG optionsRequests;     // 12
    volatile LONG clickRequests;       // 16
    std::uint8_t reserved[8];          // 20..27
    DWORD mapBytes;                   // 28
    LONG quotaLeft, quotaTop, quotaRight, quotaBottom; // 32..47
    volatile LONG quotaStamp;          // 48
    volatile LONG lowQuotaPercent;    // 52, percent remaining
    volatile LONG panelState;         // 56, bit 0 Dot, 1 voice, 2 expanded ring, 3 layered pet, 4 quota-only target
    volatile LONG petCenterX;         // 60, client coordinate of the painted ring
    LONG activeLeft, activeTop, activeRight, activeBottom; // 64..79
    volatile LONG activeStamp;         // 80
    volatile LONG ringMetrics;        // 84, low 15 bits diameter, bit 15 quota-only, high word center Y
    volatile LONG64 clickWindow;      // 88, actual taskbar HWND for the click
    volatile LONG primaryRemaining;    // 96, -1 unknown
    volatile LONG activeCount;         // 100, -1 unknown
    volatile LONG paddingDips;         // 104
    volatile LONG gapDips;             // 108
    volatile LONG fontPt;              // 112, 0 inherit
    volatile LONG animations;          // 116
    volatile LONG iconSize;            // 120, DIP (0 auto)
    volatile LONG iconSequence;        // 124, odd while publishing
};
static_assert(sizeof(SharedState) == 128, "mapping ABI must stay 128 bytes");
static_assert(offsetof(SharedState, magic) == 0 && offsetof(SharedState, parentPid) == 4, "mapping header ABI changed");
static_assert(offsetof(SharedState, shutdown) == 8 && offsetof(SharedState, optionsRequests) == 12 && offsetof(SharedState, clickRequests) == 16, "mapping request ABI changed");
static_assert(offsetof(SharedState, quotaLeft) == 32 && offsetof(SharedState, quotaStamp) == 48, "quota rect ABI changed");
static_assert(offsetof(SharedState, activeLeft) == 64 && offsetof(SharedState, activeStamp) == 80, "active rect ABI changed");
static_assert(offsetof(SharedState, lowQuotaPercent) == 52, "quota threshold ABI changed");
static_assert(offsetof(SharedState, petCenterX) == 60 && offsetof(SharedState, ringMetrics) == 84 && offsetof(SharedState, clickWindow) == 88, "anchor ABI changed");
static_assert(offsetof(SharedState, panelState) == 56, "panel state ABI changed");
static_assert(offsetof(SharedState, primaryRemaining) == 96 && offsetof(SharedState, animations) == 116, "companion settings ABI changed");

ItemLayout* item_layout(SharedState* state) {
    return state && state->mapBytes >= kMappingSize
        ? reinterpret_cast<ItemLayout*>(reinterpret_cast<BYTE*>(state) + kLayoutOffset) : nullptr;
}

void publish_item(SharedState* state, ItemKind kind, RECT bounds, PaintedRing ring) {
    if (auto* layout = item_layout(state)) {
        auto& row = layout->rows[static_cast<int>(kind)];
        InterlockedIncrement(&row.sequence);
        row.bounds = bounds;
        row.ring = ring;
        row.tick = GetTickCount();
        InterlockedIncrement(&row.sequence);
    }
}

std::atomic<bool> g_stop{false};
HMODULE g_module{};

int clamp_setting(LONG value, int lo, int hi, int fallback) {
    if (value < lo || value > hi) return fallback;
    return static_cast<int>(value);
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
        return kind_ == ItemKind::Quota ? L"100%" : (kind_ == ItemKind::Active ? L"999  " : L"100% / 999  ");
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

std::wstring activity_text(int count) {
    if (count < 0) return L"?";
    return count == 0 ? L"\u2013" : std::to_wstring(count);
}

struct ActivityMetrics {
    int size, gap, top;
};

ActivityMetrics activity_metrics(HDC dc) {
    TEXTMETRICW tm{};
    GetTextMetricsW(dc, &tm);
    MAT2 identity{};
    identity.eM11.value = identity.eM22.value = 1;
    GLYPHMETRICS digit{};
    const bool measured = GetGlyphOutlineW(dc, L'0', GGO_METRICS, &digit, 0, nullptr, &identity) != GDI_ERROR &&
                          digit.gmBlackBoxY > 0;
    const int height = measured ? static_cast<int>(digit.gmBlackBoxY) : tm.tmAscent - tm.tmInternalLeading;
    const int size = std::clamp(height + 1, 8, 48);
    const int baseline = measured ? tm.tmAscent - digit.gmptGlyphOrigin.y : tm.tmInternalLeading;
    return {size, std::max(3, size / 3), baseline - tm.tmHeight / 2 + (height - size) / 2};
}

// Reserve a stable width for three digits and the spinner, including at idle.
int activity_width(HDC dc, int count) {
    SIZE sample{}, actual{};
    GetTextExtentPoint32W(dc, L"888", 3, &sample);
    const auto text = activity_text(count);
    GetTextExtentPoint32W(dc, text.c_str(), static_cast<int>(text.size()), &actual);
    const auto m = activity_metrics(dc);
    return std::max(sample.cx, actual.cx) + m.gap + m.size;
}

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
        auto* host = app_.load(std::memory_order_acquire);
        if (host) bm_sensor::QuietDialogs::on_sample();
        if (state_) {
            auto* snapshot = reinterpret_cast<HardwareSnapshot*>(reinterpret_cast<std::uint8_t*>(state_) + kLegacyMappingSize);
            publish_hardware_snapshot(snapshot, host);
            if (snapshot->sequence) tray_.sample(snapshot->values);
        }
        poll_and_start_helper();
    }
    const wchar_t* GetInfo(PluginInfoIndex index) override {
        switch (index) {
        case TMI_NAME: return L"BetterMonitor";
        case TMI_DESCRIPTION: return L"Hardware readings, agent usage and ChatGPT Dot";
        case TMI_AUTHOR: return L"BetterMonitor";
        case TMI_COPYRIGHT: return L"Copyright (c) BetterMonitor";
        case TMI_VERSION: return L"0.15.15";
        case TMI_URL: return L"https://github.com/iceisnicehq/BetterMonitor";
        default: return L"";
        }
    }
    void OnInitialize(ITrafficMonitor* app) override {
        ensure_mapping();
        if (state_) tray_.initialize(app, reinterpret_cast<bm_tray::State*>(reinterpret_cast<BYTE*>(state_) + kTrayOffset));
        const auto version = app && app->GetAPIVersion() >= 0 ? app->GetVersion() : nullptr;
        if (state_ && version && wcscmp(version, L"1.86") == 0)
            bm_sensor::QuietDialogs::initialize(mappingName_.c_str());
        app_.store(app, std::memory_order_release);
    }
    void OnExtenedInfo(ExtendedInfoIndex index, const wchar_t* value) override {
        if (index == EI_DRAW_TASKBAR_WND) {
            tray_.attach();
            taskbarPaint_.store(value && wcscmp(value, L"1") == 0, std::memory_order_relaxed);
        } else if (index == EI_LABEL_TEXT_COLOR || index == EI_VALUE_TEXT_COLOR) {
            if (value) {
                wchar_t* end{};
                const auto parsed = wcstoul(value, &end, 10);
                if (end != value) textColor_.store(static_cast<COLORREF>(parsed), std::memory_order_relaxed);
            }
        }
    }
    const wchar_t* GetTooltipInfo() override {
        // TrafficMonitor also asks for text on its UI thread when the agent
        // item is hidden. Keep its non-tray tooltips unchanged.
        tray_.attach();
        return L"";
    }
    OptionReturn ShowOptionsDialog(void*) override {
        ensure_mapping();
        tray_.attach();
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
        const int activity = activity_width(dc, read_value(100));
        if (kind == ItemKind::Active) return pad * 2 + activity;
        SIZE quota{};
        GetTextExtentPoint32W(dc, L"100% / ", stackedLayout ? 4 : 7, &quota);
        const int content = stackedLayout ? std::max(static_cast<int>(quota.cx), activity) : quota.cx + activity;
        const int diameter = cached_ring_diameter(dc, cacheValid ? cachedHeight : dip_px(dc, 32), 36);
        return pad * 2 + diameter + gap + content;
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
        auto* host = app_.load(std::memory_order_acquire);
        const int hostDpi = host ? host->GetDPI(ITrafficMonitor::DPI_TASKBAR) : 0;
        return hostDpi > 0 ? hostDpi : (dc ? GetDeviceCaps(dc, LOGPIXELSX) : 96);
    }
    int dip_px(HDC dc, int dips) const { return MulDiv(dips, std::max(1, dpi_taskbar(dc)), 96); }
    int cached_ring_diameter(HDC dc, int h, int preferredDips) const {
        const int size = setting(120, 12, 64, preferredDips);
        const int preferred = dip_px(dc, size);
        return h > 0 ? std::max(8, std::min(preferred, h - dip_px(dc, 1))) : preferred;
    }
    bool animations() const { return setting(116, 0, 1, 1) != 0; }
    int remaining() const { return read_value(96); }
    int active_count() const { return read_value(100); }
    void draw(Item& item, HDC dc, int x, int y, int w, int h, bool darkMode);
    int click(void* hwnd, ItemKind kind) {
        ensure_mapping();
        // Windows grants foreground rights to the process receiving the click.
        // Pass them to our own helper before it can consume this request.
        poll_and_start_helper(true);
        if (state_) {
            if (auto* layout = item_layout(state_)) InterlockedExchange(&layout->clicked, static_cast<LONG>(kind));
            InterlockedExchange64(&state_->clickWindow, reinterpret_cast<LONG64>(hwnd));
            InterlockedIncrement(&state_->clickRequests);
        }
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
        state_->mapBytes = static_cast<DWORD>(kMappingSize);
        state_->magic = kMagic;
        state_->parentPid = pid;
        state_->lowQuotaPercent = 15;
        state_->primaryRemaining = -1;
        state_->activeCount = -1;
        state_->paddingDips = 4;
        state_->gapDips = 4;
        state_->fontPt = 0;
        state_->animations = 1;
    }
    void poll_and_start_helper(bool clicked = false) {
        std::lock_guard<std::mutex> guard(helperMutex_);
        if (g_stop.load(std::memory_order_relaxed) || !state_) return;
        const ULONGLONG now = GetTickCount64();
        if (childProcess_) {
            if (WaitForSingleObject(childProcess_, 0) == WAIT_TIMEOUT) {
                if (clicked) {
                    const DWORD pid = GetProcessId(childProcess_);
                    if (pid) AllowSetForegroundWindow(pid);
                }
                return;
            }
            CloseHandle(childProcess_);
            childProcess_ = nullptr;
            // A companion that exited mid-hover no longer owns the outline.
            InterlockedExchange(&state_->panelState, 0);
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
            if (clicked) AllowSetForegroundWindow(pi.dwProcessId);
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
    bm_tray::TrayTip tray_;
    std::atomic<ITrafficMonitor*> app_{nullptr};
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
int Item::GetItemWidthEx(void* hdc) const {
    owner_.tray_.attach();
    return owner_.width(static_cast<HDC>(hdc), kind_);
}
int Item::OnMouseEvent(MouseEventType type, int, int, void* hwnd, int flags) {
    return type == MT_LCLICKED && (flags & MF_TASKBAR_WND) ? owner_.click(hwnd, kind_) : 0;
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

struct Rgb { double r, g, b; };

Rgb rgb(COLORREF c) { return {double(GetRValue(c)), double(GetGValue(c)), double(GetBValue(c))}; }
Rgb mix(Rgb a, Rgb b, double t) {
    t = std::clamp(t, 0.0, 1.0);
    return {a.r + (b.r - a.r) * t, a.g + (b.g - a.g) * t, a.b + (b.b - a.b) * t};
}
Rgb quota_color(int percent, bool darkMode) {
    if (percent < 0) return darkMode ? Rgb{170, 179, 190} : Rgb{92, 102, 113};
    const Rgb red{239, 68, 68}, amber{245, 158, 11}, green{34, 197, 94};
    const double level = std::clamp(percent, 0, 100) / 100.0;
    return level < 0.5 ? mix(red, amber, level * 2.0) : mix(amber, green, (level - 0.5) * 2.0);
}
double segment_distance(double x, double y, double x1, double y1, double x2, double y2) {
    const double dx = x2 - x1, dy = y2 - y1;
    const double length2 = dx * dx + dy * dy;
    const double t = length2 > 0 ? std::clamp(((x - x1) * dx + (y - y1) * dy) / length2, 0.0, 1.0) : 0.0;
    return std::hypot(x - (x1 + t * dx), y - (y1 + t * dy));
}

struct RingLayout {
    int top;
    int inkDiameter;
};

// Use the same two vertically centered lines as DrawText below. The visible
// digit box excludes font leading and stays stable as the numbers change.
RingLayout stacked_ring(HDC dc, const TEXTMETRICW& tm, int height, int canvas) {
    MAT2 identity{};
    identity.eM11.value = identity.eM22.value = 1;
    GLYPHMETRICS digit{};
    if (GetGlyphOutlineW(dc, L'0', GGO_METRICS, &digit, 0, nullptr, &identity) == GDI_ERROR ||
        !digit.gmBlackBoxY) return {(height - canvas) / 2, 0};
    const int split = height / 2;
    const int first = (split - tm.tmHeight) / 2 + tm.tmAscent - digit.gmptGlyphOrigin.y;
    const int last = split + (height - split - tm.tmHeight) / 2 + tm.tmAscent -
                     digit.gmptGlyphOrigin.y + static_cast<int>(digit.gmBlackBoxY);
    // Optical overshoot: extend the curve one pixel beyond each line of
    // ink, keeping the same center and space for the outer glow.
    const int inset = std::max(1, canvas / 16);
    return {std::clamp((first + last - canvas) / 2, 0, height - canvas),
            std::clamp(last - first + 2, canvas / 2, canvas - 2 * inset)};
}

struct CachedGlyph {
    int diameter{};
    int inkDiameter{};
    int percent{};
    COLORREF hueColor{};
    COLORREF markColor{};
    bool animated{};
    int frame{};
    LONG sequence{};
    LONG panelState{};
    int dpi{};
    HBITMAP bitmap{};
    HDC dc{};
    std::uint64_t used{};
};

struct GlyphCache {
    std::mutex mutex;
    std::vector<CachedGlyph> entries;
    std::uint64_t clock{};
    ~GlyphCache() {
        for (auto& entry : entries) {
            if (entry.dc) DeleteDC(entry.dc);
            if (entry.bitmap) DeleteObject(entry.bitmap);
        }
    }
};

int animation_frame(ULONGLONG ticks, LONG speed) {
    return static_cast<int>((ticks * std::clamp(speed, 25L, 200L) / 10000) % 18);
}

double ring_diameter(const IconFrame& icon, int canvas, int inkDiameter) {
    if (icon.custom && ((icon.ring >> 8) & 255)) return canvas * .91;
    return icon.ring && inkDiameter ? inkDiameter : canvas * .79;
}

void render_glyph(std::uint32_t* pixels, int diameter, int percent, COLORREF hueColor,
                  COLORREF markColor, bool animated, const IconFrame& icon, int dpi, int frame, int inkDiameter = 0, int gutter = 0, LONG panelState = 0) {
    constexpr int scale = 4;
    const int samples = scale * scale;
    const int side = diameter * scale;
    const int width = diameter + 2 * gutter;
    std::fill_n(pixels, width * diameter, 0u);
    const double center = side / 2.0;
    // Reserve a transparent margin in the existing item. The ring stays put
    // when activity starts and the halo cannot overwrite neighboring readings.
    // Packed by IconPublisher.RingStyle. Legacy flags and the built-in mark
    // retain the original geometry. Pet artwork uses the full taskbar slot.
    enum class Layer { Legacy, Depth, RingInFront, FitInside, PetInFront };
    const auto layer = icon.custom ? static_cast<Layer>((icon.ring >> 8) & 255) : Layer::Legacy;
    const bool portrait = layer != Layer::Legacy;
    const double opacity = portrait ? std::clamp((icon.ring >> 16) & 255L, 10L, 100L) / 100.0 : 1.0;
    const double outer = std::max(2.0, ring_diameter(icon, diameter, inkDiameter) * scale / 2.0);
    const double margin = center - outer;
    const double stroke = std::max(4.0, side * 0.076);
    const double radius = outer - stroke / 2.0;
    const Rgb hue = rgb(hueColor);
    // An exhausted allowance leaves only the neutral track.
    const Rgb rail = percent < 0 ? mix(hue, {104, 109, 116}, 0.36) : Rgb{88, 92, 99};
    const Rgb fill = mix(hue, {255, 255, 255}, 0.12);
    const double quota = percent < 0 ? 0.0 : std::clamp(percent, 0, 100) / 100.0;
    const double pulse = 0.5 - 0.5 * std::cos(frame * 6.283185307179586 / 18);
    // Hover owns the full-width pulse. Do not leave a second glow or
    // white sweep behind the pet, including with the built-in icon.
    const double strength = animated && !(panelState & 4) ? std::clamp(icon.intensity, 0L, 100L) / 100.0 : 0;
    const Rgb glow = rgb(icon.color);
    const double blur = std::clamp(icon.radius, 1L, 12L) * scale * dpi / 96.0;
    // The diagonal of a square fits within the inner edge in Fit mode.
    const double markSize = layer == Layer::FitInside ? (outer - stroke) * std::sqrt(2.0) / scale :
        portrait ? diameter : icon.ring ? (outer * 2 / scale) * (icon.custom ? 0.75 : 0.71) : diameter * 0.80;
    const double head = frame * 6.283185307179586 / 18;
    const double energy = strength * (0.32 + pulse * 0.68);
    const Rgb halo = mix(glow, {255,255,255}, 0.10 + pulse * 0.17);
    const double markLeft = (side - markSize * scale) / 2.0;
    const double markTop = (side - markSize * scale) / 2.0;
    const bool simpleGlyph = markSize * 96 <= 11.0 * dpi;
    const Rgb baseLogo = rgb(markColor);
    const double glyphScale = diameter / 20.0;
    const double gx = center + 0.35 * scale * glyphScale;
    const double gy = center;
    const double ax = gx - 2.0 * scale * glyphScale;
    const double ay = gy - 1.5 * scale * glyphScale;
    const double bx = gx - 0.45 * scale * glyphScale;
    const double by = gy;
    const double cx = ax;
    const double cy = gy + 1.5 * scale * glyphScale;
    const double cursorX1 = gx - 1.6 * scale * glyphScale;
    const double cursorX2 = gx - 0.35 * scale * glyphScale;
    const double cursorY = gy + 2.3 * scale * glyphScale;
    const double glyphStroke = std::max(2.6, diameter * scale * 0.10);
    const double tau = 2.0 * 3.14159265358979323846;
    const bool inCall = (panelState & 2) != 0;
    const bool paintRing = icon.ring && !(panelState & 4);
    const double liveX = center + markSize * scale * 0.34;
    const double liveY = center - markSize * scale * 0.34;
    const double liveRadius = std::max(3.2, diameter * scale / 32.0 * 1.15);

    for (int py = 0; py < diameter; ++py) {
        for (int px = 0; px < width; ++px) {
            double ar = 0, ag = 0, ab = 0, aa = 0;
            for (int sy = 0; sy < scale; ++sy) for (int sx = 0; sx < scale; ++sx) {
                const double x = (px - gutter) * scale + sx + 0.5;
                const double y = py * scale + sy + 0.5;
                const double dx = x - center, dy = y - center;
                const double dist = std::hypot(dx, dy);
                const double theta = std::atan2(dx, -dy);
                const double angle = theta < 0 ? theta + tau : theta;
                Rgb color{};
                double alpha = 0;
                const bool onRing = paintRing && std::abs(dist - radius) <= stroke / 2.0;
                if (onRing) {
                    color = rail;
                    alpha = 0.82;
                    // Center the remaining arc on six o'clock, away from the ears.
                    if (percent > 0 && std::abs(angle - tau / 2) <= quota * tau / 2) {
                        color = fill;
                        alpha = 1.0;
                    }
                    // Mode 1 adds a clockwise white head and a short fading tail.
                    // Mode 2 keeps only the allowance arc.
                    alpha *= opacity * (animated ? .82 + .18 * pulse : 1.0);
                    if (animated && (icon.ring & 255) == 1) {
                        double behind = head - angle;
                        if (behind < -0.13) behind += tau;
                        if (behind > tau - 0.13) behind -= tau;
                        if (behind >= -0.13 && behind < 1.24) {
                            const double t = std::clamp((behind - 0.20) / 1.04, 0.0, 1.0);
                            const double shine = 1.0 - t * t * (3.0 - 2.0 * t);
                            color = mix(color, {255,255,255}, shine);
                            alpha += (1.0 - alpha) * shine;
                        }
                    }
                } else if (strength > 0) {
                    // Fade by distance from the ring, not by distance from
                    // the old circular icon boundary. Use the corners and
                    // available taskbar padding without widening the item.
                    const double edge = std::max(0.0, dist - (icon.ring ? outer : markSize * scale * 0.40));
                    const double spread = std::min(blur, side * 0.18) * (0.46 + pulse * 0.37);
                    const double falloff = edge / spread;
                    // Taper the spread toward the top and bottom rather
                    // than clipping a bright disc against the row rectangle.
                    const double horizontal = dx * dx / std::max(1.0, dist * dist);
                    const double reach = margin + std::max(0.0, gutter * scale - scale * dpi / 96.0) * horizontal;
                    const double fade = std::clamp((outer + reach - dist) /
                        (reach * (portrait ? 0.94 : 0.64)), 0.0, 1.0);
                    const bool outside = icon.ring && dist > outer;
                    alpha = std::min(1.0, energy * (outside ? 1.06 : 0.95)) *
                        std::exp(-falloff * falloff) * fade * fade * (3.0 - 2.0 * fade);
                    color = outside ? halo : glow;
                }
                double logoAlpha = 0;
                Rgb logoColor = mix(baseLogo, glow, strength * (0.10 + 0.32 * pulse));
                if (icon.custom) {
                    const int u = static_cast<int>(std::floor((x - markLeft) * 64 / (markSize * scale)));
                    const int v = static_cast<int>(std::floor((y - markTop) * 64 / (markSize * scale)));
                    if (u >= 0 && u < 64 && v >= 0 && v < 64) {
                        const BYTE* pixel = icon.pixels + 4 * (v * 64 + u);
                        logoAlpha = pixel[3] / 255.0;
                        if (logoAlpha > 0) logoColor = {pixel[2] / logoAlpha, pixel[1] / logoAlpha, pixel[0] / logoAlpha};
                    }
                } else if (!simpleGlyph) {
                    const double maxCoordinate = kCodexMarkSize - 1.0;
                    const double u = (x - markLeft) / (markSize * scale) * maxCoordinate;
                    const double v = (y - markTop) / (markSize * scale) * maxCoordinate;
                    if (u >= 0 && u <= maxCoordinate && v >= 0 && v <= maxCoordinate) {
                        const int x0 = static_cast<int>(u), y0 = static_cast<int>(v);
                        const int x1 = std::min(kCodexMarkSize - 1, x0 + 1);
                        const int y1 = std::min(kCodexMarkSize - 1, y0 + 1);
                        const double fx = u - x0, fy = v - y0;
                        const double a00 = kCodexMarkAlpha[y0 * kCodexMarkSize + x0];
                        const double a10 = kCodexMarkAlpha[y0 * kCodexMarkSize + x1];
                        const double a01 = kCodexMarkAlpha[y1 * kCodexMarkSize + x0];
                        const double a11 = kCodexMarkAlpha[y1 * kCodexMarkSize + x1];
                        logoAlpha = ((a00 * (1 - fx) + a10 * fx) * (1 - fy) +
                                     (a01 * (1 - fx) + a11 * fx) * fy) / 255.0;
                    }
                } else {
                    const double gd = std::min({segment_distance(x, y, ax, ay, bx, by),
                                                segment_distance(x, y, bx, by, cx, cy),
                                                segment_distance(x, y, cursorX1, cursorY, cursorX2, cursorY)});
                    logoAlpha = gd <= glyphStroke / 2.0 ? 1.0 : 0.0;
                }
                // A portrait has a transparent silhouette above the equator.
                // Tuck its shoulders inside the lower arc. Blend the two layer
                // orders only over the sides so there is no horizontal seam.
                double ringFront = 0;
                if (layer == Layer::Depth) {
                    const double t = std::clamp((y / side - 0.27) / 0.20, 0.0, 1.0);
                    const double front = t * t * (3.0 - 2.0 * t);
                    if (dist > outer) logoAlpha *= 1.0 - front;
                    if (onRing) ringFront = front;
                } else if (layer == Layer::RingInFront) {
                    if (dist > outer) logoAlpha = 0;
                    if (onRing) ringFront = 1;
                }
                // Opaque pets cover the background bloom. Reflect a little
                // light just inside the rim without washing out the face.
                if (portrait && strength > 0 && logoAlpha > 0 && dist <= outer) {
                    const double inset = std::max(0.0, outer - stroke - dist);
                    const double rim = std::max(0.0, 1.0 - inset / std::min(blur, side * 0.15));
                    logoColor = mix(logoColor, glow, energy * 0.66 * rim * rim);
                }
                // Premultiplied source-over in either order. The combined
                // coverage is identical, only the overlap changes ownership.
                const double overlap = alpha * logoAlpha;
                const double petWeight = logoAlpha - overlap * ringFront;
                const double baseWeight = alpha - overlap * (1.0 - ringFront);
                double sampleR = logoColor.r * petWeight + color.r * baseWeight;
                double sampleG = logoColor.g * petWeight + color.g * baseWeight;
                double sampleB = logoColor.b * petWeight + color.b * baseWeight;
                double sampleA = petWeight + baseWeight;
                if (inCall) {
                    const double liveDistance = std::hypot(x - liveX, y - liveY);
                    const double outline = std::clamp(liveRadius + scale * 0.55 + 0.5 - liveDistance, 0.0, 1.0);
                    const double dot = std::clamp(liveRadius + 0.5 - liveDistance, 0.0, 1.0);
                    const Rgb outlineColor{16, 16, 20}, liveColor{48, 224, 112};
                    sampleR = outlineColor.r * outline + sampleR * (1.0 - outline);
                    sampleG = outlineColor.g * outline + sampleG * (1.0 - outline);
                    sampleB = outlineColor.b * outline + sampleB * (1.0 - outline);
                    sampleA = outline + sampleA * (1.0 - outline);
                    sampleR = liveColor.r * dot + sampleR * (1.0 - dot);
                    sampleG = liveColor.g * dot + sampleG * (1.0 - dot);
                    sampleB = liveColor.b * dot + sampleB * (1.0 - dot);
                    sampleA = dot + sampleA * (1.0 - dot);
                }
                ar += sampleR;
                ag += sampleG;
                ab += sampleB;
                aa += sampleA;
            }
            const double a = aa / samples;
            if (a <= 0) continue;
            const unsigned A = static_cast<unsigned>(std::lround(a * 255.0));
            const unsigned R = static_cast<unsigned>(std::lround(ar / samples));
            const unsigned G = static_cast<unsigned>(std::lround(ag / samples));
            const unsigned B = static_cast<unsigned>(std::lround(ab / samples));
            pixels[static_cast<std::size_t>(py) * width + px] = (A << 24) | (R << 16) | (G << 8) | B;
        }
    }

}

// Render at 4x and box-filter into a premultiplied DIB. Keep recent frames and
// idle states as DIBs: the host repaints this surface ten times per second.
void draw_agent_glyph(HDC dc, int left, int top, int diameter, int percent,
                      COLORREF hueColor, COLORREF markColor, bool animated, SharedState* state, int dpi, ULONGLONG ticks = GetTickCount64(), int inkDiameter = 0, int rowTop = -1, bool quotaOnly = false, PaintedRing* geometry = nullptr) {
    if (!dc || diameter < 8) return;
    static GlyphCache cache;
    std::lock_guard<std::mutex> cacheGuard(cache.mutex);
    // Keep the last complete frame if the helper is midway through an update.
    static IconFrame icon{RGB(124, 58, 237), 80, 4, 1, 100, 0, {}};
    static LONG sequence = 0;
    const LONG before = state ? InterlockedCompareExchange(&state->iconSequence, 0, 0) : 0;
    if (before && !(before & 1) && before != sequence) {
        IconFrame next;
        CopyMemory(&next, reinterpret_cast<const BYTE*>(state) + 128, sizeof(next));
        if (before == InterlockedCompareExchange(&state->iconSequence, 0, 0)) {
            icon = next;
            sequence = before;
        }
    }
    const int frame = animated ? animation_frame(ticks, icon.speed) : 0;
    const bool taskbar = state && rowTop >= 0;
    if (taskbar) {
        const int painted = static_cast<int>(std::lround(ring_diameter(icon, diameter, inkDiameter)));
        const PaintedRing ring{left + diameter / 2, MAKELONG(painted | (quotaOnly ? 0x8000 : 0), top - rowTop + diameter / 2)};
        if (geometry) *geometry = ring;
        InterlockedExchange(&state->petCenterX, ring.centerX);
        InterlockedExchange(&state->ringMetrics, ring.metrics);
    }
    const LONG flags = state ? InterlockedCompareExchange(&state->panelState, 0, 0) : 0;
    // The combined status and standalone quota items may both be enabled.
    const bool target = taskbar && ((flags & 16) != 0) == quotaOnly;
    const LONG panelState = flags & (target ? 14 : 2);
    // The WPF layer follows the current decoded GIF frame and clips its
    // shoulders against the moving border. Keep publishing geometry while
    // it owns the portrait, without drawing a second copy underneath.
    if ((panelState & 12) == 12) return;
    // Width is derived from existing cache keys. Only the glow reaches
    // into the gutters. The pet and quota ring keep their original size.
    const int gutter = animated && icon.intensity > 0 ? MulDiv(4, dpi, 96) : 0;
    const int width = diameter + 2 * gutter;
    ++cache.clock;
    for (auto& entry : cache.entries) {
        if (entry.diameter == diameter && entry.inkDiameter == inkDiameter && entry.percent == percent &&
            entry.hueColor == hueColor && entry.markColor == markColor &&
            entry.animated == animated && entry.frame == frame && entry.sequence == sequence && entry.panelState == panelState && entry.dpi == dpi) {
            entry.used = cache.clock;
            BLENDFUNCTION blend{AC_SRC_OVER, 0, 255, AC_SRC_ALPHA};
            AlphaBlend(dc, left - gutter, top, width, diameter, entry.dc, 0, 0, width, diameter, blend);
            return;
        }
    }
    std::vector<std::uint32_t> pixels(static_cast<std::size_t>(width) * diameter);
    render_glyph(pixels.data(), diameter, percent, hueColor, markColor, animated, icon, dpi, frame, inkDiameter, gutter, panelState);

    BITMAPINFO bmi{};
    bmi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    bmi.bmiHeader.biWidth = width;
    bmi.bmiHeader.biHeight = -diameter;
    bmi.bmiHeader.biPlanes = 1;
    bmi.bmiHeader.biBitCount = 32;
    bmi.bmiHeader.biCompression = BI_RGB;
    void* bits{};
    HBITMAP bitmap = CreateDIBSection(dc, &bmi, DIB_RGB_COLORS, &bits, nullptr, 0);
    if (!bitmap || !bits) { if (bitmap) DeleteObject(bitmap); return; }
    std::copy(pixels.begin(), pixels.end(), static_cast<std::uint32_t*>(bits));
    HDC memoryDc = CreateCompatibleDC(nullptr);
    if (!memoryDc) { DeleteObject(bitmap); return; }
    HGDIOBJ old = SelectObject(memoryDc, bitmap);
    if (cache.entries.size() >= 36) {
        auto oldest = std::min_element(cache.entries.begin(), cache.entries.end(), [](const CachedGlyph& a, const CachedGlyph& b) { return a.used < b.used; });
        if (oldest != cache.entries.end()) { DeleteDC(oldest->dc); DeleteObject(oldest->bitmap); cache.entries.erase(oldest); }
    }
    cache.entries.push_back({diameter, inkDiameter, percent, hueColor, markColor, animated, frame, sequence, panelState, dpi, bitmap, memoryDc, cache.clock});
    BLENDFUNCTION blend{AC_SRC_OVER, 0, 255, AC_SRC_ALPHA};
    AlphaBlend(dc, left - gutter, top, width, diameter, memoryDc, 0, 0, width, diameter, blend);
    (void)old;
}

// A small eight-dot spinner follows the host font color and does not
// depend on a particular Unicode or emoji font. The host repaints at 10 Hz.
void draw_spinner(HDC dc, int left, int top, int size, COLORREF color, ULONGLONG ticks) {
    BITMAPINFO info{};
    auto& header = info.bmiHeader;
    header.biSize = sizeof(header);
    header.biWidth = size;
    header.biHeight = -size;
    header.biPlanes = 1;
    header.biBitCount = 32;
    void* bits{};
    HBITMAP image = CreateDIBSection(dc, &info, DIB_RGB_COLORS, &bits, nullptr, 0);
    if (!image) return;
    auto pixels = static_cast<DWORD*>(bits);
    std::fill_n(pixels, size * size, 0u);
    const int phase = static_cast<int>(ticks / 100 % 8);
    const double center = size * 0.5;
    for (int n = 0; n < 8; ++n) {
        const double angle = (phase - n) * 0.7853981633974483;
        const double cx = center + std::sin(angle) * size * 0.38;
        const double cy = center - std::cos(angle) * size * 0.38;
        const double opacity = 1.0 - n * 0.12;
        const double radius = size * (0.084 + 0.032 * opacity);
        for (int y = std::max(0, int(cy - radius - 1)); y < std::min(size, int(cy + radius + 1)); ++y) {
            for (int x = std::max(0, int(cx - radius - 1)); x < std::min(size, int(cx + radius + 1)); ++x) {
                const double distance = std::hypot(x + 0.5 - cx, y + 0.5 - cy);
                const auto a = static_cast<DWORD>(255 * opacity * std::clamp(radius + 0.5 - distance, 0.0, 1.0));
                auto& pixel = pixels[y * size + x];
                if (a > (pixel >> 24)) pixel = (a << 24) | (GetRValue(color) * a / 255 << 16) |
                    (GetGValue(color) * a / 255 << 8) | (GetBValue(color) * a / 255);
            }
        }
    }
    HDC src = CreateCompatibleDC(dc);
    if (src) {
        auto old = SelectObject(src, image);
        AlphaBlend(dc, left, top, size, size, src, 0, 0, size, size, {AC_SRC_OVER, 0, 255, AC_SRC_ALPHA});
        SelectObject(src, old);
        DeleteDC(src);
    }
    DeleteObject(image);
}

int draw_percentage(HDC dc, RECT row, int percent, bool darkMode, int threshold) {
    const auto text = percent < 0 ? L"--%" : std::to_wstring(percent) + L"%";
    const auto original = GetTextColor(dc);
    if (percent >= 0 && percent < threshold)
        SetTextColor(dc, darkMode ? RGB(255, 88, 88) : RGB(192, 28, 38));
    DrawTextW(dc, text.c_str(), static_cast<int>(text.size()), &row,
              DT_SINGLELINE | DT_VCENTER | DT_LEFT | DT_NOPREFIX | DT_NOCLIP);
    SetTextColor(dc, original);
    SIZE extent{};
    GetTextExtentPoint32W(dc, text.c_str(), static_cast<int>(text.size()), &extent);
    return extent.cx;
}

void draw_activity(HDC dc, RECT row, int count, bool animate, ULONGLONG ticks, const std::wstring& prefix = L"") {
    const auto text = prefix + activity_text(count);
    DrawTextW(dc, text.c_str(), static_cast<int>(text.size()), &row,
              DT_SINGLELINE | DT_VCENTER | DT_LEFT | DT_NOPREFIX | DT_NOCLIP);
    if (count <= 0 || !animate) return;
    SIZE extent{};
    GetTextExtentPoint32W(dc, text.c_str(), static_cast<int>(text.size()), &extent);
    const auto m = activity_metrics(dc);
    draw_spinner(dc, row.left + extent.cx + m.gap, (row.top + row.bottom) / 2 + m.top,
                 m.size, GetTextColor(dc), ticks);
}

void Plugin::draw(Item& item, HDC dc, int x, int y, int w, int h, bool darkMode) {
    if (!dc) return;
    const bool taskbar = taskbarPaint_.load(std::memory_order_relaxed);
    PaintedRing geometry{};
    if (taskbar) {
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
        const int threshold = setting(52, 1, 99, 15);
        const int percent = remaining();
        const int knownPercent = percent < 0 ? -1 : std::clamp(percent, 0, 100);
        const auto hue = quota_color(knownPercent, darkMode);
        const COLORREF ringHue = knownPercent < 0
            ? RGB(146, 156, 169)
            : RGB(static_cast<BYTE>(hue.r),
                  static_cast<BYTE>(hue.g),
                  static_cast<BYTE>(hue.b));
        const bool running = animations() && active_count() > 0;
        const bool align = item.kind_ == ItemKind::Status && statusCanStack && read_value(120) == 0;
        const auto layout = align ? stacked_ring(dc, tm, h, diameter) : RingLayout{cy - y - diameter / 2, 0};
        const int iconDc = SaveDC(dc);
        if (iconDc) IntersectClipRect(dc, x, y, left + diameter + gap, y + h);
        draw_agent_glyph(dc, ringCx - diameter / 2, y + layout.top, diameter,
                         knownPercent, ringHue, color, running, state_, dpi_taskbar(dc), GetTickCount64(), layout.inkDiameter,
                         taskbar ? y : -1, item.kind_ == ItemKind::Quota, &geometry);
        if (iconDc) RestoreDC(dc, iconDc);
        const int textLeft = x + pad + diameter + gap;
        if (item.kind_ == ItemKind::Quota) {
            RECT textRect{textLeft, y, x + w, y + h};
            draw_percentage(dc, textRect, knownPercent, darkMode, threshold);
        } else {
            const int count = active_count();
            if (statusCanStack) {
                RECT upper{textLeft, y, x + w, y + h / 2};
                RECT lower{textLeft, y + h / 2, x + w, y + h};
                const int upperDc = SaveDC(dc);
                IntersectClipRect(dc, upper.left, upper.top, upper.right, upper.bottom);
                draw_percentage(dc, upper, knownPercent, darkMode, threshold);
                if (upperDc) RestoreDC(dc, upperDc);
                const int lowerDc = SaveDC(dc);
                IntersectClipRect(dc, lower.left, lower.top, lower.right, lower.bottom);
                draw_activity(dc, lower, count, animations(), GetTickCount64());
                if (lowerDc) RestoreDC(dc, lowerDc);
            } else {
                RECT row{textLeft, y, x + w, y + h};
                row.left += draw_percentage(dc, row, knownPercent, darkMode, threshold);
                draw_activity(dc, row, count, animations(), GetTickCount64(), L" / ");
            }
        }
    } else {
        draw_activity(dc, {x + pad, y, x + w, y + h}, active_count(), animations(), GetTickCount64());
    }
    SetTextColor(dc, savedColor);
    SetBkMode(dc, savedBk);
    RestoreDC(dc, savedDc);
    if (taskbar) publish_item(state_, item.kind_, {x, y, x + w, y + h}, geometry);
}

Plugin g_plugin;
}

extern "C" __declspec(dllexport) ITMPlugin* TMPluginGetInstance() { return &g_plugin; }

// The companion loads this exact plugin by absolute path for the options preview.
// Custom input is 64 x 64 PBGRA. Output is (size + 2 * gutter) by size, scaled by zoom.
// Preview rendering does not access the host or shared memory.
extern "C" __declspec(dllexport) void BMPreviewV2(std::uint32_t* output, const BYTE* custom,
    int rgbColor, int intensity, int radius, int ring, int speed, ULONGLONG ticks, int animated, int size, int zoom, int gutter = 0) {
    if (!output || size < 12 || size > 64 || zoom < 1 || zoom > 4 || size * zoom > 96 || gutter < 0 || gutter > 4) return;
    IconFrame icon{RGB(rgbColor >> 16, rgbColor >> 8, rgbColor), intensity, radius, ring, speed, custom ? 1 : 0, {}};
    if (custom) CopyMemory(icon.pixels, custom, sizeof(icon.pixels));
    const auto hue = quota_color(85, true);
    render_glyph(output, size * zoom, 85, RGB(static_cast<BYTE>(hue.r), static_cast<BYTE>(hue.g), static_cast<BYTE>(hue.b)),
                 RGB(255,255,255), animated != 0, icon, 96 * zoom, animation_frame(ticks, speed), 0, gutter * zoom);
}

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) { g_module = instance; DisableThreadLibraryCalls(instance); }
    else if (reason == DLL_PROCESS_DETACH) { g_stop.store(true, std::memory_order_relaxed); }
    return TRUE;
}
