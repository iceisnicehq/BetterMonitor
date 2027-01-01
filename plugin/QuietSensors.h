#pragma once

#include <windows.h>
#include <atomic>
#include <cwchar>
#include <iterator>

namespace bm_sensor {

// TrafficMonitor V1.86 calls DataRequired on the same thread that calls
// AfxMessageBox when hardware acquisition fails. Only install on that thread.
// Dialog controls are populated before activation but not necessarily visible.
inline bool known_dialog(HWND window) noexcept {
    if (GetWindowThreadProcessId(window, nullptr) != GetCurrentThreadId() ||
        GetClassLongPtrW(window, GCW_ATOM) != 32770) return false;
    wchar_t text[160]{};
    if (!GetWindowTextW(window, text, static_cast<int>(std::size(text))) ||
        wcscmp(text, L"TrafficMonitor") != 0) return false;
    bool ok = false, sensor = false;
    for (HWND child = GetWindow(window, GW_CHILD); child; child = GetWindow(child, GW_HWNDNEXT)) {
        wchar_t cls[32]{};
        if (!GetClassNameW(child, cls, static_cast<int>(std::size(cls)))) return false;
        if (_wcsicmp(cls, L"Button") == 0) {
            const int id = GetDlgCtrlID(child);
            if (ok || (id != IDOK && id != IDCANCEL) || !IsWindowEnabled(child) ||
                !GetWindowTextW(child, text, static_cast<int>(std::size(text))) ||
                _wcsicmp(text, L"OK") != 0) return false;
            ok = true;
        } else if (_wcsicmp(cls, L"Static") == 0) {
            if ((GetWindowLongPtrW(child, GWL_STYLE) & SS_TYPEMASK) == SS_ICON) continue;
            int length = GetWindowTextW(child, text, static_cast<int>(std::size(text)));
            if (!length) continue;
            if (length == static_cast<int>(std::size(text)) - 1) return false;
            while (length && wcschr(L" \t\r\n", text[length-1])) text[--length] = L'\0';
            const wchar_t* message = text + wcsspn(text, L" \t\r\n");
            if (sensor || (wcscmp(message, L"Error getting hardware monitoring data!") != 0 &&
                           wcscmp(message, L"Index was outside the bounds of the array.") != 0)) return false;
            sensor = true;
        } else return false;
    }
    return sensor && ok;
}

// This is an in-process filter. It never observes keyboard/mouse input or
// installs a hook on a game, the shell, or another process.
class QuietDialogs {
    inline static wchar_t eventName_[160]{};
    inline static DWORD uiThread_{};
    inline static std::atomic<DWORD> sensorThread_{0};
    inline static HHOOK startupHook_{};
    inline static ULONGLONG startupUntil_{};
    inline static HWINEVENTHOOK firstReadHook_{};
    inline static std::atomic<bool> sampled_{false};
    inline static thread_local HWND ending_{};
    // The host has no plugin shutdown callback. Its acquisition thread can
    // outlive the main window. Keep this module valid until the host exits,
    // instead of calling User32 from a DLL detach routine under loader lock.
    static HMODULE callback_module() noexcept {
        HMODULE module{};
        GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
                           reinterpret_cast<LPCWSTR>(eventName_), &module);
        return module;
    }

    static LRESULT CALLBACK sensor(int code, WPARAM wp, LPARAM lp) noexcept {
        if (sensorThread_.load() != GetCurrentThreadId()) return CallNextHookEx(nullptr, code, wp, lp);
        if (code == HCBT_DESTROYWND && reinterpret_cast<HWND>(wp) == ending_) ending_ = nullptr;
        if (code == HCBT_ACTIVATE || code == HCBT_SETFOCUS) {
            const auto target = reinterpret_cast<HWND>(wp);
            const auto dialog = code == HCBT_ACTIVATE ? target : GetAncestor(target, GA_ROOT);
            if (dialog && dialog == ending_) return 1;
            if (dialog && known_dialog(dialog)) {
                // A live, opted-in companion owns the signal. Without one,
                // preserve the normal host dialog and its error reporting.
                HANDLE signal = OpenSemaphoreW(SEMAPHORE_MODIFY_STATE, FALSE, eventName_);
                // The first hardware read after *automatic* restart precedes
                // the first plugin sample, so the helper may not exist yet.
                if (signal || (!sampled_.load() && GetTickCount64() < startupUntil_)) {
                    ending_ = dialog;
                    const bool handled = EndDialog(dialog, IDOK) != FALSE;
                    if (!handled) ending_ = nullptr;
                    if (signal) {
                        if (handled) ReleaseSemaphore(signal, 1, nullptr);
                        CloseHandle(signal);
                    }
                    if (handled) return 1;
                }
            }
        }
        return CallNextHookEx(nullptr, code, wp, lp);
    }

