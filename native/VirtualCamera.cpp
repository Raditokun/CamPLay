#include <dshow.h>
#include <ks.h>
#include <ksproxy.h>
#include <ksmedia.h>
#include <wrl/client.h>
#include <algorithm>
#include <atomic>
#include <chrono>
#include <cstring>
#include <mutex>
#include <new>
#include <thread>
#include <type_traits>
#include "FrameProtocol.h"

using Microsoft::WRL::ComPtr;
using namespace camplay;
using namespace std::chrono_literals;

namespace {
HMODULE module;
std::atomic<long> objects{};

HRESULT videoType(AM_MEDIA_TYPE* type) {
    if (!type) return E_POINTER;
    *type = {};
    auto info = static_cast<VIDEOINFOHEADER*>(CoTaskMemAlloc(sizeof(VIDEOINFOHEADER)));
    if (!info) return E_OUTOFMEMORY;
    *info = {};
    info->AvgTimePerFrame = interval;
    info->dwBitRate = frameBytes * 8 * 30;
    info->bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    info->bmiHeader.biWidth = width;
    info->bmiHeader.biHeight = height;
    info->bmiHeader.biPlanes = 1;
    info->bmiHeader.biBitCount = 32;
    info->bmiHeader.biCompression = BI_RGB;
    info->bmiHeader.biSizeImage = frameBytes;
    type->majortype = MEDIATYPE_Video;
    type->subtype = MEDIASUBTYPE_RGB32;
    type->formattype = FORMAT_VideoInfo;
    type->bFixedSizeSamples = TRUE;
    type->lSampleSize = frameBytes;
    type->cbFormat = sizeof(*info);
    type->pbFormat = reinterpret_cast<BYTE*>(info);
    return S_OK;
}

bool supports(const AM_MEDIA_TYPE* type) {
    if (!type || type->majortype != MEDIATYPE_Video || type->subtype != MEDIASUBTYPE_RGB32 ||
        type->formattype != FORMAT_VideoInfo || type->cbFormat < sizeof(VIDEOINFOHEADER) || !type->pbFormat) return false;
    const auto& info = *reinterpret_cast<const VIDEOINFOHEADER*>(type->pbFormat);
    return info.bmiHeader.biWidth == width && info.bmiHeader.biHeight == height &&
        info.bmiHeader.biBitCount == 32 && info.bmiHeader.biCompression == BI_RGB &&
        (info.AvgTimePerFrame == interval || info.AvgTimePerFrame == 0);
}

void freeType(AM_MEDIA_TYPE& type) {
    CoTaskMemFree(type.pbFormat);
    if (type.pUnk) type.pUnk->Release();
    type = {};
}

HRESULT allocType(AM_MEDIA_TYPE** type) {
    if (!type) return E_POINTER;
    *type = static_cast<AM_MEDIA_TYPE*>(CoTaskMemAlloc(sizeof(AM_MEDIA_TYPE)));
    if (!*type) return E_OUTOFMEMORY;
    const auto hr = videoType(*type);
    if (FAILED(hr)) { CoTaskMemFree(*type); *type = nullptr; }
    return hr;
}

// Both DirectShow enumerators contain exactly one entry.
template<class Interface, class Entry>
class SingleEnum final : public Interface {
public:
    SingleEnum(IPin* pin, bool consumed = false) : pin_(pin), consumed_(consumed) { ++objects; }
    ~SingleEnum() { --objects; }
    STDMETHODIMP QueryInterface(REFIID id, void** out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (id != IID_IUnknown && id != __uuidof(Interface)) return E_NOINTERFACE;
        *out = static_cast<Interface*>(this);
        AddRef();
        return S_OK;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return ++refs_; }
    STDMETHODIMP_(ULONG) Release() override { const auto n = --refs_; if (!n) delete this; return n; }
    STDMETHODIMP Next(ULONG count, Entry** entries, ULONG* fetched) override {
        if (fetched) *fetched = 0;
        if (!entries || (!fetched && count != 1)) return E_POINTER;
        if (!count) return S_OK;
        *entries = nullptr;
        if (consumed_) return S_FALSE;
        if constexpr (std::is_same_v<Entry, IPin>) {
            *entries = pin_.Get();
            (*entries)->AddRef();
        } else {
            const auto hr = allocType(entries);
            if (FAILED(hr)) return hr;
        }
        consumed_ = true;
        if (fetched) *fetched = 1;
        return count == 1 ? S_OK : S_FALSE;
    }
    STDMETHODIMP Skip(ULONG count) override {
        if (!count) return S_OK;
        const auto within = !consumed_ && count == 1;
        consumed_ = true;
        return within ? S_OK : S_FALSE;
    }
    STDMETHODIMP Reset() override { consumed_ = false; return S_OK; }
    STDMETHODIMP Clone(Interface** out) override {
        if (!out) return E_POINTER;
        *out = new (std::nothrow) SingleEnum(pin_.Get(), consumed_);
        return *out ? S_OK : E_OUTOFMEMORY;
    }
private:
    std::atomic<ULONG> refs_{1};
    ComPtr<IPin> pin_;
    bool consumed_;
};

class FrameReader {
public:
    explicit FrameReader(REFGUID id) : names_(id) {}
    ~FrameReader() {
        if (frame_) UnmapViewOfFile(frame_);
        if (mapping_) CloseHandle(mapping_);
        if (lock_) CloseHandle(lock_);
    }
    bool copy(BYTE* output) {
        if (!mapping_) mapping_ = OpenFileMappingW(FILE_MAP_READ, FALSE, names_.map);
        if (mapping_ && !frame_) frame_ = static_cast<Frame*>(MapViewOfFile(mapping_, FILE_MAP_READ, 0, 0, sizeof(Frame)));
        if (!lock_) lock_ = OpenMutexW(SYNCHRONIZE | MUTEX_MODIFY_STATE, FALSE, names_.lock);
        if (!frame_ || !lock_) return false;
        const DWORD result = WaitForSingleObject(lock_, 4);
        if (result != WAIT_OBJECT_0 && result != WAIT_ABANDONED) return false;
        const bool fresh = result == WAIT_OBJECT_0 && frame_->signature == magic && GetTickCount64() - frame_->tick < 1000;
        if (fresh) {
            for (int y = 0; y < height; ++y)
                std::memcpy(output + y * stride, frame_->pixels + (height - 1 - y) * stride, stride);
        }
        ReleaseMutex(lock_);
        return fresh;
    }
private:
    FrameNames names_;
    HANDLE mapping_{};
    HANDLE lock_{};
    Frame* frame_{};
};

class Filter;

class Pin final : public IPin, public IAMStreamConfig, public IKsPropertySet {
public:
    explicit Pin(Filter& owner) : owner_(owner) {}
    ~Pin() { freeType(type_); }
    STDMETHODIMP QueryInterface(REFIID, void**) override;
    STDMETHODIMP_(ULONG) AddRef() override;
    STDMETHODIMP_(ULONG) Release() override;
    STDMETHODIMP Connect(IPin*, const AM_MEDIA_TYPE*) override;
    STDMETHODIMP ReceiveConnection(IPin*, const AM_MEDIA_TYPE*) override { return VFW_E_INVALID_DIRECTION; }
    STDMETHODIMP Disconnect() override;
    STDMETHODIMP ConnectedTo(IPin** out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        return peer_ ? peer_.CopyTo(out) : VFW_E_NOT_CONNECTED;
    }
    STDMETHODIMP ConnectionMediaType(AM_MEDIA_TYPE* out) override {
        if (!out) return E_POINTER;
        if (!peer_) { *out = {}; return VFW_E_NOT_CONNECTED; }
        return videoType(out);
    }
    STDMETHODIMP QueryPinInfo(PIN_INFO*) override;
    STDMETHODIMP QueryDirection(PIN_DIRECTION* dir) override { if (!dir) return E_POINTER; *dir = PINDIR_OUTPUT; return S_OK; }
    STDMETHODIMP QueryId(LPWSTR* out) override {
        if (!out) return E_POINTER;
        constexpr wchar_t id[] = L"Capture";
        *out = static_cast<LPWSTR>(CoTaskMemAlloc(sizeof(id)));
        if (!*out) return E_OUTOFMEMORY;
        std::memcpy(*out, id, sizeof(id));
        return S_OK;
    }
    STDMETHODIMP QueryAccept(const AM_MEDIA_TYPE* type) override { return supports(type) ? S_OK : S_FALSE; }
    STDMETHODIMP EnumMediaTypes(IEnumMediaTypes** out) override {
        if (!out) return E_POINTER;
        *out = new (std::nothrow) SingleEnum<IEnumMediaTypes, AM_MEDIA_TYPE>(this);
        return *out ? S_OK : E_OUTOFMEMORY;
    }
    STDMETHODIMP QueryInternalConnections(IPin**, ULONG*) override { return E_NOTIMPL; }
    STDMETHODIMP EndOfStream() override { return E_UNEXPECTED; }
    STDMETHODIMP BeginFlush() override { return E_UNEXPECTED; }
    STDMETHODIMP EndFlush() override { return E_UNEXPECTED; }
    STDMETHODIMP NewSegment(REFERENCE_TIME, REFERENCE_TIME, double) override { return E_UNEXPECTED; }
    STDMETHODIMP SetFormat(AM_MEDIA_TYPE* type) override { return supports(type) ? S_OK : VFW_E_INVALIDMEDIATYPE; }
    STDMETHODIMP GetFormat(AM_MEDIA_TYPE** out) override { return allocType(out); }
    STDMETHODIMP GetNumberOfCapabilities(int* count, int* size) override {
        if (!count || !size) return E_POINTER;
        *count = 1;
        *size = sizeof(VIDEO_STREAM_CONFIG_CAPS);
        return S_OK;
    }
    STDMETHODIMP GetStreamCaps(int index, AM_MEDIA_TYPE** out, BYTE* data) override {
        if (!out || !data) return E_POINTER;
        *out = nullptr;
        if (index != 0) return S_FALSE;
        VIDEO_STREAM_CONFIG_CAPS caps{};
        caps.guid = FORMAT_VideoInfo;
        caps.InputSize = caps.MinCroppingSize = caps.MaxCroppingSize = caps.MinOutputSize = caps.MaxOutputSize = {width, height};
        caps.CropGranularityX = caps.CropGranularityY = caps.OutputGranularityX = caps.OutputGranularityY = 1;
        caps.MinFrameInterval = caps.MaxFrameInterval = interval;
        caps.MinBitsPerSecond = caps.MaxBitsPerSecond = frameBytes * 8 * 30;
        std::memcpy(data, &caps, sizeof(caps));
        return allocType(out);
    }
    STDMETHODIMP Set(REFGUID, DWORD, LPVOID, DWORD, LPVOID, DWORD) override { return E_NOTIMPL; }
    STDMETHODIMP QuerySupported(REFGUID set, DWORD id, DWORD* flags) override {
        if (set != AMPROPSETID_Pin) return E_PROP_SET_UNSUPPORTED;
        if (id != AMPROPERTY_PIN_CATEGORY) return E_PROP_ID_UNSUPPORTED;
        if (flags) *flags = KSPROPERTY_SUPPORT_GET;
        return S_OK;
    }
    STDMETHODIMP Get(REFGUID set, DWORD id, LPVOID, DWORD, LPVOID data, DWORD size, DWORD* written) override {
        const auto hr = QuerySupported(set, id, nullptr);
        if (FAILED(hr)) return hr;
        if (written) *written = sizeof(GUID);
        if (!data) return written ? S_OK : E_POINTER;
        if (size < sizeof(GUID)) return HRESULT_FROM_WIN32(ERROR_MORE_DATA);
        std::memcpy(data, &PIN_CATEGORY_CAPTURE, sizeof(GUID));
        return S_OK;
    }
    ComPtr<IPin> peer_;
    ComPtr<IMemInputPin> consumer_;
    ComPtr<IMemAllocator> allocator_;
private:
    Filter& owner_;
    AM_MEDIA_TYPE type_{};
};

class Filter final : public IBaseFilter {
public:
    explicit Filter(REFGUID id) : id_(id), pin_(*this) { ++objects; }
    ~Filter() { Stop(); --objects; }
    STDMETHODIMP QueryInterface(REFIID id, void** out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (id != IID_IUnknown && id != IID_IPersist && id != IID_IMediaFilter && id != IID_IBaseFilter) return E_NOINTERFACE;
        *out = static_cast<IBaseFilter*>(this);
        AddRef();
        return S_OK;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return ++refs_; }
    STDMETHODIMP_(ULONG) Release() override { const auto n = --refs_; if (!n) delete this; return n; }
    STDMETHODIMP GetClassID(CLSID* id) override { if (!id) return E_POINTER; *id = id_; return S_OK; }
    STDMETHODIMP Stop() override {
        std::lock_guard guard(control_);
        state_ = State_Stopped;
        stopWorker();
        return S_OK;
    }
    STDMETHODIMP Pause() override {
        std::lock_guard guard(control_);
        if (state_ == State_Running) stopWorker();
        state_ = State_Paused;
        // Capture sources have no frames to preroll while paused.
        return VFW_S_CANT_CUE;
    }
    STDMETHODIMP Run(REFERENCE_TIME start) override {
        std::lock_guard guard(control_);
        if (state_ == State_Running) return S_OK;
        if (pin_.allocator_) {
            const auto hr = pin_.allocator_->Commit();
            if (FAILED(hr)) return hr;
            try {
                auto clock = clock_;
                worker_ = std::jthread([this, start, clock](std::stop_token stop) { stream(stop, start, clock.Get()); });
            } catch (const std::system_error&) {
                pin_.allocator_->Decommit();
                return E_FAIL;
            }
        }
        state_ = State_Running;
        return S_OK;
    }
    STDMETHODIMP GetState(DWORD, FILTER_STATE* out) override {
        if (!out) return E_POINTER;
        *out = state_;
        return *out == State_Paused ? VFW_S_CANT_CUE : S_OK;
    }
    STDMETHODIMP SetSyncSource(IReferenceClock* clock) override { std::lock_guard guard(control_); clock_ = clock; return S_OK; }
    STDMETHODIMP GetSyncSource(IReferenceClock** out) override { std::lock_guard guard(control_); return clock_.CopyTo(out); }
    STDMETHODIMP EnumPins(IEnumPins** out) override {
        if (!out) return E_POINTER;
        *out = new (std::nothrow) SingleEnum<IEnumPins, IPin>(&pin_);
        return *out ? S_OK : E_OUTOFMEMORY;
    }
    STDMETHODIMP FindPin(LPCWSTR id, IPin** out) override {
        if (!id || !out) return E_POINTER;
        *out = nullptr;
        if (wcscmp(id, L"Capture") != 0) return VFW_E_NOT_FOUND;
        *out = &pin_;
        pin_.AddRef();
        return S_OK;
    }
    STDMETHODIMP QueryFilterInfo(FILTER_INFO* info) override {
        if (!info) return E_POINTER;
        wcscpy_s(info->achName, name_);
        info->pGraph = graph_;
        if (graph_) graph_->AddRef();
        return S_OK;
    }
    STDMETHODIMP JoinFilterGraph(IFilterGraph* graph, LPCWSTR name) override {
        graph_ = graph;
        wcsncpy_s(name_, name ? name : cameraName, _TRUNCATE);
        return S_OK;
    }
    STDMETHODIMP QueryVendorInfo(LPWSTR*) override { return E_NOTIMPL; }
    std::atomic<FILTER_STATE> state_{State_Stopped};
    std::mutex control_;
private:
    void stopWorker() {
        if (!worker_.joinable()) return;
        worker_.request_stop();
        pin_.peer_->BeginFlush();
        pin_.allocator_->Decommit();
        worker_.join();
        pin_.peer_->EndFlush();
    }
    void stream(std::stop_token stop, REFERENCE_TIME start, IReferenceClock* clock) {
        const HRESULT com = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
        FrameReader reader(id_);
        auto next = std::chrono::steady_clock::now();
        REFERENCE_TIME position = 0;
        if (clock) {
            REFERENCE_TIME now;
            if (SUCCEEDED(clock->GetTime(&now))) position = (std::max)(REFERENCE_TIME{0}, now - start);
        }
        pin_.peer_->NewSegment(0, MAXLONGLONG, 1.0);
        bool first = true;
        while (!stop.stop_requested()) {
            ComPtr<IMediaSample> sample;
            if (FAILED(pin_.allocator_->GetBuffer(&sample, nullptr, nullptr, 0))) break;
            BYTE* data{};
            if (FAILED(sample->GetPointer(&data)) || sample->GetSize() < frameBytes) break;
            if (!reader.copy(data)) std::memset(data, 0, frameBytes);
            auto end = position + interval;
            sample->SetActualDataLength(frameBytes);
            sample->SetTime(&position, &end);
            sample->SetMediaTime(nullptr, nullptr);
            sample->SetSyncPoint(TRUE);
            sample->SetDiscontinuity(first);
            sample->SetPreroll(FALSE);
            first = false;
            if (pin_.consumer_->Receive(sample.Get()) != S_OK) break;
            sample.Reset();
            next += std::chrono::nanoseconds(interval * 100);
            position = end;
            // Skip missed slots rather than bursting after a slow consumer.
            const auto late = std::chrono::steady_clock::now() - next;
            if (late > 0ns) {
                const auto missed = late / std::chrono::nanoseconds(interval * 100) + 1;
                next += missed * std::chrono::nanoseconds(interval * 100);
                position += missed * interval;
            }
            std::this_thread::sleep_until(next);
        }
        if (SUCCEEDED(com)) CoUninitialize();
    }
    std::atomic<ULONG> refs_{1};
    const GUID id_;
    Pin pin_;
    ComPtr<IReferenceClock> clock_;
    IFilterGraph* graph_{}; // Graph owns the filter.
    wchar_t name_[128] = L"Camplay Virtual Camera";
    std::jthread worker_;
};

STDMETHODIMP_(ULONG) Pin::AddRef() { return owner_.AddRef(); }
STDMETHODIMP_(ULONG) Pin::Release() { return owner_.Release(); }

STDMETHODIMP Pin::QueryInterface(REFIID id, void** out) {
    if (!out) return E_POINTER;
    *out = nullptr;
    if (id == IID_IUnknown || id == IID_IPin) *out = static_cast<IPin*>(this);
    else if (id == IID_IAMStreamConfig) *out = static_cast<IAMStreamConfig*>(this);
    else if (id == __uuidof(IKsPropertySet)) *out = static_cast<IKsPropertySet*>(this);
    else return E_NOINTERFACE;
    AddRef();
    return S_OK;
}

STDMETHODIMP Pin::QueryPinInfo(PIN_INFO* info) {
    if (!info) return E_POINTER;
    owner_.AddRef();
    info->pFilter = &owner_;
    info->dir = PINDIR_OUTPUT;
    wcscpy_s(info->achName, L"Capture");
    return S_OK;
}

STDMETHODIMP Pin::Connect(IPin* peer, const AM_MEDIA_TYPE* requested) {
    if (!peer) return E_POINTER;
    std::lock_guard guard(owner_.control_);
    if (owner_.state_ != State_Stopped) return VFW_E_NOT_STOPPED;
    if (peer_) return VFW_E_ALREADY_CONNECTED;
    PIN_DIRECTION direction;
    auto hr = peer->QueryDirection(&direction);
    if (FAILED(hr)) return hr;
    if (direction != PINDIR_INPUT) return VFW_E_INVALID_DIRECTION;
    // A GUID_NULL major/subtype/formattype is a partial media type from ConnectDirect.
    if (requested && requested->formattype != GUID_NULL && !supports(requested)) return VFW_E_TYPE_NOT_ACCEPTED;
    if (requested && ((requested->majortype != GUID_NULL && requested->majortype != MEDIATYPE_Video) ||
        (requested->subtype != GUID_NULL && requested->subtype != MEDIASUBTYPE_RGB32))) return VFW_E_TYPE_NOT_ACCEPTED;
    ComPtr<IMemInputPin> consumer;
    hr = peer->QueryInterface(IID_PPV_ARGS(&consumer));
    if (FAILED(hr)) return hr;
    hr = videoType(&type_);
    if (FAILED(hr)) return hr;
    hr = peer->ReceiveConnection(this, &type_);
    if (FAILED(hr)) { freeType(type_); return hr; }
    ComPtr<IMemAllocator> allocator;
    if (FAILED(consumer->GetAllocator(&allocator)) || !allocator) {
        hr = CoCreateInstance(CLSID_MemoryAllocator, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&allocator));
    }
    if (SUCCEEDED(hr)) {
        ALLOCATOR_PROPERTIES wanted{};
        consumer->GetAllocatorRequirements(&wanted);
        wanted.cbAlign = (std::max)(wanted.cbAlign, 1L);
        wanted.cBuffers = (std::max)(wanted.cBuffers, 3L);
        wanted.cbBuffer = (std::max)(wanted.cbBuffer, static_cast<long>(frameBytes));
        ALLOCATOR_PROPERTIES actual{};
        hr = allocator->SetProperties(&wanted, &actual);
        if (SUCCEEDED(hr) && actual.cbBuffer < frameBytes) hr = E_FAIL;
        if (SUCCEEDED(hr)) hr = consumer->NotifyAllocator(allocator.Get(), FALSE);
    }
    if (FAILED(hr)) {
        peer->Disconnect();
        freeType(type_);
        return hr;
    }
    peer_ = peer;
    consumer_ = consumer;
    allocator_ = allocator;
    return S_OK;
}

