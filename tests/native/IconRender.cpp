// Exercise the exact DLL renderer in a memory DC without a running taskbar.
#include "../../plugin/BetterMonitorTrafficMonitor.cpp"
#include <cassert>
#include <cstdio>

static_assert(sizeof(SharedState) == 128);
static_assert(offsetof(SharedState, panelState) == 56);
static_assert(kLegacyMappingSize == 16536 && kTrayOffset == 16664 && kLayoutOffset == 16932 && kMappingSize == 17032);
static_assert(offsetof(HardwareSnapshot, values) == 8 && offsetof(HardwareSnapshot, physicalBytes) == 112);

class StubTrafficMonitor final : public ITrafficMonitor {
public:
    explicit StubTrafficMonitor(int apiVersion) : apiVersion_(apiVersion) {}
    int GetAPIVersion() override { return apiVersion_; }
    const wchar_t* GetVersion() override { return L"stub"; }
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
    int calls{};
private:
    int apiVersion_;
};

int wmain(int argc, wchar_t** argv) {
    HardwareSnapshot snapshot{};
    publish_hardware_snapshot(&snapshot, nullptr);
    StubTrafficMonitor oldHost(-1);
    publish_hardware_snapshot(&snapshot, &oldHost);
    assert(snapshot.sequence == 0 && oldHost.calls == 0);
    StubTrafficMonitor host(0);
    publish_hardware_snapshot(&snapshot, &host);
    assert(snapshot.sequence == 2 && host.calls == 13);
    for (int item = ITrafficMonitor::MI_UP; item <= ITrafficMonitor::MI_TODAY_DOWN_TRAFFIC; ++item)
        assert(snapshot.values[item] == 1000.25 + item);
    assert(snapshot.tick != 0 && static_cast<DWORD>(GetTickCount() - snapshot.tick) < 1000);
    assert(snapshot.physicalBytes > 0 && snapshot.availableBytes <= snapshot.physicalBytes);

    constexpr int width = 360, height = 48;
    BITMAPINFO info{};
    auto& h = info.bmiHeader;
    h.biSize = sizeof(h); h.biWidth = width; h.biHeight = -height;
    h.biPlanes = 1; h.biBitCount = 32; h.biCompression = BI_RGB;
    void* bits{};
    auto dc = CreateCompatibleDC(nullptr);
    auto bitmap = CreateDIBSection(dc, &info, DIB_RGB_COLORS, &bits, nullptr, 0);
    auto previous = SelectObject(dc, bitmap);
    auto pixels = static_cast<DWORD*>(bits);
    // Three items may be enabled together. Each item must keep its own hit target
    // and painted ring independently of draw order.
    {
        Plugin plugin;
        plugin.OnInitialize(&host);
        plugin.OnExtenedInfo(ITMPlugin::EI_DRAW_TASKBAR_WND, L"1");
        auto state = plugin.state();
        assert(state);
        for (int pass = 0; pass < 2; ++pass) {
            for (int i = 0; i < 3; ++i) {
                const int item = pass ? 2 - i : i;
                plugin.GetItem(item)->DrawItem(dc, item * 112 + pass, 3, 104, 40, true);
            }
            assert(state->mapBytes == kMappingSize);
            for (int item = 0; item < 3; ++item) {
                const auto* row = reinterpret_cast<const LONG*>(reinterpret_cast<const BYTE*>(state) + 16932 + item * 32);
                const int x = item * 112 + pass;
                assert(row[0] == x && row[1] == 3 && row[2] == x + 104 && row[3] == 43);
                assert(row[4] && row[7] && (row[7] & 1) == 0);
                if (item == 1) assert(row[5] == 0 && row[6] == 0);
                else {
                    assert(row[5] > x && row[5] < x + 104 && (row[6] & 0x7fff) > 0);
                    assert(((row[6] & 0x8000) != 0) == (item == 0));
                }
            }
        }
        plugin.OnExtenedInfo(ITMPlugin::EI_DRAW_TASKBAR_WND, L"0");
        plugin.GetItem(0)->DrawItem(dc, 280, 0, 80, 40, true);
        assert(*reinterpret_cast<const LONG*>(reinterpret_cast<const BYTE*>(state) + kLayoutOffset) == 1);
        std::puts("Three independent item bounds, painted rings and reversed draw order passed.");
    }

    std::fill_n(pixels, width * height, 0xff101014u);
    struct Page { SharedState state; IconFrame icon; } page{};
    auto& icon = page.icon;
    icon = {RGB(124,58,237), 80, 4, 1, 100, 0, {}};
    auto render = [&](int slot, bool active, int tick) {
        draw_agent_glyph(dc, 8 + 48 * slot, 8, 32, 85, RGB(64,230,121),
                         RGB(255,255,255), active, &page.state, 96, tick);
        GdiFlush();
    };
    page.state.iconSequence = 2;
    render(0, false, 0);
    render(1, true, 0);
    render(2, true, 900);
    int changed = 0;
    for (int y=8; y<40; ++y) for (int x=8; x<40; ++x)
        changed += pixels[y*width+x+48] != pixels[y*width+x+96];
    assert(changed > 150);
    // Compare the exact preview pixels before compositing with a taskbar.
    DWORD preview[64 * 64]{};
    auto sample = [&](int tick, int mode, int strength, bool motion) {
        BMPreviewV2(reinterpret_cast<std::uint32_t*>(preview), nullptr, 0x7C3AED, strength, 4,
                    mode, 100, tick, motion, 32, 1);
    };
    auto white = [](DWORD pixel) { return (pixel & 255) > 238 && ((pixel >> 8) & 255) > 238 && ((pixel >> 16) & 255) > 238; };
    sample(0, 1, 80, true);
    assert(white(preview[4 * 32 + 16]));
    sample(900, 1, 80, true);
    assert(!white(preview[4 * 32 + 16]) && white(preview[27 * 32 + 16]));
    assert((preview[1 * 32 + 16] >> 24) > 110); // outside the allowance ring
    assert(!preview[0]); // fully transparent corners
    sample(900, 2, 80, true);
    assert(!white(preview[27 * 32 + 16]));
    sample(900, 1, 0, true);
    assert(white(preview[27 * 32 + 16]) && !preview[1 * 32 + 16]);
    sample(900, 1, 80, false);
    assert(!preview[1 * 32 + 16] && !white(preview[27 * 32 + 16]));

    // A solid red test sprite makes occlusion unambiguous. Green only
    // appears where the allowance arc is in front of the sprite.
    BYTE red[64 * 64 * 4]{};
    for (int i = 0; i < 4096; ++i) red[4*i+2] = red[4*i+3] = 255;
    auto layer = [&](int mode, int opacity, bool sweep = false) {
        const int flags = (sweep ? 1 : 2) | (mode << 8) | (opacity << 16);
        BMPreviewV2(reinterpret_cast<std::uint32_t*>(preview), red, 0x7C3AED, 0, 4,
                    flags, 100, 900, sweep, 32, 1);
    };
    constexpr int top = 2*32+16, bottom = 29*32+16;
    layer(1, 68);
    assert(preview[top] == 0xffff0000 && preview[bottom] != preview[top]);
    assert(preview[31*32] == 0 && preview[16*32+16] == 0xffff0000);
    const auto blended = preview[bottom];
    layer(2, 68);
    // At 85%, the empty track is at the top. Both arcs overlay the pet.
    assert(preview[top] != 0xffff0000 && preview[top] != blended && preview[bottom] == blended);
    layer(2, 100);
    assert(GetGValue(preview[bottom]) > GetGValue(blended));
    layer(3, 68);
    assert(preview[16*32+16] == 0xffff0000 && (preview[bottom] >> 24) < 200);
    layer(4, 68);
    assert(preview[top] == 0xffff0000 && preview[bottom] == preview[top]);
    layer(1, 68, true);
    assert(white(preview[bottom]));

    // Reproduce a full-size pet with a white glow and no sweep. Sample
    // outside the old 31px image and ensure the center stays untinted.
    auto portrait = [&](int tick, int intensity, bool running) {
        BMPreviewV2(reinterpret_cast<std::uint32_t*>(preview), red, 0xffffff, intensity, 4,
                    2 | (1 << 8) | (68 << 16), 100, tick, running, 31, 1, 4);
        assert(preview[15 * 39 + 19] == 0xffff0000);
        assert(preview[0] == 0 && preview[15 * 39] == 0);
        return preview[15 * 39 + 3] >> 24;
    };
    assert(portrait(900, 80, false) == 0 && portrait(900, 0, true) == 0);
    const auto dim = portrait(0, 80, true);
    const auto bright = portrait(900, 80, true);
    assert(bright > 95 && bright > dim + 65);

    // Check symmetric drainage with an opaque pet and no moving highlight.
    IconFrame pet{0, 0, 4, 2 | (1 << 8) | (100 << 16), 100, 1, {}};
    CopyMemory(pet.pixels, red, sizeof(red));
    std::uint32_t ringPixels[31 * 31]{};
    auto drain = [&](int percent) {
        render_glyph(ringPixels, 31, percent, RGB(0,255,0), RGB(255,255,255), false, pet, 96, 0);
        for (int y=0; y<31; ++y) for (int x=0; x<15; ++x)
            assert(ringPixels[y*31+x] == ringPixels[y*31+30-x]);
    };
    drain(100);
    assert(GetGValue(ringPixels[15*31+2]) == 255);
    drain(50);
    assert(GetGValue(ringPixels[10*31+3]) < 128 && GetGValue(ringPixels[20*31+3]) > 200);
    drain(1);
    assert(GetGValue(ringPixels[28*31+15]) > GetGValue(ringPixels[28*31+13]));
    drain(0);
    assert(GetGValue(ringPixels[28*31+15]) < 128);

    // The hover window temporarily takes over the stroke, never the pet.
    render_glyph(ringPixels, 31, 100, RGB(0,255,0), RGB(255,255,255), false, pet, 96, 0, 0, 0, 4);
    assert(ringPixels[15*31+2] == 0xffff0000 && ringPixels[15*31+15] == 0xffff0000);
    assert(ringPixels[30*31] == 0 && ringPixels[2*31+15] == 0xffff0000);
    render_glyph(ringPixels, 31, 100, RGB(0,255,0), RGB(255,255,255), true, pet, 96, 0);
    const auto dimRim = GetGValue(ringPixels[15*31+2]);
    render_glyph(ringPixels, 31, 100, RGB(0,255,0), RGB(255,255,255), true, pet, 96, 9);
    assert(GetGValue(ringPixels[15*31+2]) > dimRim + 25);
    assert(std::lround(ring_diameter(pet,31,0)) == 28);
    // No glow, pulse or sweep may remain behind the expanded outline.
    IconFrame activePet = pet;
    activePet.intensity = 100;
    activePet.color = RGB(255,255,255);
    activePet.ring -= 1;
    std::uint32_t expanded[31*31]{};
    render_glyph(expanded, 31, 74, RGB(64,230,121), RGB(255,255,255), true, activePet, 96, 0, 0, 0, 4);
    render_glyph(ringPixels, 31, 74, RGB(64,230,121), RGB(255,255,255), true, activePet, 96, 9, 0, 0, 4);
    assert(std::equal(std::begin(expanded),std::end(expanded),std::begin(ringPixels)));

    // The open flag preserves the pet and allowance. Voice remains visible when closed.
    std::uint32_t normalPanel[32 * 32]{}, openPanel[32 * 32]{}, voicePanel[32 * 32]{};
    render_glyph(normalPanel, 32, 85, RGB(64,230,121), RGB(255,255,255), false, pet, 96, 0);
    render_glyph(openPanel, 32, 85, RGB(64,230,121), RGB(255,255,255), false, pet, 96, 0, 0, 0, 1);
    render_glyph(voicePanel, 32, 85, RGB(64,230,121), RGB(255,255,255), false, pet, 96, 0, 0, 0, 2);
    int greenLive = 0, greenWithoutCall = 0;
    for (int y=2; y<9; ++y) for (int x=24; x<31; ++x) {
        const DWORD live = voicePanel[y*32+x], idle = normalPanel[y*32+x];
        greenLive += (live >> 24) > 140 && GetGValue(live) > 150 && GetGValue(live) > GetRValue(live) * 1.5;
        greenWithoutCall += (idle >> 24) > 140 && GetGValue(idle) > 150 && GetGValue(idle) > GetRValue(idle) * 1.5;
    }
    assert(std::equal(std::begin(normalPanel),std::end(normalPanel),std::begin(openPanel)));
    assert(greenLive >= 4 && greenWithoutCall == 0);
    assert(openPanel[15*32+2] == normalPanel[15*32+2]);
    for (int x=0; x<32; ++x) assert(openPanel[31*32+x] == normalPanel[31*32+x]);

    icon.custom = 1;
    for (int i=0; i<4096; ++i) {
        if (std::hypot(i%64-31.5, i/64-31.5) < 30) {
            icon.pixels[4*i+2]=255; icon.pixels[4*i+1]=160; icon.pixels[4*i+3]=255;
        }
    }
    page.state.iconSequence = 4;
    render(3, true, 900);
    assert((pixels[24*width+168] & 0xffffff) == 0xffa000);
    // When both taskbar layouts are enabled, only the one attached to
    // the overlay yields its pixels. The other item stays visible.
    for (bool quotaOnly : {false,true}) {
        for (bool hoverQuota : {false,true}) {
            page.state.panelState = 12 | (hoverQuota ? 16 : 0);
            std::fill_n(pixels+24*width+308,32,0xff101014u);
            draw_agent_glyph(dc,308,8,32,74,RGB(34,197,94),RGB(255,255,255),false,&page.state,96,0,0,0,quotaOnly);
            GdiFlush();
            assert((pixels[24*width+324]==0xff101014u) == (hoverQuota==quotaOnly));
            assert(page.state.petCenterX==324 && (page.state.ringMetrics>>16)==24);
            assert(((page.state.ringMetrics & 0x8000)!=0)==quotaOnly);
        }
    }
    page.state.panelState=0;
    icon.ring = 0;
    page.state.iconSequence = 6;
    render(4, false, 0);
    assert((pixels[9*width+216] & 0xffffff) == 0x101014);
    // Each draw must start from the same background, otherwise a second
    // AlphaBlend darkens the antialiased edge even for an identical glyph.
    auto panelRender = [&]() {
        for (int y=0;y<height;++y) std::fill_n(pixels+y*width+240,48,0xff101014u);
        render(5,false,0);
    };
    page.state.panelState = 0;
    panelRender();
    DWORD closedCache[32*32];
    for (int y=0; y<32; ++y) CopyMemory(closedCache+y*32, pixels+(8+y)*width+248, 32*sizeof(DWORD));
    page.state.panelState = 1;
    panelRender();
    int invalidated = 0;
    for (int y=0; y<32; ++y) for (int x=0; x<32; ++x)
        invalidated += closedCache[y*32+x] != pixels[(8+y)*width+248+x];
    assert(invalidated == 0);
    DWORD panelCache[32*32];
    for (int y=0; y<32; ++y) CopyMemory(panelCache+y*32, pixels+(8+y)*width+248, 32*sizeof(DWORD));
    page.state.panelState = 3;
    panelRender();
    invalidated = 0;
    for (int y=0; y<32; ++y) for (int x=0; x<32; ++x)
        invalidated += panelCache[y*32+x] != pixels[(8+y)*width+248+x];
    assert(invalidated >= 4);
    // Compare the visible ring against actual 9 pt GDI text on two 16 px rows.
    auto font = CreateFontW(-12, 0, 0, 0, FW_NORMAL, FALSE, FALSE, FALSE, DEFAULT_CHARSET,
                            OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY,
                            DEFAULT_PITCH, L"JetBrains Mono");
    auto oldFont = SelectObject(dc, font);
    TEXTMETRICW tm{};
    GetTextMetricsW(dc, &tm);
    auto layout = stacked_ring(dc, tm, 32, 31);
    icon.ring = 1; icon.custom = 0; page.state.iconSequence = 8;
    draw_agent_glyph(dc, 244, 8 + layout.top, 31, 100, RGB(64,230,121),
                     RGB(255,255,255), false, &page.state, 96, 0, layout.inkDiameter);
    SetBkMode(dc, TRANSPARENT); SetTextColor(dc, RGB(255,255,255));
    RECT upper{279,8,360,24}, lower{279,24,360,40};
    for (int threshold : {1, 15, 27, 99})
    for (int percent : {-1, 0, 1, 14, 15, 16, 26, 27, 28, 98, 99, 100}) {
        GdiFlush();
        for (int y=upper.top; y<upper.bottom; ++y)
            std::fill(pixels + y*width + upper.left, pixels + y*width + upper.right, 0xff101014u);
        draw_percentage(dc, upper, percent, true, threshold);
        GdiFlush();
        assert(GetTextColor(dc) == RGB(255,255,255));
        int maxGreen = 0, maxRed = 0;
        for (int y=upper.top; y<upper.bottom; ++y) for (int x=upper.left; x<upper.right; ++x) {
            DWORD pixel = pixels[y*width+x];
            maxGreen = std::max(maxGreen, int(GetGValue(pixel)));
            maxRed = std::max(maxRed, int(GetBValue(pixel))); // BGRA DIB
        }
        assert(maxRed > 200 && (maxGreen < 140) == (percent >= 0 && percent < threshold));
    }
    puts("Symmetric bottom arc and low percentage color checks passed.");
    assert(activity_text(0) == L"\u2013" && activity_text(-1) == L"?" && activity_text(12) == L"12");
    const int reserved = activity_width(dc, 0);
    assert(activity_width(dc, 1) == reserved && activity_width(dc, 999) == reserved);
    assert(reserved < 60);
    auto activityPixels = [&](int count, bool animate, ULONGLONG ticks) {
        GdiFlush();
        for (int y=lower.top; y<lower.bottom; ++y)
            std::fill(pixels + y*width + lower.left, pixels + y*width + lower.right, 0xff101014u);
        draw_activity(dc, lower, count, animate, ticks);
        GdiFlush();
        std::vector<DWORD> capture;
        for (int y=lower.top; y<lower.bottom; ++y) {
            for (int x=lower.left; x<lower.right; ++x) {
                if (x >= lower.left + reserved) assert(pixels[y*width+x] == 0xff101014u);
                capture.push_back(pixels[y*width+x]);
            }
        }
        return capture;
    };
    assert(activityPixels(0,true,0) == activityPixels(0,true,200));
    assert(activityPixels(1,false,0) == activityPixels(1,false,200));
    assert(activityPixels(12,true,0) != activityPixels(12,true,200));
    activityPixels(999,true,300);
    activityPixels(3,true,0);
    GdiFlush();
    auto bounds = [&](int start, int end) {
        int top = height, bottom = -1;
        for (int y=0; y<height; ++y) for (int x=start; x<end; ++x) {
            if (((pixels[y*width+x] >> 8) & 255) < 120) continue;
            top = std::min(top,y); bottom = std::max(bottom,y);
        }
        return std::make_pair(top,bottom);
    };
    auto ring = bounds(244,275), text = bounds(279,288);
    printf("Ring %d..%d, text %d..%d\n", ring.first, ring.second, text.first, text.second);
    assert(ring.first == text.first - 1 && ring.second == text.second + 1);
    draw_activity(dc, {318,8,360,24}, 12, true, 300);
    draw_activity(dc, {318,24,360,40}, 0, true, 300);
    GdiFlush();
    printf("Count and spinner width %d px; motion, idle and clipping checks passed.\n", reserved);
    SelectObject(dc, oldFont); DeleteObject(font);
    if (argc == 2) {
        BITMAPFILEHEADER file{};
        file.bfType=0x4d42; file.bfOffBits=sizeof(file)+sizeof(h); file.bfSize=file.bfOffBits+width*height*4;
        FILE* out = nullptr;
        if (_wfopen_s(&out,argv[1],L"wb") != 0) return 1;
        fwrite(&file,sizeof(file),1,out); fwrite(&h,sizeof(h),1,out);
        fwrite(pixels,4,width*height,out); fclose(out);
    }
    SelectObject(dc,previous); DeleteObject(bitmap); DeleteDC(dc);
    puts("Native glow, custom color and hidden quota ring passed.");
}
