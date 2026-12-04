#include <atomic>
#include <OverlayPlace.h>
#include <OverlayPad.h>

namespace {
thread_local std::string overlayCreateError;
struct OverlayTransform {
    float center[2], inverseScale[2], cosine, sine;
    UINT tile, masked;
    int bounds[4];
};
struct OverlayConstants {
    int width,height,imageWidth,imageHeight;
    OverlayTransform transform;
    UINT groups,unused[3];
};
static_assert(sizeof(OverlayConstants)==80,"Overlay shader constants");
struct OverlayPlacement {
    ComPtr<ID3D11Device> device;
    std::vector<uint8_t> imageBytes,baseBytes,maskBytes;
    std::vector<UINT> seamPairs;
    std::atomic<int> status{0};
    std::string error;
    ComPtr<ID3D11ComputeShader> place,pad;
    ComPtr<ID3D11Texture2D> target,paddedTarget,flat,padded;
    ComPtr<ID3D11UnorderedAccessView> flatWrite,paddedWrite;
    ComPtr<ID3D11ShaderResourceView> image,base,mask,flatRead,groups,donors;
    ComPtr<ID3D11Buffer> constants;
    OverlayConstants data={};

    void Input(UINT w,UINT h,DXGI_FORMAT format,const void* bytes,UINT stride,ComPtr<ID3D11ShaderResourceView>& view) {
        if(!bytes)return; // An unbound SRV reads zero.
        D3D11_TEXTURE2D_DESC desc={};
        desc.Width=w;desc.Height=h;desc.MipLevels=desc.ArraySize=desc.SampleDesc.Count=1;
        desc.Format=format;desc.Usage=D3D11_USAGE_IMMUTABLE;desc.BindFlags=D3D11_BIND_SHADER_RESOURCE;
        D3D11_SUBRESOURCE_DATA init={bytes,stride,0};
        ComPtr<ID3D11Texture2D> tex;
        Check(device->CreateTexture2D(&desc,&init,&tex),"Overlay input");
        Check(device->CreateShaderResourceView(tex.Get(),nullptr,&view),"Overlay input view");
    }
    void Output(ID3D11Texture2D* destination,ComPtr<ID3D11Texture2D>& scratch,ComPtr<ID3D11UnorderedAccessView>& write) {
        D3D11_TEXTURE2D_DESC d={};destination->GetDesc(&d);
        if(d.Width!=(UINT)data.width || d.Height!=(UINT)data.height || d.MipLevels!=1 || d.ArraySize!=1 ||
           (d.Format!=DXGI_FORMAT_R8G8B8A8_UNORM && d.Format!=DXGI_FORMAT_R8G8B8A8_TYPELESS && d.Format!=DXGI_FORMAT_R8G8B8A8_UNORM_SRGB))
            throw std::runtime_error("Unsupported overlay target format "+std::to_string(d.Format)+" at "+std::to_string(d.Width)+"x"+std::to_string(d.Height)+" mips "+std::to_string(d.MipLevels));
        d.Format=DXGI_FORMAT_R8G8B8A8_UNORM;d.Usage=D3D11_USAGE_DEFAULT;d.CPUAccessFlags=d.MiscFlags=0;
        d.BindFlags=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_UNORDERED_ACCESS;
        Check(device->CreateTexture2D(&d,nullptr,&scratch),"Overlay surface");
        Check(device->CreateUnorderedAccessView(scratch.Get(),nullptr,&write),"Overlay surface view");
    }
    void Words(const std::vector<UINT>& words,ComPtr<ID3D11ShaderResourceView>& view) {
        D3D11_BUFFER_DESC d={};d.ByteWidth=(UINT)words.size()*4;d.BindFlags=D3D11_BIND_SHADER_RESOURCE;d.Usage=D3D11_USAGE_IMMUTABLE;
        D3D11_SUBRESOURCE_DATA init={words.data(),0,0};ComPtr<ID3D11Buffer> buffer;
        Check(device->CreateBuffer(&d,&init,&buffer),"Overlay padding indices");
        D3D11_SHADER_RESOURCE_VIEW_DESC v={};v.Format=DXGI_FORMAT_R32_UINT;v.ViewDimension=D3D11_SRV_DIMENSION_BUFFER;v.Buffer.NumElements=(UINT)words.size();
        Check(device->CreateShaderResourceView(buffer.Get(),&v,&view),"Overlay padding index view");
    }
    void InitPadding(const UINT* pairs,int count) {
        // Preserve the first donor on an alpha tie, as ApplyOverEmpty does.
        std::vector<UINT> order(count),groupWords,sources;
        for(int i=0;i<count;i++){
            if(pairs[2*i]>=(UINT)(data.width*data.height)||pairs[2*i+1]>=(UINT)(data.width*data.height))throw std::runtime_error("Invalid seam");
            order[i]=i;
        }
        std::stable_sort(order.begin(),order.end(),[&](UINT a,UINT b){return pairs[2*a]<pairs[2*b];});
        for(UINT ix:order){
            UINT dst=pairs[2*ix];
            if(groupWords.empty() || groupWords[groupWords.size()-3]!=dst){
                groupWords.push_back(dst); groupWords.push_back((UINT)sources.size()); groupWords.push_back(0);
            }
            groupWords.back()++;sources.push_back(pairs[2*ix+1]);
        }
        data.groups=(UINT)groupWords.size()/3;
        Words(groupWords,groups);Words(sources,donors);
        Check(device->CreateShaderResourceView(flat.Get(),nullptr,&flatRead),"Overlay padding source");
        Output(paddedTarget.Get(),padded,paddedWrite);
        Check(device->CreateComputeShader(OverlayPadBytes,sizeof(OverlayPadBytes),nullptr,&pad),"Overlay padding shader");
    }
    void Initialize() {
        target->GetDevice(&device);
        Input(data.imageWidth,data.imageHeight,DXGI_FORMAT_R8G8B8A8_UINT,imageBytes.data(),data.imageWidth*4,image);
        if(!baseBytes.empty())Input(data.width,data.height,DXGI_FORMAT_R8G8B8A8_UINT,baseBytes.data(),data.width*4,base);
        if(!maskBytes.empty())Input(data.width,data.height,DXGI_FORMAT_R8_UINT,maskBytes.data(),data.width,mask);
        Output(target.Get(),flat,flatWrite);
        Check(device->CreateComputeShader(OverlayPlaceBytes,sizeof(OverlayPlaceBytes),nullptr,&place),"Overlay shader");
        D3D11_BUFFER_DESC d={};d.ByteWidth=sizeof(OverlayConstants);d.BindFlags=D3D11_BIND_CONSTANT_BUFFER;
        Check(device->CreateBuffer(&d,nullptr,&constants),"Overlay constants");
        if(!seamPairs.empty()) InitPadding(seamPairs.data(),(int)seamPairs.size()/2);
        std::vector<uint8_t>().swap(imageBytes);std::vector<uint8_t>().swap(baseBytes);std::vector<uint8_t>().swap(maskBytes);
        std::vector<UINT>().swap(seamPairs);
    }
    void Frame(const OverlayTransform& transform) {
        if(status.load()<0)return;
        if(!device)Initialize();
        ComPtr<ID3D11DeviceContext> context; device->GetImmediateContext(&context);
        ContextState restore(context.Get());
        data.transform=transform;
        context->UpdateSubresource(constants.Get(),0,nullptr,&data,0,0);
        ID3D11Buffer* cb=constants.Get(); context->CSSetConstantBuffers(0,1,&cb);
        ID3D11ShaderResourceView* inputs[]={image.Get(),base.Get(),mask.Get()};
        context->CSSetShaderResources(0,3,inputs);
        ID3D11UnorderedAccessView* output=flatWrite.Get();context->CSSetUnorderedAccessViews(0,1,&output,nullptr);
        context->CSSetShader(place.Get(),nullptr,0);
        context->Dispatch((data.width+7)/8,(data.height+7)/8,1);
        output=nullptr;context->CSSetUnorderedAccessViews(0,1,&output,nullptr);
        context->CopyResource(target.Get(),flat.Get());
        if (data.groups) {
            context->CopyResource(padded.Get(),flat.Get());
            ID3D11ShaderResourceView* reads[]={flatRead.Get(),groups.Get(),donors.Get()};
            context->CSSetShaderResources(3,3,reads);
            output=paddedWrite.Get();context->CSSetUnorderedAccessViews(0,1,&output,nullptr);
            context->CSSetShader(pad.Get(),nullptr,0);
            UINT threads=(data.groups+63)/64;
            // Group dimensions above 65535 use the second dispatch dimension.
            context->Dispatch(std::min(65535u,threads),(threads+65534)/65535,1);
            output=nullptr;context->CSSetUnorderedAccessViews(0,1,&output,nullptr);
            context->CopyResource(paddedTarget.Get(),padded.Get());
        }
        status.store(1);
    }
};
using OverlayOwner=std::shared_ptr<OverlayPlacement>;
struct OverlayFrame {OverlayOwner owner;OverlayTransform transform;};
std::mutex overlayFrameMutex;
std::unordered_map<int,OverlayFrame> overlayFrames;
int overlayTicket=0;
void __stdcall DrawOverlayFrame(int ticket) {
    OverlayFrame frame;
    {
        std::lock_guard<std::mutex> lock(overlayFrameMutex);
        auto it=overlayFrames.find(ticket);if(it==overlayFrames.end())return;
        frame=std::move(it->second);overlayFrames.erase(it);
    }
    try {frame.owner->Frame(frame.transform);}
    catch(const std::exception& e){frame.owner->error=e.what();frame.owner->status.store(-1);}
    catch(...){frame.owner->status.store(-1);}
}
}
CFMP_API void* __cdecl CFMP_NewOverlayPlacement(ID3D11Texture2D* target,ID3D11Texture2D* paddedTarget,int w,int h,
    const uint8_t* pixels,int iw,int ih,const uint8_t* base,const uint8_t* mask,const UINT* seams,int seamCount) try {
    if(!target||!pixels||w<1||h<1||w>4096||h>4096||iw<1||ih<1||iw>8192||ih>8192||
       seamCount<0||(seamCount && (!paddedTarget||!seams)))return nullptr;
    auto p=std::make_shared<OverlayPlacement>();
    p->data.width=w;p->data.height=h;p->data.imageWidth=iw;p->data.imageHeight=ih;
    p->target=target;p->paddedTarget=paddedTarget;
    p->imageBytes.assign(pixels,pixels+(size_t)iw*ih*4);
    if(base)p->baseBytes.assign(base,base+(size_t)w*h*4);
    if(mask)p->maskBytes.assign(mask,mask+(size_t)w*h);
    if(seamCount)p->seamPairs.assign(seams,seams+(size_t)seamCount*2);
    return new OverlayOwner(std::move(p));
} catch(const std::exception& e){overlayCreateError=e.what();return nullptr;} catch(...) {return nullptr;}
CFMP_API const char* __cdecl CFMP_OverlayCreateError(){return overlayCreateError.c_str();}
CFMP_API void __cdecl CFMP_FreeOverlayPlacement(OverlayOwner* p){delete p;}
CFMP_API void* __cdecl CFMP_OverlayRenderEvent(){return (void*)&DrawOverlayFrame;}
CFMP_API int __cdecl CFMP_QueueOverlayPlacement(OverlayOwner* p,const OverlayTransform* transform) try {
    if(!p||!transform)return -1;
    if((*p)->status.load()<0){overlayCreateError=(*p)->error;return -1;}
    std::lock_guard<std::mutex> lock(overlayFrameMutex);
    if(overlayFrames.size()>=256)return -1;
    do {overlayTicket=overlayTicket==INT_MAX?1:overlayTicket+1;} while(overlayFrames.count(overlayTicket));
    overlayFrames.emplace(overlayTicket,OverlayFrame{*p,*transform});
    return overlayTicket;
} catch(...) {return -1;}

CFMP_API int __cdecl CFMP_OverlayStatus(OverlayOwner* p){return p?(*p)->status.load():-1;}
