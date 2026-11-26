#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <mferror.h>
#include <mmdeviceapi.h>
#include <audioclient.h>
#include <ks.h>
#include <ksmedia.h>
#include <wrl/client.h>
#include <algorithm>
#include <cmath>
#include <cstring>
#include <limits>
#include <new>

using Microsoft::WRL::ComPtr;
#define EXPORT extern "C" __declspec(dllexport)

namespace {
constexpr DWORD videoStream = static_cast<DWORD>(MF_SOURCE_READER_FIRST_VIDEO_STREAM);
constexpr DWORD allStreams = static_cast<DWORD>(MF_SOURCE_READER_ALL_STREAMS);

struct Apartment {
    HRESULT result = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    ~Apartment() { if (SUCCEEDED(result)) CoUninitialize(); }
    HRESULT status() const { return result == RPC_E_CHANGED_MODE ? S_OK : result; }
};

struct MediaFoundation {
    HRESULT result = MFStartup(MF_VERSION, MFSTARTUP_NOSOCKET);
    ~MediaFoundation() { if (SUCCEEDED(result)) MFShutdown(); }
};

struct CameraDevices {
    IMFActivate** devices{};
    UINT32 count{};
    ~CameraDevices() {
        for (UINT32 i = 0; i < count; ++i) devices[i]->Release();
        CoTaskMemFree(devices);
    }
    HRESULT enumerate() {
        ComPtr<IMFAttributes> attributes;
        auto hr = MFCreateAttributes(&attributes, 1);
        if (SUCCEEDED(hr)) hr = attributes->SetGUID(MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE, MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID);
        if (SUCCEEDED(hr)) hr = MFEnumDeviceSources(attributes.Get(), &devices, &count);
        return hr;
    }
};

bool isCamplay(LPCWSTR name) {
    if (!name) return false;
    if (wcscmp(name, L"Camplay Virtual Camera") == 0) return true;
    if (wcsncmp(name, L"Camplay ", 8) != 0 || !name[8]) return false;
    for (auto p = name + 8; *p; ++p) if (*p < L'0' || *p > L'9') return false;
    return true;
}

class Camera {
    Apartment apartment_;
    MediaFoundation mf_;
    ComPtr<IMFMediaSource> source_;
    ComPtr<IMFSourceReader> reader_;
    UINT32 width_{};
    UINT32 height_{};
    LONG stride_{};
public:
    ~Camera() { reader_.Reset(); if (source_) source_->Shutdown(); }
    HRESULT open(LPCWSTR wanted, int* width, int* height) {
        auto hr = apartment_.status();
        if (FAILED(hr)) return hr;
        if (FAILED(mf_.result)) return mf_.result;
        CameraDevices list;
        hr = list.enumerate();
        if (FAILED(hr)) return hr;
        for (UINT32 i = 0; i < list.count; ++i) {
            wchar_t* id{};
            if (FAILED(list.devices[i]->GetAllocatedString(MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK, &id, nullptr))) continue;
            const bool match = wcscmp(id, wanted) == 0;
            CoTaskMemFree(id);
            if (match) {
                hr = list.devices[i]->ActivateObject(IID_PPV_ARGS(&source_));
                if (FAILED(hr)) return hr;
                break;
            }
        }
        if (!source_) return HRESULT_FROM_WIN32(ERROR_NOT_FOUND);
        ComPtr<IMFAttributes> attributes;
        hr = MFCreateAttributes(&attributes, 1);
        if (SUCCEEDED(hr)) hr = attributes->SetUINT32(MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING, TRUE);
        if (SUCCEEDED(hr)) hr = MFCreateSourceReaderFromMediaSource(source_.Get(), attributes.Get(), &reader_);
        if (FAILED(hr)) return hr;
        hr = reader_->SetStreamSelection(allStreams, FALSE);
        if (SUCCEEDED(hr)) hr = reader_->SetStreamSelection(videoStream, TRUE);
        if (FAILED(hr)) return hr;

        // Try the closest native size/rate first, then the camera's initial size.
        ComPtr<IMFMediaType> best;
        double bestScore = std::numeric_limits<double>::infinity();
        for (DWORD index = 0;; ++index) {
            ComPtr<IMFMediaType> type;
            if (FAILED(reader_->GetNativeMediaType(videoStream, index, &type))) break;
            UINT32 w{}, h{}, num{}, den{};
            if (FAILED(MFGetAttributeSize(type.Get(), MF_MT_FRAME_SIZE, &w, &h)) || !w || !h || w > 3840 || h > 2160) continue;
            MFGetAttributeRatio(type.Get(), MF_MT_FRAME_RATE, &num, &den);
            const double fps = den ? static_cast<double>(num) / den : 30.0;
            const double score = std::abs(std::log(w / 1280.0)) + std::abs(std::log(h / 720.0)) + std::abs(fps - 30.0) / 30.0;
            if (score < bestScore) { best = type; bestScore = score; }
        }
        ComPtr<IMFMediaType> initial;
        reader_->GetCurrentMediaType(videoStream, &initial);
        hr = best ? configure(best.Get()) : E_FAIL;
        if (FAILED(hr) && initial) hr = configure(initial.Get());
        if (FAILED(hr)) return hr;
        *width = static_cast<int>(width_);
        *height = static_cast<int>(height_);
        return S_OK;
    }