    static void bind_worker() noexcept {
        const DWORD current = GetCurrentThreadId();
        if (!uiThread_ || current == uiThread_ || sensorThread_.load() == current) return;
        // The OS releases this host-local filter when its thread exits.
        if (callback_module() && SetWindowsHookExW(WH_CBT, sensor, nullptr, current))
            sensorThread_.store(current);
    }

    // Only on a recovery launch, listen for a dialog being constructed
    // inside this exact process before its first DataRequired callback.
    static void CALLBACK first_read(HWINEVENTHOOK, DWORD, HWND w, LONG object, LONG child,
                                    DWORD thread, DWORD) noexcept {
        if (sampled_.load() || !w || object != OBJID_WINDOW || child != CHILDID_SELF ||
            GetTickCount64() >= startupUntil_ || thread == uiThread_ || thread != GetCurrentThreadId() ||
            GetWindowThreadProcessId(w, nullptr) != thread || GetClassLongPtrW(w, GCW_ATOM) != 32770) return;
        bind_worker();
    }

    static void WINAPI finish_startup(HWND, UINT, UINT_PTR id, DWORD) noexcept {
        if (id) KillTimer(nullptr, id);
        if (firstReadHook_ && UnhookWinEvent(firstReadHook_)) firstReadHook_ = nullptr;
        if (startupHook_ && UnhookWindowsHookEx(startupHook_)) startupHook_ = nullptr;
    }

    static LRESULT CALLBACK startup(int code, WPARAM wp, LPARAM lp) noexcept {
        if (code >= 0 && GetTickCount64() >= startupUntil_) {
            finish_startup(nullptr,0,0,0);
        } else if (code == HCBT_ACTIVATE || code == HCBT_SETFOCUS) {
            HWND w = reinterpret_cast<HWND>(wp);
            // Only our own host's main and taskbar windows during automatic
            // startup. Leave prompts, settings and manual launches alone.
            for (int i = 0; w && i < 8 && GetWindowThreadProcessId(w, nullptr) == uiThread_; ++i) {
                wchar_t name[80]{};
                if (GetClassNameW(w,name,static_cast<int>(std::size(name))) &&
                    wcscmp(name,L"TrafficMonitor_r7XZaS4p")==0) return 1;
                if (GetWindowTextW(w,name,static_cast<int>(std::size(name))) &&
                    wcscmp(name,L"TrafficMonitorTaskbarWindow")==0) return 1;
                if (!(GetWindowLongPtrW(w,GWL_STYLE) & WS_CHILD)) break;
                w = GetParent(w);
            }
        }
        return CallNextHookEx(nullptr, code, wp, lp);
    }

public:
    static void initialize(const wchar_t* mapping) noexcept {
        if (!mapping || !*mapping || uiThread_) return;
        wchar_t host[1024]{};
        const auto length = GetModuleFileNameW(nullptr, host, static_cast<DWORD>(std::size(host)));
        if (!length || length >= std::size(host)) return;
        const auto slash = wcsrchr(host, L'\\');
        if (!slash || _wcsicmp(slash + 1, L"TrafficMonitor.exe") != 0) return;
        if (swprintf_s(eventName_, L"%s.SensorError", mapping) < 0) return;
        uiThread_ = GetCurrentThreadId();
        wchar_t restarted[3]{};
        if (GetEnvironmentVariableW(L"BETTERMONITOR_SENSOR_RESTART", restarted, 3) != 1 || restarted[0] != L'1') return;
        HMODULE module = callback_module();
        if (!module) return;
        startupUntil_ = GetTickCount64() + 3000;
        startupHook_ = SetWindowsHookExW(WH_CBT, startup, nullptr, uiThread_);
        firstReadHook_ = SetWinEventHook(EVENT_OBJECT_CREATE, EVENT_OBJECT_CREATE, module, first_read,
            GetCurrentProcessId(), 0, WINEVENT_INCONTEXT | WINEVENT_SKIPOWNTHREAD);
        SetTimer(nullptr, 0, 3000, finish_startup);
    }

    static void on_sample() noexcept {
        if (!uiThread_ || GetCurrentThreadId() == uiThread_) return;
        sampled_.store(true);
        bind_worker();
    }
};
}
