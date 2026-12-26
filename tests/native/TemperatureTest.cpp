#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>

#include <cmath>
#include <cstdio>
#include <cwchar>
#include <cstdint>
#include <limits>

#include "PluginInterface.h"

namespace {
class TestTrafficMonitor final : public ITrafficMonitor {
public:
    int GetAPIVersion() override { return 0; }
    const wchar_t* GetVersion() override { return L"1.86 (temperature test)"; }
    double GetMonitorValue(MonitorItem item) override {
        return item == MI_CPU_TEMP ? cpu : item == MI_GPU_TEMP ? gpu : 0.0;
    }
    const wchar_t* GetMonitorValueString(MonitorItem, int) override { return L""; }
    void ShowNotifyMessage(const wchar_t*) override {}
    unsigned short GetLanguageId() const override { return 1033; }
    const wchar_t* GetPluginConfigDir() const override { return L""; }
    int GetDPI(DPIType) const override { return 96; }
    unsigned int GetThemeColor() const override { return 0; }
    const wchar_t* GetStringRes(const wchar_t*, const wchar_t*) override { return L""; }

    double cpu{};
    double gpu{};
};

[[noreturn]] void fail(const wchar_t* message) {
    std::fwprintf(stderr, L"FAIL: %ls\n", message);
    ExitProcess(1);
}

void expect(bool condition, const wchar_t* message) {
    if (!condition) fail(message);
}

void expect_text(IPluginItem* item, const wchar_t* expected, const wchar_t* message) {
    const wchar_t* actual = item->GetItemValueText();
    if (!actual || std::wcscmp(actual, expected) != 0) fail(message);
}

void expect_temperature_pixels(IPluginItem* item, COLORREF expected, const wchar_t* message) {
    constexpr int width = 96;
    constexpr int height = 40;
    constexpr std::uint32_t background = 0;
    BITMAPINFO info{};
    info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    info.bmiHeader.biWidth = width;
    info.bmiHeader.biHeight = -height;
    info.bmiHeader.biPlanes = 1;
    info.bmiHeader.biBitCount = 32;
    info.bmiHeader.biCompression = BI_RGB;
    HDC screen = GetDC(nullptr);
    void* bits = nullptr;
    HBITMAP bitmap = CreateDIBSection(screen, &info, DIB_RGB_COLORS, &bits, nullptr, 0);
    HDC dc = bitmap ? CreateCompatibleDC(screen) : nullptr;
    ReleaseDC(nullptr, screen);
    if (!bitmap || !bits || !dc) fail(message);

    HFONT font = CreateFontW(-MulDiv(11, 96, 72), 0, 0, 0, FW_NORMAL, FALSE, FALSE, FALSE,
        DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, ANTIALIASED_QUALITY,
        VARIABLE_PITCH, L"Segoe UI");
    if (!font) fail(message);
    const HGDIOBJ oldBitmap = SelectObject(dc, bitmap);
    const HGDIOBJ oldFont = SelectObject(dc, font);
    auto* pixels = static_cast<std::uint32_t*>(bits);
    for (int i = 0; i < width * height; ++i) pixels[i] = background;
    SetBkMode(dc, OPAQUE);
    SetBkColor(dc, RGB(255, 255, 255));
    SetTextColor(dc, RGB(255, 255, 255));
    const int originalBkMode = GetBkMode(dc);
    const COLORREF originalTextColor = GetTextColor(dc);
    const int itemWidth = item->GetItemWidthEx(dc);
    expect(item->IsCustomDraw(), L"Temperature item must use custom drawing.");
    expect(itemWidth > 0, L"Temperature item width must use the selected host font.");
    item->DrawItem(dc, 8, 4, itemWidth, 32, false);
    expect(GetBkMode(dc) == originalBkMode && GetTextColor(dc) == originalTextColor,
           L"Temperature drawing did not restore HDC text state.");

    const int er = GetRValue(expected), eg = GetGValue(expected), eb = GetBValue(expected);
    int colored = 0, untouched = 0;
    for (int i = 0; i < width * height; ++i) {
        const std::uint32_t pixel = pixels[i];
        if (pixel == background) { ++untouched; continue; }
        const int r = static_cast<int>((pixel >> 16) & 0xFF);
        const int g = static_cast<int>((pixel >> 8) & 0xFF);
        const int b = static_cast<int>(pixel & 0xFF);
        const bool rightHue = er > eg
            ? r > g * 2 && r > b * 2
            : g > r * 1.3 && g > b * 2;
        if (!rightHue || r > er || g > eg || b > eb) fail(message);
        ++colored;
    }
    expect(colored > 0 && untouched > 0, message);
    SelectObject(dc, oldFont);
    SelectObject(dc, oldBitmap);
    DeleteObject(font);
    DeleteDC(dc);
    DeleteObject(bitmap);
}

void expect_temperature_cell_clipping(IPluginItem* item, COLORREF expected, int fontPointSize,
                                      const wchar_t* message) {
    constexpr int width = 64;
    constexpr int height = 40;
    constexpr int cellX = 24;
    constexpr int cellWidth = 6;
    constexpr int cellY = 4;
    constexpr int cellHeight = 32;
    constexpr std::uint32_t sentinel = RGB(0, 0, 0);
    BITMAPINFO info{};
    info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    info.bmiHeader.biWidth = width;
    info.bmiHeader.biHeight = -height;
    info.bmiHeader.biPlanes = 1;
    info.bmiHeader.biBitCount = 32;
    info.bmiHeader.biCompression = BI_RGB;
    HDC screen = GetDC(nullptr);
    void* bits = nullptr;
    HBITMAP bitmap = CreateDIBSection(screen, &info, DIB_RGB_COLORS, &bits, nullptr, 0);
    HDC dc = bitmap ? CreateCompatibleDC(screen) : nullptr;
    ReleaseDC(nullptr, screen);
    if (!bitmap || !bits || !dc) fail(message);

    HFONT font = CreateFontW(-MulDiv(fontPointSize, 96, 72), 0, 0, 0, FW_NORMAL, FALSE, FALSE, FALSE,
        DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, ANTIALIASED_QUALITY,
        VARIABLE_PITCH, L"Segoe UI");
    if (!font) fail(message);
    const HGDIOBJ oldBitmap = SelectObject(dc, bitmap);
    const HGDIOBJ oldFont = SelectObject(dc, font);
    auto* pixels = static_cast<std::uint32_t*>(bits);
    for (int i = 0; i < width * height; ++i) pixels[i] = sentinel;
    SetBkMode(dc, OPAQUE);
    SetBkColor(dc, RGB(255, 255, 255));
    SetTextColor(dc, RGB(255, 255, 255));
    RECT originalClip{};
    expect(GetClipBox(dc, &originalClip) == SIMPLEREGION,
           L"Temperature clipping test could not read initial clip box.");
    item->DrawItem(dc, cellX, cellY, cellWidth, cellHeight, false);
    RECT restoredClip{};
    expect(GetClipBox(dc, &restoredClip) == SIMPLEREGION &&
           EqualRect(&originalClip, &restoredClip),
           L"Temperature drawing did not restore HDC clipping state.");

    int paintedInside = 0;
    for (int y = 0; y < height; ++y) {
        for (int x = 0; x < width; ++x) {
            const std::uint32_t pixel = pixels[y * width + x];
            const bool insideCell = x >= cellX && x < cellX + cellWidth &&
                                    y >= cellY && y < cellY + cellHeight;
            if (!insideCell) {
                if (pixel != sentinel) fail(message);
            } else if (pixel != sentinel) {
                const int r = static_cast<int>((pixel >> 16) & 0xFF);
                const int g = static_cast<int>((pixel >> 8) & 0xFF);
                const int b = static_cast<int>(pixel & 0xFF);
                const int er = GetRValue(expected), eg = GetGValue(expected), eb = GetBValue(expected);
                const bool rightHue = er > eg ? r > g * 2 && r > b * 2 : g > r * 1.3 && g > b * 2;
                if (!rightHue || r > er || g > eg || b > eb) fail(message);
                ++paintedInside;
            }
        }
    }
    expect(paintedInside > 0, message);
    SelectObject(dc, oldFont);
    SelectObject(dc, oldBitmap);
    DeleteObject(font);
    DeleteDC(dc);
    DeleteObject(bitmap);
}

int run(const wchar_t* dllPath) {
    HMODULE library = LoadLibraryW(dllPath);
    if (!library) fail(L"Could not load plugin DLL.");
    using GetInstance = ITMPlugin* (*)();
    auto getInstance = reinterpret_cast<GetInstance>(GetProcAddress(library, "TMPluginGetInstance"));
    if (!getInstance) { FreeLibrary(library); fail(L"TMPluginGetInstance export was not found."); }

    ITMPlugin* plugin = getInstance();
    expect(plugin != nullptr, L"Plugin factory returned null.");
    expect(plugin->GetAPIVersion() == 7, L"Plugin API version is not 7.");
    expect(std::wcscmp(plugin->GetInfo(ITMPlugin::TMI_NAME), L"BetterMonitor Temperatures") == 0,
           L"Plugin name is incorrect.");
    expect(std::wcscmp(plugin->GetInfo(ITMPlugin::TMI_VERSION), L"1.1.1") == 0,
           L"Plugin version is incorrect.");

    IPluginItem* cpuItem = plugin->GetItem(0);
    IPluginItem* gpuItem = plugin->GetItem(1);
    expect(cpuItem && gpuItem && plugin->GetItem(2) == nullptr && plugin->GetItem(-1) == nullptr,
           L"Plugin must expose exactly two items.");
    expect(std::wcscmp(cpuItem->GetItemId(), L"bm_cpu_celsius") == 0 &&
           std::wcscmp(gpuItem->GetItemId(), L"bm_gpu_celsius") == 0,
           L"Temperature item IDs or ordering are incorrect.");
    expect(std::wcscmp(cpuItem->GetItemName(), L"CPU \u00B0C (number)") == 0 &&
           std::wcscmp(gpuItem->GetItemName(), L"GPU \u00B0C (number)") == 0,
           L"Temperature item names are incorrect.");
    expect(std::wcscmp(cpuItem->GetItemLableText(), L"") == 0 &&
           std::wcscmp(gpuItem->GetItemLableText(), L"") == 0,
           L"Temperature item labels must be blank.");

    TestTrafficMonitor host;
    plugin->OnInitialize(&host);
    plugin->DataRequired();
    expect_text(cpuItem, L"--", L"Missing CPU reading should display --.");
    expect_text(gpuItem, L"--", L"Missing GPU reading should display --.");
    const wchar_t* retainedCpu = cpuItem->GetItemValueText();

    host.cpu = 42.6;
    host.gpu = 67.2;
    plugin->DataRequired();
    expect_text(cpuItem, L"42", L"CPU reading did not update to truncated integer Celsius.");
    expect_text(gpuItem, L"67", L"GPU reading did not update to truncated integer Celsius.");
    expect(std::wcscmp(retainedCpu, L"--") == 0, L"Previously returned text pointer was not kept alive.");
    expect_temperature_pixels(cpuItem, RGB(237, 28, 36), L"CPU custom draw must paint red transparent text.");
    expect_temperature_pixels(gpuItem, RGB(118, 185, 0), L"GPU custom draw must paint green transparent text.");

    host.cpu = 100.0;
    host.gpu = 100.0;
    plugin->DataRequired();
    expect_temperature_cell_clipping(cpuItem, RGB(237, 28, 36), 11,
        L"CPU custom draw escaped its six-pixel cell or did not paint red text.");
    expect_temperature_cell_clipping(gpuItem, RGB(118, 185, 0), 22,
        L"GPU custom draw escaped its six-pixel cell or did not paint green text.");

    host.cpu = 0.0;
    host.gpu = -1.0;
    plugin->DataRequired();
    expect_text(cpuItem, L"--", L"Zero CPU reading should display --.");
    expect_text(gpuItem, L"--", L"Negative GPU reading should display --.");

    host.cpu = std::numeric_limits<double>::quiet_NaN();
    host.gpu = std::numeric_limits<double>::infinity();
    plugin->DataRequired();
    expect_text(cpuItem, L"--", L"Invalid CPU reading should display --.");
    expect_text(gpuItem, L"--", L"Invalid GPU reading should display --.");

    host.cpu = 201.0;
    host.gpu = std::numeric_limits<double>::max();
    plugin->DataRequired();
    expect_text(cpuItem, L"--", L"Unsupported CPU reading should display --.");
    expect_text(gpuItem, L"--", L"Out-of-range GPU reading should display --.");

    FreeLibrary(library);
    std::wprintf(L"Temperature plugin passed: two ordered items, formatting, red and green ink, cell clipping, updates, invalid values and stable text pointers.\n");
    return 0;
}
}

int wmain(int argc, wchar_t** argv) {
    if (argc != 2) {
        std::fwprintf(stderr, L"Usage: TemperatureTest.exe <path-to-Temperatures.dll>\n");
        return 2;
    }
    return run(argv[1]);
}