    HRESULT read(BYTE* output, int capacity) {
        if (capacity < static_cast<int>(width_ * height_ * 4)) return E_INVALIDARG;
        DWORD flags{};
        ComPtr<IMFSample> sample;
        auto hr = reader_->ReadSample(videoStream, 0, nullptr, &flags, nullptr, &sample);
        if (FAILED(hr)) return hr;
        if (flags & (MF_SOURCE_READERF_ERROR | MF_SOURCE_READERF_ENDOFSTREAM | MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED)) return MF_E_VIDEO_RECORDING_DEVICE_INVALIDATED;
        if (!sample) return S_FALSE;
        ComPtr<IMFMediaBuffer> buffer;
        hr = sample->ConvertToContiguousBuffer(&buffer);
        if (FAILED(hr)) return hr;
        ComPtr<IMF2DBuffer> plane;
        BYTE* source{};
        LONG stride{};
        if (SUCCEEDED(buffer.As(&plane)) && SUCCEEDED(plane->Lock2D(&source, &stride))) {
            hr = copy(source, stride, output);
            plane->Unlock2D();
            return hr;
        }
        DWORD length{};
        hr = buffer->Lock(&source, nullptr, &length);
        if (FAILED(hr)) return hr;
        if (static_cast<ULONGLONG>(std::abs(stride_)) * height_ > length) hr = E_FAIL;
        else {
            if (stride_ < 0) source += static_cast<size_t>(-stride_) * (height_ - 1);
            hr = copy(source, stride_, output);
        }
        buffer->Unlock();
        return hr;
    }
private:
    HRESULT configure(IMFMediaType* native) {
        auto hr = reader_->SetCurrentMediaType(videoStream, nullptr, native);
        UINT32 w{}, h{}, num{}, den{};
        if (SUCCEEDED(hr)) hr = MFGetAttributeSize(native, MF_MT_FRAME_SIZE, &w, &h);
        if (FAILED(hr) || !w || !h || w > 3840 || h > 2160) return E_FAIL;
        ComPtr<IMFMediaType> rgb;
        hr = MFCreateMediaType(&rgb);
        if (SUCCEEDED(hr)) hr = rgb->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
        if (SUCCEEDED(hr)) hr = rgb->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_RGB32);
        if (SUCCEEDED(hr)) hr = MFSetAttributeSize(rgb.Get(), MF_MT_FRAME_SIZE, w, h);
        if (SUCCEEDED(hr) && SUCCEEDED(MFGetAttributeRatio(native, MF_MT_FRAME_RATE, &num, &den)))
            hr = MFSetAttributeRatio(rgb.Get(), MF_MT_FRAME_RATE, num, den);
        if (SUCCEEDED(hr)) hr = reader_->SetCurrentMediaType(videoStream, nullptr, rgb.Get());
        if (FAILED(hr)) return hr;
        ComPtr<IMFMediaType> actual;
        hr = reader_->GetCurrentMediaType(videoStream, &actual);
        if (SUCCEEDED(hr)) hr = MFGetAttributeSize(actual.Get(), MF_MT_FRAME_SIZE, &width_, &height_);
        if (FAILED(hr) || width_ != w || height_ != h) return E_FAIL;
        UINT32 stride{};
        if (SUCCEEDED(actual->GetUINT32(MF_MT_DEFAULT_STRIDE, &stride))) stride_ = static_cast<LONG>(stride);
        else if (FAILED(MFGetStrideForBitmapInfoHeader(MFVideoFormat_RGB32.Data1, w, &stride_))) return E_FAIL;
        return S_OK;
    }
    HRESULT copy(const BYTE* source, LONG stride, BYTE* output) const {
        const auto bytes = width_ * 4;
        if (static_cast<UINT32>(std::abs(stride)) < bytes) return E_FAIL;
        for (UINT32 y = 0; y < height_; ++y) {
            std::memcpy(output + y * bytes, source, bytes);
            source += stride;
        }
        return S_OK;
    }
};

