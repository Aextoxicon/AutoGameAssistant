// DispatcherQueueController::CreateOnDedicatedThread自带泵线程
// 像素格式B8G8R8A8UIntNormalized
//订阅FrameArrived在专用线程把帧拷入共享缓冲，主线程wgc_read_bgra取最新一帧

#include <windows.h>
#include <d3d11.h>
#include <dxgi.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Graphics.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <winrt/Windows.System.h>
#include <cstdio>
#include <cstdarg>
#include <cstring>
#include <cstdint>
#include <cstddef>
#include <mutex>
#include <vector>
#include <string>
#include <atomic>

// 由C#侧按trace落盘状态设置，默认静默
static std::atomic<bool> g_dbg_enabled{ false };

static void dbg(const char* fmt, ...)
{
    if (!g_dbg_enabled.load(std::memory_order_relaxed)) { return; }
    va_list ap;
    va_start(ap, fmt);
    vfprintf(stderr, fmt, ap);
    va_end(ap);
    fputc('\n', stderr);
    fflush(stderr);
}

using namespace winrt;
using namespace winrt::Windows::Foundation;
using namespace winrt::Windows::Graphics;
using namespace winrt::Windows::Graphics::Capture;
using namespace winrt::Windows::Graphics::DirectX;
using namespace winrt::Windows::Graphics::DirectX::Direct3D11;
using namespace winrt::Windows::System;

static void ensure_apartment()
{
    static std::once_flag once;
    std::call_once(once, []() {
        try { winrt::init_apartment(winrt::apartment_type::multi_threaded); }
        catch (...) {}
    });
}


struct WgcSession
{
    winrt::com_ptr<ID3D11Device> device;
    winrt::com_ptr<ID3D11DeviceContext> ctx;
    IDirect3DDevice direct3dDevice{ nullptr };
    GraphicsCaptureItem captureItem{ nullptr };
    Direct3D11CaptureFramePool framePool{ nullptr };
    GraphicsCaptureSession session{ nullptr };
    DispatcherQueueController dqController{ nullptr };
    winrt::event_token frameArrivedToken{};
    HANDLE started = nullptr;
    int32_t lastW = 0;
    int32_t lastH = 0;
    // staging纹理按源texture真实desc重建，记录实际资源属性而非ContentSize
    winrt::com_ptr<ID3D11Texture2D> stagingTex;
    D3D11_TEXTURE2D_DESC stagingDesc{};
    bool stagingValid = false;
    // 专线写scratch（锁外），锁内swap到latest
    // 保留RowPitch的padding，probe按stride跳行
    std::vector<uint8_t> latestBgra;
    std::vector<uint8_t> scratchBgra;
    int32_t latestW = 0;
    int32_t latestH = 0;
    int32_t latestStride = 0;
    unsigned long long latestTs = 0;
    bool hasFrame = false;
    std::mutex frameMtx;
    std::atomic<uint64_t> delivered{ 0 }; // 专线投递帧计数
};

// 探测ABI
struct ProbeSpec
{
    int32_t roiX;
    int32_t roiY;
    int32_t roiW;
    int32_t roiH;
    double hMin;
    double hMax;
    double sMin;
    double sMax;
    double vMin;
    double vMax;
};

struct ProbeResult
{
    int32_t matches;
    double ratio;
    double centroidX;
    double centroidY;
};

static_assert(sizeof(ProbeSpec) == 64, "ProbeSpec must match C# NativeProbeSpec layout");
static_assert(offsetof(ProbeSpec, hMin) == 16, "hMin offset must be 16");
static_assert(sizeof(ProbeResult) == 32, "ProbeResult must match C# NativeProbeResult layout");
static_assert(offsetof(ProbeResult, ratio) == 8, "ratio offset must be 8");
static_assert(offsetof(ProbeResult, centroidX) == 16, "centroidX offset must be 16");

