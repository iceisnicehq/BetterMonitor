// An isolated host window. The tests never touch Explorer or a real icon.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include "../../plugin/TrayTip.h"
#include <cassert>
#include <cstdio>

class StubTrafficMonitor final : public ITrafficMonitor {
public:
    explicit StubTrafficMonitor(int apiVersion) : apiVersion_(apiVersion) {}
    int GetAPIVersion() override { return apiVersion_; }
    const wchar_t* GetVersion() override { return version; }
    double GetMonitorValue(MonitorItem item) override {
        ++calls;
        return 1000.25 + static_cast<int>(item);
    }
    const wchar_t* GetMonitorValueString(MonitorItem, int) override { return L""; }
    void ShowNotifyMessage(const wchar_t*) override {}
    unsigned short GetLanguageId() const override { return 1033; }
    const wchar_t* GetPluginConfigDir() const override { return L""; }
    int GetDPI(DPIType) const override { return 96; }
    unsigned int GetThemeColor() const override { return 0; }
    const wchar_t* GetStringRes(const wchar_t*, const wchar_t*) override { return L""; }
    const wchar_t* version = L"1.86";
    int calls{};
private:
    int apiVersion_;
};

namespace {
constexpr UINT callback = WM_USER + 1005;
constexpr WPARAM mainTimer = 1234;
unsigned hostRefreshes{}, modifications{}, clicks{};
UINT lastId{};
HWND expectedOwner{};
bool accept = true;
std::wstring actual;

BOOL WINAPI fake_notify(DWORD action, PNOTIFYICONDATAW icon) {
    assert(action == NIM_MODIFY && icon->hWnd == expectedOwner);
    assert(icon->cbSize == sizeof(*icon) && icon->uFlags == NIF_TIP);
    assert(!icon->hIcon && !icon->uCallbackMessage && !icon->szInfo[0]);
    assert(icon->szTip[127] == 0 && wcslen(icon->szTip) <= 127);
    ++modifications;
    actual = icon->szTip;
    lastId = icon->uID;
    return accept;
}

LRESULT CALLBACK procedure(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp) {
    if (msg == WM_TIMER && wp == mainTimer) {
        ++hostRefreshes;
        actual = L"Original tooltip";
        return 37;
    }
    if (msg == callback && lp == WM_LBUTTONDOWN) { ++clicks; return 42; }
    if (msg == callback && lp == WM_RBUTTONUP) { ++clicks; return 43; }
    return DefWindowProcW(hwnd, msg, wp, lp);
}
}

int wmain() {
    WNDCLASSW cls{};
    cls.hInstance=GetModuleHandleW(nullptr);
    cls.lpfnWndProc=procedure;
    cls.lpszClassName=L"TrafficMonitor_r7XZaS4p";
    assert(RegisterClassW(&cls));
    auto owner=CreateWindowExW(0,cls.lpszClassName,L"TrafficMonitor",WS_POPUP,
        0,0,1,1,nullptr,nullptr,cls.hInstance,nullptr);
    assert(owner); expectedOwner=owner;

    StubTrafficMonitor host(0);
    bm_tray::State state{};
    bm_tray::TrayTip tray(fake_notify);
    auto tick=[&]() { assert(SendMessageW(owner,WM_TIMER,mainTimer,0)==37); };
    double values[13]{6646,252723,5,58,13,39,38,-1,-1,1,-1,0,0};
    state.enabled=1;
    host.version=L"1.85";
    tray.initialize(&host,&state);
    tray.attach(); tray.sample(values); tick();
    assert(modifications==0);
    host.version=L"1.86";
    tray.initialize(&host,&state);
    tray.attach(); tray.attach(); tick();
    assert(modifications==0); // No valid sample yet.
    tray.sample(values);
    SendMessageW(owner,WM_TIMER,1238,0);
    assert(modifications==0);
    tick();
    assert(hostRefreshes==3 && modifications==1 && lastId==0);
    assert(actual==bm_tray::format_tip(values) && actual.find(L"GPU 13% \u00B7 38\u00B0C")!=std::wstring::npos);
    assert(state.accepted && state.sequence==2 && actual==state.text);
    SendMessageW(owner,callback,83,WM_MOUSEMOVE);
    SendMessageW(owner,callback,83,WM_MOUSEMOVE);
    assert(lastId==83 && modifications==2);
    assert(SendMessageW(owner,callback,83,WM_LBUTTONDOWN)==42 && clicks==1 && modifications==2);
    assert(SendMessageW(owner,callback,83,WM_RBUTTONUP)==43 && clicks==2 && modifications==2);
    values[ITrafficMonitor::MI_GPU_TEMP]=45.8;
    tray.sample(values); tick();
    assert(actual.find(L"GPU 13% \u00B7 45\u00B0C")!=std::wstring::npos && modifications==3);
    state.enabled=0; tick();
    // A shell-recreated icon can report a different ID during opt-out.
    SendMessageW(owner,callback,101,WM_MOUSEMOVE);
    assert(actual==L"Original tooltip" && modifications==3);
    state.enabled=1;
    accept=false; tick();
    assert(!state.accepted && state.sequence==8 && modifications==4);
    accept=true; tick();
    assert(state.accepted && modifications==5 && lastId==101);
    assert(DestroyWindow(owner));
    assert(UnregisterClassW(cls.lpszClassName,cls.hInstance));
    puts("Tray tooltip refresh, ownership, icon discovery, unchanged clicks, opt-out and recovery passed.");
    return 0;
}
