#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <dshow.h>
#include <olectl.h>
#include <objbase.h>
#include <ks.h>
#include <ksmedia.h>
#include <mmreg.h>
#include <amvideo.h>
#include <vfwmsgs.h>
#include <atomic>
#include <chrono>
#include <cstdint>
#include <cstring>
#include <memory>
#include <mutex>
#include <thread>
#include <vector>

// {9A7C2F10-4D3B-4A89-9E5F-0A1B2C3D4E01}
static const GUID CLSID_UnityPhoneCamera = { 0x9a7c2f10, 0x4d3b, 0x4a89, { 0x9e, 0x5f, 0x0a, 0x1b, 0x2c, 0x3d, 0x4e, 0x01 } };
// {9A7C2F10-4D3B-4A89-9E5F-0A1B2C3D4E02}
static const GUID CLSID_UnityPhoneMic = { 0x9a7c2f10, 0x4d3b, 0x4a89, { 0x9e, 0x5f, 0x0a, 0x1b, 0x2c, 0x3d, 0x4e, 0x02 } };

static constexpr uint32_t CAM_MAGIC = 0x55564331u; // UVC1
static constexpr uint32_t CAM_WIDTH = 640;
static constexpr uint32_t CAM_HEIGHT = 480;
static constexpr uint32_t CAM_STRIDE = CAM_WIDTH * 3;
static constexpr size_t CAM_BYTES = size_t(CAM_STRIDE) * CAM_HEIGHT;
static constexpr uint32_t MIC_MAGIC = 0x55564D31u; // UVM1
static constexpr uint32_t MIC_RATE = 48000;
static constexpr uint16_t MIC_CHANNELS = 1;
static constexpr uint16_t MIC_BITS = 16;
static constexpr size_t MIC_FRAME_BYTES = 960;
static constexpr size_t MIC_SLOTS = 256;

#pragma pack(push, 8)
struct CameraShmHeader
{
    uint32_t magic;
    uint32_t width;
    uint32_t height;
    uint32_t stride;
    uint32_t active;
    uint32_t padding;
    uint64_t sequence;
    int64_t timestamp_ms;
    uint8_t reserved[24];
};

struct MicShmHeader
{
    uint32_t magic;
    uint32_t sample_rate;
    uint16_t channels;
    uint16_t bits;
    uint32_t active;
    uint64_t write_seq;
    uint8_t reserved[40];
};
#pragma pack(pop)

static_assert(sizeof(CameraShmHeader) == 64, "CameraShmHeader must be 64 bytes");
static_assert(offsetof(CameraShmHeader, active) == 16, "CameraShmHeader::active must be at offset 16");
static_assert(offsetof(CameraShmHeader, sequence) == 24, "CameraShmHeader::sequence must be at offset 24");
static_assert(offsetof(CameraShmHeader, timestamp_ms) == 32, "CameraShmHeader::timestamp_ms must be at offset 32");
static_assert(sizeof(MicShmHeader) == 64, "MicShmHeader must be 64 bytes");
static_assert(offsetof(MicShmHeader, active) == 12, "MicShmHeader::active must be at offset 12");
static_assert(offsetof(MicShmHeader, write_seq) == 16, "MicShmHeader::write_seq must be at offset 16");

static HMODULE g_hModule = nullptr;
static std::atomic<long> g_dllRefCount{ 0 };

enum class CaptureKind { Camera, Microphone };

static AM_MEDIA_TYPE CreateCaptureMediaType(CaptureKind kind)
{
    AM_MEDIA_TYPE mt{};
    mt.bFixedSizeSamples = TRUE;
    mt.bTemporalCompression = FALSE;
    mt.pUnk = nullptr;
    if (kind == CaptureKind::Camera)
    {
        auto* vih = static_cast<VIDEOINFOHEADER*>(CoTaskMemAlloc(sizeof(VIDEOINFOHEADER)));
        ZeroMemory(vih, sizeof(VIDEOINFOHEADER));
        vih->AvgTimePerFrame = 333333; // ~30 fps
        vih->bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
        vih->bmiHeader.biWidth = CAM_WIDTH;
        vih->bmiHeader.biHeight = CAM_HEIGHT;
        vih->bmiHeader.biPlanes = 1;
        vih->bmiHeader.biBitCount = 24;
        vih->bmiHeader.biCompression = BI_RGB;
        vih->bmiHeader.biSizeImage = static_cast<DWORD>(CAM_BYTES);

        mt.majortype = MEDIATYPE_Video;
        mt.subtype = MEDIASUBTYPE_RGB24;
        mt.lSampleSize = static_cast<ULONG>(CAM_BYTES);
        mt.formattype = FORMAT_VideoInfo;
        mt.cbFormat = sizeof(VIDEOINFOHEADER);
        mt.pbFormat = reinterpret_cast<BYTE*>(vih);
    }
    else
    {
        auto* wfx = static_cast<WAVEFORMATEX*>(CoTaskMemAlloc(sizeof(WAVEFORMATEX)));
        ZeroMemory(wfx, sizeof(WAVEFORMATEX));
        wfx->wFormatTag = WAVE_FORMAT_PCM;
        wfx->nChannels = MIC_CHANNELS;
        wfx->nSamplesPerSec = MIC_RATE;
        wfx->wBitsPerSample = MIC_BITS;
        wfx->nBlockAlign = (MIC_CHANNELS * MIC_BITS) / 8;
        wfx->nAvgBytesPerSec = MIC_RATE * wfx->nBlockAlign;
        wfx->cbSize = 0;

        mt.majortype = MEDIATYPE_Audio;
        mt.subtype = MEDIASUBTYPE_PCM;
        mt.lSampleSize = static_cast<ULONG>(MIC_FRAME_BYTES);
        mt.formattype = FORMAT_WaveFormatEx;
        mt.cbFormat = sizeof(WAVEFORMATEX);
        mt.pbFormat = reinterpret_cast<BYTE*>(wfx);
    }
    return mt;
}

