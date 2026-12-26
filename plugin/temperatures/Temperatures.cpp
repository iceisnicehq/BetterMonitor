#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>

#include "../vendor/PluginInterface.h"

#include <array>
#include <atomic>
#include <cmath>
#include <cstddef>
#include <string>

namespace {

const std::array<std::wstring, 201> kValueTexts = [] {
    std::array<std::wstring, 201> texts{};
    texts[0] = L"--";
    for (std::size_t value = 1; value < texts.size(); ++value)
        texts[value] = std::to_wstring(value);
    return texts;
}();

class TemperatureItem final : public IPluginItem {
public:
    TemperatureItem(const wchar_t* name, const wchar_t* id, COLORREF color)
        : name_(name), id_(id), color_(color) {}

    const wchar_t* GetItemName() const override { return name_; }
    const wchar_t* GetItemId() const override { return id_; }
    const wchar_t* GetItemLableText() const override { return L""; }
    const wchar_t* GetItemValueText() const override {
        return kValueTexts[value_.load(std::memory_order_acquire)].c_str();
    }
    const wchar_t* GetItemValueSampleText() const override { return L"000"; }
    bool IsCustomDraw() const override { return true; }
    int GetItemWidth() const override { return 24; }
    int GetItemWidthEx(void* hdc) const override {
        if (!hdc) return 0;
        SIZE size{};
        return GetTextExtentPoint32W(static_cast<HDC>(hdc), L"000", 3, &size) ? size.cx : 0;
    }
    void DrawItem(void* hdc, int x, int y, int w, int h, bool) override {
        HDC dc = static_cast<HDC>(hdc);
        if (!dc || w <= 0 || h <= 0) return;
        const int textWidth = GetItemWidthEx(dc);
        if (textWidth <= 0) return;
        const int saved = SaveDC(dc);
        if (saved == 0) return;
        if (IntersectClipRect(dc, x, y, x + w, y + h) == ERROR) {
            RestoreDC(dc, saved);
            return;
        }
        SetBkMode(dc, TRANSPARENT);
        SetTextColor(dc, color_);
        RECT rect{ x + (w - textWidth) / 2, y, x + (w + textWidth) / 2, y + h };
        const std::wstring& value = kValueTexts[value_.load(std::memory_order_acquire)];
        DrawTextW(dc, value.c_str(), static_cast<int>(value.size()), &rect,
            DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX);
        RestoreDC(dc, saved);
    }

    void SetValue(double value) {
        unsigned valueIndex = 0;
        if (std::isfinite(value) && value > 0.0 && value <= 200.0) {
            const auto integer = static_cast<unsigned>(value);
            if (integer > 0) valueIndex = integer;
        }
        value_.store(valueIndex, std::memory_order_release);
    }

private:
    const wchar_t* const name_;
    const wchar_t* const id_;
    const COLORREF color_;
    std::atomic<unsigned> value_{0};
};

class TemperaturesPlugin final : public ITMPlugin {
public:
    IPluginItem* GetItem(int index) override {
        if (index == 0) return &cpu_;
        if (index == 1) return &gpu_;
        return nullptr;
    }

    void DataRequired() override {
        ITrafficMonitor* host = host_.load(std::memory_order_acquire);
        if (!host) {
            cpu_.SetValue(0.0);
            gpu_.SetValue(0.0);
            return;
        }
        cpu_.SetValue(host->GetMonitorValue(ITrafficMonitor::MI_CPU_TEMP));
        gpu_.SetValue(host->GetMonitorValue(ITrafficMonitor::MI_GPU_TEMP));
    }

    const wchar_t* GetInfo(PluginInfoIndex index) override {
        switch (index) {
        case TMI_NAME: return L"BetterMonitor Temperatures";
        case TMI_DESCRIPTION: return L"CPU and GPU temperatures from TrafficMonitor";
        case TMI_AUTHOR: return L"BetterMonitor";
        case TMI_COPYRIGHT: return L"";
        case TMI_VERSION: return L"1.1.1";
        case TMI_URL: return L"";
        default: return L"";
        }
    }

    void OnInitialize(ITrafficMonitor* app) override {
        host_.store(app, std::memory_order_release);
    }

private:
    TemperatureItem cpu_{L"CPU \u00B0C (number)", L"bm_cpu_celsius", RGB(237, 28, 36)};
    TemperatureItem gpu_{L"GPU \u00B0C (number)", L"bm_gpu_celsius", RGB(118, 185, 0)};
    std::atomic<ITrafficMonitor*> host_{nullptr};
};

TemperaturesPlugin g_plugin;
}

extern "C" __declspec(dllexport) ITMPlugin* TMPluginGetInstance() {
    return &g_plugin;
}