static bool probe_hue_ok(double h, const ProbeSpec& s)
{
    return s.hMin <= s.hMax
        ? (h >= s.hMin && h <= s.hMax)
        : (h >= s.hMin || h <= s.hMax);
}

// 先V再S最后H，H要除法放末尾
static bool probe_in_range(uint8_t b, uint8_t g, uint8_t r, const ProbeSpec& s)
{
    int maxc = std::max(r, std::max(g, b));
    int minc = std::min(r, std::min(g, b));
    int delta = maxc - minc;

    double v = maxc / 255.0;
    if (v < s.vMin || v > s.vMax) { return false; }

    double sat = maxc == 0 ? 0.0 : static_cast<double>(delta) / maxc;
    if (sat < s.sMin || sat > s.sMax) { return false; }

    if (delta == 0) { return probe_hue_ok(0.0, s); }

    double h;
    if (maxc == r)
    {
        h = static_cast<double>(g - b) / delta;
        if (h < 0) { h += 6; }
    }
    else if (maxc == g)
    {
        h = static_cast<double>(b - r) / delta + 2;
    }
    else
    {
        h = static_cast<double>(r - g) / delta + 4;
    }
    return probe_hue_ok(h / 6, s);
}

// 按ROI扫描一帧，ratio分母是裁剪后面积
// stride按真实行跨度传入，带padding的帧按行跳，padding字节不参与扫描
static void probe_frame(
    const uint8_t* bgra, int w, int h, int stride,
    const ProbeSpec& spec, ProbeResult& out)
{
    out.matches = 0;
    out.ratio = 0.0;
    out.centroidX = 0.0;
    out.centroidY = 0.0;
    if (!bgra || w <= 0 || h <= 0 || stride < w * 4) { return; }

    int x0 = std::clamp(spec.roiX, 0, w);
    int y0 = std::clamp(spec.roiY, 0, h);
    int x1 = std::clamp(spec.roiX + spec.roiW, x0, w);
    int y1 = std::clamp(spec.roiY + spec.roiH, y0, h);
    if (x1 <= x0 || y1 <= y0) { return; }

    int matches = 0;
    int64_t sumX = 0;
    int64_t sumY = 0;
    for (int y = y0; y < y1; y++)
    {
        const uint8_t* row = bgra + static_cast<size_t>(y) * stride;
        for (int x = x0; x < x1; x++)
        {
            const uint8_t* px = row + static_cast<size_t>(x) * 4;
            if (!probe_in_range(px[0], px[1], px[2], spec)) { continue; }
            matches++;
            sumX += x;
            sumY += y;
        }
    }
    out.matches = matches;
    out.ratio = static_cast<double>(matches) / ((x1 - x0) * (y1 - y0));
    if (matches > 0)
    {
        out.centroidX = static_cast<double>(sumX) / matches;
        out.centroidY = static_cast<double>(sumY) / matches;
    }
}

// 创建失败与wgc_release共用，避免失败路径漏关句柄或漏停专线
static void destroy_session(WgcSession* s)
{
    if (!s) return;
    // 非agile对象必须在创建它们的专线释放，否则跨线程析构不完整
    auto cleanup = [s]() {
        try
        {
            if (s->session) { s->session.Close(); s->session = nullptr; }
        }
        catch (winrt::hresult_error const& e)
        {
            dbg("[wgc] cleanup close failed hr=0x%08x", (unsigned)e.code());
            s->session = nullptr;
        }
        catch (...) { s->session = nullptr; }
        try
        {
            if (s->framePool && s->frameArrivedToken.value)
            {
                s->framePool.FrameArrived(s->frameArrivedToken);
                s->frameArrivedToken = {};
            }
        }
        catch (...) { dbg("[wgc] cleanup unsubscribe failed"); }
        s->framePool = nullptr;
        s->captureItem = nullptr;
        // stagingTex在专线创建
        s->stagingTex = nullptr;
        s->direct3dDevice = nullptr;
        s->ctx = nullptr;
        s->device = nullptr;
    };
    if (s->dqController)
    {
        try
        {
            auto dq = s->dqController.DispatcherQueue();
            bool enq = dq.TryEnqueue(cleanup);
            s->dqController.ShutdownQueueAsync().get();
            if (!enq) { cleanup(); }
        }
        catch (winrt::hresult_error const& e)
        {
            dbg("[wgc] shutdown failed hr=0x%08x", (unsigned)e.code());
            cleanup();
        }
        catch (...) { cleanup(); }
        s->dqController = nullptr;
    }
    else
    {
        cleanup();
    }
    if (s->started) { CloseHandle(s->started); s->started = nullptr; }
    delete s;
}

