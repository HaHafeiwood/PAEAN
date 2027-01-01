// 48 kHz mono, 1 s of samples. Only the sending app owns the write handle.
struct Stream {
    struct Page {
        DWORD version,sequence,produced,length;
        ULONGLONG start;
        float gain,voice,samples[48000];
        DWORD endpoint[4];
    };
    GUID endpoint{};
    bool bound=true;
    void bind(IPropertyStore* properties){
        bound=false;
        if(!properties)return;
        static constexpr PROPERTYKEY keys[]={
            {{0x1da5d803,0xd492,0x4edd,{0x8c,0x23,0xe0,0xc0,0xff,0xee,0x7f,0x0e}},4},
            {{0x9c119480,0xddc2,0x4954,{0xa1,0x50,0x5b,0xd2,0x40,0xd4,0x54,0xad}},10}
        };
        auto v=static_cast<PROPVARIANT*>(CoTaskMemAlloc(sizeof(PROPVARIANT)));
        if(!v)return;
        for(auto& key:keys){
            PropVariantInit(v);
            if(SUCCEEDED(properties->GetValue(key,v)) && v->vt==VT_LPWSTR && v->pwszVal){
                auto start=v->pwszVal;
                for(auto p=start;*p;++p)if(*p==L'{')start=p;
                bound=*start==L'{' && SUCCEEDED(CLSIDFromString(start,&endpoint));
            }
            PropVariantClear(v);
            if(bound)break;
        }
        CoTaskMemFree(v);
    }
    const volatile Page* page=nullptr;
    DWORD seq=0, cursor=0;
    void close(){
        if(page) UnmapViewOfFile(const_cast<const Page*>(page));
        page=nullptr; seq=cursor=0;
    }
    ~Stream(){ close(); }
    bool open(){
        close();
        HANDLE f=CreateFileW(L"C:\\ProgramData\\PAEAN-G435\\sound.v1",GENERIC_READ,
            FILE_SHARE_READ|FILE_SHARE_WRITE|FILE_SHARE_DELETE,nullptr,OPEN_EXISTING,
            FILE_FLAG_OPEN_REPARSE_POINT,nullptr);
        if(f==INVALID_HANDLE_VALUE)return false;
        HANDLE m=CreateFileMappingW(f,nullptr,PAGE_READONLY,0,0,nullptr);
        CloseHandle(f);
        if(!m)return false;
        page=static_cast<const Page*>(MapViewOfFile(m,FILE_MAP_READ,0,0,sizeof(Page)));
        CloseHandle(m);
        return page!=nullptr;
    }
    static float valid(float v,float fallback){
        return (v>=0 && v<=1)?v:fallback;
    }
    bool begin(float& gain,float& voice){
        if(!bound||!page||page->version!=2)return false;
        for(int i=0;i<16;++i)
            if(reinterpret_cast<const BYTE*>(&endpoint)[i]!=reinterpret_cast<const volatile BYTE*>(page->endpoint)[i])return false;
        DWORD next=page->sequence;
        if(!next||(next&1))return false;
        ULONGLONG now=GetTickCount64(),start=page->start;
        if(now<start||now-start>120000)return false;
        DWORD elapsed=DWORD(now-start)*48;
        if(seq!=next||elapsed>cursor+9600||cursor>elapsed+9600){
            cursor=elapsed;seq=next;
        }
        if(cursor>=page->length || cursor>=5760000)return false;
        gain=valid(page->gain,0);
        voice=valid(page->voice,1);
        return page->sequence==seq;
    }
    float read(){
        DWORD n=cursor++, end=page->produced;
        if(n>=end||end-n>48000||n>=page->length)return 0;
        float x=page->samples[n%48000];
        return page->sequence==seq && x>=-1 && x<=1 ? x : 0;
    }
};
