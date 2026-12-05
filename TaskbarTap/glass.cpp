// WibnGlass.dll: Wibn's live liquid glass (the taskbar's, the info bars', the desktop panel's) drawn by the
// graphics card, at the screen's own frame rate.
//
// What's behind comes from Desktop Duplication: Windows hands over each new screen frame as a picture on the
// graphics card (only when something changed, and only the parts that changed), with Wibn's own windows left
// out (they are excluded from screen copies). The bend, the colors splitting, the frost, the tint and the rim
// are a few small shaders. Each glass is its own little window right under its Wibn window, shown through
// DirectComposition, so nothing goes through the processor or through WPF.
//
// Everything runs on one thread of its own. Wibn (C#) only creates, moves (by its window), and destroys glasses.

#include <windows.h>
#include <d3d11.h>
#include <dxgi1_6.h>
#include <dcomp.h>
#include <d3dcompiler.h>
#include <dwmapi.h>
#include <wrl/client.h>
#include <vector>
#include <mutex>
#include <atomic>
#include <cmath>
#include <cstdio>
#include <string>
#include <algorithm>

using Microsoft::WRL::ComPtr;

#pragma comment(lib, "d3d11.lib")
#pragma comment(lib, "dxgi.lib")
#pragma comment(lib, "dcomp.lib")

#pragma comment(lib, "dwmapi.lib")

// ---- What Wibn passes in ------------------------------------------------------------------------------------

struct WgLook
{
    float radius;       // corner radius, pixels
    float bezel;        // how far in from the edge it bends, pixels
    float bend;         // 0–1
    float dispersion;   // 0–1
    float sigma;        // frost (blur) strength, pixels
    float tintR, tintG, tintB, tintA;   // 0–1
    float rim;          // 0–1
    float scale;        // pixels per device-independent pixel
    float spot;         // the light under the mouse: its size (pixels); 0 = from the glass's size
    float rimSpot;      // 0–1: the edge's light near the mouse (as strong as the taskbar's on every glass)
    float faceLight;    // 0–1: the soft light on the glass itself under the mouse (not the edges'); 1 = full
    float reach;        // how far out the edge shows what's beside it, pixels (the bend zone is wider than this)
};

// ---- Shaders --------------------------------------------------------------------------------------------------

static const char* kShaders = R"(
cbuffer P : register(b0)
{
    float2 size;        // final pass: the glass, pixels
    float2 glassOff;    // final pass: the glass's corner in the capture (capture pixels)
    float2 srcSize;     // the texture read, texels
    float2 dir;         // blur: one step, texels of the texture read
    float2 srcOrg;      // first blur: the capture's corner on the screen copy (its pixels)
    float  k;           // capture pixels per blur texel
    float  sigma;       // blur strength, in steps
    float  radius, bezel, bend, disp;
    float  rim, scale, opacity, bendMax;
    float4 tint;
    float4 pointer;     // the mouse on the glass (pixels), how much it's there (0–1), the light's size (0 = from the glass)
    float4 extra;       // x: the edge's light near the mouse (0–1), y: the light on the glass under the mouse (0–1)
};

// The edges' own soft light, all the time (was 0.42: too bright). The light near the mouse doesn't use it: as strong as before.
static const float EdgeGlow = 0.25;

Texture2D Src : register(t0);
SamplerState Smp : register(s0);

struct V { float4 p : SV_Position; };

V VS(uint i : SV_VertexID)
{
    V o;
    float2 uv = float2((i << 1) & 2, i & 2);
    o.p = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return o;
}

float3 Blur(float2 at, float2 step, float s)
{
    if (s < 0.4) return Src.SampleLevel(Smp, at / srcSize, 0).rgb;
    int taps = (int)min(ceil(s * 3), 48);
    float3 sum = 0; float wsum = 0;
    [loop] for (int j = -taps; j <= taps; j++)
    {
        float w = exp(-(j * j) / (2 * s * s));
        sum += Src.SampleLevel(Smp, (at + step * j) / srcSize, 0).rgb * w;
        wsum += w;
    }
    return sum / wsum;
}

// Across, from the screen copy (and smaller by k).
float4 PSBlurH(V i) : SV_Target
{
    float2 at = srcOrg + i.p.xy * k;
    return float4(Blur(at, dir, sigma), 1);
}

// Down, in the small picture.
float4 PSBlurV(V i) : SV_Target
{
    return float4(Blur(i.p.xy, dir, sigma), 1);
}

float Sdf(float2 q)
{
    float2 h = size * 0.5;
    float2 d = abs(q - h) - (h - radius);
    return length(max(d, 0)) + min(max(d.x, d.y), 0) - radius;
}

// How far the glass bends at a depth t (0 = the edge, 1 = the flat middle): a squircle surface, the light
// broken through it by Snell's law (glass 1.5), with a little of a soft curve so it reaches in.
float BendAt(float t)
{
    float u = 1 - t;
    float inner = 1 - u * u * u * u;
    float slope = inner <= 1e-6 ? 1000 : 2 * u * u * u / pow(inner, 0.75);
    float hit = atan(slope);
    float broken = asin(sin(hit) / 1.5);
    return 0.7 * tan(hit - broken) / bendMax + 0.3 * u * u;
}

float4 At(float2 capturePx)
{
    return Src.SampleLevel(Smp, capturePx / k / srcSize, 0);
}

float4 PSFinal(V i) : SV_Target
{
    float2 p = i.p.xy;
    float s = Sdf(p);
    float mask = saturate(0.5 - s);
    if (mask <= 0) return 0;
    float d = -s;
    float2 n = float2(Sdf(p + float2(1, 0)) - Sdf(p - float2(1, 0)), Sdf(p + float2(0, 1)) - Sdf(p - float2(0, 1)));
    float len = length(n);
    n = len > 1e-5 ? n / len : float2(0, 0);

    float t = saturate(d / bezel);
    float amount = extra.z * bend * BendAt(t);
    float2 off = n * amount;

    // Around the mouse the glass bends as at its edges, but inward (it magnifies) and smoothly: strongest a little out from the mouse and
    // fading to nothing on both sides, so there's no circle line, no shine and no shadow; just the bend.
    float v = pointer.z;
    float2 dm = p - pointer.xy;
    float dist = length(dm);
    float lensR = min(30 * scale, min(size.x, size.y) * 0.35);
    if (v > 0.001 && dist > 1e-3 && dist < 3 * lensR)
    {
        float x = dist / lensR;
        off -= (dm / dist) * (extra.z * bend * 0.2 * v * 2.33 * x * exp(-x * x));
    }

    float2 c = glassOff + p;
    float r = At(c + off * (1 + disp)).r;
    float g = At(c + off).g;
    float b = At(c + off * (1 - disp)).b;
    float3 col = float3(r, g, b) * (1 - tint.a) + tint.rgb * tint.a;

    // Light: the edges glow softly all around; with the mouse on it, brighter near the mouse, with a little
    // light where the mouse is.
    float edge = saturate(1 - d / (7 * scale));
    edge *= edge;
    float sig = pointer.w > 0 ? pointer.w : clamp(min(size.x, size.y) * 0.45, 30 * scale, 220 * scale);
    float spot = exp(-dot(dm, dm) / (2 * sig * sig));
    float shine = edge * (rim * EdgeGlow + extra.x * 0.6 * v * spot) + rim * v * 0.20 * spot * extra.y;
    // Thickness: a faint shadow a few pixels in, where the bent edge meets the flat middle.
    float ring = (d - 5 * scale) / (3.5 * scale);
    float dark = bend * 0.12 * exp(-ring * ring);
    col *= 1 - saturate(dark);
    col += (1 - col) * saturate(shine);

    float a = mask * opacity;
    return float4(col * a, a);
}
)";

struct CB
{
    float size[2], glassOff[2], srcSize[2], dir[2], srcOrg[2];
    float k, sigma;
    float radius, bezel, bend, disp;
    float rim, scale, opacity, bendMax;
    float tint[4];
    float pointer[4];
    float extra[4];
};
static_assert(sizeof(CB) % 16 == 0, "constant buffer size");

// ---- State ----------------------------------------------------------------------------------------------------

struct Gpu;   // one per graphics card

