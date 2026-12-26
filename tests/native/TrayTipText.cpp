#include "../../plugin/TrayTipText.h"

#include <cassert>
#include <cstdio>
#include <cmath>
#include <cstdint>
#include <limits>
#include <string>

namespace {

void empty_values(double (&values)[13]) {
    for (double& value : values) value = -1.0;
}

std::wstring only_up(double bytesPerSecond) {
    double values[13];
    empty_values(values);
    values[ITrafficMonitor::MI_UP] = bytesPerSecond;
    return bm_tray::format_tip(values);
}

void test_screenshot_values() {
    double values[13];
    empty_values(values);
    values[ITrafficMonitor::MI_UP] = 6645.76;
    values[ITrafficMonitor::MI_DOWN] = 252723.2;
    values[ITrafficMonitor::MI_CPU] = 5.9;
    values[ITrafficMonitor::MI_CPU_TEMP] = 39.9;
    values[ITrafficMonitor::MI_MEMORY] = 58.9;
    values[ITrafficMonitor::MI_GPU_USAGE] = 13.9;
    values[ITrafficMonitor::MI_GPU_TEMP] = 38.9;
    values[ITrafficMonitor::MI_HDD_USAGE] = 1.9;
    values[ITrafficMonitor::MI_HDD_TEMP] = 29.9;
    values[ITrafficMonitor::MI_MAIN_BOARD_TEMP] = 40.9;
    const std::wstring expected = L"TrafficMonitor\r\n\u2191 6.49 KB/s\r\n\u2193 246.8 KB/s\r\n"
        L"CPU 5% \u00B7 39\u00B0C\r\nRAM 58%\r\nGPU 13% \u00B7 38\u00B0C\r\n"
        L"Disk 1% \u00B7 29\u00B0C\r\nBoard 40\u00B0C";
    assert(bm_tray::format_tip(values) == expected);
}

void test_speed_limits_and_boundaries() {
    assert(only_up(0.0) == L"TrafficMonitor\r\n\u2191 0.00 KB/s");
    assert(only_up(1023.0) == L"TrafficMonitor\r\n\u2191 1.00 KB/s");
    assert(only_up(1024.0) == L"TrafficMonitor\r\n\u2191 1.00 KB/s");
    assert(only_up(10239.0) == L"TrafficMonitor\r\n\u2191 10.00 KB/s");
    assert(only_up(10240.0) == L"TrafficMonitor\r\n\u2191 10.0 KB/s");
    assert(only_up(1048575.0) == L"TrafficMonitor\r\n\u2191 1024.0 KB/s");
    assert(only_up(1048576.0) == L"TrafficMonitor\r\n\u2191 1.00 MB/s");
    assert(only_up(static_cast<double>((std::numeric_limits<std::uint64_t>::max)())) ==
        L"TrafficMonitor\r\n\u2191 16.00 EB/s");
}

void test_full_sensor_length() {
    double values[13];
    empty_values(values);
    values[ITrafficMonitor::MI_UP] = static_cast<double>((std::numeric_limits<std::uint64_t>::max)());
    values[ITrafficMonitor::MI_DOWN] = static_cast<double>((std::numeric_limits<std::uint64_t>::max)());
    values[ITrafficMonitor::MI_CPU] = values[ITrafficMonitor::MI_MEMORY] = 100.0;
    values[ITrafficMonitor::MI_GPU_USAGE] = values[ITrafficMonitor::MI_HDD_USAGE] = 100.0;
    values[ITrafficMonitor::MI_CPU_TEMP] = values[ITrafficMonitor::MI_GPU_TEMP] = 200.0;
    values[ITrafficMonitor::MI_HDD_TEMP] = values[ITrafficMonitor::MI_MAIN_BOARD_TEMP] = 200.0;
    const std::wstring result = bm_tray::format_tip(values);
    assert(result.size() <= 127);
    assert(result.find(L"\r\n\u2191 16.00 EB/s") != std::wstring::npos);
    assert(result.find(L"\r\n\u2193 16.00 EB/s") != std::wstring::npos);
    assert(result.find(L"\r\nCPU 100% \u00B7 200\u00B0C") != std::wstring::npos);
    assert(result.find(L"\r\nRAM 100%") != std::wstring::npos);
    assert(result.find(L"\r\nBoard 200\u00B0C") != std::wstring::npos);
    assert(result.find(L"\r\nGPU 100% \u00B7 200\u00B0C") != std::wstring::npos);
    values[ITrafficMonitor::MI_UP] = values[ITrafficMonitor::MI_DOWN] = 1024.0*1024*1024-1;
    const auto widest = bm_tray::format_tip(values);
    assert(widest.size()==124);
    assert(widest.find(L"Disk 100% \u00B7 200\u00B0C\r\nBoard 200\u00B0C") != std::wstring::npos);
    assert(widest.find(L"\u2191 1024.00 MB/s\r\n\u2193 1024.00 MB/s") != std::wstring::npos);
}

void test_invalid_and_missing_sensors() {
    double values[13];
    empty_values(values);
    values[ITrafficMonitor::MI_CPU] = 101.0;
    values[ITrafficMonitor::MI_CPU_TEMP] = std::numeric_limits<double>::quiet_NaN();
    values[ITrafficMonitor::MI_MEMORY] = 58.0;
    values[ITrafficMonitor::MI_GPU_USAGE] = -0.5;
    values[ITrafficMonitor::MI_GPU_TEMP] = 38.0;
    values[ITrafficMonitor::MI_HDD_USAGE] = 1.0;
    values[ITrafficMonitor::MI_HDD_TEMP] = 0.0;
    values[ITrafficMonitor::MI_MAIN_BOARD_TEMP] = 201.0;
    const std::wstring result = bm_tray::format_tip(values);
    assert(result == L"TrafficMonitor\r\nRAM 58%\r\nGPU 38\u00B0C\r\nDisk 1%");

    values[ITrafficMonitor::MI_UP] = -1.0;
    values[ITrafficMonitor::MI_DOWN] = std::numeric_limits<double>::infinity();
    assert(bm_tray::format_tip(values) == result);
}

void test_temperature_only_and_idle() {
    double values[13];
    empty_values(values);
    values[ITrafficMonitor::MI_CPU_TEMP] = 39.8;
    values[ITrafficMonitor::MI_GPU_TEMP] = 38.2;
    values[ITrafficMonitor::MI_HDD_TEMP] = 29.9;
    values[ITrafficMonitor::MI_MAIN_BOARD_TEMP] = 40.7;
    assert(bm_tray::format_tip(values) == L"TrafficMonitor\r\nCPU 39\u00B0C\r\nGPU 38\u00B0C\r\n"
        L"Disk 29\u00B0C\r\nBoard 40\u00B0C");

    empty_values(values);
    values[ITrafficMonitor::MI_UP] = 0.0;
    values[ITrafficMonitor::MI_DOWN] = 0.0;
    assert(bm_tray::format_tip(values) == L"TrafficMonitor\r\n\u2191 0.00 KB/s\r\n\u2193 0.00 KB/s");
}

} // namespace

int wmain() {
    test_screenshot_values();
    test_speed_limits_and_boundaries();
    test_full_sensor_length();
    test_invalid_and_missing_sensors();
    test_temperature_only_and_idle();
    puts("Tray tooltip formatting and all sensor rows within 124/127 UTF-16 units passed.");
    return 0;
}
