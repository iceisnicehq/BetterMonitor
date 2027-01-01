// Isolated TrafficMonitor 1.86 stand-in. Exercise the packaged DLL and
// companion together, including the actual relaunch. No real sensors or games.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <atomic>
#include <cstdio>
#include <thread>
#include "../../plugin/vendor/PluginInterface.h"

namespace {
constexpr wchar_t hostClass[] = L"TrafficMonitor_r7XZaS4p";
constexpr wchar_t first[] = L"Error getting hardware monitoring data!";
constexpr wchar_t second[] = L"Index was outside the bounds of the array.";
constexpr wchar_t caption[] = L"TrafficMonitor";

struct Host final : ITrafficMonitor {
    int GetAPIVersion() override { return 0; }
    const wchar_t* GetVersion() override { return L"1.86"; }
    double GetMonitorValue(MonitorItem item) override { return item==MI_GPU_TEMP ? -1.0 : 32.0; }
    const wchar_t* GetMonitorValueString(MonitorItem,int) override { return L""; }
    void ShowNotifyMessage(const wchar_t*) override {}
    unsigned short GetLanguageId() const override { return 1033; }
    const wchar_t* GetPluginConfigDir() const override { return L""; }
    int GetDPI(DPIType) const override { return 96; }
    unsigned int GetThemeColor() const override { return 0; }
    const wchar_t* GetStringRes(const wchar_t*,const wchar_t*) override { return L""; }
};
std::atomic<int> focusChanges{}, shows{}, unhandled{};
std::atomic<bool> stop{}, failed{};
HWND mainWindow{};

void note(const char* line) {
    FILE* f{};
    if (fopen_s(&f,"quiet.log","a") == 0) { fprintf(f,"%s\n",line); fclose(f); }
}
bool require(bool ok,const char* why) {
    if (!ok) { failed=true; note(why); }
    return ok;
}
LRESULT CALLBACK windowProc(HWND w,UINT msg,WPARAM wp,LPARAM lp) {
    if ((msg==WM_ACTIVATE && LOWORD(wp)!=WA_INACTIVE) || msg==WM_SETFOCUS) ++focusChanges;
    if (msg==WM_CLOSE && w==mainWindow) stop=true;
    return DefWindowProcW(w,msg,wp,lp);
}
// The test guard runs only if the DLL lets a real Windows message box
// through. End it before display so negative cases cannot block automation.
LRESULT CALLBACK fallback(int code,WPARAM wp,LPARAM lp) {
    if (code==HCBT_ACTIVATE) {
        const HWND w=reinterpret_cast<HWND>(wp);
        if (GetClassLongPtrW(w,GCW_ATOM)==32770) {
            ++unhandled;
            EndDialog(w,IDOK);
            return 1;
        }
    }
    return CallNextHookEx(nullptr,code,wp,lp);
}
LRESULT CALLBACK observe(int code,WPARAM wp,LPARAM lp) {
    if (code>=0) {
        const auto* m=reinterpret_cast<CWPSTRUCT*>(lp);
        if (m->message==WM_SETFOCUS || (m->message==WM_ACTIVATE && LOWORD(m->wParam)!=WA_INACTIVE)) ++focusChanges;
        // The three child controls get WS_VISIBLE while their dialog is
        // still hidden. Count a dialog show or a genuinely visible child.
        if ((m->message==WM_SHOWWINDOW && m->wParam) ||
            (m->message==WM_WINDOWPOSCHANGED && (reinterpret_cast<const WINDOWPOS*>(m->lParam)->flags & SWP_SHOWWINDOW))) {
            if (GetClassLongPtrW(m->hwnd,GCW_ATOM)==32770 || IsWindowVisible(m->hwnd)) ++shows;
        }
    }
    return CallNextHookEx(nullptr,code,wp,lp);
}
void sensor(ITMPlugin* plugin) {
    auto fallbackHook = SetWindowsHookExW(WH_CBT,fallback,nullptr,GetCurrentThreadId());
    auto observer = SetWindowsHookExW(WH_CALLWNDPROC,observe,nullptr,GetCurrentThreadId());
    if (!require(fallbackHook && observer,"FAIL: test observers")) { stop=true; return; }
    plugin->DataRequired();
    // Allow the private companion to finish initialization.
    Sleep(2800);
    for (const auto* text : {first,second,first,second}) {
        if (stop) break;
        const int reply=MessageBoxW(nullptr,text,caption,MB_ICONERROR|MB_OK);
        if (reply!=IDOK || unhandled || shows || focusChanges) {
            char detail[180]{};
            sprintf_s(detail,"FAIL: sensor result=%d, test guard=%d, shows=%d, activations=%d",reply,
                      unhandled.load(),shows.load(),focusChanges.load());
            note(detail);
            failed=true;
            stop=true;
            break;
        }
        plugin->DataRequired();
        Sleep(550);
    }
    if (!stop) {
        // One dialog can attempt activation more than once.
        unhandled=0;
        MessageBoxW(nullptr,L"An unrelated message",caption,MB_OK);
        require(unhandled>0,"FAIL: unrelated message swallowed");
        unhandled=0;
        MessageBoxW(nullptr,second,caption,MB_RETRYCANCEL);
        require(unhandled>0,"FAIL: user choice swallowed");
        if (!failed) note("OK sensor dialogs blocked before show, activation and focus; unrelated dialogs preserved");
    }
    UnhookWindowsHookEx(observer);
    UnhookWindowsHookEx(fallbackHook);
}
}