class Mic {
    Apartment apartment_;
    ComPtr<IAudioClient> client_;
    ComPtr<IAudioCaptureClient> capture_;
    WAVEFORMATEX* format_{};
    bool float_{};
public:
    ~Mic() { if (client_) client_->Stop(); CoTaskMemFree(format_); }
    HRESULT open(LPCWSTR wanted) {
        auto hr = apartment_.status();
        if (FAILED(hr)) return hr;
        ComPtr<IMMDeviceEnumerator> enumerator;
        hr = CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&enumerator));
        if (FAILED(hr)) return hr;
        ComPtr<IMMDevice> device;
        hr = *wanted ? enumerator->GetDevice(wanted, &device) : enumerator->GetDefaultAudioEndpoint(eCapture, eConsole, &device);
        if (SUCCEEDED(hr)) hr = device->Activate(__uuidof(IAudioClient), CLSCTX_INPROC_SERVER, nullptr, reinterpret_cast<void**>(client_.GetAddressOf()));
        if (SUCCEEDED(hr)) hr = client_->GetMixFormat(&format_);
        if (FAILED(hr)) return hr;
        bool pcm = format_->wFormatTag == WAVE_FORMAT_PCM;
        float_ = format_->wFormatTag == WAVE_FORMAT_IEEE_FLOAT;
        if (format_->wFormatTag == WAVE_FORMAT_EXTENSIBLE && format_->cbSize >= 22) {
            const auto* extended = reinterpret_cast<WAVEFORMATEXTENSIBLE*>(format_);
            const GUID floatSubtype = {3, 0, 0x10, {0x80, 0, 0, 0xaa, 0, 0x38, 0x9b, 0x71}};
            const GUID pcmSubtype = {1, 0, 0x10, {0x80, 0, 0, 0xaa, 0, 0x38, 0x9b, 0x71}};
            float_ = extended->SubFormat == floatSubtype;
            pcm = extended->SubFormat == pcmSubtype;
        }
        const auto bits = format_->wBitsPerSample;
        if (!(float_ && bits == 32) && !(pcm && (bits == 16 || bits == 24 || bits == 32))) return AUDCLNT_E_UNSUPPORTED_FORMAT;
        hr = client_->Initialize(AUDCLNT_SHAREMODE_SHARED, 0, 1000000, 0, format_, nullptr);
        if (SUCCEEDED(hr)) hr = client_->GetService(IID_PPV_ARGS(&capture_));
        if (SUCCEEDED(hr)) hr = client_->Start();
        return hr;
    }
    HRESULT read(float* db) {
        UINT32 frames{};
        auto hr = capture_->GetNextPacketSize(&frames);
        double sum = 0;
        unsigned count = 0;
        while (SUCCEEDED(hr) && frames) {
            BYTE* bytes{};
            DWORD flags{};
            hr = capture_->GetBuffer(&bytes, &frames, &flags, nullptr, nullptr);
            if (FAILED(hr)) return hr;
            if (!(flags & AUDCLNT_BUFFERFLAGS_SILENT) && bytes) {
                for (UINT32 i = 0; i < frames; ++i) {
                    const BYTE* frame = bytes + i * format_->nBlockAlign;
                    double peak = 0;
                    for (unsigned ch = 0; ch < format_->nChannels; ++ch) {
                        const auto v = readSample(frame + ch * (format_->wBitsPerSample / 8));
                        if (std::isfinite(v)) peak = (std::max)(peak, std::abs(v));
                    }
                    sum += peak * peak;
                }
            }
            count += frames;
            hr = capture_->ReleaseBuffer(frames);
            if (SUCCEEDED(hr)) hr = capture_->GetNextPacketSize(&frames);
        }
        if (FAILED(hr)) return hr;
        if (!count) return S_FALSE;
        *db = static_cast<float>((std::min)(0.0, 10.0 * std::log10((std::max)(sum / count, 1e-9))));
        return S_OK;
    }
