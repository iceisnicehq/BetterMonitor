#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#ifndef _WIN32_WINNT
#define _WIN32_WINNT 0x0600
#endif

#include <windows.h>
#include <ole2.h>
#include <exdisp.h>
#include <servprov.h>
#include <shlguid.h>
#include <shlobj.h>
#include <shldisp.h>
#include <oleauto.h>

#include <array>
#include <cwchar>
#include <string_view>

namespace {
template <typename T>
class ComPtr final {
public:
    ComPtr() = default;
    ComPtr(const ComPtr&) = delete;
    ComPtr& operator=(const ComPtr&) = delete;
    ~ComPtr() { reset(); }

    T** put() {
        reset();
        return &value_;
    }
    T* get() const { return value_; }
    T* operator->() const { return value_; }
    void reset() {
        if (value_) {
            value_->Release();
            value_ = nullptr;
        }
    }

private:
    T* value_{};
};

class Variant final {
public:
    Variant() { VariantInit(&value_); }
    Variant(const Variant&) = delete;
    Variant& operator=(const Variant&) = delete;
    ~Variant() { VariantClear(&value_); }
    VARIANT* get() { return &value_; }
    VARIANT& value() { return value_; }

private:
    VARIANT value_{};
};

bool valid_token(LPCWSTR token) {
    if (!token || wcslen(token) != 32) return false;
    for (const wchar_t ch : std::wstring_view(token, 32)) {
        if (!((ch >= L'0' && ch <= L'9') || (ch >= L'a' && ch <= L'f'))) return false;
    }
    return true;
}

HRESULT get_executable_path(std::array<wchar_t, 32768>& path) {
    const DWORD length = GetModuleFileNameW(nullptr, path.data(), static_cast<DWORD>(path.size()));
    if (length == 0) return HRESULT_FROM_WIN32(GetLastError());
    if (length >= path.size()) return HRESULT_FROM_WIN32(ERROR_INSUFFICIENT_BUFFER);

    const wchar_t* basename = path.data();
    for (DWORD i = 0; i < length; ++i) {
        if (path[i] == L'\\' || path[i] == L'/') basename = path.data() + i + 1;
    }
    return CompareStringOrdinal(basename, -1, L"BetterMonitor.exe", -1, TRUE) == CSTR_EQUAL
        ? S_OK
        : HRESULT_FROM_WIN32(ERROR_BAD_EXE_FORMAT);
}

HRESULT open_through_desktop(LPCWSTR executable, LPCWSTR token) {
    ComPtr<IShellWindows> shell_windows;
    HRESULT hr = CoCreateInstance(CLSID_ShellWindows, nullptr, CLSCTX_LOCAL_SERVER,
                                  IID_PPV_ARGS(shell_windows.put()));
    if (FAILED(hr)) return hr;

    Variant location;
    Variant root;
    long desktop_window = 0;
    ComPtr<IDispatch> desktop_dispatch;
    hr = shell_windows->FindWindowSW(location.get(), root.get(), SWC_DESKTOP,
                                     &desktop_window,
                                     SWFO_NEEDDISPATCH, desktop_dispatch.put());
    if (FAILED(hr)) return hr;
    if (!desktop_dispatch.get()) return E_NOINTERFACE;

    ComPtr<IServiceProvider> service_provider;
    hr = desktop_dispatch->QueryInterface(IID_PPV_ARGS(service_provider.put()));
    if (FAILED(hr)) return hr;

    ComPtr<IShellBrowser> shell_browser;
    hr = service_provider->QueryService(SID_STopLevelBrowser, IID_PPV_ARGS(shell_browser.put()));
    if (FAILED(hr)) return hr;

    ComPtr<IShellView> shell_view;
    hr = shell_browser->QueryActiveShellView(shell_view.put());
    if (FAILED(hr)) return hr;

    ComPtr<IDispatch> background_dispatch;
    hr = shell_view->GetItemObject(SVGIO_BACKGROUND, IID_IDispatch,
                                   reinterpret_cast<void**>(background_dispatch.put()));
    if (FAILED(hr)) return hr;

    ComPtr<IShellFolderViewDual> desktop;
    hr = background_dispatch->QueryInterface(IID_PPV_ARGS(desktop.put()));
    if (FAILED(hr)) return hr;
    ComPtr<IDispatch> application;
    hr = desktop->get_Application(application.put());
    if (FAILED(hr)) return hr;
    if (!application.get()) return E_NOINTERFACE;
    ComPtr<IShellDispatch2> shell_dispatch;
    hr = application->QueryInterface(IID_PPV_ARGS(shell_dispatch.put()));
    if (FAILED(hr)) return hr;

    wchar_t arguments[48]{};
    if (swprintf_s(arguments, L"--dot-panel %ls", token) < 0) return E_INVALIDARG;
    BSTR executable_bstr = SysAllocString(executable);
    if (!executable_bstr) return E_OUTOFMEMORY;
    BSTR arguments_bstr = SysAllocString(arguments);
    if (!arguments_bstr) {
        SysFreeString(executable_bstr);
        return E_OUTOFMEMORY;
    }

    Variant args;
    Variant directory;
    Variant operation;
    Variant show;
    args.value().vt = VT_BSTR;
    args.value().bstrVal = arguments_bstr;
    hr = shell_dispatch->ShellExecute(executable_bstr, args.value(), directory.value(),
                                      operation.value(), show.value());

    SysFreeString(executable_bstr);
    return hr;
}
} // namespace

extern "C" __declspec(dllexport) HRESULT WINAPI BMOpenDot(LPCWSTR token) {
    if (!valid_token(token)) return E_INVALIDARG;

    std::array<wchar_t, 32768> executable{};
    const HRESULT path_hr = get_executable_path(executable);
    if (FAILED(path_hr)) return path_hr;

    // The managed caller owns apartment setup and invokes this from its STA.
    // Avoid changing COM apartment state or privileges in the native helper.
    return open_through_desktop(executable.data(), token);
}