struct Output
{
    Gpu* gpu = nullptr;
    ComPtr<IDXGIOutput1> out;
    RECT rect{};                       // on the desktop, pixels
    bool rotated = false;
    ComPtr<IDXGIOutputDuplication> dup;
    ComPtr<ID3D11Texture2D> desk;      // the latest screen, kept (only changed parts are copied in)
    ComPtr<ID3D11ShaderResourceView> deskView;
    UINT deskW = 0, deskH = 0;
    bool full = true;                  // the next frame is copied whole
    ULONGLONG retryAt = 0;             // duplication failed for now: try again then
    bool unsupported = false;
    std::vector<RECT> changed;         // this round, on the desktop
    bool seen = false;                 // still there at the last look
    bool fresh = false;                // the kept picture is the screen as it is (not one from before a pause)
};

struct Gpu
{
    LUID luid{};
    ComPtr<IDXGIAdapter1> adapter;
    ComPtr<ID3D11Device> dev;
    ComPtr<ID3D11DeviceContext> ctx;
    ComPtr<IDCompositionDevice> dcomp;
    ComPtr<IDXGIFactory2> factory;
    ComPtr<ID3D11VertexShader> vs;
    ComPtr<ID3D11PixelShader> blurH, blurV, final_;
    ComPtr<ID3D11Buffer> cb;
    ComPtr<ID3D11SamplerState> smp;
    bool broken = false;               // it couldn't be set up: never tried again
    bool lost = false;                 // the card was reset (driver update, TDR): a new one is made for it
};

struct Glass
{
    HWND owner = nullptr;
    int offX = 0, offY = 0, w = 0, h = 0;
    WgLook look{};
    std::atomic<float> opacity{ 1.0f };
    std::atomic<float> light{ -1.0f };
    std::atomic<int> state{ 0 };       // 0 starting, 1 on, -1 can't (Wibn draws it the other way)
    std::atomic<bool> dead{ false };
    std::atomic<HWND> hwnd{ nullptr };
    std::wstring savePath;             // tests: the next picture into a .bmp
    std::atomic<bool> saveWanted{ false };
    // A new size / place in its window (wg_resize, any thread): taken by the render thread at its next round.
    std::atomic<bool> resizeWanted{ false };
    std::atomic<int> newOffX{ 0 }, newOffY{ 0 }, newW{ 0 }, newH{ 0 };
    float askedRadius = 0;             // the radius Wibn asked for (before it's kept to the size)
    bool forceDraw = false;            // resized: drawn again at once from the picture it has

    // Render-thread only.
    bool ready = false;
    Gpu* gpu = nullptr;
    Output* output = nullptr;
    ComPtr<IDXGISwapChain1> swap;
    ComPtr<ID3D11RenderTargetView> swapView;
    ComPtr<IDCompositionTarget> target;
    ComPtr<IDCompositionVisual> visual;
    ComPtr<ID3D11Texture2D> blurA, blurB;
    ComPtr<ID3D11RenderTargetView> blurAView, blurBView;
    ComPtr<ID3D11ShaderResourceView> blurASrv, blurBSrv;
    ComPtr<ID3D11Texture2D> lightCopy;
    UINT blurW = 0, blurH = 0, mips = 1;
    int k = 1, margin = 0;
    int x = INT_MIN, y = INT_MIN;      // where it is on the screen now
    bool shown = false, drawnOnce = false;
    ULONGLONG waitingSince = 0;        // shown but no picture of the screen to draw from yet (since then)
    float drawnOpacity = -1;
    ULONGLONG cloakCheckedAt = 0;
    bool ownerCloaked = false;
    ULONGLONG lightAt = 0;
    bool lightPending = false;
    UINT lightW = 1, lightH = 1;       // the part of lightCopy filled (what's right behind the glass)
    long presentedRound = -100;        // the round it last showed a new picture
    // The mouse: where Wibn says it is (any thread), and where the light is now (eased toward it, render thread).
    std::atomic<float> pointerX{ 0 }, pointerY{ 0 };
    std::atomic<bool> pointerIn{ false };
    float lightX = 0, lightY = 0, lightOn = 0;
    LARGE_INTEGER lightTime{};
};

static std::mutex g_lock;
static std::vector<Glass*> g_new, g_glasses;
static std::vector<Gpu*> g_gpus;
static std::vector<Output*> g_outputs;
static HANDLE g_wake = nullptr;
static HANDLE g_thread = nullptr;
static std::atomic<ULONGLONG> g_pauseUntil{ 0 };
static std::atomic<bool> g_resumeFull{ false };
static std::atomic<long> g_frames{ 0 }, g_renders{ 0 };
static RECT g_lastChanged{};   // tests: where the last frame changed (g_testLock)
static std::mutex g_testLock;  // the tests' calls come from Wibn's thread, the frames on the render thread
static wchar_t g_error[512] = L"";
static ULONGLONG g_outputsAt = 0;
static float g_bendMax = 1.0f;
static long g_round = 0;
static ATOM g_class = 0;

static void Note(const wchar_t* what, HRESULT hr = S_OK)
{
    std::lock_guard<std::mutex> l(g_lock);
    if (hr != S_OK) swprintf_s(g_error, L"%s (0x%08X)", what, (unsigned)hr);
    else wcsncpy_s(g_error, what, _TRUNCATE);
}

// ---- Graphics card --------------------------------------------------------------------------------------------