STDMETHODIMP Pin::Disconnect() {
    std::lock_guard guard(owner_.control_);
    if (owner_.state_ != State_Stopped) return VFW_E_NOT_STOPPED;
    if (!peer_) return S_FALSE;
    peer_.Reset();
    consumer_.Reset();
    allocator_.Reset();
    freeType(type_);
    return S_OK;
}

class Factory final : public IClassFactory {
public:
    explicit Factory(REFGUID id) : id_(id) { ++objects; }
    ~Factory() { --objects; }
    STDMETHODIMP QueryInterface(REFIID id, void** out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (id != IID_IUnknown && id != IID_IClassFactory) return E_NOINTERFACE;
        *out = static_cast<IClassFactory*>(this);
        AddRef();
        return S_OK;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return ++refs_; }
    STDMETHODIMP_(ULONG) Release() override { const auto n = --refs_; if (!n) delete this; return n; }
    STDMETHODIMP CreateInstance(IUnknown* outer, REFIID id, void** out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (outer) return CLASS_E_NOAGGREGATION;
        auto filter = new (std::nothrow) Filter(id_);
        if (!filter) return E_OUTOFMEMORY;
        const auto hr = filter->QueryInterface(id, out);
        filter->Release();
        return hr;
    }
    STDMETHODIMP LockServer(BOOL lock) override { if (lock) ++objects; else --objects; return S_OK; }
private:
    std::atomic<ULONG> refs_{1};
    const GUID id_;
};