static void FreeMediaTypeFields(AM_MEDIA_TYPE& mt)
{
    if (mt.cbFormat != 0 && mt.pbFormat != nullptr)
    {
        CoTaskMemFree(mt.pbFormat);
        mt.cbFormat = 0;
        mt.pbFormat = nullptr;
    }
    if (mt.pUnk != nullptr)
    {
        mt.pUnk->Release();
        mt.pUnk = nullptr;
    }
}

static HRESULT CopyMediaType(AM_MEDIA_TYPE& dst, const AM_MEDIA_TYPE& src)
{
    dst = src;
    if (src.cbFormat > 0 && src.pbFormat != nullptr)
    {
        dst.pbFormat = static_cast<BYTE*>(CoTaskMemAlloc(src.cbFormat));
        if (!dst.pbFormat) return E_OUTOFMEMORY;
        std::memcpy(dst.pbFormat, src.pbFormat, src.cbFormat);
    }
    if (dst.pUnk) dst.pUnk->AddRef();
    return S_OK;
}

class UnityCaptureFilter;

class UnityEnumMediaTypes final : public IEnumMediaTypes
{
    std::atomic<ULONG> m_ref{ 1 };
    CaptureKind m_kind;
    ULONG m_pos = 0;

public:
    explicit UnityEnumMediaTypes(CaptureKind kind, ULONG pos = 0) : m_kind(kind), m_pos(pos)
    {
        g_dllRefCount.fetch_add(1, std::memory_order_relaxed);
    }
    ~UnityEnumMediaTypes() { g_dllRefCount.fetch_sub(1, std::memory_order_relaxed); }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IEnumMediaTypes) { *ppv = static_cast<IEnumMediaTypes*>(this); AddRef(); return S_OK; }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return m_ref.fetch_add(1, std::memory_order_relaxed) + 1; }
    ULONG STDMETHODCALLTYPE Release() override
    {
        auto r = m_ref.fetch_sub(1, std::memory_order_acq_rel) - 1;
        if (r == 0) delete this;
        return r;
    }

    HRESULT STDMETHODCALLTYPE Next(ULONG cMediaTypes, AM_MEDIA_TYPE** ppMediaTypes, ULONG* pcFetched) override
    {
        if (!ppMediaTypes) return E_POINTER;
        ULONG fetched = 0;
        if (cMediaTypes > 0 && m_pos == 0)
        {
            auto* mt = static_cast<AM_MEDIA_TYPE*>(CoTaskMemAlloc(sizeof(AM_MEDIA_TYPE)));
            if (!mt) return E_OUTOFMEMORY;
            *mt = CreateCaptureMediaType(m_kind);
            ppMediaTypes[0] = mt;
            m_pos = 1;
            fetched = 1;
        }
        if (pcFetched) *pcFetched = fetched;
        return fetched == cMediaTypes ? S_OK : S_FALSE;
    }
    HRESULT STDMETHODCALLTYPE Skip(ULONG cMediaTypes) override { m_pos = (m_pos + cMediaTypes > 1) ? 1 : m_pos + cMediaTypes; return m_pos <= 1 ? S_OK : S_FALSE; }
    HRESULT STDMETHODCALLTYPE Reset() override { m_pos = 0; return S_OK; }
    HRESULT STDMETHODCALLTYPE Clone(IEnumMediaTypes** ppEnum) override
    {
        if (!ppEnum) return E_POINTER;
        *ppEnum = new UnityEnumMediaTypes(m_kind, m_pos);
        return S_OK;
    }
};

class UnityCapturePin final : public IPin, public IAMStreamConfig, public IKsPropertySet
{
    std::atomic<ULONG> m_ref{ 1 };
    UnityCaptureFilter* m_filter;
    CaptureKind m_kind;
    std::mutex m_lock;
    IPin* m_connected = nullptr;
    IMemInputPin* m_inputPin = nullptr;
    IMemAllocator* m_allocator = nullptr;
    AM_MEDIA_TYPE m_mt{};
    bool m_hasMt = false;

public:
    UnityCapturePin(UnityCaptureFilter* filter, CaptureKind kind) : m_filter(filter), m_kind(kind)
    {
        m_mt = CreateCaptureMediaType(kind);
        m_hasMt = true;
    }
    ~UnityCapturePin()
    {
        if (m_allocator) { m_allocator->Release(); m_allocator = nullptr; }
        if (m_inputPin) { m_inputPin->Release(); m_inputPin = nullptr; }
        if (m_connected) { m_connected->Release(); m_connected = nullptr; }
        if (m_hasMt) FreeMediaTypeFields(m_mt);
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IPin) { *ppv = static_cast<IPin*>(this); AddRef(); return S_OK; }
        if (riid == IID_IAMStreamConfig) { *ppv = static_cast<IAMStreamConfig*>(this); AddRef(); return S_OK; }
        if (riid == IID_IKsPropertySet) { *ppv = static_cast<IKsPropertySet*>(this); AddRef(); return S_OK; }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override;
    ULONG STDMETHODCALLTYPE Release() override;

    bool IsConnected(IMemInputPin** outPin, IMemAllocator** outAlloc)
    {
        std::lock_guard<std::mutex> guard(m_lock);
        if (!m_inputPin || !m_allocator) return false;
        *outPin = m_inputPin; (*outPin)->AddRef();
        *outAlloc = m_allocator; (*outAlloc)->AddRef();
        return true;
    }

    void CommitAllocator(bool commit)
    {
        std::lock_guard<std::mutex> guard(m_lock);
        if (!m_allocator) return;
        if (commit) m_allocator->Commit();
        else m_allocator->Decommit();
    }

    bool IsTopDown()
    {
        std::lock_guard<std::mutex> guard(m_lock);
        if (m_kind != CaptureKind::Camera || !m_hasMt || m_mt.formattype != FORMAT_VideoInfo || !m_mt.pbFormat) return false;
        auto* vih = reinterpret_cast<const VIDEOINFOHEADER*>(m_mt.pbFormat);
        return vih->bmiHeader.biHeight < 0;
    }