// The shader compiler is loaded only while the shaders are compiled (once per graphics card), then let go:
// kept loaded it only took memory.
struct Compiler
{
    HMODULE lib = LoadLibraryExW(L"d3dcompiler_47.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    pD3DCompile compile = lib ? (pD3DCompile)GetProcAddress(lib, "D3DCompile") : nullptr;
    ~Compiler() { if (lib) FreeLibrary(lib); }
};

static bool Compile(Gpu* g)
{
    Compiler compiler;
    if (!compiler.compile) { Note(L"d3dcompiler_47.dll"); return false; }
    UINT flags = D3DCOMPILE_OPTIMIZATION_LEVEL3;
    auto make = [&](const char* entry, const char* model, ComPtr<ID3DBlob>& blob) -> bool
    {
        ComPtr<ID3DBlob> errors;
        HRESULT hr = compiler.compile(kShaders, strlen(kShaders), "glass", nullptr, nullptr, entry, model, flags, 0, &blob, &errors);
        if (FAILED(hr))
        {
            wchar_t msg[400];
            swprintf_s(msg, L"shader %S: %S", entry, errors ? (const char*)errors->GetBufferPointer() : "?");
            Note(msg);
            return false;
        }
        return true;
    };
    ComPtr<ID3DBlob> b;
    if (!make("VS", "vs_4_0", b) || FAILED(g->dev->CreateVertexShader(b->GetBufferPointer(), b->GetBufferSize(), nullptr, &g->vs))) return false;
    if (!make("PSBlurH", "ps_4_0", b) || FAILED(g->dev->CreatePixelShader(b->GetBufferPointer(), b->GetBufferSize(), nullptr, &g->blurH))) return false;
    if (!make("PSBlurV", "ps_4_0", b) || FAILED(g->dev->CreatePixelShader(b->GetBufferPointer(), b->GetBufferSize(), nullptr, &g->blurV))) return false;
    if (!make("PSFinal", "ps_4_0", b) || FAILED(g->dev->CreatePixelShader(b->GetBufferPointer(), b->GetBufferSize(), nullptr, &g->final_))) return false;

    D3D11_BUFFER_DESC bd{ sizeof(CB), D3D11_USAGE_DEFAULT, D3D11_BIND_CONSTANT_BUFFER, 0, 0, 0 };
    if (FAILED(g->dev->CreateBuffer(&bd, nullptr, &g->cb))) return false;
    D3D11_SAMPLER_DESC sd{};
    sd.Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR;
    sd.AddressU = sd.AddressV = sd.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
    sd.MaxLOD = D3D11_FLOAT32_MAX;
    if (FAILED(g->dev->CreateSamplerState(&sd, &g->smp))) return false;
    return true;
}

static Gpu* GpuFor(IDXGIAdapter1* adapter)
{
    DXGI_ADAPTER_DESC1 ad{};
    adapter->GetDesc1(&ad);
    // A card that was reset is skipped (a new one is made below); the old one stays in the list, as glasses may
    // still point at it until they're set up again.
    for (auto* g : g_gpus)
        if (!g->lost && g->luid.LowPart == ad.AdapterLuid.LowPart && g->luid.HighPart == ad.AdapterLuid.HighPart) return g->broken ? nullptr : g;
    auto* g = new Gpu();
    g->luid = ad.AdapterLuid;
    g->adapter = adapter;
    g_gpus.push_back(g);
    D3D_FEATURE_LEVEL levels[] = { D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0, D3D_FEATURE_LEVEL_10_1, D3D_FEATURE_LEVEL_10_0 };
    HRESULT hr = D3D11CreateDevice(adapter, D3D_DRIVER_TYPE_UNKNOWN, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_SINGLETHREADED,
                                   levels, 4, D3D11_SDK_VERSION, &g->dev, nullptr, &g->ctx);
    if (hr == E_INVALIDARG)   // no 11.1 on this system
        hr = D3D11CreateDevice(adapter, D3D_DRIVER_TYPE_UNKNOWN, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_SINGLETHREADED,
                               levels + 1, 3, D3D11_SDK_VERSION, &g->dev, nullptr, &g->ctx);
    if (FAILED(hr)) { Note(L"D3D11CreateDevice", hr); g->broken = true; return nullptr; }
    ComPtr<IDXGIDevice> dxgiDev;
    g->dev.As(&dxgiDev);
    hr = DCompositionCreateDevice(dxgiDev.Get(), IID_PPV_ARGS(&g->dcomp));
    if (FAILED(hr)) { Note(L"DCompositionCreateDevice", hr); g->broken = true; return nullptr; }
    hr = adapter->GetParent(IID_PPV_ARGS(&g->factory));
    if (FAILED(hr)) { Note(L"factory", hr); g->broken = true; return nullptr; }
    if (!Compile(g)) { g->broken = true; return nullptr; }
    return g;
}

/// Every screen and the card it's on (looked at again now and then: screens come and go).
static void LookAtOutputs()
{
    ComPtr<IDXGIFactory1> f;
    if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&f)))) return;   // (the screens stay as they were)
    for (auto* o : g_outputs) o->seen = false;
    ComPtr<IDXGIAdapter1> a;
    for (UINT ai = 0; f->EnumAdapters1(ai, &a) != DXGI_ERROR_NOT_FOUND; ai++, a.Reset())
    {
        ComPtr<IDXGIOutput> out;
        for (UINT oi = 0; a->EnumOutputs(oi, &out) != DXGI_ERROR_NOT_FOUND; oi++, out.Reset())
        {
            DXGI_OUTPUT_DESC od{};
            out->GetDesc(&od);
            if (!od.AttachedToDesktop) continue;
            Output* found = nullptr;
            for (auto* o : g_outputs)
                if (EqualRect(&o->rect, &od.DesktopCoordinates) && !o->seen) { found = o; break; }
            bool rotated = od.Rotation != DXGI_MODE_ROTATION_IDENTITY && od.Rotation != DXGI_MODE_ROTATION_UNSPECIFIED;
            // The same screen, unless its card was reset: then it's set up again on a new one.
            if (found && found->rotated == rotated && !(found->gpu && found->gpu->lost)) { found->seen = true; continue; }
            auto* o = found ? found : new Output();
            if (!found) g_outputs.push_back(o);
            o->seen = true;
            o->rect = od.DesktopCoordinates;
            o->rotated = rotated;
            o->dup.Reset(); o->desk.Reset(); o->deskView.Reset(); o->out.Reset();
            o->full = true; o->unsupported = false; o->retryAt = 0; o->fresh = false;
            out.As(&o->out);
            o->gpu = o->out ? GpuFor(a.Get()) : nullptr;
            if (!o->gpu || rotated) o->unsupported = true;
        }
    }
    // A screen that's gone (or now another size): it goes, with its copy (the glasses there move to the nearest
    // screen). Kept, they piled up with every resolution change or dock and undock.
    for (size_t i = 0; i < g_outputs.size();)
    {
        auto* o = g_outputs[i];
        if (o->seen) { i++; continue; }
        for (auto* g : g_glasses)
            if (g->output == o) g->output = nullptr;
        delete o;
        g_outputs.erase(g_outputs.begin() + i);
    }
}

static bool StartDuplication(Output* o)
{
    if (o->dup) return true;
    if (o->unsupported || !o->gpu || o->gpu->lost || !o->out) return false;
    ULONGLONG now = GetTickCount64();
    if (now < o->retryAt) return false;
    HRESULT hr = E_FAIL;
    ComPtr<IDXGIOutput5> o5;
    if (SUCCEEDED(o->out.As(&o5)))
    {
        DXGI_FORMAT formats[] = { DXGI_FORMAT_B8G8R8A8_UNORM };
        hr = o5->DuplicateOutput1(o->gpu->dev.Get(), 0, 1, formats, &o->dup);
    }
    if (FAILED(hr)) hr = o->out->DuplicateOutput(o->gpu->dev.Get(), &o->dup);
    if (FAILED(hr))
    {
        o->dup.Reset();
        if (hr == DXGI_ERROR_UNSUPPORTED || hr == E_NOTIMPL) { o->unsupported = true; Note(L"duplication unsupported", hr); }
        else o->retryAt = now + 1000;   // the lock screen, a UAC prompt, too many copying apps: soon again
        return false;
    }
    o->full = true;
    return true;
}

/// A new screen frame, if there is one: its changed parts into the kept picture.
static void TakeFrame(Output* o)
{
    o->changed.clear();
    if (!StartDuplication(o)) return;
    DXGI_OUTDUPL_FRAME_INFO info{};
    ComPtr<IDXGIResource> res;
    HRESULT hr = o->dup->AcquireNextFrame(0, &info, &res);
    if (hr == DXGI_ERROR_WAIT_TIMEOUT) return;
    if (FAILED(hr))
    {
        o->dup.Reset();
        o->fresh = false;
        o->retryAt = GetTickCount64() + (hr == DXGI_ERROR_ACCESS_LOST ? 50 : 500);
        if (hr == DXGI_ERROR_DEVICE_REMOVED || hr == DXGI_ERROR_DEVICE_RESET) { o->gpu->lost = true; g_outputsAt = 0; }
        return;
    }
    g_frames++;
    if (info.LastPresentTime.QuadPart != 0 || info.AccumulatedFrames > 0)
    {
        ComPtr<ID3D11Texture2D> tex;
        res.As(&tex);
        if (tex)
        {
            D3D11_TEXTURE2D_DESC td{};
            tex->GetDesc(&td);
            auto* ctx = o->gpu->ctx.Get();
            if (!o->desk || td.Width != o->deskW || td.Height != o->deskH)
            {
                D3D11_TEXTURE2D_DESC kd = td;
                kd.MipLevels = 1; kd.ArraySize = 1; kd.Usage = D3D11_USAGE_DEFAULT;
                kd.BindFlags = D3D11_BIND_SHADER_RESOURCE; kd.CPUAccessFlags = 0; kd.MiscFlags = 0;
                kd.SampleDesc = { 1, 0 };
                o->desk.Reset(); o->deskView.Reset();
                if (SUCCEEDED(o->gpu->dev->CreateTexture2D(&kd, nullptr, &o->desk)))
                    o->gpu->dev->CreateShaderResourceView(o->desk.Get(), nullptr, &o->deskView);
                o->deskW = td.Width; o->deskH = td.Height;
                o->full = true;
            }
            if (o->desk)
            {
                bool full = o->full;
                std::vector<BYTE> meta;
                UINT need = info.TotalMetadataBufferSize;
                RECT changedNow{};
                if (!full && need > 0)
                {
                    meta.resize(need);
                    UINT moveBytes = 0, dirtyBytes = 0;
                    auto* moves = (DXGI_OUTDUPL_MOVE_RECT*)meta.data();
                    if (FAILED(o->dup->GetFrameMoveRects(need, moves, &moveBytes))) full = true;
                    else
                    {
                        auto* dirty = (RECT*)(meta.data() + moveBytes);
                        if (FAILED(o->dup->GetFrameDirtyRects(need - moveBytes, dirty, &dirtyBytes))) full = true;
                        else
                        {
                            auto add = [&](const RECT& r)
                            {
                                D3D11_BOX box{ (UINT)std::max(0L, r.left), (UINT)std::max(0L, r.top), 0,
                                               (UINT)std::min((LONG)o->deskW, r.right), (UINT)std::min((LONG)o->deskH, r.bottom), 1 };
                                if (box.right <= box.left || box.bottom <= box.top) return;
                                ctx->CopySubresourceRegion(o->desk.Get(), 0, box.left, box.top, 0, tex.Get(), 0, &box);
                                RECT d{ r.left + o->rect.left, r.top + o->rect.top, r.right + o->rect.left, r.bottom + o->rect.top };
                                o->changed.push_back(d);
                                UnionRect(&changedNow, &changedNow, &d);
                            };
                            for (UINT i = 0; i < moveBytes / sizeof(DXGI_OUTDUPL_MOVE_RECT); i++) add(moves[i].DestinationRect);
                            for (UINT i = 0; i < dirtyBytes / sizeof(RECT); i++) add(dirty[i]);
                        }
                    }
                }
                else if (!full && need == 0) { /* nothing changed in the picture */ }
                if (full)
                {
                    ctx->CopyResource(o->desk.Get(), tex.Get());
                    o->changed.clear();
                    o->changed.push_back(o->rect);
                    o->full = false;
                    o->fresh = true;
                }
                std::lock_guard<std::mutex> l(g_testLock);
                g_lastChanged = changedNow;
            }
        }
    }
    o->dup->ReleaseFrame();
}

