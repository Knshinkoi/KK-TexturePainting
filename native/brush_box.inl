// A box needs neither paint layers nor a brush context. Keep the GPU work
// and nonblocking readback together in a short-lived, cancellable ticket.
#include <BoxModel.h>
#include <BoxCanvas.h>
#include <atomic>
namespace {
using BoxSpan=CfmpBoxSpan;
using BoxReceiver=CfmpBoxReceiver;
using BoxDepth=CfmpBoxDepth;
using BoxView=CfmpBoxView;
struct BoxParams {
    BoxView view;
    int firstGroup,wordCount,rectCount,width,height,hasUI,weighted,rects[16];
    float paintRect[4],softness;uint32_t customFalloff,reserved[2];
    float falloff[64][4];
};
static_assert(sizeof(BoxSpan)==24 && sizeof(BoxReceiver)==160 && sizeof(BoxDepth)==80 && sizeof(BoxParams)==1184,"Box packet layouts");
struct BoxPacket {
    std::vector<BoxSpan> spans;
    std::vector<BoxReceiver> receivers;
    std::vector<BoxDepth> depth;
    std::vector<int> starts,indices;
    std::vector<CfmpAlphaMap> maps;
    std::vector<uint32_t> alpha,ui;
};
struct BoxTicket {
    enum Stage { Queued, Reading, Ready, Failed };
    std::atomic<Stage> stage{Queued};
    BoxParams params{};
    int pixelCount=0;
    std::unique_ptr<BoxPacket> model;
    ComPtr<ID3D11Resource> anchor;
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<ID3D11Buffer> staging;
    std::vector<uint32_t> words;
};
std::mutex boxMutex;
std::unordered_map<int,std::shared_ptr<BoxTicket>> boxTickets;
int nextBox=1;
int PublishBox(const std::shared_ptr<BoxTicket>& ticket) {
    std::lock_guard<std::mutex> lock(boxMutex);
    if(boxTickets.size()>=4)return -2;
    int id;
    do {id=nextBox;nextBox=nextBox==INT_MAX?1:nextBox+1;}while(boxTickets.count(id));
    boxTickets.emplace(id,ticket);
    return id;
}
template<typename T>
void BoxAssign(std::vector<T>& storage,const T* data,int count){
    if(count)storage.assign(data,data+count);
}
void BoxBytes(std::vector<uint32_t>& storage,const uint8_t* bytes,int count){
    if(!count)return;
    storage.resize((count+3)/4);
    memcpy(storage.data(),bytes,count);
}
template<typename T>
Buffer BoxBuffer(D3D11Context& gpu,const std::vector<T>& data){
    return data.empty()?Buffer():gpu.Structured(sizeof(T),data.size(),data.data(),false);
}
void StartBox(BoxTicket& t){
    D3D11Context gpu(t.anchor.Get());
    auto ctx=gpu.context.Get();
    ContextState restore(ctx);
    ComPtr<ID3D11ComputeShader> shader;
    Check(gpu.device->CreateComputeShader(t.model?BoxModelBytes:BoxCanvasBytes,
        t.model?sizeof(BoxModelBytes):sizeof(BoxCanvasBytes),nullptr,&shader),"Create rectangle shader");
    Buffer output=gpu.Structured(4,t.params.wordCount,nullptr,true);
    std::array<Buffer,8> inputs;
    int groups=(t.params.wordCount+63)/64;
    if(t.model){
        auto& p=*t.model;
        inputs={BoxBuffer(gpu,p.spans),BoxBuffer(gpu,p.receivers),BoxBuffer(gpu,p.depth),BoxBuffer(gpu,p.starts),
            BoxBuffer(gpu,p.indices),BoxBuffer(gpu,p.maps),BoxBuffer(gpu,p.alpha),BoxBuffer(gpu,p.ui)};
        groups=(int)p.spans.size();
        const UINT zeros[4]={};
        ctx->ClearUnorderedAccessViewUint(output.uav.Get(),zeros);
    }
    D3D11_BUFFER_DESC desc={};
    desc.ByteWidth=output.bytes;
    desc.Usage=D3D11_USAGE_STAGING;
    desc.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
    Check(gpu.device->CreateBuffer(&desc,nullptr,&t.staging),"Create rectangle staging buffer");
    auto constants=gpu.Constants(sizeof(t.params),&t.params);
    ID3D11ShaderResourceView* srv[8]={};
    for(size_t i=0;i<inputs.size();++i)srv[i]=inputs[i].srv.Get();
    ctx->CSSetShaderResources(0,8,srv);
    ctx->CSSetUnorderedAccessViews(0,1,output.uav.GetAddressOf(),nullptr);
    ctx->CSSetConstantBuffers(0,1,constants.GetAddressOf());
    ctx->CSSetShader(shader.Get(),nullptr,0);
    const int batch=8192;
    for(int first=0;first<groups;first+=batch){
        t.params.firstGroup=first;
        ctx->UpdateSubresource(constants.Get(),0,nullptr,&t.params,0,0);
        ctx->Dispatch(std::min(groups-first,batch),1,1);
    }
    ID3D11UnorderedAccessView* unused=nullptr;
    ctx->CSSetUnorderedAccessViews(0,1,&unused,nullptr);
    ctx->CopyResource(t.staging.Get(),output.resource.Get());
    t.context=gpu.context;
    t.model.reset();
    t.stage=BoxTicket::Reading;
}
void PollBox(BoxTicket& t){
    t.words.resize(t.params.wordCount);
    D3D11_MAPPED_SUBRESOURCE mapped={};
    HRESULT hr=t.context->Map(t.staging.Get(),0,D3D11_MAP_READ,D3D11_MAP_FLAG_DO_NOT_WAIT,&mapped);
    if(hr==DXGI_ERROR_WAS_STILL_DRAWING)return;
    Check(hr,"Read rectangle selection");
    memcpy(t.words.data(),mapped.pData,t.words.size()*4);
    t.context->Unmap(t.staging.Get(),0);
    t.staging.Reset(); t.context.Reset(); t.anchor.Reset();
    t.stage=BoxTicket::Ready;
}
}
static void ProcessBrushBoxes(){
    // A cancellation can release its ticket while the render thread retains
    // a local reference. GPU resources outlive that draw and no result is applied.
    std::array<std::shared_ptr<BoxTicket>,4> active;
    size_t n=0;
    {std::lock_guard<std::mutex> lock(boxMutex);
     for(auto& entry:boxTickets)active[n++]=entry.second;}
    for(size_t i=0;i<n;++i){
        auto& t=*active[i];
        try{
            if(t.stage==BoxTicket::Queued)StartBox(t);
            if(t.stage==BoxTicket::Reading)PollBox(t);
        }catch(...){t.stage=BoxTicket::Failed;}
    }
}
CFMP_API int __cdecl CFMP_GetBrushBoxVersion(){return 1;}
CFMP_API int __cdecl CFMP_BrushBoxCanvas(void* anchor,int width,int height,const int* rects,int count)try{
    if(!anchor||width<1||height<1||width>16384||height>16384||count<0||count>4||(count&&!rects))return -1;
    auto t=std::make_shared<BoxTicket>();
    t->anchor=(ID3D11Resource*)anchor;
    t->pixelCount=width*height;
    auto& p=t->params;
    p.width=width;p.height=height;p.rectCount=count;p.wordCount=(t->pixelCount+31)/32;
    for(int i=0;i<count;++i){
        const int* r=rects+4*i;
        if(r[0]<0||r[1]<0||r[0]>r[2]||r[1]>r[3]||r[2]>=width||r[3]>=height)return -1;
    }
    if(count)memcpy(p.rects,rects,16*count);
    return PublishBox(t);
}catch(...){return -1;}
static int SubmitModelBox(void* anchor,const BoxView* view,int wordCount,
    const BoxSpan* spans,int spanCount,const BoxReceiver* receivers,int receiverCount,const BoxDepth* depth,int depthCount,
    const int* starts,int startCount,const int* indices,int indexCount,const CfmpAlphaMap* maps,int mapCount,
    const uint8_t* alpha,int alphaBytes,const uint8_t* ui,int uiBytes,const CfmpBoxPaintView* paint)try{
    const int pixelsPerWord=paint?4:32;
    if(!anchor||!view||wordCount<1||wordCount>(paint?67108864:8388608)||
       !starts||view->columns<1||view->rows<1||(int64_t)view->columns*view->rows+1!=startCount||
       view->uiWidth<1||view->uiHeight<1||view->uiWidth>32768||view->uiHeight>32768||
       spanCount<0||spanCount>2097152||(!spans&&spanCount)||receiverCount<0||receiverCount>1048576||(!receivers&&receiverCount)||
       depthCount<0||depthCount>2097152||(!depth&&depthCount)||indexCount<0||indexCount>32*1024*1024||(!indices&&indexCount)||
       startCount<1||startCount>4194304||mapCount<0||mapCount>65536||(!maps&&mapCount)||
       alphaBytes<0||alphaBytes>128*1024*1024||(!alpha&&alphaBytes)||uiBytes<0||(!ui&&uiBytes)||
       (uiBytes && uiBytes!=((int64_t)view->uiWidth*view->uiHeight+7)/8))return -1;
    if(starts[0]!=0||starts[startCount-1]!=indexCount)return -1;
    for(int i=1;i<startCount;++i)if(starts[i]<starts[i-1])return -1;
    for(int i=0;i<indexCount;++i)if(indices[i]<0||indices[i]>=depthCount)return -1;
    for(int i=0;i<mapCount;++i){
        auto& m=maps[i];
        if(m.width<=0||m.height<=0||m.offset<0||(int64_t)m.offset+(int64_t)m.width*m.height>alphaBytes)return -1;
    }
    for(int i=0;i<depthCount;++i)if(depth[i].map<0||depth[i].map>mapCount)return -1;
    for(int i=0;i<receiverCount;++i){
        auto& r=receivers[i];
        if(r.map<0||r.map>mapCount||r.width<1||r.height<1||r.width>16384||r.height>16384||
           r.wordOffset<0||r.wordOffset+(int64_t(r.width)*r.height+pixelsPerWord-1)/pixelsPerWord>wordCount)return -1;
    }
    for(int i=0;i<spanCount;++i){
        auto& s=spans[i];
        if(s.receiver<0||s.receiver>=receiverCount||s.count<1||s.count>64||s.x>INT_MAX-s.count)return -1;
    }
    auto t=std::make_shared<BoxTicket>();
    t->anchor=(ID3D11Resource*)anchor; t->pixelCount=wordCount*pixelsPerWord;
    if(paint){
        t->params.weighted=1;t->params.softness=paint->softness;
        if(auto curve=CurrentFalloff()){t->params.customFalloff=1;memcpy(t->params.falloff,curve->table,sizeof(curve->table));}
        auto rect=t->params.paintRect;rect[0]=paint->x0;rect[1]=paint->y0;rect[2]=paint->x1;rect[3]=paint->y1;
    }
    t->params.view=*view;t->params.wordCount=wordCount;t->params.hasUI=uiBytes!=0;
    auto p=std::make_unique<BoxPacket>();
    BoxAssign(p->spans,spans,spanCount);BoxAssign(p->receivers,receivers,receiverCount);
    BoxAssign(p->depth,depth,depthCount);BoxAssign(p->starts,starts,startCount);BoxAssign(p->indices,indices,indexCount);
    BoxAssign(p->maps,maps,mapCount);BoxBytes(p->alpha,alpha,alphaBytes);BoxBytes(p->ui,ui,uiBytes);
    t->model=std::move(p);
    return PublishBox(t);
}catch(...){return -1;}
CFMP_API int __cdecl CFMP_BrushBoxModel(void* anchor,const BoxView* view,int wordCount,
    const BoxSpan* spans,int spanCount,const BoxReceiver* receivers,int receiverCount,const BoxDepth* depth,int depthCount,
    const int* starts,int startCount,const int* indices,int indexCount,const CfmpAlphaMap* maps,int mapCount,
    const uint8_t* alpha,int alphaBytes,const uint8_t* ui,int uiBytes){
    return SubmitModelBox(anchor,view,wordCount,spans,spanCount,receivers,receiverCount,depth,depthCount,starts,startCount,indices,indexCount,maps,mapCount,alpha,alphaBytes,ui,uiBytes,nullptr);
}
CFMP_API int __cdecl CFMP_BrushBoxPaint(void* anchor,const CfmpBoxPaintView* view,int wordCount,
    const BoxSpan* spans,int spanCount,const BoxReceiver* receivers,int receiverCount,const BoxDepth* depth,int depthCount,
    const int* starts,int startCount,const int* indices,int indexCount,const CfmpAlphaMap* maps,int mapCount,
    const uint8_t* alpha,int alphaBytes,const uint8_t* ui,int uiBytes){
    if (!view || !(view->softness > 0 && view->softness <= 2 && view->x0 < view->x1 && view->y0 < view->y1)) return -1;
    return SubmitModelBox(anchor,&view->view,wordCount,spans,spanCount,receivers,receiverCount,depth,depthCount,starts,startCount,indices,indexCount,maps,mapCount,alpha,alphaBytes,ui,uiBytes,view);
}
CFMP_API int __cdecl CFMP_BrushBoxRead(int id,uint8_t* result,int size)try{
    std::shared_ptr<BoxTicket> t;
    {std::lock_guard<std::mutex> lock(boxMutex);auto it=boxTickets.find(id);if(it==boxTickets.end())return -1;t=it->second;}
    if(!result||size!=t->pixelCount||t->stage==BoxTicket::Failed)return -1;
    if(t->stage!=BoxTicket::Ready)return 0;
    if(t->params.weighted){memcpy(result,t->words.data(),size);return 1;}
    static const auto expansion=[]{
        std::array<std::array<uint8_t,8>,256> values{};
        for(int i=0;i<256;++i)for(int j=0;j<8;++j)values[i][j]=(i&(1<<j))?255:0;
        return values;
    }();
    const uint8_t* packed=reinterpret_cast<const uint8_t*>(t->words.data());
    for(int i=0;i<size/8;++i)memcpy(result+i*8,expansion[packed[i]].data(),8);
    if(size%8)memcpy(result+(size&~7),expansion[packed[size/8]].data(),size%8);
    return 1;
}catch(...){return -1;}
CFMP_API void __cdecl CFMP_BrushBoxRelease(int id){
    std::lock_guard<std::mutex> lock(boxMutex);boxTickets.erase(id);
}
