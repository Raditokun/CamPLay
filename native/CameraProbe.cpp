#include <dshow.h>
#include <wrl/client.h>
#include <cstdio>
#include <cstring>
#include <memory>
#include "FrameProtocol.h"

using Microsoft::WRL::ComPtr;
using namespace camplay;

namespace {
constexpr GUID sampleGrabber = {0xc1f400a0, 0x3f08, 0x11d3, {0x9f,0x0b,0x00,0x60,0x08,0x03,0x9e,0x37}};
constexpr GUID nullRenderer = {0xc1f400a4, 0x3f08, 0x11d3, {0x9f,0x0b,0x00,0x60,0x08,0x03,0x9e,0x37}};
struct __declspec(uuid("6B652FFF-11FE-4fce-92AD-0266B5D7C78F")) ISampleGrabber : IUnknown {
    virtual HRESULT STDMETHODCALLTYPE SetOneShot(BOOL) = 0;
    virtual HRESULT STDMETHODCALLTYPE SetMediaType(const AM_MEDIA_TYPE*) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetConnectedMediaType(AM_MEDIA_TYPE*) = 0;
    virtual HRESULT STDMETHODCALLTYPE SetBufferSamples(BOOL) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetCurrentBuffer(long*, long*) = 0;
};

HRESULT findRegistered(IBaseFilter** out) {
    ComPtr<ICreateDevEnum> system;
    auto hr = CoCreateInstance(CLSID_SystemDeviceEnum, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&system));
    if (FAILED(hr)) return hr;
    ComPtr<IEnumMoniker> devices;
    hr = system->CreateClassEnumerator(CLSID_VideoInputDeviceCategory, &devices, 0);
    if (hr != S_OK) return VFW_E_NOT_FOUND;
    ComPtr<IMoniker> moniker;
    while (devices->Next(1, moniker.ReleaseAndGetAddressOf(), nullptr) == S_OK) {
        ComPtr<IPropertyBag> bag;
        if (FAILED(moniker->BindToStorage(nullptr, nullptr, IID_PPV_ARGS(&bag)))) continue;
        VARIANT value{};
        const bool found = SUCCEEDED(bag->Read(L"FriendlyName", &value, nullptr)) && value.vt == VT_BSTR && wcscmp(value.bstrVal, cameraName) == 0;
        VariantClear(&value);
        if (found) return moniker->BindToObject(nullptr, nullptr, IID_IBaseFilter, reinterpret_cast<void**>(out));
    }
    return VFW_E_NOT_FOUND;
}

HRESULT firstPin(IBaseFilter* filter, PIN_DIRECTION wanted, IPin** out) {
    ComPtr<IEnumPins> pins;
    auto hr = filter->EnumPins(&pins);
    if (FAILED(hr)) return hr;
    ComPtr<IPin> pin;
    while (pins->Next(1, pin.ReleaseAndGetAddressOf(), nullptr) == S_OK) {
        PIN_DIRECTION direction;
        if (SUCCEEDED(pin->QueryDirection(&direction)) && direction == wanted) return pin.CopyTo(out);
    }
    return VFW_E_NOT_FOUND;
}

HRESULT connect(IGraphBuilder* graph, IBaseFilter* from, IBaseFilter* to) {
    ComPtr<IPin> output, input;
    auto hr = firstPin(from, PINDIR_OUTPUT, &output);
    if (SUCCEEDED(hr)) hr = firstPin(to, PINDIR_INPUT, &input);
    return SUCCEEDED(hr) ? graph->ConnectDirect(output.Get(), input.Get(), nullptr) : hr;
}

class TestWriter {
    HANDLE mapping_ = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, sizeof(Frame), mapName);
    HANDLE lock_ = CreateMutexW(nullptr, FALSE, lockName);
    Frame* frame_ = mapping_ ? static_cast<Frame*>(MapViewOfFile(mapping_, FILE_MAP_WRITE, 0, 0, sizeof(Frame))) : nullptr;
public:
    ~TestWriter() {
        if (frame_) UnmapViewOfFile(frame_);
        if (mapping_) CloseHandle(mapping_);
        if (lock_) CloseHandle(lock_);
    }
    bool write(BYTE top, BYTE bottom) {
        if (!frame_ || !lock_) return false;
        const auto wait = WaitForSingleObject(lock_, 1000);
        if (wait != WAIT_OBJECT_0 && wait != WAIT_ABANDONED) return false;
        std::memset(frame_->pixels, top, frameBytes / 2);
        std::memset(frame_->pixels + frameBytes / 2, bottom, frameBytes / 2);
        frame_->signature = magic;
        frame_->tick = GetTickCount64();
        ReleaseMutex(lock_);
        return true;
    }
};