// ---- One glass ------------------------------------------------------------------------------------------------

static LRESULT CALLBACK GlassProc(HWND h, UINT msg, WPARAM w, LPARAM l)
{
    switch (msg)
    {
    case WM_MOUSEACTIVATE: return MA_NOACTIVATE;
    case WM_NCHITTEST: return HTTRANSPARENT;
    case WM_ERASEBKGND: return 1;
    }
    return DefWindowProcW(h, msg, w, l);
}

static void FreeGlass(Glass* g)
{
    g->ready = false;
    g->swapView.Reset(); g->swap.Reset();
    g->visual.Reset(); g->target.Reset();
    g->blurA.Reset(); g->blurB.Reset();
    g->blurAView.Reset(); g->blurBView.Reset(); g->blurASrv.Reset(); g->blurBSrv.Reset();
    g->lightCopy.Reset();
    g->gpu = nullptr;
}

static Output* OutputAt(int cx, int cy)
{
    POINT p{ cx, cy };
    Output* best = nullptr;
    long bestDist = LONG_MAX;
    for (auto* o : g_outputs)
    {
        if (!o->seen) continue;
        if (PtInRect(&o->rect, p)) return o;
        long dx = cx < o->rect.left ? o->rect.left - cx : cx > o->rect.right ? cx - o->rect.right : 0;
        long dy = cy < o->rect.top ? o->rect.top - cy : cy > o->rect.bottom ? cy - o->rect.bottom : 0;
        if (dx + dy < bestDist) { bestDist = dx + dy; best = o; }
    }
    return best;
}

static bool SetUp(Glass* g, Gpu* gpu)
{
    FreeGlass(g);
    g->gpu = gpu;
    auto* dev = gpu->dev.Get();

    DXGI_SWAP_CHAIN_DESC1 sd{};
    sd.Width = g->w; sd.Height = g->h;
    sd.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    sd.SampleDesc = { 1, 0 };
    sd.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
    sd.BufferCount = 2;
    sd.Scaling = DXGI_SCALING_STRETCH;
    sd.SwapEffect = DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL;
    sd.AlphaMode = DXGI_ALPHA_MODE_PREMULTIPLIED;
    HRESULT hr = gpu->factory->CreateSwapChainForComposition(dev, &sd, nullptr, &g->swap);
    if (FAILED(hr)) { Note(L"CreateSwapChainForComposition", hr); return false; }
    ComPtr<ID3D11Texture2D> back;
    g->swap->GetBuffer(0, IID_PPV_ARGS(&back));
    if (!back || FAILED(dev->CreateRenderTargetView(back.Get(), nullptr, &g->swapView))) return false;

    hr = gpu->dcomp->CreateTargetForHwnd(g->hwnd, TRUE, &g->target);
    if (FAILED(hr)) { Note(L"CreateTargetForHwnd", hr); return false; }
    gpu->dcomp->CreateVisual(&g->visual);
    if (!g->visual) return false;
    g->visual->SetContent(g->swap.Get());
    g->target->SetRoot(g->visual.Get());
    gpu->dcomp->Commit();

    // The frost is worked out smaller (it's soft anyway): much less for the card to do.
    float s = g->look.sigma;
    g->k = s >= 6 ? 3 : s >= 3 ? 2 : 1;
    g->margin = (int)std::ceil(g->look.reach * g->look.bend * (1 + g->look.dispersion)) + 2 + (int)std::ceil(3 * s) + g->k;
    int cw = g->w + 2 * g->margin, ch = g->h + 2 * g->margin;
    g->blurW = (UINT)((cw + g->k - 1) / g->k);
    g->blurH = (UINT)((ch + g->k - 1) / g->k);

    D3D11_TEXTURE2D_DESC td{};
    td.Width = g->blurW; td.Height = g->blurH; td.MipLevels = 1; td.ArraySize = 1;
    td.Format = DXGI_FORMAT_B8G8R8A8_UNORM; td.SampleDesc = { 1, 0 };
    td.Usage = D3D11_USAGE_DEFAULT; td.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
    if (FAILED(dev->CreateTexture2D(&td, nullptr, &g->blurA))) return false;
    // The second one has all its smaller sizes too: the smallest (1 x 1) is how light it is behind.
    td.MipLevels = 0; td.MiscFlags = D3D11_RESOURCE_MISC_GENERATE_MIPS;
    if (FAILED(dev->CreateTexture2D(&td, nullptr, &g->blurB))) return false;
    D3D11_TEXTURE2D_DESC got{};
    g->blurB->GetDesc(&got);
    g->mips = got.MipLevels;
    dev->CreateRenderTargetView(g->blurA.Get(), nullptr, &g->blurAView);
    dev->CreateShaderResourceView(g->blurA.Get(), nullptr, &g->blurASrv);
    D3D11_RENDER_TARGET_VIEW_DESC rv{};
    rv.Format = td.Format; rv.ViewDimension = D3D11_RTV_DIMENSION_TEXTURE2D; rv.Texture2D.MipSlice = 0;
    dev->CreateRenderTargetView(g->blurB.Get(), &rv, &g->blurBView);
    dev->CreateShaderResourceView(g->blurB.Get(), nullptr, &g->blurBSrv);
    if (!g->blurAView || !g->blurASrv || !g->blurBView || !g->blurBSrv) return false;

    D3D11_TEXTURE2D_DESC ld{};
    ld.Width = 64; ld.Height = 64; ld.MipLevels = 1; ld.ArraySize = 1; ld.Format = td.Format; ld.SampleDesc = { 1, 0 };
    ld.Usage = D3D11_USAGE_STAGING; ld.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    dev->CreateTexture2D(&ld, nullptr, &g->lightCopy);

    g->ready = true;
    g->drawnOnce = false;
    return true;
}