int wmain(int argc,wchar_t**) {
    if (GetFileAttributesW(L"quiet-fixture.flag")==INVALID_FILE_ATTRIBUTES) return 2;
    const bool restarted=argc==1;
    wchar_t marker[8]{};
    bool marked=GetEnvironmentVariableW(L"BETTERMONITOR_SENSOR_RESTART",marker,8)==1 && marker[0]=='1';
    if (!require(marked==restarted,"FAIL: recovery marker mismatch")) return 1;
    auto module=LoadLibraryExW(L"plugins\\BetterMonitorAgents.dll",nullptr,0);
    if (!require(module!=nullptr,"FAIL: DLL load"))return 1;
    auto entry=reinterpret_cast<ITMPlugin*(__cdecl*)()>(GetProcAddress(module,"TMPluginGetInstance"));
    ITMPlugin* plugin=entry?entry():nullptr;
    if (!require(plugin!=nullptr,"FAIL: plugin entry"))return 1;
    Host host;
    plugin->OnInitialize(&host);

    WNDCLASSW cls{};
    cls.hInstance=GetModuleHandleW(nullptr);cls.lpfnWndProc=windowProc;cls.lpszClassName=hostClass;
    if (!require(RegisterClassW(&cls)!=0,"FAIL: register"))return 1;
    mainWindow=CreateWindowExW(WS_EX_TOOLWINDOW,hostClass,caption,WS_POPUP,-20000,-20000,100,80,
        nullptr,nullptr,cls.hInstance,nullptr);
    if (!require(mainWindow!=nullptr,"FAIL: create"))return 1;
    if (restarted) {
        // Attempt a normal MFC-style startup, even when the launcher supplied SW_HIDE.
        // A separate edit window stands in for the user's active application.
        // Set only this isolated test thread's focus. Never send input.
        HWND witness=CreateWindowExW(WS_EX_TOOLWINDOW,L"EDIT",L"Typing target",WS_POPUP,
            -20000,-20000,100,30,nullptr,nullptr,cls.hInstance,nullptr);
        if (!require(witness!=nullptr,"FAIL: focus witness"))return 1;
        ShowWindow(witness,SW_SHOWNOACTIVATE);
        SetActiveWindow(witness);
        SetFocus(witness);
        if (!require(GetFocus()==witness && GetActiveWindow()==witness,"FAIL: initial focus"))return 1;
        HWND before=GetForegroundWindow();
        ShowWindow(mainWindow,SW_SHOW);
        SetActiveWindow(mainWindow);
        SetFocus(mainWindow);
        cls.lpszClassName=L"QuietFixtureTaskbar";
        RegisterClassW(&cls);
        auto bar=CreateWindowExW(WS_EX_TOOLWINDOW,cls.lpszClassName,L"TrafficMonitorTaskbarWindow",
            WS_POPUP,-20000,-20000,100,40,nullptr,nullptr,cls.hInstance,nullptr);
        if (!require(bar!=nullptr,"FAIL: taskbar"))return 1;
        ShowWindow(bar,SW_SHOW);
        SetActiveWindow(bar);
        SetFocus(bar);
        if (!require(!focusChanges && GetActiveWindow()==witness && GetFocus()==witness,
                     "FAIL: startup interrupted the other window"))return 1;
        if (!require(!before || (GetForegroundWindow()!=bar && GetForegroundWindow()!=mainWindow),
                     "FAIL: startup stole foreground")) return 1;
        // A driver update can still be in progress on the very first
        // acquisition, before the worker reaches the DLL's DataRequired.
        std::atomic<bool> earlyDone{};
        std::thread early([&]{
            auto fallbackHook = SetWindowsHookExW(WH_CBT,fallback,nullptr,GetCurrentThreadId());
            auto observer = SetWindowsHookExW(WH_CALLWNDPROC,observe,nullptr,GetCurrentThreadId());
            require(fallbackHook && observer,"FAIL: startup observers");
            MessageBoxW(nullptr,second,caption,MB_ICONERROR|MB_OK);
            UnhookWindowsHookEx(observer);
            UnhookWindowsHookEx(fallbackHook);
            earlyDone = true;
        });
        while (!earlyDone) {
            MSG m{};
            while (PeekMessageW(&m,nullptr,0,0,PM_REMOVE)) {TranslateMessage(&m);DispatchMessageW(&m);}
            Sleep(5);
        }
        early.join();
        if (!require(!unhandled && !shows && !focusChanges && GetFocus()==witness,
                     "FAIL: first hardware read interrupted startup"))return 1;
        // Once the startup interval ends the monitor must be usable again.
        Sleep(3200);
        SetActiveWindow(mainWindow);
        SetFocus(mainWindow);
        if (!require(GetActiveWindow()==mainWindow && GetFocus()==mainWindow,
                     "FAIL: startup guard persisted"))return 1;
        DestroyWindow(bar);DestroyWindow(mainWindow);DestroyWindow(witness);
        note("OK background relaunch; separate window retained focus and normal activation resumed");
        return 0;
    }
    std::thread worker(sensor,plugin);
    ULONGLONG until=GetTickCount64()+20000;
    while (!stop && GetTickCount64()<until) {
        MSG m{};
        while (PeekMessageW(&m,nullptr,0,0,PM_REMOVE)) {TranslateMessage(&m);DispatchMessageW(&m);}
        Sleep(10);
    }
    if (!stop) { failed=true; note("FAIL: no deferred restart after repeated sensor errors");stop=true; }
    worker.join();
    if (failed) return 1;
    note("OK normal close after repeated errors");
    return 0;
}