// 把一帧拷入s->latestBgra共享缓冲（D3D拷贝全在专线完成）
// staging纹理常驻复用，整帧按RowPitch整块拷到scratch，锁内只swap，padding留给probe按stride跳
static void store_frame(WgcSession* s, Direct3D11CaptureFrame const& latest)
{
    auto size = latest.ContentSize();
    int32_t w = size.Width;
    int32_t h = size.Height;

    if (w != s->lastW || h != s->lastH)
    {
        dbg("[wgc] recreate pool %dx%d", w, h);
        s->framePool.Recreate(s->direct3dDevice,
            DirectXPixelFormat::B8G8R8A8UIntNormalized, 2, SizeInt32{ w, h });
        s->lastW = w; s->lastH = h;
    }

    auto surface = latest.Surface();
    winrt::com_ptr<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess> dxgiAccess;
    winrt::check_hresult(reinterpret_cast<::IUnknown*>(winrt::get_abi(surface))->QueryInterface(
        __uuidof(::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess), dxgiAccess.put_void()));
    winrt::com_ptr<ID3D11Texture2D> texture;
    winrt::check_hresult(dxgiAccess->GetInterface(IID_PPV_ARGS(&texture)));

    // 每帧取源texture真实desc，staging的一切判断都基于它而非ContentSize
    D3D11_TEXTURE2D_DESC srcDesc{};
    texture->GetDesc(&srcDesc);
    D3D11_TEXTURE2D_DESC* pStg = s->stagingValid ? &s->stagingDesc : nullptr;
    bool needRebuild = !s->stagingTex || !pStg
        || pStg->Width != srcDesc.Width
        || pStg->Height != srcDesc.Height
        || pStg->Format != srcDesc.Format
        || pStg->SampleDesc.Count != srcDesc.SampleDesc.Count
        || pStg->SampleDesc.Quality != srcDesc.SampleDesc.Quality
        || pStg->ArraySize != srcDesc.ArraySize;
    if (needRebuild)
    {
        D3D11_TEXTURE2D_DESC staging = srcDesc;
        staging.Usage = D3D11_USAGE_STAGING;
        staging.BindFlags = 0;
        staging.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        staging.MiscFlags = 0;
        s->stagingTex = nullptr;
        winrt::check_hresult(s->device->CreateTexture2D(&staging, nullptr, s->stagingTex.put()));
        // 记录实际创建资源的真实属性，不用ContentSize的w/h
        s->stagingTex->GetDesc(&s->stagingDesc);
        s->stagingValid = true;
        dbg("[wgc] rebuild staging src=%ux%u/%d -> stg=%ux%u/%d",
            srcDesc.Width, srcDesc.Height, (int)srcDesc.Format,
            s->stagingDesc.Width, s->stagingDesc.Height, (int)s->stagingDesc.Format);
    }

    // CopyResource前校验源目标desc一致，不满足则跳过，不把旧staging当新帧
    D3D11_TEXTURE2D_DESC* pStgNow = &s->stagingDesc;
    bool compatible =
        pStgNow->Width == srcDesc.Width
        && pStgNow->Height == srcDesc.Height
        && pStgNow->Format == srcDesc.Format
        && pStgNow->SampleDesc.Count == srcDesc.SampleDesc.Count
        && pStgNow->SampleDesc.Quality == srcDesc.SampleDesc.Quality
        && pStgNow->ArraySize == srcDesc.ArraySize;
    if (!compatible)
    {
        dbg("[wgc] skip copy src=%ux%u/%d samp=%u/%u arr=%u stg=%ux%u/%d samp=%u/%u arr=%u",
            srcDesc.Width, srcDesc.Height, (int)srcDesc.Format,
            srcDesc.SampleDesc.Count, srcDesc.SampleDesc.Quality, srcDesc.ArraySize,
            pStgNow->Width, pStgNow->Height, (int)pStgNow->Format,
            pStgNow->SampleDesc.Count, pStgNow->SampleDesc.Quality, pStgNow->ArraySize);
        return;
    }
    s->ctx->CopyResource(s->stagingTex.get(), texture.get());

    D3D11_MAPPED_SUBRESOURCE mapped{};
    winrt::check_hresult(s->ctx->Map(s->stagingTex.get(), 0, D3D11_MAP_READ, 0, &mapped));

    // 整块拷含padding的行，不去padding，stride记RowPitch，probe按它跳行
    size_t bytes = static_cast<size_t>(mapped.RowPitch) * h;
    if (s->scratchBgra.size() != bytes) { s->scratchBgra.resize(bytes); }
    std::memcpy(s->scratchBgra.data(), mapped.pData, bytes);
    int stride = static_cast<int>(mapped.RowPitch);

    // 诊断：采样CopyResource后的像素，核对源与目标desc是否一致
    if (g_dbg_enabled.load(std::memory_order_relaxed))
    {
        D3D11_TEXTURE2D_DESC sd{}; texture->GetDesc(&sd);
        D3D11_TEXTURE2D_DESC td{}; s->stagingTex->GetDesc(&td);
        uint64_t smp = 1469598103934665603ull;
        for (int gy = 0; gy < 4; ++gy)
        {
            for (int gx = 0; gx < 4; ++gx)
            {
                int yy = static_cast<int>(sd.Height) * (gy * 2 + 1) / 8;
                int xx = static_cast<int>(sd.Width) * (gx * 2 + 1) / 8;
                const uint8_t* p = static_cast<const uint8_t*>(mapped.pData)
                    + static_cast<size_t>(yy) * mapped.RowPitch + static_cast<size_t>(xx) * 4;
                for (int k = 0; k < 4; ++k) { smp ^= p[k]; smp *= 1099511628211ull; }
            }
        }
        dbg("[wgc] s=%p f#%llu src=%ux%u/%d stg=%ux%u/%d smp=%016llx ts=%llu",
            (void*)s, (unsigned long long)s->delivered.load(std::memory_order_relaxed),
            sd.Width, sd.Height, (int)sd.Format, td.Width, td.Height, (int)td.Format,
            (unsigned long long)smp,
            (unsigned long long)(latest.SystemRelativeTime().count() / 10000));
    }

    s->ctx->Unmap(s->stagingTex.get(), 0);

    {
        std::lock_guard<std::mutex> lock(s->frameMtx);
        s->latestBgra.swap(s->scratchBgra);
        s->latestW = w;
        s->latestH = h;
        s->latestStride = stride;
        s->latestTs = static_cast<unsigned long long>(latest.SystemRelativeTime().count() / 10000);
        s->hasFrame = true;
        s->delivered.fetch_add(1, std::memory_order_relaxed);
    }
}