    HRESULT STDMETHODCALLTYPE Connect(IPin* pReceivePin, const AM_MEDIA_TYPE* pmt) override
    {
        if (!pReceivePin) return E_POINTER;
        std::lock_guard<std::mutex> guard(m_lock);
        if (m_connected) return VFW_E_ALREADY_CONNECTED;
        if (pmt && QueryAccept(pmt) != S_OK) return VFW_E_TYPE_NOT_ACCEPTED;

        AM_MEDIA_TYPE offer{};
        if (pmt)
        {
            HRESULT cpHr = CopyMediaType(offer, *pmt);
            if (FAILED(cpHr)) return cpHr;
        }
        else if (m_hasMt)
        {
            HRESULT cpHr = CopyMediaType(offer, m_mt);
            if (FAILED(cpHr)) return cpHr;
        }
        else
        {
            offer = CreateCaptureMediaType(m_kind);
        }
        HRESULT hr = pReceivePin->ReceiveConnection(this, &offer);
        if (FAILED(hr)) { FreeMediaTypeFields(offer); return hr; }

        IMemInputPin* memPin = nullptr;
        hr = pReceivePin->QueryInterface(IID_IMemInputPin, reinterpret_cast<void**>(&memPin));
        if (FAILED(hr)) { pReceivePin->Disconnect(); FreeMediaTypeFields(offer); return hr; }

        IMemAllocator* alloc = nullptr;
        hr = memPin->GetAllocator(&alloc);
        if (FAILED(hr) || !alloc)
        {
            hr = CoCreateInstance(CLSID_MemoryAllocator, nullptr, CLSCTX_INPROC_SERVER, IID_IMemAllocator, reinterpret_cast<void**>(&alloc));
            if (SUCCEEDED(hr) && alloc) memPin->NotifyAllocator(alloc, FALSE);
        }
        if (FAILED(hr) || !alloc)
        {
            memPin->Release();
            pReceivePin->Disconnect();
            FreeMediaTypeFields(offer);
            return E_FAIL;
        }

        ALLOCATOR_PROPERTIES req{}, actual{};
        req.cBuffers = m_kind == CaptureKind::Camera ? 2 : 4;
        req.cbBuffer = static_cast<long>(m_kind == CaptureKind::Camera ? CAM_BYTES : MIC_FRAME_BYTES);
        req.cbAlign = 4;
        alloc->SetProperties(&req, &actual);

        if (m_hasMt) FreeMediaTypeFields(m_mt);
        m_mt = offer;
        m_hasMt = true;
        m_connected = pReceivePin; m_connected->AddRef();
        m_inputPin = memPin;
        m_allocator = alloc;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE ReceiveConnection(IPin*, const AM_MEDIA_TYPE*) override { return E_UNEXPECTED; }
    HRESULT STDMETHODCALLTYPE Disconnect() override
    {
        std::lock_guard<std::mutex> guard(m_lock);
        if (!m_connected) return S_FALSE;
        if (m_allocator) { m_allocator->Decommit(); m_allocator->Release(); m_allocator = nullptr; }
        if (m_inputPin) { m_inputPin->Release(); m_inputPin = nullptr; }
        m_connected->Release(); m_connected = nullptr;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE ConnectedTo(IPin** pPin) override
    {
        if (!pPin) return E_POINTER;
        std::lock_guard<std::mutex> guard(m_lock);
        if (!m_connected) { *pPin = nullptr; return VFW_E_NOT_CONNECTED; }
        *pPin = m_connected; (*pPin)->AddRef();
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE ConnectionMediaType(AM_MEDIA_TYPE* pmt) override
    {
        if (!pmt) return E_POINTER;
        std::lock_guard<std::mutex> guard(m_lock);
        if (!m_connected || !m_hasMt) return VFW_E_NOT_CONNECTED;
        return CopyMediaType(*pmt, m_mt);
    }
    HRESULT STDMETHODCALLTYPE QueryPinInfo(PIN_INFO* pInfo) override;
    HRESULT STDMETHODCALLTYPE QueryDirection(PIN_DIRECTION* pPinDir) override
    {
        if (!pPinDir) return E_POINTER;
        *pPinDir = PINDIR_OUTPUT;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE QueryId(LPWSTR* Id) override
    {
        if (!Id) return E_POINTER;
        const wchar_t* name = L"Capture";
        auto bytes = (wcslen(name) + 1) * sizeof(wchar_t);
        *Id = static_cast<LPWSTR>(CoTaskMemAlloc(bytes));
        if (!*Id) return E_OUTOFMEMORY;
        std::memcpy(*Id, name, bytes);
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE QueryAccept(const AM_MEDIA_TYPE* pmt) override
    {
        if (!pmt) return E_POINTER;
        if (m_kind == CaptureKind::Camera)
        {
            if (pmt->majortype == MEDIATYPE_Video && pmt->subtype == MEDIASUBTYPE_RGB24 && pmt->formattype == FORMAT_VideoInfo && pmt->pbFormat)
            {
                auto* vih = reinterpret_cast<const VIDEOINFOHEADER*>(pmt->pbFormat);
                if (vih->bmiHeader.biWidth == CAM_WIDTH && std::abs(vih->bmiHeader.biHeight) == CAM_HEIGHT && vih->bmiHeader.biBitCount == 24)
                    return S_OK;
            }
            return S_FALSE;
        }
        if (pmt->majortype == MEDIATYPE_Audio && pmt->subtype == MEDIASUBTYPE_PCM && pmt->formattype == FORMAT_WaveFormatEx && pmt->pbFormat)
        {
            auto* wfx = reinterpret_cast<const WAVEFORMATEX*>(pmt->pbFormat);
            if (wfx->nSamplesPerSec == MIC_RATE && wfx->nChannels == MIC_CHANNELS && wfx->wBitsPerSample == MIC_BITS)
                return S_OK;
        }
        return S_FALSE;
    }
    HRESULT STDMETHODCALLTYPE EnumMediaTypes(IEnumMediaTypes** ppEnum) override
    {
        if (!ppEnum) return E_POINTER;
        *ppEnum = new UnityEnumMediaTypes(m_kind);
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE QueryInternalConnections(IPin**, ULONG*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE EndOfStream() override { return S_OK; }
    HRESULT STDMETHODCALLTYPE BeginFlush() override { return S_OK; }
    HRESULT STDMETHODCALLTYPE EndFlush() override { return S_OK; }
    HRESULT STDMETHODCALLTYPE NewSegment(REFERENCE_TIME, REFERENCE_TIME, double) override { return S_OK; }

    // IAMStreamConfig
    HRESULT STDMETHODCALLTYPE SetFormat(AM_MEDIA_TYPE* pmt) override
    {
        if (!pmt) return E_POINTER;
        if (QueryAccept(pmt) != S_OK) return VFW_E_TYPE_NOT_ACCEPTED;
        std::lock_guard<std::mutex> guard(m_lock);
        if (m_connected) return VFW_E_WRONG_STATE;
        AM_MEDIA_TYPE copy{};
        HRESULT hr = CopyMediaType(copy, *pmt);
        if (FAILED(hr)) return hr;
        if (m_hasMt) FreeMediaTypeFields(m_mt);
        m_mt = copy;
        m_hasMt = true;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetFormat(AM_MEDIA_TYPE** ppmt) override
    {
        if (!ppmt) return E_POINTER;
        std::lock_guard<std::mutex> guard(m_lock);
        auto* mt = static_cast<AM_MEDIA_TYPE*>(CoTaskMemAlloc(sizeof(AM_MEDIA_TYPE)));
        if (!mt) return E_OUTOFMEMORY;
        if (m_hasMt)
        {
            HRESULT hr = CopyMediaType(*mt, m_mt);
            if (FAILED(hr)) { CoTaskMemFree(mt); return hr; }
        }
        else
        {
            *mt = CreateCaptureMediaType(m_kind);
        }
        *ppmt = mt;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetNumberOfCapabilities(int* piCount, int* piSize) override
    {
        if (!piCount || !piSize) return E_POINTER;
        *piCount = 1;
        *piSize = m_kind == CaptureKind::Camera ? sizeof(VIDEO_STREAM_CONFIG_CAPS) : sizeof(AUDIO_STREAM_CONFIG_CAPS);
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetStreamCaps(int iIndex, AM_MEDIA_TYPE** ppmt, BYTE* pSCC) override
    {
        if (iIndex != 0) return S_FALSE;
        if (!ppmt || !pSCC) return E_POINTER;
        auto* mt = static_cast<AM_MEDIA_TYPE*>(CoTaskMemAlloc(sizeof(AM_MEDIA_TYPE)));
        if (!mt) return E_OUTOFMEMORY;
        *mt = CreateCaptureMediaType(m_kind);
        *ppmt = mt;
        if (m_kind == CaptureKind::Camera)
        {
            auto* caps = reinterpret_cast<VIDEO_STREAM_CONFIG_CAPS*>(pSCC);
            ZeroMemory(caps, sizeof(*caps));
            caps->guid = FORMAT_VideoInfo;
            caps->VideoStandard = AnalogVideo_None;
            caps->InputSize = { static_cast<LONG>(CAM_WIDTH), static_cast<LONG>(CAM_HEIGHT) };
            caps->MinCroppingSize = caps->MaxCroppingSize = caps->InputSize;
            caps->CropGranularityX = 1;
            caps->CropGranularityY = 1;
            caps->MinOutputSize = caps->MaxOutputSize = caps->InputSize;
            caps->OutputGranularityX = 1;
            caps->OutputGranularityY = 1;
            caps->MinFrameInterval = caps->MaxFrameInterval = 333333;
            caps->MinBitsPerSecond = caps->MaxBitsPerSecond = static_cast<LONG>(CAM_BYTES * 8 * 30);
        }
        else
        {
            auto* caps = reinterpret_cast<AUDIO_STREAM_CONFIG_CAPS*>(pSCC);
            ZeroMemory(caps, sizeof(*caps));
            caps->guid = FORMAT_WaveFormatEx;
            caps->MinimumChannels = caps->MaximumChannels = MIC_CHANNELS;
            caps->ChannelsGranularity = 1;
            caps->MinimumSampleFrequency = caps->MaximumSampleFrequency = MIC_RATE;
            caps->SampleFrequencyGranularity = 1;
            caps->MinimumBitsPerSample = caps->MaximumBitsPerSample = MIC_BITS;
            caps->BitsPerSampleGranularity = 1;
        }
        return S_OK;
    }

    // IKsPropertySet
    HRESULT STDMETHODCALLTYPE Set(REFGUID, DWORD, LPVOID, DWORD, LPVOID, DWORD) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE Get(REFGUID guidPropSet, DWORD dwPropID, LPVOID, DWORD, LPVOID pPropData, DWORD cbPropData, DWORD* pcbReturned) override
    {
        if (guidPropSet != AMPROPSETID_Pin || dwPropID != AMPROPERTY_PIN_CATEGORY) return E_PROP_SET_UNSUPPORTED;
        if (pcbReturned) *pcbReturned = sizeof(GUID);
        if (!pPropData || cbPropData < sizeof(GUID)) return E_POINTER;
        *reinterpret_cast<GUID*>(pPropData) = PIN_CATEGORY_CAPTURE;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE QuerySupported(REFGUID guidPropSet, DWORD dwPropID, DWORD* pTypeSupport) override
    {
        if (guidPropSet != AMPROPSETID_Pin || dwPropID != AMPROPERTY_PIN_CATEGORY) return E_PROP_SET_UNSUPPORTED;
        if (pTypeSupport) *pTypeSupport = KSPROPERTY_SUPPORT_GET;
        return S_OK;
    }
};

class UnityEnumPins final : public IEnumPins
{
    std::atomic<ULONG> m_ref{ 1 };
    IPin* m_pin;
    ULONG m_pos = 0;

public:
    UnityEnumPins(IPin* pin, ULONG pos = 0) : m_pin(pin), m_pos(pos)
    {
        m_pin->AddRef();
        g_dllRefCount.fetch_add(1, std::memory_order_relaxed);
    }
    ~UnityEnumPins()
    {
        m_pin->Release();
        g_dllRefCount.fetch_sub(1, std::memory_order_relaxed);
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IEnumPins) { *ppv = static_cast<IEnumPins*>(this); AddRef(); return S_OK; }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return m_ref.fetch_add(1, std::memory_order_relaxed) + 1; }
    ULONG STDMETHODCALLTYPE Release() override
    {
        auto r = m_ref.fetch_sub(1, std::memory_order_acq_rel) - 1;
        if (r == 0) delete this;
        return r;
    }

    HRESULT STDMETHODCALLTYPE Next(ULONG cPins, IPin** ppPins, ULONG* pcFetched) override
    {
        if (!ppPins) return E_POINTER;
        ULONG fetched = 0;
        if (cPins > 0 && m_pos == 0) { ppPins[0] = m_pin; m_pin->AddRef(); m_pos = 1; fetched = 1; }
        if (pcFetched) *pcFetched = fetched;
        return fetched == cPins ? S_OK : S_FALSE;
    }
    HRESULT STDMETHODCALLTYPE Skip(ULONG cPins) override { m_pos = (m_pos + cPins > 1) ? 1 : m_pos + cPins; return m_pos <= 1 ? S_OK : S_FALSE; }
    HRESULT STDMETHODCALLTYPE Reset() override { m_pos = 0; return S_OK; }
    HRESULT STDMETHODCALLTYPE Clone(IEnumPins** ppEnum) override
    {
        if (!ppEnum) return E_POINTER;
        *ppEnum = new UnityEnumPins(m_pin, m_pos);
        return S_OK;
    }
};

class UnityCaptureFilter final : public IBaseFilter, public IAMFilterMiscFlags, public IPersistPropertyBag
{
    std::atomic<ULONG> m_ref{ 1 };
    CaptureKind m_kind;
    UnityCapturePin m_pin;
    std::mutex m_lock;
    FILTER_STATE m_state = State_Stopped;
    IFilterGraph* m_graph = nullptr;
    IReferenceClock* m_clock = nullptr;
    std::wstring m_name;
    std::atomic<bool> m_running{ false };
    std::thread m_worker;

public:
    explicit UnityCaptureFilter(CaptureKind kind)
        : m_kind(kind),
          m_pin(this, kind),
          m_name(kind == CaptureKind::Camera ? L"Unity Phone Camera" : L"Unity Phone Microphone")
    {
        g_dllRefCount.fetch_add(1, std::memory_order_relaxed);
    }
    ~UnityCaptureFilter()
    {
        Stop();
        if (m_clock) m_clock->Release();
        g_dllRefCount.fetch_sub(1, std::memory_order_relaxed);
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IBaseFilter || riid == IID_IMediaFilter || riid == IID_IPersist)
        { *ppv = static_cast<IBaseFilter*>(this); AddRef(); return S_OK; }
        if (riid == IID_IAMFilterMiscFlags) { *ppv = static_cast<IAMFilterMiscFlags*>(this); AddRef(); return S_OK; }
        if (riid == IID_IPersistPropertyBag) { *ppv = static_cast<IPersistPropertyBag*>(this); AddRef(); return S_OK; }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return m_ref.fetch_add(1, std::memory_order_relaxed) + 1; }
    ULONG STDMETHODCALLTYPE Release() override
    {
        auto r = m_ref.fetch_sub(1, std::memory_order_acq_rel) - 1;
        if (r == 0) delete this;
        return r;
    }

    ULONG STDMETHODCALLTYPE GetMiscFlags() override { return AM_FILTER_MISC_FLAGS_IS_SOURCE; }

    // IPersist / IPersistPropertyBag
    HRESULT STDMETHODCALLTYPE GetClassID(CLSID* pClassID) override
    {
        if (!pClassID) return E_POINTER;
        *pClassID = m_kind == CaptureKind::Camera ? CLSID_UnityPhoneCamera : CLSID_UnityPhoneMic;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE InitNew() override { return S_OK; }
    HRESULT STDMETHODCALLTYPE Load(IPropertyBag*, IErrorLog*) override { return S_OK; }
    HRESULT STDMETHODCALLTYPE Save(IPropertyBag*, BOOL, BOOL) override { return S_OK; }

    // IMediaFilter
    HRESULT STDMETHODCALLTYPE Stop() override
    {
        m_running.store(false, std::memory_order_release);
        m_pin.CommitAllocator(false);
        if (m_worker.joinable()) m_worker.join();
        std::lock_guard<std::mutex> guard(m_lock);
        m_state = State_Stopped;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE Pause() override
    {
        std::lock_guard<std::mutex> guard(m_lock);
        if (m_state == State_Stopped) m_pin.CommitAllocator(true);
        m_state = State_Paused;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE Run(REFERENCE_TIME) override
    {
        std::lock_guard<std::mutex> guard(m_lock);
        if (m_state == State_Stopped) m_pin.CommitAllocator(true);
        m_state = State_Running;
        if (!m_running.exchange(true, std::memory_order_acq_rel))
        {
            if (m_worker.joinable()) m_worker.join();
            m_worker = std::thread([this] { WorkerLoop(); });
        }
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetState(DWORD, FILTER_STATE* State) override
    {
        if (!State) return E_POINTER;
        std::lock_guard<std::mutex> guard(m_lock);
        *State = m_state;
        return m_state == State_Paused ? VFW_S_CANT_CUE : S_OK;
    }
    HRESULT STDMETHODCALLTYPE SetSyncSource(IReferenceClock* pClock) override
    {
        std::lock_guard<std::mutex> guard(m_lock);
        if (m_clock) m_clock->Release();
        m_clock = pClock;
        if (m_clock) m_clock->AddRef();
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetSyncSource(IReferenceClock** pClock) override
    {
        if (!pClock) return E_POINTER;
        std::lock_guard<std::mutex> guard(m_lock);
        *pClock = m_clock;
        if (*pClock) (*pClock)->AddRef();
        return S_OK;
    }

    // IBaseFilter
    HRESULT STDMETHODCALLTYPE EnumPins(IEnumPins** ppEnum) override
    {
        if (!ppEnum) return E_POINTER;
        *ppEnum = new UnityEnumPins(&m_pin);
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE FindPin(LPCWSTR Id, IPin** ppPin) override
    {
        if (!ppPin) return E_POINTER;
        if (Id && wcscmp(Id, L"Capture") == 0) { *ppPin = &m_pin; m_pin.AddRef(); return S_OK; }
        *ppPin = nullptr;
        return VFW_E_NOT_FOUND;
    }
    HRESULT STDMETHODCALLTYPE QueryFilterInfo(FILTER_INFO* pInfo) override
    {
        if (!pInfo) return E_POINTER;
        std::lock_guard<std::mutex> guard(m_lock);
        wcsncpy_s(pInfo->achName, m_name.c_str(), _TRUNCATE);
        pInfo->pGraph = m_graph;
        if (pInfo->pGraph) pInfo->pGraph->AddRef();
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE JoinFilterGraph(IFilterGraph* pGraph, LPCWSTR pName) override
    {
        std::lock_guard<std::mutex> guard(m_lock);
        m_graph = pGraph;
        if (pName) m_name = pName;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE QueryVendorInfo(LPWSTR* pVendorInfo) override
    {
        if (!pVendorInfo) return E_POINTER;
        const wchar_t* vendor = L"Unity Windows";
        auto bytes = (wcslen(vendor) + 1) * sizeof(wchar_t);
        *pVendorInfo = static_cast<LPWSTR>(CoTaskMemAlloc(bytes));
        if (!*pVendorInfo) return E_OUTOFMEMORY;
        std::memcpy(*pVendorInfo, vendor, bytes);
        return S_OK;
    }

private:
    void WorkerLoop()
    {
        const wchar_t* shmName = m_kind == CaptureKind::Camera ? L"Local\\UnityVirtualCameraV1" : L"Local\\UnityVirtualMicV1";
        const size_t shmSize = m_kind == CaptureKind::Camera ? (64 + CAM_BYTES) : (64 + MIC_SLOTS * MIC_FRAME_BYTES);
        HANDLE mapHandle = nullptr;
        uint8_t* view = nullptr;
        uint64_t readSeq = 0;
        REFERENCE_TIME pts = 0;
        const auto period = m_kind == CaptureKind::Camera ? std::chrono::microseconds(33333) : std::chrono::microseconds(10000);
        auto nextTick = std::chrono::steady_clock::now();
        HANDLE hiResTimer = CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);

        while (m_running.load(std::memory_order_acquire))
        {
            IMemInputPin* inputPin = nullptr;
            IMemAllocator* allocator = nullptr;
            if (!m_pin.IsConnected(&inputPin, &allocator))
            {
                std::this_thread::sleep_for(std::chrono::milliseconds(20));
                nextTick = std::chrono::steady_clock::now();
                continue;
            }

            if (!view)
            {
                mapHandle = OpenFileMappingW(FILE_MAP_READ, FALSE, shmName);
                if (mapHandle)
                {
                    view = static_cast<uint8_t*>(MapViewOfFile(mapHandle, FILE_MAP_READ, 0, 0, shmSize));
                    if (!view) { CloseHandle(mapHandle); mapHandle = nullptr; }
                }
            }

            IMediaSample* sample = nullptr;
            if (SUCCEEDED(allocator->GetBuffer(&sample, nullptr, nullptr, 0)) && sample)
            {
                BYTE* dst = nullptr;
                long maxLen = sample->GetSize();
                if (SUCCEEDED(sample->GetPointer(&dst)) && dst)
                {
                    if (m_kind == CaptureKind::Camera && maxLen >= static_cast<long>(CAM_BYTES))
                    {
                        FillCameraBuffer(view, dst, m_pin.IsTopDown());
                        sample->SetActualDataLength(static_cast<long>(CAM_BYTES));
                        sample->SetSyncPoint(TRUE);
                        REFERENCE_TIME end = pts + 333333;
                        sample->SetTime(&pts, &end);
                        pts = end;
                    }
                    else if (m_kind == CaptureKind::Microphone && maxLen >= static_cast<long>(MIC_FRAME_BYTES))
                    {
                        FillMicBuffer(view, dst, readSeq);
                        sample->SetActualDataLength(static_cast<long>(MIC_FRAME_BYTES));
                        sample->SetSyncPoint(TRUE);
                        REFERENCE_TIME end = pts + 100000;
                        sample->SetTime(&pts, &end);
                        pts = end;
                    }
                    inputPin->Receive(sample);
                }
                sample->Release();
            }

            inputPin->Release();
            allocator->Release();
            nextTick += period;
            auto now = std::chrono::steady_clock::now();
            if (nextTick > now)
            {
                auto waitNs = std::chrono::duration_cast<std::chrono::nanoseconds>(nextTick - now).count();
                if (hiResTimer && waitNs >= 100)
                {
                    LARGE_INTEGER due{};
                    due.QuadPart = -(waitNs / 100);
                    if (SetWaitableTimer(hiResTimer, &due, 0, nullptr, nullptr, FALSE))
                        WaitForSingleObject(hiResTimer, INFINITE);
                }
                else
                {
                    std::this_thread::sleep_until(nextTick);
                }
            }
            else if (now - nextTick > std::chrono::milliseconds(100))
            {
                nextTick = now;
            }
        }

        if (hiResTimer) CloseHandle(hiResTimer);
        if (view) UnmapViewOfFile(view);
        if (mapHandle) CloseHandle(mapHandle);
    }

    static void FillCameraBuffer(const uint8_t* view, BYTE* dst, bool topDown)
    {
        if (view)
        {
            const auto* hdr = reinterpret_cast<const CameraShmHeader*>(view);
            if (hdr->magic == CAM_MAGIC && hdr->width == CAM_WIDTH && hdr->height == CAM_HEIGHT && hdr->active != 0)
            {
                if (!topDown)
                {
                    std::memcpy(dst, view + 64, CAM_BYTES);
                }
                else
                {
                    for (uint32_t row = 0; row < CAM_HEIGHT; row++)
                    {
                        std::memcpy(dst + size_t(row) * CAM_STRIDE, view + 64 + size_t(CAM_HEIGHT - 1 - row) * CAM_STRIDE, CAM_STRIDE);
                    }
                }
                return;
            }
        }
        // Clean slate idle frame when stream is inactive.
        for (size_t i = 0; i < CAM_BYTES; i += 3)
        {
            dst[i + 0] = 36; // B
            dst[i + 1] = 28; // G
            dst[i + 2] = 22; // R
        }
    }

    static void FillMicBuffer(const uint8_t* view, BYTE* dst, uint64_t& readSeq)
    {
        if (view)
        {
            const auto* hdr = reinterpret_cast<const MicShmHeader*>(view);
            if (hdr->magic == MIC_MAGIC && hdr->active != 0 && hdr->sample_rate == MIC_RATE)
            {
                uint64_t wseq = hdr->write_seq;
                std::atomic_thread_fence(std::memory_order_acquire);
                if (wseq > readSeq)
                {
                    if (wseq - readSeq > MIC_SLOTS - 2)
                        readSeq = wseq - 2;
                    size_t slot = static_cast<size_t>(readSeq % MIC_SLOTS);
                    std::memcpy(dst, view + 64 + slot * MIC_FRAME_BYTES, MIC_FRAME_BYTES);
                    readSeq++;
                    return;
                }
            }
            else
            {
                readSeq = hdr->write_seq;
            }
        }
        ZeroMemory(dst, MIC_FRAME_BYTES);
    }
};

ULONG STDMETHODCALLTYPE UnityCapturePin::AddRef() { return m_filter->AddRef(); }
ULONG STDMETHODCALLTYPE UnityCapturePin::Release() { return m_filter->Release(); }
HRESULT STDMETHODCALLTYPE UnityCapturePin::QueryPinInfo(PIN_INFO* pInfo)
{
    if (!pInfo) return E_POINTER;
    pInfo->pFilter = m_filter;
    m_filter->AddRef();
    pInfo->dir = PINDIR_OUTPUT;
    wcscpy_s(pInfo->achName, L"Capture");
    return S_OK;
}

class UnityClassFactory final : public IClassFactory
{
    std::atomic<ULONG> m_ref{ 1 };
    CaptureKind m_kind;

public:
    explicit UnityClassFactory(CaptureKind kind) : m_kind(kind)
    {
        g_dllRefCount.fetch_add(1, std::memory_order_relaxed);
    }
    ~UnityClassFactory() { g_dllRefCount.fetch_sub(1, std::memory_order_relaxed); }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IClassFactory) { *ppv = static_cast<IClassFactory*>(this); AddRef(); return S_OK; }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return m_ref.fetch_add(1, std::memory_order_relaxed) + 1; }
    ULONG STDMETHODCALLTYPE Release() override
    {
        auto r = m_ref.fetch_sub(1, std::memory_order_acq_rel) - 1;
        if (r == 0) delete this;
        return r;
    }
    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* pUnkOuter, REFIID riid, void** ppv) override
    {
        if (pUnkOuter) return CLASS_E_NOAGGREGATION;
        auto* filter = new UnityCaptureFilter(m_kind);
        auto hr = filter->QueryInterface(riid, ppv);
        filter->Release();
        return hr;
    }
    HRESULT STDMETHODCALLTYPE LockServer(BOOL fLock) override
    {
        if (fLock) g_dllRefCount.fetch_add(1, std::memory_order_relaxed);
        else g_dllRefCount.fetch_sub(1, std::memory_order_relaxed);
        return S_OK;
    }
};

static std::wstring GuidToString(REFGUID guid)
{
    wchar_t buf[64]{};
    StringFromGUID2(guid, buf, 64);
    return buf;
}

static HRESULT SetRegKeyValue(HKEY root, const std::wstring& subkey, const wchar_t* name, const wchar_t* value)
{
    HKEY key = nullptr;
    auto rc = RegCreateKeyExW(root, subkey.c_str(), 0, nullptr, REG_OPTION_NON_VOLATILE, KEY_WRITE, nullptr, &key, nullptr);
    if (rc != ERROR_SUCCESS) return HRESULT_FROM_WIN32(rc);
    rc = RegSetValueExW(key, name, 0, REG_SZ, reinterpret_cast<const BYTE*>(value), static_cast<DWORD>((wcslen(value) + 1) * sizeof(wchar_t)));
    RegCloseKey(key);
    return HRESULT_FROM_WIN32(rc);
}

static HRESULT RegisterOneDevice(HKEY hkcuClasses, IFilterMapper2* mapper, REFCLSID clsid, REFCLSID category, const wchar_t* friendlyName, REFGUID majorType, REFGUID subType, const wchar_t* dllPath)
{
    auto clsidStr = GuidToString(clsid);
    auto base = L"CLSID\\" + clsidStr;
    HRESULT hr = SetRegKeyValue(hkcuClasses, base, nullptr, friendlyName);
    if (FAILED(hr)) return hr;
    hr = SetRegKeyValue(hkcuClasses, base + L"\\InprocServer32", nullptr, dllPath);
    if (FAILED(hr)) return hr;
    hr = SetRegKeyValue(hkcuClasses, base + L"\\InprocServer32", L"ThreadingModel", L"Both");
    if (FAILED(hr)) return hr;

    REGPINTYPES pinTypes = { &majorType, &subType };
    REGFILTERPINS pins{};
    pins.strName = const_cast<LPWSTR>(L"Capture");
    pins.bRendered = FALSE;
    pins.bOutput = TRUE;
    pins.bZero = FALSE;
    pins.bMany = FALSE;
    pins.clsConnectsToFilter = &CLSID_NULL;
    pins.strConnectsToPin = nullptr;
    pins.nMediaTypes = 1;
    pins.lpMediaType = &pinTypes;

    REGFILTER2 rf2{};
    rf2.dwVersion = 1;
    rf2.dwMerit = MERIT_DO_NOT_USE;
    rf2.cPins = 1;
    rf2.rgPins = &pins;

    return mapper->RegisterFilter(clsid, friendlyName, nullptr, &category, friendlyName, &rf2);
}

static HRESULT UnregisterOneDevice(HKEY hkcuClasses, IFilterMapper2* mapper, REFCLSID clsid, REFCLSID category)
{
    if (mapper)
    {
        mapper->UnregisterFilter(&category, nullptr, clsid);
    }
    auto base = L"CLSID\\" + GuidToString(clsid);
    RegDeleteTreeW(hkcuClasses, base.c_str());
    return S_OK;
}

BOOL APIENTRY DllMain(HMODULE hModule, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        g_hModule = hModule;
        DisableThreadLibraryCalls(hModule);
    }
    return TRUE;
}

STDAPI DllCanUnloadNow()
{
    return g_dllRefCount.load(std::memory_order_acquire) == 0 ? S_OK : S_FALSE;
}

STDAPI DllGetClassObject(REFCLSID rclsid, REFIID riid, LPVOID* ppv)
{
    if (!ppv) return E_POINTER;
    UnityClassFactory* factory = nullptr;
    if (rclsid == CLSID_UnityPhoneCamera) factory = new UnityClassFactory(CaptureKind::Camera);
    else if (rclsid == CLSID_UnityPhoneMic) factory = new UnityClassFactory(CaptureKind::Microphone);
    else { *ppv = nullptr; return CLASS_E_CLASSNOTAVAILABLE; }

    auto hr = factory->QueryInterface(riid, ppv);
    factory->Release();
    return hr;
}

STDAPI DllRegisterServer()
{
    wchar_t dllPath[MAX_PATH]{};
    if (!GetModuleFileNameW(g_hModule, dllPath, MAX_PATH)) return HRESULT_FROM_WIN32(GetLastError());

    HKEY hkcuClasses = nullptr;
    auto rc = RegCreateKeyExW(HKEY_CURRENT_USER, L"Software\\Classes", 0, nullptr, REG_OPTION_NON_VOLATILE, KEY_ALL_ACCESS, nullptr, &hkcuClasses, nullptr);
    if (rc != ERROR_SUCCESS) return HRESULT_FROM_WIN32(rc);

    bool needUninit = SUCCEEDED(CoInitializeEx(nullptr, COINIT_MULTITHREADED));
    IFilterMapper2* mapper = nullptr;
    HRESULT hr = CoCreateInstance(CLSID_FilterMapper2, nullptr, CLSCTX_INPROC_SERVER, IID_IFilterMapper2, reinterpret_cast<void**>(&mapper));
    if (FAILED(hr))
    {
        if (needUninit) CoUninitialize();
        RegCloseKey(hkcuClasses);
        return hr;
    }

    RegOverridePredefKey(HKEY_CLASSES_ROOT, hkcuClasses);

    HRESULT hrCam = RegisterOneDevice(hkcuClasses, mapper, CLSID_UnityPhoneCamera, CLSID_VideoInputDeviceCategory, L"Unity Phone Camera", MEDIATYPE_Video, MEDIASUBTYPE_RGB24, dllPath);
    HRESULT hrMic = RegisterOneDevice(hkcuClasses, mapper, CLSID_UnityPhoneMic, CLSID_AudioInputDeviceCategory, L"Unity Phone Microphone", MEDIATYPE_Audio, MEDIASUBTYPE_PCM, dllPath);

    RegOverridePredefKey(HKEY_CLASSES_ROOT, nullptr);
    mapper->Release();
    if (needUninit) CoUninitialize();
    RegCloseKey(hkcuClasses);
    return FAILED(hrCam) ? hrCam : hrMic;
}

STDAPI DllUnregisterServer()
{
    HKEY hkcuClasses = nullptr;
    auto rc = RegOpenKeyExW(HKEY_CURRENT_USER, L"Software\\Classes", 0, KEY_ALL_ACCESS, &hkcuClasses);
    if (rc != ERROR_SUCCESS) return S_OK;

    bool needUninit = SUCCEEDED(CoInitializeEx(nullptr, COINIT_MULTITHREADED));
    IFilterMapper2* mapper = nullptr;
    CoCreateInstance(CLSID_FilterMapper2, nullptr, CLSCTX_INPROC_SERVER, IID_IFilterMapper2, reinterpret_cast<void**>(&mapper));

    RegOverridePredefKey(HKEY_CLASSES_ROOT, hkcuClasses);

    UnregisterOneDevice(hkcuClasses, mapper, CLSID_UnityPhoneCamera, CLSID_VideoInputDeviceCategory);
    UnregisterOneDevice(hkcuClasses, mapper, CLSID_UnityPhoneMic, CLSID_AudioInputDeviceCategory);

    RegOverridePredefKey(HKEY_CLASSES_ROOT, nullptr);
    if (mapper) mapper->Release();
    if (needUninit) CoUninitialize();
    RegCloseKey(hkcuClasses);
    return S_OK;
}
