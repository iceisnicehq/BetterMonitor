#pragma once

#include <windows.h>
#include <commctrl.h>
#include <shellapi.h>
#include <algorithm>
#include <cstddef>
#include <cwchar>
#include <iterator>
#include <mutex>
#include "TrayTipText.h"

namespace bm_tray {

// Appended to the existing shared view. The helper owns enabled, and
// the host publishes a coherent copy of the last NIF_TIP submission.
struct State {
    volatile LONG enabled;
    volatile LONG sequence;
    BOOL accepted;
    wchar_t text[128];
};
static_assert(sizeof(State) == 268 && offsetof(State, text) == 12);

class TrayTip {
public:
    using Notify = decltype(&Shell_NotifyIconW);
    explicit TrayTip(Notify notify = Shell_NotifyIconW) : notify_(notify) {}

    void initialize(ITrafficMonitor* host, State* state) {
        // V1.86 owns a single legacy notification icon. Its class, callback
        // and main timer are defined by TrafficMonitor/stdafx.h at V1.86.
        const wchar_t* version = host && host->GetAPIVersion() >= 0 ? host->GetVersion() : nullptr;
        if (!version || wcscmp(version, L"1.86") != 0 || !state) return;
        state_ = state;
        thread_ = GetCurrentThreadId();
    }

    void attach() {
        // OnInitialize runs before TrafficMonitor creates its main dialog.
        // Wait for a normal layout/paint on that same UI thread. No polling
        // timer, shell process access or additional notification icon.
        if (!thread_ || GetCurrentThreadId() != thread_ || owner_) return;
        const auto now = GetTickCount64();
        if (now < nextAttempt_) return;
        nextAttempt_ = now + 1000;
        HWND hwnd{};
        EnumThreadWindows(thread_, [](HWND window, LPARAM data) -> BOOL {
            wchar_t name[64]{};
            if (GetClassNameW(window, name, static_cast<int>(std::size(name))) &&
                wcscmp(name, L"TrafficMonitor_r7XZaS4p") == 0) {
                *reinterpret_cast<HWND*>(data) = window;
                return FALSE;
            }
            return TRUE;
        }, reinterpret_cast<LPARAM>(&hwnd));
        if (!hwnd) return;
        if (SetWindowSubclass(hwnd, window_proc, reinterpret_cast<UINT_PTR>(this), reinterpret_cast<DWORD_PTR>(this)))
            owner_ = hwnd;
    }

    void sample(const double (&values)[13]) {
        if (!state_) return;
        std::lock_guard<std::mutex> guard(lock_);
        std::copy(std::begin(values), std::end(values), sample_);
        ready_ = true;
    }

private:
    static constexpr UINT notifyMessage = WM_USER + 1005;
    static constexpr UINT_PTR mainTimer = 1234;
    Notify notify_;
    State* state_{};
    DWORD thread_{};
    HWND owner_{};
    ULONGLONG nextAttempt_{};
    UINT iconId_{};
    bool callbackSeen_{};
    bool updating_{};
    std::mutex lock_;
    double sample_[13]{};
    bool ready_{};

    void submit() {
        if (updating_ || !state_->enabled) return;
        double values[13];
        {
            std::lock_guard<std::mutex> guard(lock_);
            if (!ready_) return;
            std::copy(std::begin(sample_), std::end(sample_), values);
        }
        const auto text = format_tip(values);
        NOTIFYICONDATAW icon{};
        if (text.empty() || text.size() >= std::size(icon.szTip)) return;
        icon.cbSize = sizeof(icon);
        icon.hWnd = owner_;
        icon.uID = iconId_;
        icon.uFlags = NIF_TIP;
        std::copy(text.begin(), text.end(), icon.szTip);
        updating_ = true;
        const BOOL sent = notify_(NIM_MODIFY, &icon);
        updating_ = false;
        InterlockedIncrement(&state_->sequence);
        state_->accepted = sent;
        std::copy(std::begin(icon.szTip), std::end(icon.szTip), state_->text);
        InterlockedIncrement(&state_->sequence);
    }

    static LRESULT CALLBACK window_proc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp, UINT_PTR id, DWORD_PTR data) {
        auto& self = *reinterpret_cast<TrayTip*>(data);
        if (msg == WM_NCDESTROY) {
            RemoveWindowSubclass(hwnd, window_proc, id);
            self.owner_ = nullptr;
            self.iconId_ = 0;
            self.callbackSeen_ = false;
        }
        // Let the host refresh its icon, operate the menu and handle clicks
        // normally. Only replace its tooltip text after the main refresh.
        const LRESULT result = DefSubclassProc(hwnd, msg, wp, lp);
        if (self.owner_ != hwnd) return result;
        try {
            if (msg == WM_TIMER && wp == mainTimer && !lp) {
                self.submit();
            } else if (msg == notifyMessage && lp == WM_MOUSEMOVE &&
                       (!self.callbackSeen_ || self.iconId_ != static_cast<UINT>(wp))) {
                // Older NOTIFYICONDATA callbacks carry the actual icon ID in
                // wParam. Honor it if TrafficMonitor chose a nonzero ID.
                self.iconId_ = static_cast<UINT>(wp);
                self.callbackSeen_ = true;
                self.submit();
            }
        } catch (...) {
            // A formatting/allocation failure leaves TrafficMonitor's own
            // text in place and must not unwind through the host's WndProc.
            self.updating_ = false;
        }
        return result;
    }
};
}
