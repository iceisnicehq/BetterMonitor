#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <commctrl.h>
#include <tlhelp32.h>

#include <algorithm>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <string>
#include <vector>

#include "PluginInterface.h"

namespace {
constexpr wchar_t kWindowTitle[] = L"TrafficMonitorTaskbarWindow";
constexpr wchar_t kWindowClass[] = L"BetterMonitorNativeAbiHarnessWindow";
constexpr wchar_t kPopupTitle[] = L"BetterMonitor agents";
constexpr wchar_t kUsageTitle[] = L"BetterMonitor usage";
constexpr wchar_t kHardwareTitle[] = L"BetterMonitor hardware";
constexpr wchar_t kOptionsTitle[] = L"BetterMonitor plugin options";
constexpr std::uint32_t kTransparent = 0;

struct ItemSlot {
    std::wstring id;
    IPluginItem* item{};
};

class TestTrafficMonitor final : public ITrafficMonitor {
public:
    int GetAPIVersion() override { return 0; }
    const wchar_t* GetVersion() override { return L"1.86 (native ABI harness)"; }
    double GetMonitorValue(MonitorItem item) override {
        switch (item) {
        case MI_UP: return 125000.0;
        case MI_DOWN: return 2400000.0;
        case MI_CPU: return 37.5;
        case MI_MEMORY: return 62.0;
        case MI_GPU_USAGE: return 48.0;
        case MI_CPU_TEMP: return 63.0;
        case MI_GPU_TEMP: return 58.0;
        case MI_HDD_TEMP: return 41.0;
        case MI_MAIN_BOARD_TEMP: return 39.0;
        case MI_HDD_USAGE: return 27.0;
        case MI_CPU_FREQ: return 4.2;
        case MI_TODAY_UP_TRAFFIC: return 8.4e9;
        case MI_TODAY_DOWN_TRAFFIC: return 42.7e9;
        default: return 0.0;
        }
    }
    const wchar_t* GetMonitorValueString(MonitorItem item, int) override {
        switch (item) {
        case MI_UP: return L"125.0 KB/s";
        case MI_DOWN: return L"2.40 MB/s";
        case MI_CPU: return L"37.5%";
        case MI_MEMORY: return L"62.0%";
        case MI_GPU_USAGE: return L"48.0%";
        case MI_CPU_TEMP: return L"63 C";
        case MI_GPU_TEMP: return L"58 C";
        case MI_HDD_TEMP: return L"41 C";
        case MI_MAIN_BOARD_TEMP: return L"39 C";
        case MI_HDD_USAGE: return L"27.0%";
        case MI_CPU_FREQ: return L"4.20 GHz";
        case MI_TODAY_UP_TRAFFIC: return L"8.40 GB";
        case MI_TODAY_DOWN_TRAFFIC: return L"42.7 GB";
        default: return L"0";
        }
    }
    void ShowNotifyMessage(const wchar_t*) override {}
    unsigned short GetLanguageId() const override { return 1033; }
    const wchar_t* GetPluginConfigDir() const override { return L""; }
    int GetDPI(DPIType) const override { return 96; }
    unsigned int GetThemeColor() const override { return RGB(32, 32, 32); }
    const wchar_t* GetStringRes(const wchar_t*, const wchar_t*) override { return L""; }
};

struct TestState {
    ITMPlugin* plugin{};
    std::vector<ItemSlot> items;
    int windowWidth{520};
    int windowHeight{64};
    int agentLeft{170};
    int agentTop{6};
    int agentWidth{250};
    bool combined{};
};

TestState g_test;
DWORD g_companionPid{};
HWND g_hostWindow{};
HWND g_nativeTooltip{};
bool g_cursorMotionBlocked{};
std::wstring g_bitmapPath;
HBRUSH g_backgroundBrush{};
HFONT g_hostFont{};

void fail(const wchar_t* message) {
    std::fwprintf(stderr, L"FAIL: %ls\n", message);
    std::fflush(stderr);
    ExitProcess(1);
}

bool equal_id(const std::wstring& left, const wchar_t* right) {
    return left == right;
}

LRESULT CALLBACK WindowProc(HWND hwnd, UINT message, WPARAM wParam, LPARAM lParam) {
    switch (message) {
    case WM_PAINT: {
        PAINTSTRUCT paint{};
        HDC dc = BeginPaint(hwnd, &paint);
        if (dc) {
            FillRect(dc, &paint.rcPaint, g_backgroundBrush);
            HGDIOBJ previousFont = g_hostFont ? SelectObject(dc, g_hostFont) : nullptr;
            SetBkMode(dc, TRANSPARENT);
            SetTextColor(dc, RGB(210, 220, 230));
            RECT neighborTop{8, 4, 156, 30};
            RECT neighborBottom{8, 30, 156, 58};
            DrawTextW(dc, L"NETWORK", -1, &neighborTop, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
            DrawTextW(dc, L"1.0 MB/s", -1, &neighborBottom, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
            SetTextColor(dc, RGB(255, 255, 255));
            if (g_test.combined) {
                for (const auto& slot : g_test.items) {
                    if (equal_id(slot.id, L"bm_agents_status")) {
                        slot.item->DrawItem(dc, g_test.agentLeft, g_test.agentTop,
                            g_test.agentWidth, 48, true);
                        break;
                    }
                }
            } else {
                int row = 0;
                for (const auto& slot : g_test.items) {
                    if (!equal_id(slot.id, L"bm_agents_quota") && !equal_id(slot.id, L"bm_agents_active")) continue;
                    slot.item->DrawItem(dc, g_test.agentLeft, g_test.agentTop + row * 24,
                        g_test.agentWidth, 24, true);
                    ++row;
                }
            }
            if (previousFont) SelectObject(dc, previousFont);
            EndPaint(hwnd, &paint);
        }
        return 0;
    }
    case WM_TIMER:
        InvalidateRect(hwnd, nullptr, FALSE);
        return 0;
    case WM_CLOSE:
        DestroyWindow(hwnd);
        return 0;
    case WM_DESTROY:
        KillTimer(hwnd, 1);
        if (g_nativeTooltip) { DestroyWindow(g_nativeTooltip); g_nativeTooltip = nullptr; }
        if (g_backgroundBrush) { DeleteObject(g_backgroundBrush); g_backgroundBrush = nullptr; }
        if (g_hostFont) { DeleteObject(g_hostFont); g_hostFont = nullptr; }
        PostQuitMessage(0);
        return 0;
    }
    return DefWindowProcW(hwnd, message, wParam, lParam);
}

void pump_messages() {
    MSG message{};
    while (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE)) {
        TranslateMessage(&message);
        DispatchMessageW(&message);
    }
}

bool wait_until(bool (*condition)(), DWORD timeoutMs) {
    const ULONGLONG deadline = GetTickCount64() + timeoutMs;
    while (GetTickCount64() < deadline) {
        pump_messages();
        if (condition()) return true;
        MsgWaitForMultipleObjectsEx(0, nullptr, 20, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
    }
    pump_messages();
    return condition();
}

struct WindowSearch {
    const wchar_t* title;
    DWORD pid;
    HWND found;
};

BOOL CALLBACK find_companion_window(HWND hwnd, LPARAM parameter) {
    auto* search = reinterpret_cast<WindowSearch*>(parameter);
    DWORD pid = 0;
    GetWindowThreadProcessId(hwnd, &pid);
    if (pid != search->pid) return TRUE;
    wchar_t title[256]{};
    GetWindowTextW(hwnd, title, static_cast<int>(std::size(title)));
    if (wcscmp(title, search->title) == 0) {
        search->found = hwnd;
        return FALSE;
    }
    return TRUE;
}

HWND companion_window(const wchar_t* title) {
    if (!g_companionPid) return nullptr;
    WindowSearch search{title, g_companionPid, nullptr};
    EnumWindows(find_companion_window, reinterpret_cast<LPARAM>(&search));
    return search.found;
}

bool window_visible_with_title(const wchar_t* title) {
    HWND hwnd = companion_window(title);
    return hwnd && IsWindowVisible(hwnd);
}

bool popup_visible() { return window_visible_with_title(kPopupTitle); }
bool usage_visible() { return window_visible_with_title(kUsageTitle); }
bool hardware_visible() { return window_visible_with_title(kHardwareTitle); }
bool options_visible() { return window_visible_with_title(kOptionsTitle); }
bool native_tooltip_hidden() { return g_nativeTooltip && !IsWindowVisible(g_nativeTooltip); }
bool native_tooltip_visible() { return g_nativeTooltip && IsWindowVisible(g_nativeTooltip); }
// The harness registers TTF_SUBCLASS. Send the actual button sequence to
// its owner so the common control relays exactly one event per message.
void check_tooltip_after_click(HWND host) {
    POINT pt{};
    if (!GetCursorPos(&pt) || !ScreenToClient(host, &pt))
        fail(L"Could not locate the pointer in the test taskbar.");
    LPARAM pos = MAKELPARAM(pt.x, pt.y);
    SendMessageW(host, WM_LBUTTONDOWN, MK_LBUTTON, pos);
    SendMessageW(host, WM_LBUTTONUP, 0, pos);
    SendMessageW(host, WM_MOUSEMOVE, 0, pos);
    if (wait_until(native_tooltip_visible, 350))
        fail(L"TrafficMonitor's tooltip reappeared after a taskbar button event.");
}

bool usage_hidden() { HWND hwnd = companion_window(kUsageTitle); return !hwnd || !IsWindowVisible(hwnd); }
bool hardware_hidden() { HWND hwnd = companion_window(kHardwareTitle); return !hwnd || !IsWindowVisible(hwnd); }
bool pointer_over_usage() {
    HWND popup = companion_window(kUsageTitle);
    RECT rect{};
    if (!popup || !IsWindowVisible(popup) || !GetWindowRect(popup, &rect)) return false;
    POINT interior{(rect.left+rect.right)/2, (rect.top+rect.bottom)/2};
    HWND under = WindowFromPoint(interior);
    return under && GetAncestor(under, GA_ROOT) == popup;
}
bool window_has_expected_size(const wchar_t* title, int minWidthDip, int maxWidthDip,
    int minHeightDip, int maxHeightDip) {
    HWND hwnd = companion_window(title);
    RECT rect{};
    if (!hwnd || !GetWindowRect(hwnd, &rect)) return false;
    const int width = rect.right - rect.left;
    const int height = rect.bottom - rect.top;
    const int dpi = static_cast<int>(GetDpiForWindow(hwnd));
    const int scale = dpi > 0 ? dpi : 96;
    std::wprintf(L"%ls size: %d x %d pixels (%d DPI)\n", title, width, height, scale);
    return width >= MulDiv(minWidthDip, scale, 96) && width <= MulDiv(maxWidthDip, scale, 96) &&
        height >= MulDiv(minHeightDip, scale, 96) && height <= MulDiv(maxHeightDip, scale, 96);
}
bool hardware_has_expected_size() { return window_has_expected_size(kHardwareTitle, 330, 390, 290, 350); }

bool usage_above_host() {
    HWND usage = companion_window(kUsageTitle);
    if (!usage || !IsWindowVisible(usage)) return false;
    HWND above = GetWindow(g_hostWindow, GW_HWNDPREV);
    for (int i = 0; above && i < 128; ++i, above = GetWindow(above, GW_HWNDPREV))
        if (above == usage) return true;
    return false;
}

bool usage_has_expected_capsule_geometry(HWND host, HWND usage) {
    RECT rect{};
    POINT itemStart{g_test.agentLeft, g_test.agentTop};
    if (!GetWindowRect(usage, &rect) || !ClientToScreen(host, &itemStart)) return false;
    const int dpi = static_cast<int>(GetDpiForWindow(host));
    const int leftOffset = rect.left - itemStart.x;
    const int rightOffset = rect.right - (itemStart.x + g_test.agentWidth);
    const int height = rect.bottom - rect.top;
    const int centerOffset = (rect.top + rect.bottom) - (itemStart.y * 2 + 48);
    std::wprintf(L"Agent hover capsule: left=%dpx from item, right=%dpx past item, height=%dpx, center delta=%dpx (%d DPI)\n",
        leftOffset, rightOffset, height, centerOffset / 2, dpi);
    return leftOffset >= 0 && leftOffset <= MulDiv(10,dpi,96) &&
        std::abs(rightOffset - MulDiv(94,dpi,96)) <= 2 &&
        height >= MulDiv(34,dpi,96) && height <= MulDiv(52,dpi,96) &&
        std::abs(centerOffset) <= 4;
}

BOOL CALLBACK dump_window(HWND hwnd, LPARAM) {
    DWORD pid = 0;
    GetWindowThreadProcessId(hwnd, &pid);
    if (pid != GetCurrentProcessId() && pid != g_companionPid) return TRUE;
    wchar_t title[256]{};
    wchar_t className[128]{};
    GetWindowTextW(hwnd, title, static_cast<int>(std::size(title)));
    GetClassNameW(hwnd, className, static_cast<int>(std::size(className)));
    std::fwprintf(stderr, L"WINDOW pid=%lu visible=%d class=%ls title=%ls\n", pid,
        IsWindowVisible(hwnd) ? 1 : 0, className, title);
    return TRUE;
}

void dump_windows() {
    POINT cursor{};
    GetCursorPos(&cursor);
    HWND under = WindowFromPoint(cursor);
    wchar_t title[256]{};
    DWORD pid = 0;
    GetWindowThreadProcessId(under, &pid);
    if (pid == GetCurrentProcessId() || pid == g_companionPid) {
        GetWindowTextW(under, title, static_cast<int>(std::size(title)));
        std::fwprintf(stderr, L"CURSOR=%ld,%ld HWND=%p pid=%lu title=%ls\n", cursor.x, cursor.y, under, pid, title);
    } else {
        std::fwprintf(stderr, L"CURSOR=%ld,%ld HWND=%p is outside the harness process set\n", cursor.x, cursor.y, under);
    }
    EnumWindows(dump_window, 0);
}

void dump_hover_state(const wchar_t* phase) {
    POINT cursor{};
    GetCursorPos(&cursor);
    HWND under = WindowFromPoint(cursor);
    wchar_t underClass[128]{};
    if (under) GetClassNameW(under, underClass, static_cast<int>(std::size(underClass)));
    std::fwprintf(stderr, L"HOVER phase=%ls cursor=%ld,%ld under=%p/%ls host=%p tooltip=%p tooltipVisible=%d popup=%p popupVisible=%d\n",
        phase, cursor.x, cursor.y, under, underClass, g_hostWindow, g_nativeTooltip,
        g_nativeTooltip && IsWindowVisible(g_nativeTooltip), companion_window(kPopupTitle), popup_visible());
    dump_windows();
}

std::vector<DWORD> child_companions() {
    std::vector<DWORD> result;
    HANDLE snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snapshot == INVALID_HANDLE_VALUE) return result;
    PROCESSENTRY32W entry{};
    entry.dwSize = sizeof(entry);
    if (Process32FirstW(snapshot, &entry)) {
        do {
            if (entry.th32ParentProcessID == GetCurrentProcessId() &&
                _wcsicmp(entry.szExeFile, L"BetterMonitor.exe") == 0) {
                result.push_back(entry.th32ProcessID);
            }
        } while (Process32NextW(snapshot, &entry));
    }
    CloseHandle(snapshot);
    return result;
}

bool wait_child_exit(HANDLE process, DWORD timeoutMs) {
    const ULONGLONG deadline = GetTickCount64() + timeoutMs;
    while (GetTickCount64() < deadline) {
        pump_messages();
        if (WaitForSingleObject(process, 0) == WAIT_OBJECT_0) return true;
        MsgWaitForMultipleObjectsEx(0, nullptr, 20, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
    }
    return WaitForSingleObject(process, 0) == WAIT_OBJECT_0;
}

bool check_dib_pixels(IPluginItem* item, int width, int height) {
    const int margin = 8;
    const int bitmapWidth = width + margin * 2;
    const int bitmapHeight = height + margin * 2;
    BITMAPINFO info{};
    info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    info.bmiHeader.biWidth = bitmapWidth;
    info.bmiHeader.biHeight = -bitmapHeight;
    info.bmiHeader.biPlanes = 1;
    info.bmiHeader.biBitCount = 32;
    info.bmiHeader.biCompression = BI_RGB;

    HDC screen = GetDC(nullptr);
    void* bits = nullptr;
    HBITMAP bitmap = CreateDIBSection(screen, &info, DIB_RGB_COLORS, &bits, nullptr, 0);
    HDC dc = bitmap ? CreateCompatibleDC(screen) : nullptr;
    ReleaseDC(nullptr, screen);
    if (!bitmap || !bits || !dc) {
        if (dc) DeleteDC(dc);
        if (bitmap) DeleteObject(bitmap);
        return false;
    }
    HGDIOBJ old = SelectObject(dc, bitmap);
    auto* pixels = static_cast<std::uint32_t*>(bits);
    std::fill(pixels, pixels + bitmapWidth * bitmapHeight, kTransparent);
    SetBkMode(dc, TRANSPARENT);
    SetTextColor(dc, RGB(255, 255, 255));
    item->DrawItem(dc, margin, margin, width, height, true);

    bool outsideTransparent = true;
    bool sawPainted = false;
    bool sawTransparentInside = false;
    for (int y = 0; y < bitmapHeight; ++y) {
        for (int x = 0; x < bitmapWidth; ++x) {
            const bool inside = x >= margin && x < margin + width && y >= margin && y < margin + height;
            const std::uint32_t pixel = pixels[y * bitmapWidth + x];
            if (!inside && pixel != kTransparent) outsideTransparent = false;
            if (inside && pixel != kTransparent) sawPainted = true;
            if (inside && pixel == kTransparent) sawTransparentInside = true;
        }
    }
    SelectObject(dc, old);
    DeleteDC(dc);
    DeleteObject(bitmap);
    return outsideTransparent && sawPainted && sawTransparentInside;
}

bool save_host_bitmap(HWND hwnd, const std::wstring& path) {
    RECT client{};
    if (!GetClientRect(hwnd, &client)) return false;
    const int width = client.right - client.left;
    const int height = client.bottom - client.top;
    if (width <= 0 || height <= 0) return false;
    BITMAPINFO info{};
    info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    info.bmiHeader.biWidth = width;
    info.bmiHeader.biHeight = -height;
    info.bmiHeader.biPlanes = 1;
    info.bmiHeader.biBitCount = 32;
    info.bmiHeader.biCompression = BI_RGB;
    info.bmiHeader.biSizeImage = static_cast<DWORD>(width * height * 4);
    void* bits = nullptr;
    HDC screen = GetDC(nullptr);
    HBITMAP bitmap = CreateDIBSection(screen, &info, DIB_RGB_COLORS, &bits, nullptr, 0);
    HDC memory = bitmap ? CreateCompatibleDC(screen) : nullptr;
    ReleaseDC(nullptr, screen);
    if (!bitmap || !memory || !bits) {
        if (memory) DeleteDC(memory);
        if (bitmap) DeleteObject(bitmap);
        return false;
    }
    HGDIOBJ old = SelectObject(memory, bitmap);
    HDC source = GetDC(hwnd);
    const bool copied = source && BitBlt(memory, 0, 0, width, height, source, 0, 0, SRCCOPY);
    if (source) ReleaseDC(hwnd, source);
    SelectObject(memory, old);
    DeleteDC(memory);
    if (!copied) { DeleteObject(bitmap); return false; }
    BITMAPFILEHEADER fileHeader{};
    fileHeader.bfType = 0x4D42;
    fileHeader.bfOffBits = sizeof(BITMAPFILEHEADER) + sizeof(BITMAPINFOHEADER);
    fileHeader.bfSize = fileHeader.bfOffBits + info.bmiHeader.biSizeImage;
    HANDLE file = CreateFileW(path.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS,
        FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) { DeleteObject(bitmap); return false; }
    DWORD written = 0;
    bool ok = WriteFile(file, &fileHeader, sizeof(fileHeader), &written, nullptr) && written == sizeof(fileHeader);
    ok = ok && WriteFile(file, &info.bmiHeader, sizeof(info.bmiHeader), &written, nullptr) && written == sizeof(info.bmiHeader);
    ok = ok && WriteFile(file, bits, info.bmiHeader.biSizeImage, &written, nullptr) && written == info.bmiHeader.biSizeImage;
    CloseHandle(file);
    DeleteObject(bitmap);
    return ok;
}

bool make_host_window(HINSTANCE instance, HWND* hwnd) {
    WNDCLASSEXW wc{};
    wc.cbSize = sizeof(wc);
    wc.hInstance = instance;
    wc.lpfnWndProc = WindowProc;
    wc.lpszClassName = kWindowClass;
    wc.hCursor = LoadCursorW(nullptr, MAKEINTRESOURCEW(32512));
    g_backgroundBrush = CreateSolidBrush(RGB(31, 35, 42));
    wc.hbrBackground = g_backgroundBrush;
    g_hostFont = CreateFontW(-MulDiv(11, 96, 72), 0, 0, 0, FW_NORMAL, FALSE, FALSE, FALSE,
        DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY,
        VARIABLE_PITCH, L"Segoe UI");
    if (!RegisterClassExW(&wc) && GetLastError() != ERROR_CLASS_ALREADY_EXISTS) return false;

    *hwnd = CreateWindowExW(WS_EX_TOPMOST | WS_EX_APPWINDOW, kWindowClass, kWindowTitle,
        WS_POPUP | WS_BORDER, 80, 120,
        g_test.windowWidth, g_test.windowHeight, nullptr, nullptr, instance, nullptr);
    if (!*hwnd) return false;
    SetTimer(*hwnd, 1, 200, nullptr);
    ShowWindow(*hwnd, SW_SHOWNOACTIVATE);
    UpdateWindow(*hwnd);
    INITCOMMONCONTROLSEX controls{ sizeof(controls), ICC_WIN95_CLASSES };
    if (!InitCommonControlsEx(&controls)) {
        std::fwprintf(stderr, L"InitCommonControlsEx failed: %lu\n", GetLastError());
        return false;
    }
    g_nativeTooltip = CreateWindowExW(WS_EX_TOPMOST, TOOLTIPS_CLASSW, nullptr,
        WS_POPUP | TTS_ALWAYSTIP, CW_USEDEFAULT, CW_USEDEFAULT, CW_USEDEFAULT, CW_USEDEFAULT,
        *hwnd, nullptr, instance, nullptr);
    if (!g_nativeTooltip) {
        std::fwprintf(stderr, L"CreateWindowExW tooltips_class32 failed: %lu\n", GetLastError());
        return false;
    }
    TOOLINFOW tool{};
    tool.cbSize = TTTOOLINFOW_V1_SIZE;
    tool.uFlags = TTF_SUBCLASS;
    tool.hwnd = *hwnd;
    tool.uId = 1;
    GetClientRect(*hwnd, &tool.rect);
    // The first label starts at x=8. Keep its blank left inset outside the
    // tool so TTF_SUBCLASS can relay a real mouse move out of the tool.
    tool.rect.left = 8;
    tool.lpszText = const_cast<LPWSTR>(L"Native network and system readings");
    if (!SendMessageW(g_nativeTooltip, TTM_ADDTOOLW, 0, reinterpret_cast<LPARAM>(&tool))) {
        std::fwprintf(stderr, L"TTM_ADDTOOLW failed: %lu cbSize=%u sizeof=%zu flags=%u hwnd=%p id=%p\n",
            GetLastError(), tool.cbSize, sizeof(tool), tool.uFlags, tool.hwnd, reinterpret_cast<void*>(tool.uId));
        DestroyWindow(g_nativeTooltip); g_nativeTooltip = nullptr;
        return false;
    }
    SendMessageW(g_nativeTooltip, TTM_SETDELAYTIME, TTDT_INITIAL, 100);
    return true;
}

void set_cursor(POINT target) {
    BOOL moved = SetCursorPos(target.x, target.y);
    POINT actual{};
    GetCursorPos(&actual);
    if (!moved || actual.x != target.x || actual.y != target.y) {
        const int left = GetSystemMetrics(SM_XVIRTUALSCREEN);
        const int top = GetSystemMetrics(SM_YVIRTUALSCREEN);
        const int width = std::max(2, GetSystemMetrics(SM_CXVIRTUALSCREEN));
        const int height = std::max(2, GetSystemMetrics(SM_CYVIRTUALSCREEN));
        INPUT input{};
        input.type = INPUT_MOUSE;
        input.mi.dx = static_cast<LONG>((static_cast<long long>(target.x - left) * 65535) / (width - 1));
        input.mi.dy = static_cast<LONG>((static_cast<long long>(target.y - top) * 65535) / (height - 1));
        input.mi.dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK;
        const UINT sent = SendInput(1, &input, sizeof(input));
        GetCursorPos(&actual);
        std::fwprintf(stderr,
            L"Mouse move diagnostic: SetCursorPos=%d SendInput=%u target=%ld,%ld actual=%ld,%ld virtual=%d,%d,%d,%d\n",
            moved, sent, target.x, target.y, actual.x, actual.y, left, top, width, height);
        g_cursorMotionBlocked = true;
    }
}

void position_host_under_stationary_cursor(HWND hwnd, int clientX, int clientY) {
    POINT target{clientX, clientY}, cursor{};
    if (!ClientToScreen(hwnd, &target)) fail(L"Could not locate the native host target area on screen.");
    GetCursorPos(&cursor);
    RECT rect{};
    if (!GetWindowRect(hwnd, &rect)) fail(L"Could not measure the native host window.");
    const int width = rect.right - rect.left, height = rect.bottom - rect.top;
    if (!SetWindowPos(hwnd, HWND_TOPMOST, rect.left + cursor.x - target.x,
        rect.top + cursor.y - target.y, width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW)) {
        fail(L"Could not move the test host beneath the stationary cursor.");
    }
    InvalidateRect(hwnd, nullptr, FALSE);
    UpdateWindow(hwnd);
    if (g_test.plugin) g_test.plugin->DataRequired();
    if (WindowFromPoint(cursor) != hwnd) fail(L"The test host is not the topmost window under the stationary cursor.");
}

void collect_items(ITMPlugin* plugin) {
    bool sawQuota = false, sawActive = false, sawCombined = false;
    for (int index = 0; index < 8; ++index) {
        IPluginItem* item = plugin->GetItem(index);
        if (!item) {
            if (index == 0) fail(L"Plugin returned no display items.");
            for (int later = index + 1; later < 8; ++later) {
                if (plugin->GetItem(later)) fail(L"Plugin item indexes must be contiguous.");
            }
            break;
        }
        const wchar_t* id = item->GetItemId();
        if (!id || !*id) fail(L"Plugin returned an empty official item ID.");
        ItemSlot slot{ id, item };
        if (equal_id(slot.id, L"bm_agents_quota")) sawQuota = true;
        else if (equal_id(slot.id, L"bm_agents_active")) sawActive = true;
        else if (equal_id(slot.id, L"bm_agents_status")) sawCombined = true;
        else fail(L"Plugin returned an unexpected official item ID.");
        g_test.items.push_back(std::move(slot));
    }
    if (!sawCombined || !sawQuota || !sawActive) {
        fail(L"Expected the official bm_agents_status, bm_agents_quota, and bm_agents_active item IDs.");
    }
    g_test.combined = sawCombined;
    g_test.agentWidth = 0;

    HDC dc = GetDC(nullptr);
    for (const auto& slot : g_test.items) {
        if (!slot.item->IsCustomDraw()) fail(L"Native agent items must use the official custom-draw ABI.");
        const int width = slot.item->GetItemWidthEx(dc);
        if (width <= 0) fail(L"GetItemWidthEx returned a non-positive width.");
        if (equal_id(slot.id, L"bm_agents_status") ||
            equal_id(slot.id, L"bm_agents_quota") ||
            equal_id(slot.id, L"bm_agents_active")) {
            g_test.agentWidth = std::max(g_test.agentWidth, width);
        }
        const int itemHeight = equal_id(slot.id, L"bm_agents_status") ? 48 : 24;
        if (!check_dib_pixels(slot.item, width, itemHeight)) {
            ReleaseDC(nullptr, dc);
            fail(L"DrawItem changed pixels outside its clip or failed to preserve transparent DIB pixels.");
        }
    }
    ReleaseDC(nullptr, dc);
    g_test.windowWidth = std::max(440, g_test.agentLeft + g_test.agentWidth + 24);
    g_test.windowHeight = 64;
}

void move_to_agent(HWND hwnd) {
    g_hostWindow = hwnd;
    POINT point{g_test.agentLeft + 16, g_test.agentTop + (g_test.combined ? 24 : 12)};
    if (!ClientToScreen(hwnd, &point)) fail(L"Could not convert the agent row position to screen coordinates.");
    set_cursor(point);
    if (g_cursorMotionBlocked) position_host_under_stationary_cursor(hwnd,
        g_test.agentLeft + g_test.agentWidth / 2, g_test.agentTop + (g_test.combined ? 24 : 12));
    InvalidateRect(hwnd, nullptr, FALSE);
}

void move_to_neighbor(HWND hwnd) {
    if (g_cursorMotionBlocked) {
        HWND popup = companion_window(kPopupTitle);
        RECT rect{}; POINT cursor{};
        if (popup && GetWindowRect(popup, &rect) && GetCursorPos(&cursor)) {
            int width = rect.right - rect.left, height = rect.bottom - rect.top;
            int left = GetSystemMetrics(SM_XVIRTUALSCREEN), top = GetSystemMetrics(SM_YVIRTUALSCREEN);
            int right = left + GetSystemMetrics(SM_CXVIRTUALSCREEN), bottom = top + GetSystemMetrics(SM_CYVIRTUALSCREEN);
            int x = cursor.x < (left + right) / 2 ? right - width : left;
            int y = cursor.y < (top + bottom) / 2 ? bottom - height : top;
            SetWindowPos(popup, HWND_TOPMOST, x, y, width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }
    }
    POINT point{72, 26};
    if (!ClientToScreen(hwnd, &point)) fail(L"Could not convert the neighboring item position to screen coordinates.");
    set_cursor(point);
    if (g_cursorMotionBlocked) position_host_under_stationary_cursor(hwnd, 72, 26);
    if (g_test.plugin) g_test.plugin->DataRequired();
    InvalidateRect(hwnd, nullptr, FALSE);
}

// TTF_SUBCLASS relays moves from its owner only. Jumping straight to
// another window never delivers WM_MOUSEMOVE outside the tool rectangle.
// Cross the blank inset while the host still receives pointer messages.
void return_after_click(HWND hwnd) {
    POINT padding{3,26};
    if (!ClientToScreen(hwnd, &padding)) fail(L"Could not locate the taskbar inset.");
    set_cursor(padding);
    if (g_cursorMotionBlocked) position_host_under_stationary_cursor(hwnd,3,26);
    POINT actual{};
    GetCursorPos(&actual);
    if (WindowFromPoint(actual)!=hwnd || !ScreenToClient(hwnd,&actual) || actual.x<0 || actual.x>=8)
        fail(L"Did not reach the test host's inset outside its tooltip tool.");
    if (wait_until(native_tooltip_visible, 350) || !usage_hidden())
        fail(L"Native tooltip or capsule remained active outside the tool.");
    move_to_neighbor(hwnd);
}

void click_agent_item(HWND hwnd) {
    for (const auto& slot : g_test.items) {
        if (equal_id(slot.id, L"bm_agents_status")) {
            if (slot.item->OnMouseEvent(IPluginItem::MT_RCLICKED, 0, 0, hwnd, IPluginItem::MF_TASKBAR_WND) ||
                slot.item->OnMouseEvent(IPluginItem::MT_LCLICKED, 0, 0, hwnd, 0))
                fail(L"The plugin intercepted a context click or a non-taskbar click.");
            return;
        }
    }
    fail(L"Could not find the combined agent item to click.");
}

void click_agent_item_without_companion(const wchar_t* dllPath, HWND hwnd) {
    HMODULE library = LoadLibraryExW(dllPath, nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
    if (!library) fail(L"Could not load the isolated click-test plugin copy.");
    using GetPlugin = ITMPlugin* (__cdecl*)();
    auto getPlugin = reinterpret_cast<GetPlugin>(GetProcAddress(library, "TMPluginGetInstance"));
    ITMPlugin* plugin = getPlugin ? getPlugin() : nullptr;
    if (!plugin || plugin->GetAPIVersion() != 7) { FreeLibrary(library); fail(L"Isolated click-test plugin did not expose ABI version 7."); }
    TestTrafficMonitor host;
    plugin->OnInitialize(&host);
    IPluginItem* agent = nullptr;
    for (int i = 0; i < 8; ++i) {
        IPluginItem* item = plugin->GetItem(i);
        if (!item) break;
        if (equal_id(item->GetItemId(), L"bm_agents_status")) agent = item;
    }
    if (!agent) { FreeLibrary(library); fail(L"Isolated plugin did not expose the combined agent item."); }
    if (agent->OnMouseEvent(IPluginItem::MT_LCLICKED, 0, 0, hwnd, 0) ||
        agent->OnMouseEvent(IPluginItem::MT_RCLICKED, 0, 0, hwnd, IPluginItem::MF_TASKBAR_WND)) {
        FreeLibrary(library); fail(L"The isolated plugin intercepted a non-taskbar or context click.");
    }
    if (!agent->OnMouseEvent(IPluginItem::MT_LCLICKED, g_test.agentLeft + 8,
        g_test.agentTop + 16, hwnd, IPluginItem::MF_TASKBAR_WND)) {
        FreeLibrary(library); fail(L"The agent item did not handle a taskbar left click.");
    }
    if (!FreeLibrary(library)) fail(L"Could not unload the isolated click-test plugin copy.");
}

void nudge_cursor_inside_agent(HWND hwnd) {
    POINT point{g_test.agentLeft + 20, g_test.agentTop + (g_test.combined ? 24 : 12)};
    if (!ClientToScreen(hwnd, &point)) fail(L"Could not locate the agent item for a native tooltip reschedule.");
    set_cursor(point);
    set_cursor(POINT{ point.x + 2, point.y });
    set_cursor(point);
}

void close_options_window() {
    HWND hwnd = companion_window(kOptionsTitle);
    if (hwnd) SendMessageW(hwnd, WM_CLOSE, 0, 0);
}

int run(const wchar_t* dllPath, const wchar_t* bitmapPath, const wchar_t* clickDllPath, bool hardwareHover) {
    g_bitmapPath = bitmapPath ? bitmapPath : L"";
    HMODULE library = LoadLibraryExW(dllPath, nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
    if (!library) {
        std::fwprintf(stderr, L"LoadLibraryEx failed for %ls: %lu\n", dllPath, GetLastError());
        return 1;
    }
    using GetPlugin = ITMPlugin* (__cdecl*)();
    auto getPlugin = reinterpret_cast<GetPlugin>(GetProcAddress(library, "TMPluginGetInstance"));
    if (!getPlugin) { FreeLibrary(library); fail(L"TMPluginGetInstance export is missing."); }
    ITMPlugin* plugin = getPlugin();
    if (!plugin || plugin->GetAPIVersion() != 7) { FreeLibrary(library); fail(L"Plugin API version is not the official version 7 ABI."); }
    g_test.plugin = plugin;

    TestTrafficMonitor host;
    plugin->OnInitialize(&host);
    plugin->OnExtenedInfo(ITMPlugin::EI_DRAW_TASKBAR_WND, L"1");
    plugin->OnExtenedInfo(ITMPlugin::EI_VALUE_TEXT_COLOR, L"16777215");
    plugin->DataRequired();
    collect_items(plugin);

    HINSTANCE instance = GetModuleHandleW(nullptr);
    HWND window{};
    if (!make_host_window(instance, &window)) { FreeLibrary(library); fail(L"Could not create the custom-class test taskbar host window."); }
    SetForegroundWindow(window);

    const ULONGLONG helperDeadline = GetTickCount64() + 10000;
    DWORD companionPid = 0;
    while (GetTickCount64() < helperDeadline && !companionPid) {
        plugin->DataRequired();
        pump_messages();
        const auto children = child_companions();
        if (!children.empty()) companionPid = children.front();
        MsgWaitForMultipleObjectsEx(0, nullptr, 20, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
    }
    if (!companionPid) { DestroyWindow(window); FreeLibrary(library); fail(L"Packaged BetterMonitor.exe companion did not start."); }
    g_companionPid = companionPid;
    HANDLE companion = OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION, FALSE, companionPid);
    if (!companion) { DestroyWindow(window); FreeLibrary(library); fail(L"Could not open the harness-owned companion process for exit verification."); }

    // Warm the collector before checking hover transitions; helper startup can take several seconds.
    move_to_agent(window);
    if (!wait_until(usage_visible, 12000)) {
        dump_hover_state(L"warm-usage-open");
        close_options_window(); DestroyWindow(window); FreeLibrary(library); CloseHandle(companion);
        fail(L"The warmed helper did not open the usage strip on agent hover.");
    }
    HWND usage = companion_window(kUsageTitle);
    if (!usage_has_expected_capsule_geometry(window, usage))
        fail(L"The single transparent hover capsule must span the pet and readings, append reset details and stay centered.");
    if (!usage || !(GetWindowLongPtrW(usage, GWL_EXSTYLE) & WS_EX_TRANSPARENT) ||
        !(GetWindowLongPtrW(usage, GWL_EXSTYLE) & WS_EX_NOACTIVATE))
        fail(L"The usage strip is not both click-through and nonactivating.");
    if (popup_visible()) fail(L"The full agent statistics window appeared during simple hover.");
    if (!native_tooltip_hidden()) fail(L"The native tooltip stayed visible while the agent usage strip was open.");
    if (pointer_over_usage()) fail(L"The usage strip intercepted the pointer during simple hover.");
    // Simulate Explorer raising its taskbar after the strip was shown.
    // The cursor stays on the same item, so no fresh mouse entry can help.
    if (!wait_until(usage_above_host, 1500)) fail(L"Usage opened behind the taskbar.");
    for (int attempt = 0; attempt < 3; ++attempt) {
        if (!SetWindowPos(window, HWND_TOPMOST, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER))
            fail(L"Failed to raise the taskbar fixture.");
        if (!wait_until(usage_above_host, 1500) || usage != companion_window(kUsageTitle))
            fail(L"A stationary hover stayed behind the taskbar or recreated the pill.");
        if (GetForegroundWindow() == usage || pointer_over_usage())
            fail(L"Layer repair took focus or intercepted a taskbar click.");
    }
    std::wprintf(L"Stationary hover recovered from three taskbar raises.\n");
    move_to_neighbor(window);
    if (!wait_until(usage_hidden, 6000)) {
        dump_hover_state(L"usage-dismiss");
        close_options_window(); DestroyWindow(window); FreeLibrary(library); CloseHandle(companion);
        fail(L"Leaving the agent item did not dismiss the usage strip.");
    }
    if (hardwareHover) {
        if (!wait_until(hardware_visible, 6000) || !hardware_has_expected_size())
            fail(L"Hardware hover did not show the hardware card at its expected geometry.");
        if (!native_tooltip_hidden()) fail(L"The native tooltip was not suppressed by hardware hover.");
        check_tooltip_after_click(window);
    } else {
        if (!hardware_hidden() || !wait_until(native_tooltip_visible, 2000)) {
            dump_hover_state(L"hardware-fallback");
            fail(L"With HardwareHover disabled, the native tooltip did not return over hardware readings.");
        }
        check_tooltip_after_click(window);
        return_after_click(window);
        if (!wait_until(native_tooltip_visible, 2000)) {
            dump_hover_state(L"hardware-fallback-after-click-reenter");
            fail(L"With HardwareHover disabled, leaving and re-entering the native tool did not restore its tooltip over hardware readings.");
        }
    }
    move_to_agent(window);
    if (!wait_until(hardware_hidden, 3000) || !wait_until(native_tooltip_hidden, 2000)) {
        dump_hover_state(L"hardware-to-agent");
        close_options_window(); DestroyWindow(window); FreeLibrary(library); CloseHandle(companion);
        fail(L"Returning to the agent item did not dismiss hardware hover and suppress the native tooltip.");
    }
    if (!wait_until(usage_visible, 12000) || popup_visible()) {
        close_options_window(); DestroyWindow(window); FreeLibrary(library); CloseHandle(companion);
        fail(L"Moving back over the agent item did not reopen only the usage strip.");
    }
    nudge_cursor_inside_agent(window);
    if (wait_until(native_tooltip_visible, 600) || pointer_over_usage()) {
        close_options_window(); DestroyWindow(window); FreeLibrary(library); CloseHandle(companion);
        fail(L"The usage strip captured pointer transit or allowed a native tooltip to reappear.");
    }
    check_tooltip_after_click(window);
    click_agent_item(window);
    if (clickDllPath) click_agent_item_without_companion(clickDllPath, window);
    plugin->DataRequired();
    const ULONGLONG frameDeadline = GetTickCount64() + 1800;
    while (GetTickCount64() < frameDeadline) {
        pump_messages();
        MsgWaitForMultipleObjectsEx(0, nullptr, 20, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
    }
    InvalidateRect(window, nullptr, FALSE);
    UpdateWindow(window);
    if (!save_host_bitmap(window, g_bitmapPath)) {
        close_options_window(); DestroyWindow(window); FreeLibrary(library); CloseHandle(companion);
        fail(L"Could not save the test-host-only native item bitmap.");
    }
    std::wprintf(L"Rendered native item bitmap: %ls\n", g_bitmapPath.c_str());
    std::fflush(stdout);
    return_after_click(window);
    if (!wait_until(usage_hidden, 6000)) {
        close_options_window(); DestroyWindow(window); FreeLibrary(library); CloseHandle(companion);
        fail(L"Moving the mouse away from the agent item did not dismiss the usage strip.");
    }
    if (hardwareHover ? !wait_until(hardware_visible, 6000) : !wait_until(native_tooltip_visible, 2000)) {
        dump_hover_state(L"hardware-after-click");
        close_options_window(); DestroyWindow(window); FreeLibrary(library); CloseHandle(companion);
        fail(L"The expected hardware hover or restored native tooltip did not appear over the neighboring reading.");
    }
    move_to_agent(window);
    if (!wait_until(usage_visible, 12000)) {
        dump_windows();
        close_options_window(); DestroyWindow(window); FreeLibrary(library); CloseHandle(companion);
        fail(L"Moving back over the agent item did not reopen the popup.");
    }

    const auto optionResult = plugin->ShowOptionsDialog(window);
    if (optionResult == ITMPlugin::OR_OPTION_NOT_PROVIDED || !wait_until(options_visible, 10000)) {
        close_options_window(); DestroyWindow(window); FreeLibrary(library); CloseHandle(companion);
        fail(L"The official ShowOptionsDialog entry point did not open plugin options.");
    }
    close_options_window();
    pump_messages();

    std::wprintf(L"Native ABI passed: API 7; item IDs:");
    for (const auto& slot : g_test.items) std::wprintf(L" %ls", slot.id.c_str());
    std::wprintf(L"; helper=%lu; usage strip, stats absent, dismiss/reopen, hardware-hover=%d, options opened.\n", companionPid, hardwareHover ? 1 : 0);
    std::fflush(stdout);

    DestroyWindow(window);
    if (!FreeLibrary(library)) { CloseHandle(companion); fail(L"FreeLibrary failed for plugin DLL."); }
    if (!wait_child_exit(companion, 10000)) {
        TerminateProcess(companion, 1);
        WaitForSingleObject(companion, 3000);
        CloseHandle(companion);
        fail(L"Packaged helper did not exit after the host unloaded the plugin DLL.");
    }
    CloseHandle(companion);
    if (window_visible_with_title(kPopupTitle) || window_visible_with_title(kUsageTitle) ||
        window_visible_with_title(kHardwareTitle) || window_visible_with_title(kOptionsTitle)) {
        fail(L"A plugin companion window remained visible after DLL unload.");
    }
    std::wprintf(L"Helper exited after plugin unload; harness finished cleanly.\n");
    return 0;
}
}

int wmain(int argc, wchar_t** argv) {
    if ((argc != 4 && argc != 6) || wcscmp(argv[2], L"--bitmap") != 0 || (argc == 6 && wcscmp(argv[4], L"--click-dll") != 0)) {
        std::fwprintf(stderr, L"Usage: TrafficMonitorNativeAbi.exe <path-to-BetterMonitorAgents.dll> --bitmap <output-bmp> [--click-dll <isolated-DLL-copy>]\n");
        return 2;
    }
    wchar_t mode[8]{};
    const DWORD modeLength = GetEnvironmentVariableW(L"BETTERMONITOR_TEST_HARDWARE_HOVER", mode, static_cast<DWORD>(std::size(mode)));
    const bool hardwareHover = modeLength == 0 || wcscmp(mode, L"1") == 0 || _wcsicmp(mode, L"true") == 0;
    return run(argv[1], argv[3], argc == 6 ? argv[5] : nullptr, hardwareHover);
}