extern "C"
{
    // 打开或关闭native日志
    __declspec(dllexport) void wgc_set_verbose(int enabled)
    {
        g_dbg_enabled.store(enabled != 0, std::memory_order_relaxed);
    }

    // 为给定窗口句柄创建并开始捕获会话，返回不透明句柄
    __declspec(dllexport) void* wgc_create(HWND hwnd)
    {
        dbg("[wgc] create enter hwnd=%p", (void*)hwnd);
        ensure_apartment();

        WgcSession* s = nullptr;
        try
        {
            s = new WgcSession();
            s->started = CreateEventW(nullptr, TRUE, FALSE, nullptr);

            // 专线泵线程
            s->dqController = DispatcherQueueController::CreateOnDedicatedThread();
            dbg("[wgc] dq controller ok");

            // 建池/会话/开捕获/订阅FrameArrived全在专线执行
            // IDirect3DDevice与GraphicsCaptureItem必须在专线创建（非agile，跨线程RPC_E_WRONG_THREAD）
            bool enq = s->dqController.DispatcherQueue().TryEnqueue([s, hwnd]() {
                try {
                    // D3D11设备（BGRA支持是WGC硬要求），专线创建并独占使用
                    winrt::check_hresult(D3D11CreateDevice(
                        nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr,
                        D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                        nullptr, 0, D3D11_SDK_VERSION,
                        s->device.put(), nullptr, nullptr));
                    dbg("[wgc] d3d11 device ok");
                    s->device->GetImmediateContext(s->ctx.put());

                    // D3D11设备->WinRT的IDirect3DDevice
                    winrt::com_ptr<IDXGIDevice> dxgiDevice;
                    winrt::check_hresult(s->device->QueryInterface(IID_PPV_ARGS(&dxgiDevice)));
                    void* inspectableRaw = nullptr;
                    winrt::check_hresult(CreateDirect3D11DeviceFromDXGIDevice(
                        dxgiDevice.get(), reinterpret_cast<::IInspectable**>(&inspectableRaw)));
                    s->direct3dDevice = IDirect3DDevice{ inspectableRaw, winrt::take_ownership_from_abi };
                    dbg("[wgc] winrt direct3ddevice ok");

                    // 取窗口捕获项（interop：HWND->GraphicsCaptureItem）
                    auto factory = winrt::get_activation_factory<GraphicsCaptureItem>();
                    winrt::com_ptr<IGraphicsCaptureItemInterop> interop;
                    winrt::check_hresult(reinterpret_cast<::IUnknown*>(winrt::get_abi(factory))->QueryInterface(
                        __uuidof(IGraphicsCaptureItemInterop), interop.put_void()));
                    GraphicsCaptureItem item{ nullptr };
                    winrt::check_hresult(interop->CreateForWindow(
                        hwnd, winrt::guid_of<IGraphicsCaptureItem>(), winrt::put_abi(item)));
                    auto sz = item.Size();
                    dbg("[wgc] item ok size=%dx%d", sz.Width, sz.Height);
                    s->captureItem = item;

                    s->framePool = Direct3D11CaptureFramePool::Create(
                        s->direct3dDevice,
                        DirectXPixelFormat::B8G8R8A8UIntNormalized,
                        2,
                        s->captureItem.Size());
                    dbg("[wgc] pool ok");
                    s->session = s->framePool.CreateCaptureSession(s->captureItem);
                    dbg("[wgc] session ok");

                    // 订阅FrameArrived在专用线程把帧拷入共享缓冲（WGC帧经DispatcherQueue投递）
                    s->frameArrivedToken = s->framePool.FrameArrived([s](Direct3D11CaptureFramePool const& sender, winrt::Windows::Foundation::IInspectable const&) {
                        try {
                            Direct3D11CaptureFrame latest{ nullptr };
                            while (auto f = sender.TryGetNextFrame()) { latest = f; }
                            if (!latest) return;
                            store_frame(s, latest);
                        }
                        catch (winrt::hresult_error const& e) {
                            dbg("[wgc] frame handler failed hr=0x%08x %ls", (unsigned)e.code(), e.message().c_str());
                        }
                        catch (...) {}
                    });
                    dbg("[wgc] framedArrived subscribed");

                    s->session.StartCapture();
                    dbg("[wgc] start capture ok");
                }
                catch (winrt::hresult_error const& e) {
                    dbg("[wgc] setup failed hr=0x%08x %ls", (unsigned)e.code(), e.message().c_str());
                }
                catch (...) { dbg("[wgc] setup failed unknown"); }
                SetEvent(s->started);
            });
            if (!enq) { dbg("[wgc] enqueue setup failed"); destroy_session(s); return nullptr; }
            dbg("[wgc] enqueue setup ok");

            WaitForSingleObject(s->started, INFINITE);
            if (!s->session) { dbg("[wgc] did not start capture"); destroy_session(s); return nullptr; }
            dbg("[wgc] create done session=%p", (void*)winrt::get_abi(s->session));
            return s;
        }
        catch (winrt::hresult_error const& e)
        {
            dbg("[wgc] create failed hr=0x%08x %ls", (unsigned)e.code(), e.message().c_str());
            destroy_session(s);
            return nullptr;
        }
        catch (...) { dbg("[wgc] create failed unknown"); destroy_session(s); return nullptr; }
    }

    // 返回1有帧/0无帧
    // 热路径每tick用它做pct->px换算，取代整帧跨桥
    __declspec(dllexport) int wgc_frame_meta(
        void* session, int* out_width, int* out_height, int* out_stride,
        unsigned long long* out_timestamp_ms)
    {
        auto s = static_cast<WgcSession*>(session);
        if (!s) { return 0; }
        std::lock_guard<std::mutex> lock(s->frameMtx);
        if (!s->hasFrame) { return 0; }
        *out_width = s->latestW;
        *out_height = s->latestH;
        *out_stride = s->latestStride;
        *out_timestamp_ms = s->latestTs;
        return 1;
    }

    // 取最新一帧BGRA8写入out_bgra，降级为失败截图/离线诊断专用，热路径不再调用
    // 成功返回>0字节数->无新帧返回0->缓冲不足返回-所需字节数（调用方按-返回值重分配后重读）
    __declspec(dllexport) int wgc_read_bgra(
        void* session, unsigned char* out_bgra, int out_capacity,
        int* out_width, int* out_height, int* out_stride,
        unsigned long long* out_timestamp_ms)
    {
        auto s = static_cast<WgcSession*>(session);
        if (!s) { return 0; }

        std::lock_guard<std::mutex> lock(s->frameMtx);
        if (!s->hasFrame) { return 0; }
        int avail = static_cast<int>(s->latestBgra.size());
        if (avail > out_capacity) { return -avail; }
        std::memcpy(out_bgra, s->latestBgra.data(), static_cast<size_t>(avail));
        *out_width = s->latestW;
        *out_height = s->latestH;
        *out_stride = s->latestStride;
        *out_timestamp_ms = s->latestTs;
        return avail;
    }

    // 用于测实际FPS
    __declspec(dllexport) unsigned long long wgc_frame_count(void* session)
    {
        auto s = static_cast<WgcSession*>(session);
        return s ? s->delivered.load(std::memory_order_relaxed) : 0;
    }

    // 按ROI+HSV区间扫描最新帧，命中结果写out，无帧返回0，成功返回1
    __declspec(dllexport) int wgc_probe(void* session, const ProbeSpec* spec, ProbeResult* out)
    {
        auto s = static_cast<WgcSession*>(session);
        if (!s || !spec || !out) { return 0; }
        std::lock_guard<std::mutex> lock(s->frameMtx);
        if (!s->hasFrame || s->latestBgra.empty()) { return 0; }
        probe_frame(s->latestBgra.data(), s->latestW, s->latestH, s->latestStride, *spec, *out);
        return 1;
    }

    // 释放捕获会话并停止捕获
    __declspec(dllexport) void wgc_release(void* session)
    {
        destroy_session(static_cast<WgcSession*>(session));
    }
}