static void SaveBmp(Glass* g)
{
    auto* gpu = g->gpu;
    ComPtr<ID3D11Texture2D> back;
    g->swap->GetBuffer(0, IID_PPV_ARGS(&back));
    if (!back) return;
    D3D11_TEXTURE2D_DESC td{};
    back->GetDesc(&td);
    td.Usage = D3D11_USAGE_STAGING; td.BindFlags = 0; td.CPUAccessFlags = D3D11_CPU_ACCESS_READ; td.MiscFlags = 0;
    ComPtr<ID3D11Texture2D> copy;
    if (FAILED(gpu->dev->CreateTexture2D(&td, nullptr, &copy))) return;
    gpu->ctx->CopyResource(copy.Get(), back.Get());
    D3D11_MAPPED_SUBRESOURCE m{};
    if (FAILED(gpu->ctx->Map(copy.Get(), 0, D3D11_MAP_READ, 0, &m))) return;
    std::wstring path;
    {
        std::lock_guard<std::mutex> l(g_testLock);   // wg_save may set a new one meanwhile
        path = g->savePath;
    }
    FILE* f = nullptr;
    if (!path.empty() && _wfopen_s(&f, path.c_str(), L"wb") == 0 && f)
    {
        BITMAPFILEHEADER fh{}; BITMAPINFOHEADER ih{};
        ih.biSize = sizeof(ih); ih.biWidth = td.Width; ih.biHeight = -(LONG)td.Height; ih.biPlanes = 1; ih.biBitCount = 32;
        fh.bfType = 0x4D42; fh.bfOffBits = sizeof(fh) + sizeof(ih); fh.bfSize = fh.bfOffBits + td.Width * td.Height * 4;
        fwrite(&fh, sizeof(fh), 1, f); fwrite(&ih, sizeof(ih), 1, f);
        for (UINT y = 0; y < td.Height; y++) fwrite((BYTE*)m.pData + y * m.RowPitch, 4, td.Width, f);
        fclose(f);
    }
    gpu->ctx->Unmap(copy.Get(), 0);
}

static void Draw(Glass* g)
{
    auto* gpu = g->gpu;
    auto* ctx = gpu->ctx.Get();
    auto* o = g->output;
    int capX = g->x - g->margin, capY = g->y - g->margin;

    CB cb{};
    cb.k = (float)g->k;
    cb.radius = g->look.radius; cb.bezel = std::max(1.0f, g->look.bezel);
    cb.bend = g->look.bend; cb.disp = g->look.dispersion;
    cb.rim = g->look.rim; cb.scale = g->look.scale;
    cb.opacity = g->opacity.load(); cb.bendMax = g_bendMax;
    cb.tint[0] = g->look.tintR; cb.tint[1] = g->look.tintG; cb.tint[2] = g->look.tintB; cb.tint[3] = g->look.tintA;
    cb.pointer[0] = g->lightX; cb.pointer[1] = g->lightY; cb.pointer[2] = g->lightOn; cb.pointer[3] = g->look.spot;
    cb.extra[0] = g->look.rimSpot;
    cb.extra[1] = g->look.faceLight;
    cb.extra[2] = std::max(0.0f, g->look.reach);

    ID3D11ShaderResourceView* none = nullptr;
    ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    ctx->IASetInputLayout(nullptr);
    ctx->VSSetShader(gpu->vs.Get(), nullptr, 0);
    ctx->PSSetConstantBuffers(0, 1, gpu->cb.GetAddressOf());
    ctx->PSSetSamplers(0, 1, gpu->smp.GetAddressOf());

    D3D11_VIEWPORT vp{ 0, 0, (float)g->blurW, (float)g->blurH, 0, 1 };
    // 1. Across, from the screen (smaller by k).
    cb.srcSize[0] = (float)o->deskW; cb.srcSize[1] = (float)o->deskH;
    cb.srcOrg[0] = (float)(capX - o->rect.left); cb.srcOrg[1] = (float)(capY - o->rect.top);
    cb.dir[0] = 1; cb.dir[1] = 0;
    cb.sigma = g->look.sigma;
    ctx->UpdateSubresource(gpu->cb.Get(), 0, nullptr, &cb, 0, 0);
    ctx->PSSetShaderResources(0, 1, &none);
    ctx->OMSetRenderTargets(1, g->blurAView.GetAddressOf(), nullptr);
    ctx->RSSetViewports(1, &vp);
    ctx->PSSetShader(gpu->blurH.Get(), nullptr, 0);
    ctx->PSSetShaderResources(0, 1, o->deskView.GetAddressOf());
    ctx->Draw(3, 0);

    // 2. Down, in the small picture.
    cb.srcSize[0] = (float)g->blurW; cb.srcSize[1] = (float)g->blurH;
    cb.dir[0] = 0; cb.dir[1] = 1;
    cb.sigma = g->look.sigma / g->k;
    ctx->UpdateSubresource(gpu->cb.Get(), 0, nullptr, &cb, 0, 0);
    ctx->PSSetShaderResources(0, 1, &none);
    ctx->OMSetRenderTargets(1, g->blurBView.GetAddressOf(), nullptr);
    ctx->PSSetShader(gpu->blurV.Get(), nullptr, 0);
    ctx->PSSetShaderResources(0, 1, g->blurASrv.GetAddressOf());
    ctx->Draw(3, 0);

    // 3. The glass.
    cb.size[0] = (float)g->w; cb.size[1] = (float)g->h;
    cb.glassOff[0] = (float)g->margin; cb.glassOff[1] = (float)g->margin;
    ctx->UpdateSubresource(gpu->cb.Get(), 0, nullptr, &cb, 0, 0);
    ctx->PSSetShaderResources(0, 1, &none);
    D3D11_VIEWPORT fvp{ 0, 0, (float)g->w, (float)g->h, 0, 1 };
    ctx->OMSetRenderTargets(1, g->swapView.GetAddressOf(), nullptr);
    ctx->RSSetViewports(1, &fvp);
    ctx->PSSetShader(gpu->final_.Get(), nullptr, 0);
    ctx->PSSetShaderResources(0, 1, g->blurBSrv.GetAddressOf());
    ctx->Draw(3, 0);
    ctx->PSSetShaderResources(0, 1, &none);
    ctx->OMSetRenderTargets(0, nullptr, nullptr);

    if (g->saveWanted.exchange(false)) SaveBmp(g);

    // How light it is behind, a few times a second (read a round later, so it never waits for the card).
    ULONGLONG now = GetTickCount64();
    if (g->lightCopy && !g->lightPending && now - g->lightAt > 300)
    {
        ctx->GenerateMips(g->blurBSrv.Get());
        // Only what's right behind the glass, not the margin round it (that's often more than the bar itself:
        // a white window just above a bar made it "light" and its text dark, on a glass that looked dark).
        // From a smaller size of the picture where that part is at most 64 x 64.
        UINT lvl = 0;
        UINT l0 = (UINT)(g->margin / g->k), t0 = l0;
        UINT r0 = (UINT)((g->margin + g->w) / g->k), b0 = (UINT)((g->margin + g->h) / g->k);
        while (lvl + 1 < g->mips && (((r0 - l0) >> lvl) > 64 || ((b0 - t0) >> lvl) > 64)) lvl++;
        UINT mw = std::max(1u, g->blurW >> lvl), mh = std::max(1u, g->blurH >> lvl);
        D3D11_BOX box{};
        box.left = std::min(l0 >> lvl, mw - 1); box.top = std::min(t0 >> lvl, mh - 1);
        box.right = std::min(std::max(box.left + 1, r0 >> lvl), std::min(mw, box.left + 64));
        box.bottom = std::min(std::max(box.top + 1, b0 >> lvl), std::min(mh, box.top + 64));
        box.front = 0; box.back = 1;
        g->lightW = box.right - box.left; g->lightH = box.bottom - box.top;
        ctx->CopySubresourceRegion(g->lightCopy.Get(), 0, 0, 0, 0, g->blurB.Get(), lvl, &box);
        g->lightPending = true;
        g->lightAt = now;
    }
    g->drawnOpacity = cb.opacity;
    g_renders++;
}

static void ReadLight(Glass* g)
{
    if (!g->lightPending || !g->lightCopy) return;
    D3D11_MAPPED_SUBRESOURCE m{};
    HRESULT hr = g->gpu->ctx->Map(g->lightCopy.Get(), 0, D3D11_MAP_READ, D3D11_MAP_FLAG_DO_NOT_WAIT, &m);
    if (hr == DXGI_ERROR_WAS_STILL_DRAWING || FAILED(hr)) return;
    // The average of the part copied (B, G, R, A per pixel).
    double sum = 0;
    for (UINT y = 0; y < g->lightH; y++)
    {
        const BYTE* row = (const BYTE*)m.pData + (size_t)y * m.RowPitch;
        for (UINT x = 0; x < g->lightW; x++) sum += row[x * 4 + 2] * 3 + row[x * 4 + 1] * 6 + row[x * 4];
    }
    float light = (float)(sum / ((double)g->lightW * g->lightH) / 10.0 / 255.0);
    g->gpu->ctx->Unmap(g->lightCopy.Get(), 0);
    g->light = light;
    g->lightPending = false;
}