HRESULT registerCategory(REFGUID id, LPCWSTR name) {
    ComPtr<IFilterMapper2> mapper;
    const auto hr = CoCreateInstance(CLSID_FilterMapper2, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&mapper));
    if (FAILED(hr)) return hr;
    if (!name) return mapper->UnregisterFilter(&CLSID_VideoInputDeviceCategory, nullptr, id);
    const REGPINTYPES types{&MEDIATYPE_Video, &MEDIASUBTYPE_RGB32};
    const REGFILTERPINS2 pins{REG_PINFLAG_B_OUTPUT, 1, 1, &types, 0, nullptr, &PIN_CATEGORY_CAPTURE};
    REGFILTER2 filter{};
    filter.dwVersion = 2;
    filter.dwMerit = MERIT_DO_NOT_USE;
    filter.cPins2 = 1;
    filter.rgPins2 = &pins;
    return mapper->RegisterFilter(id, name, nullptr, &CLSID_VideoInputDeviceCategory, nullptr, &filter);
}

HRESULT setText(const wchar_t* key, const wchar_t* name, const wchar_t* value) {
    return HRESULT_FROM_WIN32(RegSetKeyValueW(HKEY_CLASSES_ROOT, key, name, REG_SZ, value,
        static_cast<DWORD>((wcslen(value) + 1) * sizeof(wchar_t))));
}

