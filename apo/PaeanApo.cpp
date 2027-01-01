#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <propsys.h>
#include <audioenginebaseapo.h>
#include <audioengineextensionapo.h>
#include <evntprov.h>
#include "Stream.h"

#define API extern "C" __declspec(dllexport)
extern "C" int _fltused = 0;
#pragma function(memset)
extern "C" void* memset(void* dst,int value,size_t size) {
    auto p = static_cast<volatile BYTE*>(dst);
    while (size--) *p++ = static_cast<BYTE>(value);
    return dst;
}
void* operator new(size_t,void* ptr) noexcept {return ptr;}
void operator delete(void* ptr,size_t) noexcept {CoTaskMemFree(ptr);}
static constexpr GUID id={0xdbb0ae52,0x6c1f,0x45b9,{0x83,0xbd,0xf1,0xef,0x91,0x02,0xec,0xab}};
static constexpr GUID ieee={3,0,0x10,{0x80,0,0,0xaa,0,0x38,0x9b,0x71}};
static volatile LONG objects;
static bool same(REFGUID a,REFGUID b){return InlineIsEqualGUID(a,b);}

// Only called during setup and teardown. Never trace audio or device identifiers.
static void trace(PCWSTR message) {
    static constexpr GUID provider={0x23bac775,0x9449,0x4abb,{0xb7,0x96,0xd9,0xed,0x12,0x11,0xcf,0x24}};
    REGHANDLE h=0;
    if(!EventRegister(&provider,nullptr,nullptr,&h)){
        EventWriteString(h,4,0,message);
        EventUnregister(h);
    }
}
struct Formats {UNCOMPRESSEDAUDIOFORMAT input,output;};
struct Scratch {
    Formats* data=static_cast<Formats*>(CoTaskMemAlloc(sizeof(Formats)));
    ~Scratch(){CoTaskMemFree(data);}
};
static HRESULT format(IAudioMediaType* other,IAudioMediaType* requested,IAudioMediaType** result) {
    trace(L"PAEAN:format");
    if (!result || !requested) return E_POINTER;
    *result=nullptr;
    Scratch scratch;
    if(!scratch.data)return E_OUTOFMEMORY;
    auto& f=scratch.data->input;
    auto& g=scratch.data->output;
    if(FAILED(requested->GetUncompressedAudioFormat(&f)) || !same(f.guidFormatType,ieee)
       || f.dwSamplesPerFrame<1 || f.dwSamplesPerFrame>2 || f.dwBytesPerSampleContainer!=4
       || f.dwValidBitsPerSample!=32 || f.fFramesPerSecond!=48000) return APOERR_FORMAT_NOT_SUPPORTED;
    if(other && (FAILED(other->GetUncompressedAudioFormat(&g)) || !same(g.guidFormatType,ieee)
       || g.dwSamplesPerFrame!=f.dwSamplesPerFrame || g.dwBytesPerSampleContainer!=4
       || g.dwValidBitsPerSample!=32 || g.fFramesPerSecond!=f.fFramesPerSecond)) return APOERR_FORMAT_NOT_SUPPORTED;
    requested->AddRef();*result=requested;return S_OK;
}

class Mix final : public IAudioProcessingObject, public IAudioProcessingObjectRT,
    public IAudioProcessingObjectConfiguration, public IAudioSystemEffects3 {
    volatile LONG refs=1;
    // Windows can aggregate the effect. Only the private IUnknown owns
    // the inner lifetime. Public interfaces share the host's identity.
    struct Inner final : IUnknown {
        Mix* owner;
        explicit Inner(Mix* m):owner(m){}
        ULONG STDMETHODCALLTYPE AddRef() override {return InterlockedIncrement(&owner->refs);}
        ULONG STDMETHODCALLTYPE Release() override {
            auto m=owner;
            ULONG n=InterlockedDecrement(&m->refs);
            if(!n){m->~Mix();CoTaskMemFree(m);}
            return n;
        }
        HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid,void** p) override {
            if(!p)return E_POINTER;
            if(same(iid,__uuidof(IUnknown))){*p=this;AddRef();return S_OK;}
            return owner->find(iid,p);
        }
    } inner{this};
    IUnknown* controller;
    UINT32 channels=0, capacity=0;
    bool initialized=false;
    Stream stream;
