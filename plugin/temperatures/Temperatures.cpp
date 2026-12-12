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
    TemperatureItem(const wchar_t* name, const wchar_t* id) : name_(name), id_(id) {}

    const wchar_t* GetItemName() const override { return name_; }
    const wchar_t* GetItemId() const override { return id_; }
    const wchar_t* GetItemLableText() const override { return L""; }
    const wchar_t* GetItemValueText() const override {
        return kValueTexts[value_.load(std::memory_order_acquire)].c_str();
    }
    const wchar_t* GetItemValueSampleText() const override { return L"000"; }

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
        case TMI_VERSION: return L"1.0.0";
        case TMI_URL: return L"";
        default: return L"";
        }
    }

    void OnInitialize(ITrafficMonitor* app) override {
        host_.store(app, std::memory_order_release);
    }

private:
    TemperatureItem cpu_{L"CPU \u00B0C (number)", L"bm_cpu_celsius"};
    TemperatureItem gpu_{L"GPU \u00B0C (number)", L"bm_gpu_celsius"};
    std::atomic<ITrafficMonitor*> host_{nullptr};
};

TemperaturesPlugin g_plugin;
}

extern "C" __declspec(dllexport) ITMPlugin* TMPluginGetInstance() {
    return &g_plugin;
}