void classKeys(REFGUID id, wchar_t (&key)[80], wchar_t (&server)[100]) {
    wchar_t guid[39]{};
    StringFromGUID2(id, guid, ARRAYSIZE(guid));
    swprintf_s(key, L"CLSID\\%s", guid);
    swprintf_s(server, L"%s\\InprocServer32", key);
}
}

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) module = instance;
    return TRUE;
}

STDAPI DllCanUnloadNow() { return objects == 0 ? S_OK : S_FALSE; }

STDAPI DllGetClassObject(REFCLSID clsid, REFIID id, void** out) {
    if (!out) return E_POINTER;
    *out = nullptr;
    if (!isOutputId(clsid)) return CLASS_E_CLASSNOTAVAILABLE;
    auto factory = new (std::nothrow) Factory(clsid);
    if (!factory) return E_OUTOFMEMORY;
    const auto hr = factory->QueryInterface(id, out);
    factory->Release();
    return hr;
}

STDAPI CamplayRegisterOutput(const GUID* id, LPCWSTR name) {
    if (!id || !isOutputId(*id) || !name || !*name || wcslen(name) >= 128) return E_INVALIDARG;
    wchar_t path[32768];
    const auto length = GetModuleFileNameW(module, path, ARRAYSIZE(path));
    if (!length || length >= ARRAYSIZE(path)) return HRESULT_FROM_WIN32(GetLastError());
    wchar_t classKey[80], serverKey[100];
    classKeys(*id, classKey, serverKey);
    const auto previous = RegGetValueW(HKEY_CLASSES_ROOT, serverKey, nullptr, RRF_RT_REG_SZ, nullptr, nullptr, nullptr);
    auto hr = setText(classKey, nullptr, name);
    if (SUCCEEDED(hr)) hr = setText(serverKey, L"ThreadingModel", L"Both");
    if (SUCCEEDED(hr)) {
        const auto com = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
        hr = (SUCCEEDED(com) || com == RPC_E_CHANGED_MODE) ? registerCategory(*id, name) : com;
        if (SUCCEEDED(com)) CoUninitialize();
    }
    if (SUCCEEDED(hr)) hr = setText(serverKey, nullptr, path);
    if (FAILED(hr) && previous != ERROR_SUCCESS) RegDeleteTreeW(HKEY_CLASSES_ROOT, classKey);
    return hr;
}

STDAPI CamplayUnregisterOutput(const GUID* id) {
    if (!id || !isOutputId(*id)) return E_INVALIDARG;
    const auto com = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    if (FAILED(com) && com != RPC_E_CHANGED_MODE) return com;
    const auto hr = registerCategory(*id, nullptr);
    if (SUCCEEDED(com)) CoUninitialize();
    if (FAILED(hr) && hr != HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND)) return hr;
    wchar_t classKey[80], serverKey[100];
    classKeys(*id, classKey, serverKey);
    const auto result = RegDeleteTreeW(HKEY_CLASSES_ROOT, classKey);
    return result == ERROR_SUCCESS || result == ERROR_FILE_NOT_FOUND ? S_OK : HRESULT_FROM_WIN32(result);
}

STDAPI DllRegisterServer() { return CamplayRegisterOutput(&cameraId, cameraName); }
STDAPI DllUnregisterServer() { return CamplayUnregisterOutput(&cameraId); }