public:
    explicit Mix(IUnknown* outer=nullptr):controller(outer?outer:&inner){InterlockedIncrement(&objects);}
    ~Mix(){InterlockedDecrement(&objects);}
    IUnknown* identity(){return &inner;}
    ULONG STDMETHODCALLTYPE AddRef() override {return controller->AddRef();}
    ULONG STDMETHODCALLTYPE Release() override {return controller->Release();}
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid,void** p) override {
        return controller->QueryInterface(iid,p);
    }
    HRESULT find(REFIID iid,void** p) {
        if(!p)return E_POINTER;
        *p=nullptr;
        if(same(iid,__uuidof(IUnknown))||same(iid,__uuidof(IAudioProcessingObject))) *p=static_cast<IAudioProcessingObject*>(this);
        else if(same(iid,__uuidof(IAudioProcessingObjectRT))) *p=static_cast<IAudioProcessingObjectRT*>(this);
        else if(same(iid,__uuidof(IAudioProcessingObjectConfiguration))) *p=static_cast<IAudioProcessingObjectConfiguration*>(this);
        else if(same(iid,__uuidof(IAudioSystemEffects))||same(iid,__uuidof(IAudioSystemEffects2))||same(iid,__uuidof(IAudioSystemEffects3))) *p=static_cast<IAudioSystemEffects3*>(this);
        else {trace(L"PAEAN:unknown");return E_NOINTERFACE;}
        trace(L"PAEAN:query");AddRef();return S_OK;
    }
    HRESULT STDMETHODCALLTYPE Initialize(UINT32 n,BYTE* data) override {
        trace(L"PAEAN:init");
        if(initialized)return APOERR_ALREADY_INITIALIZED;
        if(n && (!data||n<sizeof(APOInitBaseStruct)))return E_INVALIDARG;
        if(n)stream.bind(n>=sizeof(APOInitSystemEffects)
            ?reinterpret_cast<APOInitSystemEffects*>(data)->pAPOEndpointProperties:nullptr);
        trace(stream.bound?L"PAEAN:bound":L"PAEAN:unbound");
        initialized=true;return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetRegistrationProperties(APO_REG_PROPERTIES** out) override {
        trace(L"PAEAN:registration");
        if(!out)return E_POINTER;
        static constexpr APO_REG_PROPERTIES props={id,static_cast<APO_FLAG>(APO_FLAG_DEFAULT|APO_FLAG_INPLACE),
            L"PAEAN Capture Mixer",L"PAEAN",1,0,1,1,1,1,0xffffffff,1,{__uuidof(IAudioProcessingObject)}};
        *out=static_cast<APO_REG_PROPERTIES*>(CoTaskMemAlloc(sizeof(props)));
        if(!*out)return E_OUTOFMEMORY;
        auto dst=reinterpret_cast<volatile BYTE*>(*out);
        for(size_t i=0;i<sizeof(props);i++) dst[i]=reinterpret_cast<const BYTE*>(&props)[i];
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetEffectsList(GUID** ids,UINT* count,HANDLE) override {
        if(!ids||!count)return E_POINTER;
        *count=0;*ids=static_cast<GUID*>(CoTaskMemAlloc(sizeof(GUID)));
        if(!*ids)return E_OUTOFMEMORY;
        **ids=id;*count=1;return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetControllableSystemEffectsList(AUDIO_SYSTEMEFFECT** list,UINT* count,HANDLE) override {
        if(!list||!count)return E_POINTER;
        *count=0;
        *list=static_cast<AUDIO_SYSTEMEFFECT*>(CoTaskMemAlloc(sizeof(AUDIO_SYSTEMEFFECT)));
        if(!*list)return E_OUTOFMEMORY;
        **list={id,FALSE,AUDIO_SYSTEMEFFECT_STATE_ON};*count=1;return S_OK;
    }
    HRESULT STDMETHODCALLTYPE SetAudioSystemEffectState(GUID,AUDIO_SYSTEMEFFECT_STATE) override {return E_NOTIMPL;}
    HRESULT STDMETHODCALLTYPE Reset() override {return S_OK;}
    HRESULT STDMETHODCALLTYPE GetLatency(HNSTIME* t) override {if(!t)return E_POINTER;*t=0;return S_OK;}
    HRESULT STDMETHODCALLTYPE GetInputChannelCount(UINT32* c) override {
        if(!c)return E_POINTER;*c=channels;return channels?S_OK:APOERR_NOT_INITIALIZED;
    }
    HRESULT STDMETHODCALLTYPE IsInputFormatSupported(IAudioMediaType* a,IAudioMediaType* b,IAudioMediaType** c) override {return format(a,b,c);}
    HRESULT STDMETHODCALLTYPE IsOutputFormatSupported(IAudioMediaType* a,IAudioMediaType* b,IAudioMediaType** c) override {return format(a,b,c);}
    HRESULT STDMETHODCALLTYPE LockForProcess(UINT32 ni,APO_CONNECTION_DESCRIPTOR** in,UINT32 no,APO_CONNECTION_DESCRIPTOR** out) override {
        trace(L"PAEAN:lock");
        if(!initialized)return APOERR_NOT_INITIALIZED;
        if(capacity)return APOERR_APO_LOCKED;
        if(ni!=1||no!=1||!in||!out||!*in||!*out||!(*in)->pFormat||!(*out)->pFormat||
           !(*in)->u32MaxFrameCount||(*in)->u32MaxFrameCount>(*out)->u32MaxFrameCount)return E_INVALIDARG;
        IAudioMediaType* supported=nullptr;
        HRESULT hr=format((*out)->pFormat,(*in)->pFormat,&supported);
        if(FAILED(hr))return hr;
        Scratch scratch;
        if(!scratch.data){supported->Release();return E_OUTOFMEMORY;}
        auto& f=scratch.data->input;
        hr=supported->GetUncompressedAudioFormat(&f);supported->Release();
        if(FAILED(hr))return hr;
        trace(stream.open()?L"PAEAN:mapped":L"PAEAN:noMap");
        channels=f.dwSamplesPerFrame;capacity=(*in)->u32MaxFrameCount;return S_OK;
    }
    HRESULT STDMETHODCALLTYPE UnlockForProcess() override {
        trace(stream.cursor?L"PAEAN:read":L"PAEAN:idle");stream.close();capacity=channels=0;return S_OK;
    }
    UINT32 STDMETHODCALLTYPE CalcInputFrames(UINT32 n) override{return n;}
    UINT32 STDMETHODCALLTYPE CalcOutputFrames(UINT32 n) override{return n;}
    void STDMETHODCALLTYPE APOProcess(UINT32 ni,APO_CONNECTION_PROPERTY** in,UINT32 no,APO_CONNECTION_PROPERTY** out) override {
        if(no!=1||!out||!*out)return;
        auto dst=*out;
        if(ni!=1||!in||!*in||!capacity||!dst->pBuffer||(*in)->u32ValidFrameCount>capacity||
           (*in)->u32BufferFlags==BUFFER_INVALID||(!(*in)->pBuffer&&(*in)->u32BufferFlags==BUFFER_VALID)){
            dst->u32ValidFrameCount=0;dst->u32BufferFlags=BUFFER_INVALID;return;
        }
        auto src=*in;
        bool silent=src->u32BufferFlags==BUFFER_SILENT;
        auto x=reinterpret_cast<const float*>(src->pBuffer);
        auto y=reinterpret_cast<float*>(dst->pBuffer);
        bool active=process(x,y,src->u32ValidFrameCount,silent);
        dst->u32ValidFrameCount=src->u32ValidFrameCount;
        dst->u32BufferFlags=silent&&!active?BUFFER_SILENT:BUFFER_VALID;
    }
    bool process(const float* x,float* y,UINT32 frames,bool silent){
        float gain=0, voice=1;
        bool active=stream.begin(gain,voice);
        for(UINT32 frame=0;frame<frames;frame++){
            float mono=active?stream.read()*gain:0;
            for(UINT32 c=0;c<channels;c++){
                size_t i=size_t(frame)*channels+c;
                float v=(silent?0.f:x[i])*(active?voice:1.f)+mono;
                y[i]=v>1?1:v< -1?-1:v;
            }
        }
        return active;
    }
};
API void PaeanMix(float* voice,const float* fx,UINT32 frames){
    if(!voice||!fx)return;
    for(size_t i=0;i<size_t(frames)*2;i++){
        float v=voice[i]+fx[i];
        voice[i]=v>1?1:v< -1?-1:v;
    }
}
class Factory final : public IClassFactory {
    volatile LONG refs=1;
public:
    Factory(){InterlockedIncrement(&objects);}
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid,void** p) override{
        if(!p)return E_POINTER;*p=nullptr;
        if(!same(iid,__uuidof(IClassFactory))&&!same(iid,__uuidof(IUnknown))){trace(L"PAEAN:factoryUnknown");return E_NOINTERFACE;}
        *p=this;AddRef();trace(L"PAEAN:factoryReady");return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override{return InterlockedIncrement(&refs);}
    ULONG STDMETHODCALLTYPE Release() override{
        ULONG n=InterlockedDecrement(&refs);
        if(!n){CoTaskMemFree(this);InterlockedDecrement(&objects);}
        return n;
    }
    HRESULT STDMETHODCALLTYPE LockServer(BOOL lock) override{if(lock)InterlockedIncrement(&objects);else InterlockedDecrement(&objects);return S_OK;}
    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* outer,REFIID iid,void** p) override{
        if(!p)return E_POINTER;*p=nullptr;
        trace(outer?L"PAEAN:outer":L"PAEAN:create");
        if(outer&&!same(iid,__uuidof(IUnknown)))return CLASS_E_NOAGGREGATION;
        void* mem=CoTaskMemAlloc(sizeof(Mix));if(!mem)return E_OUTOFMEMORY;
        auto inner=(new(mem) Mix(outer))->identity();
        auto hr=inner->QueryInterface(iid,p);inner->Release();return hr;
    }
};
STDAPI DllGetClassObject(REFCLSID cls,REFIID iid,void** out){
    trace(L"PAEAN:factory");
    if(!out)return E_POINTER;*out=nullptr;
    if(!same(cls,id)){trace(L"PAEAN:badClass");return CLASS_E_CLASSNOTAVAILABLE;}
    void* mem=CoTaskMemAlloc(sizeof(Factory));if(!mem)return E_OUTOFMEMORY;
    auto f=new(mem) Factory;auto hr=f->QueryInterface(iid,out);f->Release();return hr;
}
STDAPI DllCanUnloadNow(){return objects?S_FALSE:S_OK;}
#include "Probe.h"