/// Is it right under its window (only its window's other glasses between)?
static bool RightUnder(Glass* g)
{
    HWND h = GetWindow(g->owner, GW_HWNDNEXT);
    while (h)
    {
        if (h == g->hwnd) return true;
        bool sibling = false;
        for (auto* other : g_glasses)
            if (other != g && other->hwnd == h && other->owner == g->owner) { sibling = true; break; }
        if (!sibling) return false;
        h = GetWindow(h, GW_HWNDNEXT);
    }
    return false;
}

static bool Overlaps(const RECT& a, const RECT& b)
{
    return a.left < b.right && a.right > b.left && a.top < b.bottom && a.bottom > b.top;
}

/// A change that's only the glasses themselves showing a new picture: Windows counts that as the screen
/// changing there, though they're left out of its copy. Drawing again for it, they'd draw at every screen frame
/// forever. (Something really changing hidden right under a glass is caught a round later, once it's quiet.)
static bool OnlyGlass(const RECT& c)
{
    RECT u{};
    for (auto* g : g_glasses)
    {
        if (g->x == INT_MIN || g_round - g->presentedRound > 2) continue;
        RECT r{ g->x, g->y, g->x + g->w, g->y + g->h };
        if (Overlaps(r, c)) UnionRect(&u, &u, &r);
    }
    return c.left >= u.left && c.top >= u.top && c.right <= u.right && c.bottom <= u.bottom && !IsRectEmpty(&u);
}

static bool Touches(const std::vector<RECT>& changed, const RECT& r)
{
    for (auto& c : changed)
        if (Overlaps(c, r) && !OnlyGlass(c)) return true;
    return false;
}

/// The light follows the mouse smoothly (and fades in and out). True while it's still moving.
static bool EaseLight(Glass* g)
{
    LARGE_INTEGER now, freq;
    QueryPerformanceCounter(&now);
    QueryPerformanceFrequency(&freq);
    double dt = g->lightTime.QuadPart ? (double)(now.QuadPart - g->lightTime.QuadPart) / freq.QuadPart : 0;
    g->lightTime = now;
    dt = std::min(dt, 0.1);
    float onTarget = g->pointerIn ? 1.0f : 0.0f;
    float tx = g->pointerX, ty = g->pointerY;
    float before = g->lightOn, bx = g->lightX, by = g->lightY;
    g->lightOn += (onTarget - g->lightOn) * (float)(1 - std::exp(-dt * 10));
    if (std::fabs(onTarget - g->lightOn) < 0.002f) g->lightOn = onTarget;
    if (before < 0.01f && onTarget > 0) { g->lightX = tx; g->lightY = ty; }   // it appears where the mouse is
    else if (onTarget > 0)
    {
        float k = (float)(1 - std::exp(-dt * 18));
        g->lightX += (tx - g->lightX) * k;
        g->lightY += (ty - g->lightY) * k;
        if (std::fabs(tx - g->lightX) < 0.3f && std::fabs(ty - g->lightY) < 0.3f) { g->lightX = tx; g->lightY = ty; }
    }
    return g->lightOn != before || g->lightX != bx || g->lightY != by;
}

// ---- Sliding windows (a taskbar coming in from the screen's edge or going off it) ---------------------------
//
// Wibn used to move the bar on its own thread and this thread followed it, reading where it was after each screen
// frame: now in the same frame, now one behind. The glass (which is what's seen of the bar) shook as it slid. So
// while a window slides, this thread moves it, in the same round as its glass, which goes exactly where it was
// told to (not where the window is said to be yet).

struct Slide
{
    HWND owner;
    int x0, y0, x1, y1;
    double ms;
    LARGE_INTEGER start;
    int x, y;            // where it is this round
};
static std::vector<Slide> g_slides;   // (g_lock)
static std::vector<Slide> g_slidNow;  // this round's (this thread only)
static int g_quickVBlanks = 0;        // the screen frame's wait came back at once, this many rounds in a row

