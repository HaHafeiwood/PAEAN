// Local test endpoint matching the G435 engine's 48 kHz mono float stream.
class ProbeFormat final : public IAudioMediaType {
public:
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** out) override {
        if (!out) return E_POINTER;
        *out=nullptr;
        if(!same(iid,__uuidof(IAudioMediaType))&&!same(iid,__uuidof(IUnknown))) return E_NOINTERFACE;
        *out=this;return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override {return 2;}
    ULONG STDMETHODCALLTYPE Release() override {return 1;}
    HRESULT STDMETHODCALLTYPE IsCompressedFormat(BOOL* compressed) override {*compressed=FALSE;return S_OK;}
    HRESULT STDMETHODCALLTYPE IsEqual(IAudioMediaType*,DWORD*) override {return E_NOTIMPL;}
    const WAVEFORMATEX* STDMETHODCALLTYPE GetAudioFormat() override {return nullptr;}
    HRESULT STDMETHODCALLTYPE GetUncompressedAudioFormat(UNCOMPRESSEDAUDIOFORMAT* f) override {
        f->guidFormatType=ieee; f->dwSamplesPerFrame=1; f->dwBytesPerSampleContainer=4;
        f->dwValidBitsPerSample=32; f->fFramesPerSecond=48000; f->dwChannelMask=4;return S_OK;
    }
};

struct ProbeOuter final : IUnknown {
    ULONG refs=1;
    IUnknown* inner=nullptr;
    ULONG STDMETHODCALLTYPE AddRef() override {return ++refs;}
    ULONG STDMETHODCALLTYPE Release() override {return --refs;}
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid,void** p) override {
        if(!p)return E_POINTER;
        if(same(iid,__uuidof(IUnknown))){*p=this;AddRef();return S_OK;}
        return inner->QueryInterface(iid,p);
    }
    bool create(IClassFactory* factory,IAudioProcessingObject** apo){
        if(FAILED(factory->CreateInstance(this,IID_PPV_ARGS(&inner))) ||
           FAILED(inner->QueryInterface(IID_PPV_ARGS(apo))))return false;
        IUnknown* identity=nullptr;
        if(FAILED((*apo)->QueryInterface(IID_PPV_ARGS(&identity))))return false;
        bool ok=identity==this && refs==3;
        identity->Release();return ok;
    }
};
static int runProbe(float* mic,UINT32 frames,IPropertyStore* properties){
    ProbeOuter outer;
    IClassFactory* factory=nullptr;
    IAudioProcessingObject* apo=nullptr;
    IAudioProcessingObjectConfiguration* config=nullptr;
    IAudioProcessingObjectRT* rt=nullptr;
    ProbeFormat format;
    struct Context{ APO_CONNECTION_DESCRIPTOR desc; APO_CONNECTION_PROPERTY p; APOInitSystemEffects2 init; };
    void* buffer=CoTaskMemAlloc(sizeof(Context));
    if(!buffer)return 0;
    Context* ctx=new(buffer) Context{};
    ctx->init.APOInit.cbSize=sizeof(ctx->init);
    ctx->init.APOInit.clsid=id;
    ctx->init.pAPOEndpointProperties=properties;
    auto& desc=ctx->desc;
    desc.u32MaxFrameCount=frames;desc.pFormat=&format;
    auto d=&desc;
    auto& p=ctx->p;
    p.pBuffer=reinterpret_cast<UINT_PTR>(mic);p.u32ValidFrameCount=frames;p.u32BufferFlags=BUFFER_VALID;
    auto prop=&p;
    int result=0;
    if(SUCCEEDED(DllGetClassObject(id,IID_PPV_ARGS(&factory))) &&
       (properties?outer.create(factory,&apo):SUCCEEDED(factory->CreateInstance(nullptr,IID_PPV_ARGS(&apo)))) &&
       SUCCEEDED(apo->Initialize(properties?sizeof(ctx->init):0,properties?reinterpret_cast<BYTE*>(&ctx->init):nullptr)) &&
       SUCCEEDED(apo->QueryInterface(IID_PPV_ARGS(&config))) &&
       SUCCEEDED(apo->QueryInterface(IID_PPV_ARGS(&rt))) &&
       SUCCEEDED(config->LockForProcess(1,&d,1,&d))){
        rt->APOProcess(1,&prop,1,&prop);
        result=p.u32BufferFlags==BUFFER_VALID&&p.u32ValidFrameCount==frames;
        config->UnlockForProcess();
    }
    if(rt)rt->Release();
    if(config)config->Release();
    if(apo)apo->Release();
    if(outer.inner && outer.inner->Release()!=0)result=0;
    if(outer.refs!=1)result=0;
    if(factory)factory->Release();
    CoTaskMemFree(buffer); return result;
}
API int PaeanReadStream(float* mic,UINT32 frames){return runProbe(mic,frames,nullptr);}

API int PaeanProbeEndpoint(const WCHAR* endpoint,float* samples,UINT32 frames){
    IMMDeviceEnumerator* devices=nullptr;
    IMMDevice* device=nullptr;
    IPropertyStore* properties=nullptr;
    int result=-1;
    HRESULT hr=CoInitializeEx(nullptr,COINIT_APARTMENTTHREADED);
    if(SUCCEEDED(CoCreateInstance(__uuidof(MMDeviceEnumerator),nullptr,CLSCTX_INPROC_SERVER,IID_PPV_ARGS(&devices))) &&
        SUCCEEDED(devices->GetDevice(endpoint,&device)) &&
        SUCCEEDED(device->OpenPropertyStore(STGM_READ,&properties)))
        result=runProbe(samples,frames,properties);
    if(properties)properties->Release();
    if(device)device->Release();
    if(devices)devices->Release();
    if(SUCCEEDED(hr))CoUninitialize();
    return result;
}