bool expect(ISampleGrabber* grabber, BYTE top, BYTE bottom) {
    auto pixels = std::make_unique<long[]>(frameBytes / sizeof(long));
    for (int attempt = 0; attempt < 90; ++attempt) {
        long size = frameBytes;
        if (grabber->GetCurrentBuffer(&size, pixels.get()) == S_OK && size == frameBytes) {
            auto bytes = reinterpret_cast<const BYTE*>(pixels.get());
            if (bytes[0] == bottom && bytes[frameBytes - 4] == top) return true;
        }
        Sleep(20);
    }
    return false;
}

HRESULT test(IBaseFilter* filter, bool external) {
    ComPtr<IGraphBuilder> graph;
    ComPtr<IBaseFilter> grabberFilter, renderer;
    ComPtr<ISampleGrabber> grabber;
    ComPtr<IMediaControl> control;
    auto hr = CoCreateInstance(CLSID_FilterGraph, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&graph));
    if (SUCCEEDED(hr)) hr = CoCreateInstance(sampleGrabber, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&grabberFilter));
    if (SUCCEEDED(hr)) hr = CoCreateInstance(nullRenderer, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&renderer));
    if (SUCCEEDED(hr)) hr = grabberFilter.As(&grabber);
    if (SUCCEEDED(hr)) hr = graph.As(&control);
    if (SUCCEEDED(hr)) hr = graph->AddFilter(filter, cameraName);
    if (SUCCEEDED(hr)) hr = graph->AddFilter(grabberFilter.Get(), L"Frame validator");
    if (SUCCEEDED(hr)) hr = graph->AddFilter(renderer.Get(), L"Null renderer");
    if (SUCCEEDED(hr)) hr = connect(graph.Get(), filter, grabberFilter.Get());
    if (SUCCEEDED(hr)) hr = connect(graph.Get(), grabberFilter.Get(), renderer.Get());
    if (SUCCEEDED(hr)) hr = grabber->SetBufferSamples(TRUE);
    if (SUCCEEDED(hr)) hr = control->Run();
    if (FAILED(hr)) return hr;
    if (external) {
        // The packaged app's diagnostic mode supplies BGR values 25 and 195.
        if (!expect(grabber.Get(), 25, 195)) hr = E_FAIL;
        if (SUCCEEDED(hr) && !expect(grabber.Get(), 80, 235)) hr = E_ABORT;
    } else {
        TestWriter writer;
        if (!writer.write(30, 180) || !expect(grabber.Get(), 30, 180)) hr = E_FAIL;
        else if (!writer.write(90, 240) || !expect(grabber.Get(), 90, 240)) hr = E_ABORT;
        else if (!expect(grabber.Get(), 0, 0)) hr = E_UNEXPECTED;
    }
    control->Stop();
    return hr;
}
}

int wmain(int argc, wchar_t** argv) {
    const auto com = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    if (FAILED(com)) return 1;
    ComPtr<IBaseFilter> filter;
    HMODULE dll{};
    HRESULT hr;
    const bool external = argc > 1 && wcscmp(argv[1], L"--external") == 0;
    const int dllIndex = external ? 2 : 1;
    if (argc > dllIndex && wcscmp(argv[dllIndex], L"--registered") != 0) {
        dll = LoadLibraryW(argv[dllIndex]);
        using GetFactory = HRESULT (WINAPI*)(REFCLSID, REFIID, void**);
        GetFactory get{};
        if (dll) {
            const auto address = GetProcAddress(dll, "DllGetClassObject");
            static_assert(sizeof(get) == sizeof(address));
            std::memcpy(&get, &address, sizeof(get));
        }
        ComPtr<IClassFactory> factory;
        hr = get ? get(cameraId, IID_PPV_ARGS(&factory)) : E_FAIL;
        if (SUCCEEDED(hr)) hr = factory->CreateInstance(nullptr, IID_PPV_ARGS(&filter));
    } else hr = findRegistered(&filter);
    if (SUCCEEDED(hr)) {
        puts("Camera acquired; testing a live DirectShow capture graph.");
        hr = test(filter.Get(), external);
    }
    if (SUCCEEDED(hr)) puts("PASS: RGB32 format, image orientation, and live frame changes.");
    else printf("Camera probe failed: 0x%08lX\n", static_cast<unsigned long>(hr));
    filter.Reset();
    if (dll) FreeLibrary(dll);
    CoUninitialize();
    return FAILED(hr) ? 1 : 0;
}