/// Every sliding window a step further (once a round, right after a screen frame).
static void StepSlides()
{
    g_slidNow.clear();
    {
        std::lock_guard<std::mutex> l(g_lock);
        if (g_slides.empty()) return;
        LARGE_INTEGER t, freq;
        QueryPerformanceCounter(&t);
        QueryPerformanceFrequency(&freq);
        for (size_t i = 0; i < g_slides.size();)
        {
            auto& s = g_slides[i];
            double p = std::min(1.0, (t.QuadPart - s.start.QuadPart) * 1000.0 / freq.QuadPart / s.ms);
            double e = 1 - std::pow(1 - p, 3);   // fast, then slowing down
            s.x = (int)std::lround(s.x0 + (s.x1 - s.x0) * e);
            s.y = (int)std::lround(s.y0 + (s.y1 - s.y0) * e);
            g_slidNow.push_back(s);
            if (p >= 1) g_slides.erase(g_slides.begin() + i); else i++;
        }
    }
    // Moved now, waiting for Wibn's thread to take it: left for it to do when it got to it (it's busy as the bar
    // comes up), the bar's icons moved late and unevenly over the glass, and shook. Now they wait together.
    //
    // But not by waiting on Wibn's thread: a plain SetWindowPos on its windows waits until that thread has moved
    // them, one bar after the other, and that thread is busy as the bars come up (their icons, the widgets, Start).
    // With the taskbar, the clock's bar and the extra bars sliding together this thread lost every other frame and
    // every glass stuttered (measured: 4 bars, 7 ms a round on average, up to 23). So the moves are only asked for
    // (async, all at once), and the round waits for them at most 3 ms: nearly always they're there by then, and
    // when Wibn's thread is busy longer the glass goes on smoothly instead of stopping with it.
    if (g_slidNow.empty()) return;
    for (auto& s : g_slidNow)
        SetWindowPos(s.owner, nullptr, s.x, s.y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
    LARGE_INTEGER t0, t, freq;
    QueryPerformanceCounter(&t0);
    QueryPerformanceFrequency(&freq);
    for (;;)
    {
        bool all = true;
        for (auto& s : g_slidNow)
        {
            RECT r{};
            if (IsWindow(s.owner) && GetWindowRect(s.owner, &r) && (r.left != s.x || r.top != s.y)) { all = false; break; }
        }
        if (all) break;
        QueryPerformanceCounter(&t);
        if ((t.QuadPart - t0.QuadPart) * 1000.0 / freq.QuadPart >= 3.0) break;
        Sleep(0);
    }
}

/// One round for one glass: where its window is now, and a new picture if anything changed.
static void Step(Glass* g, bool paused)
{
    if (!IsWindow(g->owner)) { if (g->shown) { ShowWindow(g->hwnd, SW_HIDE); g->shown = false; } return; }
    ULONGLONG now = GetTickCount64();
    // A new size (the bar's piece grew or shrank: an app opened, the clock got wider). Its card things are made
    // again for it, but it stays up and is drawn again right away from the picture it has: made from scratch
    // instead, the bar showed its plain color until the screen changed again (the glass "went and came back").
    bool resized = false;
    if (g->resizeWanted.exchange(false))
    {
        int nw = g->newW.load(), nh = g->newH.load();
        g->offX = g->newOffX.load(); g->offY = g->newOffY.load();
        if (nw != g->w || nh != g->h)
        {
            g->w = nw; g->h = nh;
            g->look.radius = std::min(g->askedRadius, std::min(nw, nh) / 2.0f);
            if (g->ready && g->gpu)
            {
                bool was = g->drawnOnce;
                if (!SetUp(g, g->gpu)) { g->state = -1; return; }
                g->drawnOnce = was;
                g->forceDraw = was;
            }
        }
        resized = true;
    }
    if (now - g->cloakCheckedAt > 250)
    {
        int cloaked = 0;
        g->ownerCloaked = SUCCEEDED(DwmGetWindowAttribute(g->owner, DWMWA_CLOAKED, &cloaked, sizeof(cloaked))) && cloaked != 0;
        g->cloakCheckedAt = now;
    }
    float opacity = g->opacity.load();
    bool visible = IsWindowVisible(g->owner) && !IsIconic(g->owner) && !g->ownerCloaked && opacity > 0.001f;
    if (!visible)
    {
        if (g->shown) { ShowWindow(g->hwnd, SW_HIDE); g->shown = false; }
        // Back later: a new picture first, never the one of what was behind it before it went.
        g->drawnOnce = false;
        g->waitingSince = 0;
        return;
    }
    RECT wr{};
    if (!GetWindowRect(g->owner, &wr)) return;
    for (auto& s : g_slidNow)
        if (s.owner == g->owner) { wr.left = s.x; wr.top = s.y; break; }   // where it's being moved to this round
    int x = wr.left + g->offX, y = wr.top + g->offY;
    bool moved = x != g->x || y != g->y || resized;

    // On which screen (and card) it is now.
    Output* o = OutputAt(x + g->w / 2, y + g->h / 2);
    if (!o || o->unsupported || !o->gpu) { g->state = -1; return; }
    if (o->gpu->lost)   // its card was reset: set up on the new one at the next look at the screens
    {
        if (g->shown) { ShowWindow(g->hwnd, SW_HIDE); g->shown = false; }
        if (g->gpu == o->gpu) FreeGlass(g);
        g->drawnOnce = false;
        g_outputsAt = 0;
        return;
    }
    if (o->gpu != g->gpu || !g->ready)
    {
        if (!SetUp(g, o->gpu)) { g->state = -1; return; }
    }
    g->output = o;
    StartDuplication(o);
    // No picture of the screen to draw from (or, for a first picture, only an old one): wait for one. A glass
    // that never gets one (the screen can't be copied: too many apps copying it, access denied) gives up after a
    // while, so Wibn draws it the other way instead of the bar staying see-through.
    if (!o->desk || (!g->drawnOnce && !o->fresh))
    {
        if (g->waitingSince == 0) g->waitingSince = now;
        // Also when it was drawn before and came back (after hiding, a card reset): it used to wait for ever then,
        // with the bar see-through the whole time. Sooner then, as the card did work: the screen can't be copied now.
        else if (now - g->waitingSince > (g->state == 0 ? 8000u : 3000u)) { Note(L"no picture of the screen"); g->state = -1; }
        return;
    }
    g->waitingSince = 0;

    RECT cap{ x - g->margin, y - g->margin, x + g->w + g->margin, y + g->h + g->margin };
    bool lighting = EaseLight(g);
    bool want = !g->drawnOnce || moved || lighting || g->forceDraw || Touches(o->changed, cap) || std::fabs(opacity - g->drawnOpacity) > 0.002f || g->saveWanted;
    g->x = x; g->y = y;
    if (want && !paused)
    {
        Draw(g);
        HRESULT hr = g->swap->Present(0, 0);
        if (hr == DXGI_ERROR_DEVICE_REMOVED || hr == DXGI_ERROR_DEVICE_RESET)
        {
            // The card was reset (a driver update, a TDR): a new one is made for it at once, and every glass on it
            // is set up again there (they used to go back to the old way for good).
            Note(L"device removed", hr);
            o->gpu->lost = true;
            g_outputsAt = 0;
            if (g->shown) { ShowWindow(g->hwnd, SW_HIDE); g->shown = false; }
            FreeGlass(g);
            g->drawnOnce = false;
            return;
        }
        g->drawnOnce = true;
        g->forceDraw = false;
        g->presentedRound = g_round;
        g->state = 1;
    }
    ReadLight(g);
    if (!g->drawnOnce) return;

    // Right under its window, the same place on the screen.
    bool topmost = (GetWindowLongPtrW(g->owner, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0;
    bool mineTop = (GetWindowLongPtrW(g->hwnd, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0;
    bool under = topmost == mineTop && RightUnder(g);
    if (topmost != mineTop) SetWindowPos(g->hwnd, topmost ? HWND_TOPMOST : HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    if (moved || !under || !g->shown)
    {
        SetWindowPos(g->hwnd, under ? nullptr : g->owner, x, y, g->w, g->h,
                     SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_SHOWWINDOW | (under ? SWP_NOZORDER : 0));
        g->shown = true;
    }
}

static bool MakeWindow(Glass* g)
{
    HINSTANCE inst = GetModuleHandleW(nullptr);
    if (!g_class)
    {
        WNDCLASSEXW wc{ sizeof(wc) };
        wc.lpfnWndProc = GlassProc;
        wc.hInstance = inst;
        wc.lpszClassName = L"WibnGlass";
        g_class = RegisterClassExW(&wc);
        if (!g_class) return false;
    }
    // Layered + transparent: the mouse goes straight through it everywhere (its window above takes the clicks).
    HWND h = CreateWindowExW(WS_EX_NOREDIRECTIONBITMAP | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_LAYERED,
                             L"WibnGlass", L"Wibn glass", WS_POPUP, 0, 0, g->w, g->h, nullptr, nullptr, inst, nullptr);
    if (!h) return false;
    SetLayeredWindowAttributes(h, 0, 255, LWA_ALPHA);
    // Out of screen copies (its own copy of the screen mustn't hold it), Alt+Tab, Task View's peek.
    SetWindowDisplayAffinity(h, WDA_EXCLUDEFROMCAPTURE);
    BOOL yes = TRUE;
    DwmSetWindowAttribute(h, DWMWA_EXCLUDED_FROM_PEEK, &yes, sizeof(yes));
    int policy = DWMNCRP_DISABLED;
    DwmSetWindowAttribute(h, DWMWA_NCRENDERING_POLICY, &policy, sizeof(policy));
    int corner = 1;   // DWMWCP_DONOTROUND
    DwmSetWindowAttribute(h, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, &corner, sizeof(corner));
    g->hwnd = h;
    return true;
}

static DWORD WINAPI Loop(void*)
{
    SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_ABOVE_NORMAL);
    for (;;)
    {
        // New and gone glasses.
        std::vector<Glass*> fresh;
        {
            std::lock_guard<std::mutex> l(g_lock);
            fresh.swap(g_new);
        }
        for (auto* g : fresh)
        {
            if (!MakeWindow(g)) { g->state = -1; Note(L"glass window"); }
            g_glasses.push_back(g);
        }
        for (size_t i = 0; i < g_glasses.size();)
        {
            auto* g = g_glasses[i];
            if (g->dead)
            {
                FreeGlass(g);
                if (HWND h = g->hwnd.load()) DestroyWindow(h);
                delete g;
                g_glasses.erase(g_glasses.begin() + i);
            }
            else i++;
        }

        MSG msg;
        while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE)) { TranslateMessage(&msg); DispatchMessageW(&msg); }

        if (g_glasses.empty())
        {
            MsgWaitForMultipleObjects(1, &g_wake, FALSE, INFINITE, QS_ALLINPUT);
            continue;
        }

        StepSlides();

        ULONGLONG now = GetTickCount64();
        if (g_outputs.empty() || now - g_outputsAt > 3000) { LookAtOutputs(); g_outputsAt = now; }

        g_round++;
        bool paused = now < g_pauseUntil.load();
        if (!paused && g_resumeFull.exchange(false))
            for (auto* o : g_outputs) o->full = true;

        // Which screens have a glass showing on them: their new frame (if any). A screen whose glasses are all
        // hidden (the bar away over a full-screen game) isn't copied at all, and lets go of its copy: copying it
        // at the screen's frame rate the whole game long cost the card time for nothing.
        Output* pacer = nullptr;
        bool anyShowing = false;
        for (auto* o : g_outputs) o->changed.clear();
        auto showing = [](Glass* g)
        {
            return g->state >= 0 && IsWindow(g->owner) && IsWindowVisible(g->owner) && !IsIconic(g->owner)
                   && !g->ownerCloaked && g->opacity.load() > 0.001f;
        };
        for (auto* g : g_glasses)
            if (showing(g)) { anyShowing = true; break; }
        if (!paused)
        {
            for (auto* o : g_outputs)
            {
                bool used = false;
                for (auto* g : g_glasses)
                    if (g->x != INT_MIN && g->output == o && showing(g)) { used = true; break; }
                if (!used)
                {
                    // Not placed yet: the screen a glass's window is on.
                    for (auto* g : g_glasses)
                    {
                        RECT wr{};
                        if (g->x == INT_MIN && showing(g) && GetWindowRect(g->owner, &wr) &&
                            OutputAt(wr.left + g->offX + g->w / 2, wr.top + g->offY + g->h / 2) == o) { used = true; break; }
                    }
                }
                if (!used || !o->seen)
                {
                    if (o->dup) { o->dup.Reset(); o->fresh = false; }   // a new copy (a whole first frame) when one shows again
                    continue;
                }
                TakeFrame(o);
                if (!pacer && o->dup) pacer = o;
            }
        }

        for (auto* g : g_glasses)
        {
            if (g->state < 0 || !g->hwnd) continue;
            Step(g, paused);
        }

        // Wait for the next screen frame (or a new glass), so it keeps up with the screen without spinning.
        bool waited = false;
        if (pacer && pacer->out)
        {
            // WaitForVBlank blocks the thread; messages wait a frame, that's fine. Some setups (remote desktop,
            // a sleeping screen) answer at once, every time: then a short wait instead, so it never spins. Once
            // now and then is normal (the round took nearly a whole frame and the next one came right away):
            // taken as "it didn't wait", 16 ms more were waited, two frames lost at 144 Hz, and a sliding bar
            // stuttered.
            LARGE_INTEGER t0, t1, freq;
            QueryPerformanceCounter(&t0);
            waited = SUCCEEDED(pacer->out->WaitForVBlank());
            QueryPerformanceCounter(&t1);
            QueryPerformanceFrequency(&freq);
            double waitMs = (t1.QuadPart - t0.QuadPart) * 1000.0 / freq.QuadPart;
            if (waited && waitMs < 1) { if (++g_quickVBlanks >= 3) waited = false; }
            else g_quickVBlanks = 0;
        }
        // Nothing showing: only a look now and then whether one shows again (or a new glass wakes it at once).
        if (!waited) MsgWaitForMultipleObjects(1, &g_wake, FALSE, anyShowing ? 16 : 100, QS_ALLINPUT);
    }
}

static bool EnsureThread()
{
    if (g_thread) return true;
    // The same bend curve as the shader's, its largest value (at the very edge).
    {
        double u = 1, inner = 1 - u * u * u * u;
        double slope = inner <= 1e-6 ? 1000 : 2 * u * u * u / std::pow(inner, 0.75);
        double hit = std::atan(slope), broken = std::asin(std::sin(hit) / 1.5);
        g_bendMax = (float)std::max(1e-6, std::tan(hit - broken));
    }
    g_wake = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    g_thread = CreateThread(nullptr, 0, Loop, nullptr, 0, nullptr);
    return g_thread != nullptr;
}

// ---- What Wibn calls ------------------------------------------------------------------------------------------

extern "C"
{
    /// Can it work here at all (a card with a screen that can be copied)? Cheap after the first call.
    __declspec(dllexport) int wg_available()
    {
        static int answer = -1;
        if (answer >= 0) return answer;
        answer = 0;
        ComPtr<IDXGIFactory1> f;
        if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&f)))) return answer;
        ComPtr<IDXGIAdapter1> a;
        for (UINT i = 0; f->EnumAdapters1(i, &a) != DXGI_ERROR_NOT_FOUND; i++, a.Reset())
        {
            ComPtr<IDXGIOutput> o;
            if (a->EnumOutputs(0, &o) != DXGI_ERROR_NOT_FOUND) { answer = 1; break; }
        }
        return answer;
    }

    /// A glass for the window owner: w × h pixels, its corner (offX, offY) pixels from the window's corner.
    __declspec(dllexport) void* wg_create(HWND owner, int offX, int offY, int w, int h, const WgLook* look)
    {
        if (!owner || w < 2 || h < 2 || !look || !EnsureThread()) return nullptr;
        auto* g = new Glass();
        g->owner = owner; g->offX = offX; g->offY = offY; g->w = w; g->h = h; g->look = *look;
        g->askedRadius = g->look.radius;
        g->look.radius = std::min(g->look.radius, std::min(w, h) / 2.0f);
        {
            std::lock_guard<std::mutex> l(g_lock);
            g_new.push_back(g);
        }
        SetEvent(g_wake);
        return g;
    }

    /// A new size and place in its window, without making it again (it stays on the screen meanwhile).
    __declspec(dllexport) void wg_resize(void* p, int offX, int offY, int w, int h)
    {
        if (!p || w < 2 || h < 2) return;
        auto* g = (Glass*)p;
        g->newOffX = offX; g->newOffY = offY; g->newW = w; g->newH = h;
        g->resizeWanted = true;
        SetEvent(g_wake);
    }

    __declspec(dllexport) void wg_destroy(void* p)
    {
        if (!p) return;
        ((Glass*)p)->dead = true;
        SetEvent(g_wake);
    }

    __declspec(dllexport) void wg_set_opacity(void* p, float opacity)
    {
        if (!p) return;
        ((Glass*)p)->opacity = opacity < 0 ? 0 : opacity > 1 ? 1 : opacity;
        // Also called when its window shows again: a look at once (with nothing showing it only looks every
        // 100 ms), so the glass is there as the bar starts sliding in.
        SetEvent(g_wake);
    }

    /// The mouse is on the glass at (x, y) pixels (inside), or left it: the light follows it.
    __declspec(dllexport) void wg_set_pointer(void* p, float x, float y, int inside)
    {
        if (!p) return;
        auto* g = (Glass*)p;
        g->pointerX = x; g->pointerY = y; g->pointerIn = inside != 0;
    }

    /// 0 starting, 1 on, -1 it can't (draw it the other way).
    __declspec(dllexport) int wg_state(void* p) { return p ? ((Glass*)p)->state.load() : -1; }

    /// How light it is behind (0–1), -1 not known yet.
    __declspec(dllexport) float wg_light(void* p) { return p ? ((Glass*)p)->light.load() : -1; }

    __declspec(dllexport) HWND wg_hwnd(void* p) { return p ? ((Glass*)p)->hwnd.load() : nullptr; }

    /// The window owner slides from (x0, y0) to (x1, y1) (screen pixels) in ms, moved by the glass's thread with its
    /// glass. ms <= 0: it stops sliding where it is.
    __declspec(dllexport) void wg_slide(HWND owner, int x0, int y0, int x1, int y1, int ms)
    {
        if (!owner) return;
        {
            std::lock_guard<std::mutex> l(g_lock);
            g_slides.erase(std::remove_if(g_slides.begin(), g_slides.end(), [&](const Slide& s) { return s.owner == owner; }), g_slides.end());
            if (ms > 0)
            {
                Slide s{ owner, x0, y0, x1, y1, (double)ms };
                QueryPerformanceCounter(&s.start);
                s.x = x0; s.y = y0;
                g_slides.push_back(s);
            }
        }
        if (g_wake) SetEvent(g_wake);
    }

    /// For ms, no new pictures (a screenshot is being taken with the glass in it).
    __declspec(dllexport) void wg_pause(int ms)
    {
        g_pauseUntil = GetTickCount64() + (ULONGLONG)std::max(0, ms);
        g_resumeFull = true;
    }

    /// Screen frames taken and glass pictures drawn since it started (to see what it costs).
    __declspec(dllexport) void wg_stats(long* frames, long* renders)
    {
        if (frames) *frames = g_frames.load();
        if (renders) *renders = g_renders.load();
    }

    /// Tests: everything that changed on the screen since the last call.
    __declspec(dllexport) void wg_changed(RECT* r)
    {
        if (!r) return;
        std::lock_guard<std::mutex> l(g_testLock);
        *r = g_lastChanged;
        g_lastChanged = {};
    }

    /// The last thing that went wrong (for Wibn's log).
    __declspec(dllexport) int wg_last_error(wchar_t* buffer, int size)
    {
        std::lock_guard<std::mutex> l(g_lock);
        if (!buffer || size <= 0) return 0;
        wcsncpy_s(buffer, size, g_error, _TRUNCATE);
        return (int)wcslen(buffer);
    }

    /// Tests: the next picture of this glass into a .bmp file.
    __declspec(dllexport) void wg_save(void* p, const wchar_t* path)
    {
        if (!p || !path) return;
        auto* g = (Glass*)p;
        {
            std::lock_guard<std::mutex> l(g_testLock);
            g->savePath = path;
        }
        g->saveWanted = true;
    }
}