private:
    double readSample(const BYTE* p) const {
        if (float_) { float v; std::memcpy(&v, p, sizeof(v)); return v; }
        if (format_->wBitsPerSample == 16) { INT16 v; std::memcpy(&v, p, sizeof(v)); return v / 32768.0; }
        if (format_->wBitsPerSample == 32) { INT32 v; std::memcpy(&v, p, sizeof(v)); return v / 2147483648.0; }
        const int v = p[0] | (p[1] << 8) | (p[2] << 16);
        return (v - ((v & 0x800000) ? 0x1000000 : 0)) / 8388608.0;
    }
};
}

using DeviceCallback = void(*)(LPCWSTR id, LPCWSTR name);

EXPORT HRESULT ListCameras(DeviceCallback callback) {
    if (!callback) return E_POINTER;
    Apartment apartment;
    if (FAILED(apartment.status())) return apartment.status();
    MediaFoundation mf;
    if (FAILED(mf.result)) return mf.result;
    CameraDevices list;
    const auto hr = list.enumerate();
    if (FAILED(hr)) return hr;
    for (UINT32 i = 0; i < list.count; ++i) {
        wchar_t* id{};
        wchar_t* name{};
        if (SUCCEEDED(list.devices[i]->GetAllocatedString(MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME, &name, nullptr)) &&
            !isCamplay(name) && SUCCEEDED(list.devices[i]->GetAllocatedString(MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK, &id, nullptr)))
            callback(id, name);
        CoTaskMemFree(id);
        CoTaskMemFree(name);
    }
    return S_OK;
}

EXPORT HRESULT ListMics(DeviceCallback callback) {
    if (!callback) return E_POINTER;
    Apartment apartment;
    if (FAILED(apartment.status())) return apartment.status();
    ComPtr<IMMDeviceEnumerator> enumerator;
    auto hr = CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&enumerator));
    ComPtr<IMMDeviceCollection> devices;
    if (SUCCEEDED(hr)) hr = enumerator->EnumAudioEndpoints(eCapture, DEVICE_STATE_ACTIVE, &devices);
    UINT count{};
    if (SUCCEEDED(hr)) hr = devices->GetCount(&count);
    if (FAILED(hr)) return hr;
    constexpr PROPERTYKEY nameKey = {{0xa45c254e, 0xdf1c, 0x4efd, {0x80, 0x20, 0x67, 0xd1, 0x46, 0xa8, 0x50, 0xe0}}, 14};
    for (UINT i = 0; i < count; ++i) {
        ComPtr<IMMDevice> device;
        ComPtr<IPropertyStore> properties;
        wchar_t* id{};
        PROPVARIANT name{};
        if (SUCCEEDED(devices->Item(i, &device)) && SUCCEEDED(device->GetId(&id)) &&
            SUCCEEDED(device->OpenPropertyStore(STGM_READ, &properties)) && SUCCEEDED(properties->GetValue(nameKey, &name)) && name.vt == VT_LPWSTR)
            callback(id, name.pwszVal);
        PropVariantClear(&name);
        CoTaskMemFree(id);
    }
    return S_OK;
}

EXPORT HRESULT OpenCamera(LPCWSTR id, Camera** camera, int* width, int* height) {
    auto instance = new (std::nothrow) Camera;
    *camera = nullptr;
    if (!instance) return E_OUTOFMEMORY;
    const auto hr = instance->open(id, width, height);
    if (SUCCEEDED(hr)) *camera = instance;
    else delete instance;
    return hr;
}

EXPORT HRESULT ReadCamera(Camera* camera, BYTE* output, int capacity) { return camera->read(output, capacity); }
EXPORT void CloseCamera(Camera* camera) { delete camera; }

EXPORT HRESULT OpenMic(LPCWSTR id, Mic** mic) {
    auto instance = new (std::nothrow) Mic;
    *mic = nullptr;
    if (!instance) return E_OUTOFMEMORY;
    const auto hr = instance->open(id);
    if (SUCCEEDED(hr)) *mic = instance;
    else delete instance;
    return hr;
}

EXPORT HRESULT ReadMic(Mic* mic, float* db) { return mic->read(db); }
EXPORT void CloseMic(Mic* mic) { delete mic; }
