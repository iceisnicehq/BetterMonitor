#pragma once

#include "vendor/PluginInterface.h"
#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cwchar>
#include <iterator>
#include <limits>
#include <string>

namespace bm_tray {

// Each CRLF counts twice against szTip. The longest two rates, all four
// percentages and all four temperatures together use 124 of 127 units.
inline std::wstring format_tip(const double (&values)[13]) {
    using M = ITrafficMonitor;
    std::wstring text = L"TrafficMonitor";
    text.reserve(127);
    const auto speed = [&](const wchar_t* arrow, double bytes) {
        if (!std::isfinite(bytes) || bytes < 0) return;
        constexpr const wchar_t* units[] = {L"KB",L"MB",L"GB",L"TB",L"PB",L"EB"};
        double rate = (std::min)(bytes, static_cast<double>((std::numeric_limits<std::uint64_t>::max)())) / 1024.0;
        size_t unit = 0;
        while (rate >= 1024 && unit + 1 < std::size(units)) {
            rate /= 1024;
            ++unit;
        }
        // Match TrafficMonitor's byte rates and precision for small/large KB.
        const int precision = unit == 0 && rate >= 10 ? 1 : 2;
        wchar_t line[32]{};
        if (std::swprintf(line, std::size(line), L"\r\n%ls %.*f %ls/s", arrow, precision, rate, units[unit]) > 0)
            text += line;
    };
    const auto reading = [&](const wchar_t* label, double percent, double celsius) {
        const bool usage = std::isfinite(percent) && percent >= 0 && percent <= 100;
        const bool temp = std::isfinite(celsius) && celsius > 0 && celsius <= 200;
        if (!usage && !temp) return;
        text += L"\r\n";
        text += label;
        text += L' ';
        if (usage) text += std::to_wstring(static_cast<int>(percent)) + L"%";
        if (usage && temp) text += L" \u00B7 ";
        if (temp) text += std::to_wstring(static_cast<int>(celsius)) + L"\u00B0C";
    };
    speed(L"\u2191", values[M::MI_UP]);
    speed(L"\u2193", values[M::MI_DOWN]);
    reading(L"CPU", values[M::MI_CPU], values[M::MI_CPU_TEMP]);
    reading(L"RAM", values[M::MI_MEMORY], -1);
    reading(L"GPU", values[M::MI_GPU_USAGE], values[M::MI_GPU_TEMP]);
    reading(L"Disk", values[M::MI_HDD_USAGE], values[M::MI_HDD_TEMP]);
    reading(L"Board", -1, values[M::MI_MAIN_BOARD_TEMP]);
    return text;
}

} // namespace bm_tray
