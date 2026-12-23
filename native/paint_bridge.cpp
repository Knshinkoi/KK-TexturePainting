#define CFMP_BUILD
#include "paint_api.h"
#include "d3d11_support.h"
#include <shader_source.h>
#include <multi_claim_bytes.h>
#include <AlphaClaim.h>
#include <AlphaMultiClaim.h>
#include <MultiSelection.h>
#include <AlphaMultiSelection.h>
#include <LiningClaim.h>
#include <GroupSmearGather.h>
#include <GroupSmearApply.h>
#include <LookupSmear.h>
#include <LookupAlphaSmear.h>
#include <GatherLocatedSmear.h>
#include <ApplyLocatedSmear.h>
#include <AlphaPaint.h>
#include <FlatCanvas.h>
#include <ClonePaint.h>
#include <CloneRead.h>
#include <CloneLocate.h>
#include <CloneResolve.h>
#include <MainClaimTiled.h> // By Claude (2026-11-17b): main paint shaders baked at build time
#include <MainPaintTiled.h>
#include <MainCompose.h>
#include <MainInitializeLayer.h>
#include <MainPadSeams.h>
#include <SkinPad.h>
#include <MainGatherTiles.h>
#include <MainInspect.h>
#include <MainInspectModel.h>
#include <GuideVisibility.h>
#include <MainSelectionPicture.h> // By Claude (2026-11-18b)
#include <algorithm>
#include <cstring>
#include <array>
#include <cmath>
#include <deque>
#include <memory>
#include <mutex>
#include <unordered_map>
#include <functional>
using namespace gpu_prototype;
static void ProcessBrushBoxes();
static_assert(sizeof(CfmpTriangle)==128,"Triangle ABI");
static_assert(sizeof(CfmpSurfaceTriangle)==64,"Surface ABI");
static_assert(sizeof(CfmpParams)==144,"Params ABI");
static_assert(sizeof(CfmpStatus)==48,"Status ABI");
static_assert(sizeof(CfmpCloneFace)==32 && sizeof(CfmpCloneView)==192,"Clone ABI");
static_assert(sizeof(CfmpSmearTap)==24 && sizeof(CfmpSmearGroup)==24,"Grouped Smear ABI");
static_assert(sizeof(CfmpLookupFace)==72 && sizeof(CfmpLookupWord)==8 && sizeof(CfmpLookupChart)==28 && sizeof(CfmpLookupBatch)==176,"Smear lookup ABI");
static_assert(sizeof(CfmpAlphaFace)==28 && sizeof(CfmpAlphaMap)==20,"Alpha geometry ABI");
namespace {
constexpr int MaxQueue=256,MaxDimension=4096,TileBytes=8192;
constexpr int MaxAlphaMaskBytes=512*1024*1024;
// Bound transient queue and GPU scratch memory independently of document size.
constexpr int MaxSmearTaps=4*1024*1024, MaxQueuedSmearTaps=2*MaxSmearTaps;
size_t queuedSmearTaps=0;
enum class Kind {Create,Reset,Geometry,Shape,Selection,Seams,Transparency,Inspection,Begin,Dab,Commit,Cancel,Release,Refit,TexelMask,SelectionTarget,SelectDab,SelectionRead,SelectionLook,CloneSource,GuideVisibility,LayerInfo,RewindDrawing}; // By Claude (2026-11-18a): last three = brush selection
struct LookupRange {uint32_t first,count;};
// By Claude (0.50.277): the painter's own soft-edge curve. Each queued brush mark keeps the
// curve it was made with. Null means the built-in smooth fade.
struct FalloffCurve {float table[64][4]={};};
struct SmearCommand {
 std::shared_ptr<const FalloffCurve> falloff;
 std::vector<int> contexts, strokes;
 std::vector<CfmpSmearGroup> groups;
 std::vector<CfmpSmearTap> taps;
 std::vector<CfmpLookupFace> faces;
 std::vector<CfmpLookupWord> words;
 std::vector<CfmpLookupBatch> batches;
 std::vector<CfmpTriangle> receivers;
 std::vector<CfmpLookupChart> chart;
 std::vector<LookupRange> chartRanges;
 std::vector<uint32_t> chartIndices;
 unsigned gridSide=0;
 size_t reservedTaps=0,lookupSlots=0;
};
static_assert(sizeof(CfmpDrawing)==48,"Drawing ABI");
struct Command {
 CfmpDrawing drawing={};
 Kind kind;bool colorShape=false;int id=0,sequence=0,stroke=0,width=0,height=0,srgb=0,active=0;
 ComPtr<ID3D11Resource> anchor;
 std::vector<unsigned char> bytes,tileBytes;
 std::vector<CfmpLayerInfo> layers;std::vector<int32_t> indices;
 std::vector<CfmpTriangle> triangles;std::vector<CfmpSurfaceTriangle> surface;
 std::vector<CfmpAlphaFace> alphaFaces;std::vector<CfmpAlphaMap> alphaMaps;
 std::vector<uint32_t> pairs;CfmpParams parameters={};
 std::vector<CfmpCloneFace> cloneFaces;CfmpCloneView cloneView={};
 std::unique_ptr<SmearCommand> groupedSmear;
 std::shared_ptr<const FalloffCurve> falloff;
};
struct State;
struct Record {
 int width=0,height=0,producerStroke=0;bool producerOpen=false,released=false;
 int releaseSequence=0;
 CfmpStatus status={};std::string error;std::unique_ptr<State> gpu;
 std::vector<int32_t> keys;std::vector<unsigned char> tiles;
 std::unordered_map<int,int> cancellations;
 void* preview=nullptr;void* transparency=nullptr;void* inspection=nullptr;void* selectionPicture=nullptr; // By Claude (2026-11-18b): + selection picture
 void* modelInspection=nullptr;
 void* guideVisibility=nullptr;
 std::vector<uint32_t> selectionWords;int selectionSequence=0; // By Claude (2026-11-18a): newest finished brush-selection copy
};
std::mutex queueMutex,renderMutex;std::deque<Command> queue;
std::shared_ptr<const FalloffCurve> currentFalloff; // guarded by queueMutex
std::shared_ptr<const FalloffCurve> CurrentFalloff(){std::lock_guard<std::mutex> lock(queueMutex);return currentFalloff;}
std::unordered_map<int,std::shared_ptr<Record>> records;
// Bytecode is device-independent and immutable for this DLL. Compiling once
// avoids repeating the shader compiler work for layers and linked textures.
std::unordered_map<std::string,ComPtr<ID3DBlob>> shaderBytecode;
int nextId=1,nextSequence=1;
class ContextState {
 ID3D11DeviceContext* context;ID3D11ComputeShader* shader=nullptr;
 ID3D11ClassInstance* instances[256]={};UINT instanceCount=256;
 ID3D11Buffer* constant[2]={};ID3D11UnorderedAccessView* uavs[8]={};
 ID3D11ShaderResourceView* views[6][128]={};
public:
 explicit ContextState(ID3D11DeviceContext* value):context(value){
  context->CSGetShader(&shader,instances,&instanceCount);context->CSGetConstantBuffers(0,2,constant);context->CSGetUnorderedAccessViews(0,8,uavs);
  context->VSGetShaderResources(0,128,views[0]);context->PSGetShaderResources(0,128,views[1]);context->GSGetShaderResources(0,128,views[2]);context->HSGetShaderResources(0,128,views[3]);context->DSGetShaderResources(0,128,views[4]);context->CSGetShaderResources(0,128,views[5]);
 }
 ~ContextState(){
  ID3D11UnorderedAccessView* nu[8]={};ID3D11ShaderResourceView* ns[128]={};context->CSSetUnorderedAccessViews(0,8,nu,nullptr);context->CSSetShaderResources(0,128,ns);
  context->CSSetShader(shader,instances,instanceCount);context->CSSetConstantBuffers(0,2,constant);context->CSSetUnorderedAccessViews(0,8,uavs,nullptr);
  context->VSSetShaderResources(0,128,views[0]);context->PSSetShaderResources(0,128,views[1]);context->GSSetShaderResources(0,128,views[2]);context->HSSetShaderResources(0,128,views[3]);context->DSSetShaderResources(0,128,views[4]);context->CSSetShaderResources(0,128,views[5]);
  if(shader)shader->Release();for(auto b:constant)if(b)b->Release();for(UINT i=0;i<instanceCount;i++)if(instances[i])instances[i]->Release();for(auto v:uavs)if(v)v->Release();for(auto& stage:views)for(auto v:stage)if(v)v->Release();
 }
};
struct BvhNode {float lo[3];uint32_t escape;float hi[3];uint32_t first,count,pad0,pad1,pad2;};
static_assert(sizeof(BvhNode)==48,"BVH ABI");
struct Constants {CfmpParams brush;uint32_t layers,active,columns,mips,seams,surface,bvh,jobOffset,transparency,fullPadding,unused0,unused1;uint32_t flatRect[4],ownerBase,modelDirtyBit,alignment[2]; CfmpDrawing drawing;uint32_t falloffInfo[4];float falloff[64][4];};
static_assert(sizeof(Constants)==1312,"Constants ABI");
struct Job {uint32_t triangle,start;};
struct PreviewResource {ComPtr<ID3D11Texture2D> texture;ComPtr<ID3D11ShaderResourceView> srv;ComPtr<ID3D11UnorderedAccessView> uav;};
std::shared_ptr<Record> FindLocked(int id);
struct State {
 ComPtr<ID3D11Device> device;ComPtr<ID3D11DeviceContext> context;ComPtr<ID3D11Resource> anchor;
 ComPtr<ID3D11ComputeShader> claim,multiClaim,paint,compose,initialize,padding,gather,inspect;
 ComPtr<ID3D11ComputeShader> multiSelection,alphaMultiSelection;
 ComPtr<ID3D11ComputeShader> alphaClaim,alphaMultiClaim,alphaPaint,flatCanvas,liningClaim;
 ComPtr<ID3D11ComputeShader> smearGather,smearApply;
 Buffer smearTaps,smearResults;
 ComPtr<ID3D11ComputeShader> lookup,lookupAlpha,lookupGather,lookupApply;
 ComPtr<ID3D11Buffer> lookupCB;
 Buffer lookupFaces,lookupWords,lookupChart,lookupReceiver,lookupLocations,lookupGrid,lookupEntries;
 std::vector<int> lookupContexts,lookupSources;
 int lookupStroke=0,lookupFaceCount=0;
 void ClearLookup(){
  lookupFaces=Buffer();lookupWords=Buffer();lookupContexts.clear();lookupSources.clear();lookupStroke=lookupFaceCount=0;
 }
 Buffer alphaFaces,alphaMaps,alphaBytes;
 Buffer cloneFaces,cloneView,cloneAddresses,cloneInk,clonePixelCache;
 UINT cloneBatch=0;
 void InvalidateClonePixels(){
  if(clonePixelCache.resource){const UINT zero[4]={};context->ClearUnorderedAccessViewUint(clonePixelCache.uav.Get(),zero);}
  cloneBatch=0;
 }
 ComPtr<ID3D11ComputeShader> cloneLocateShader,cloneResolveShader,cloneReadShader,clonePaintShader;
 std::vector<int> cloneDonors;
 void ClearClone(){cloneDonors.clear();cloneFaces=Buffer();cloneView=Buffer();cloneAddresses=Buffer();cloneInk=Buffer();clonePixelCache=Buffer();cloneBatch=0;}
 void SetClone(const Command& c){
  ClearClone();
  if(!c.cloneFaces.empty())cloneFaces=Make(sizeof(CfmpCloneFace),c.cloneFaces.size(),c.cloneFaces.data(),false);
  cloneView=Make(16,12,&c.cloneView,false);cloneDonors=c.indices;
  if(!cloneLocateShader)Check(device->CreateComputeShader(CloneLocateBytes,sizeof(CloneLocateBytes),nullptr,&cloneLocateShader),"Create clone locator");
  if(!c.cloneFaces.empty() && !cloneResolveShader)Check(device->CreateComputeShader(CloneResolveBytes,sizeof(CloneResolveBytes),nullptr,&cloneResolveShader),"Create clone address resolver");
  if(!cloneReadShader)Check(device->CreateComputeShader(CloneReadBytes,sizeof(CloneReadBytes),nullptr,&cloneReadShader),"Create clone sampler");
  if(!clonePaintShader)Check(device->CreateComputeShader(ClonePaintBytes,sizeof(ClonePaintBytes),nullptr,&clonePaintShader),"Create clone painter");
 }
 void ClonePaint(size_t jobsCount){
  // Bound transient storage even for very large UV footprints. All donors finish reading
  // before this batch writes, including when the source and destination are the same GPU image.
  const UINT batch=256,slots=(UINT)std::min<size_t>(jobsCount,batch)*256;
  if(cloneAddresses.bytes<slots*16){cloneAddresses=Make(16,slots,nullptr,true);cloneInk=Make(8,slots,nullptr,true);}
  std::vector<std::shared_ptr<Record>> sources;
  sources.reserve(cloneDonors.size());
  {
   std::lock_guard<std::mutex> guard(queueMutex);
   for(int id:cloneDonors){
    auto record=FindLocked(id);
    if(!record || !record->gpu || !record->gpu->ready || record->gpu->device.Get()!=device.Get())
     throw std::runtime_error("Clone source texture is unavailable.");
    sources.push_back(record);
   }
  }
  for(UINT offset=0;offset<jobsCount;offset+=batch){
   UINT groups=(UINT)std::min<size_t>(batch,jobsCount-offset);constants.jobOffset=offset;
   const UINT zero[4]={};context->ClearUnorderedAccessViewUint(cloneInk.uav.Get(),zero);
   bool model=cloneFaces.resource!=nullptr;
   if(model){
    if(!clonePixelCache.resource){clonePixelCache=Make(24,256*256,nullptr,true);InvalidateClonePixels();}
    if(cloneBatch==UINT_MAX)InvalidateClonePixels();
    constants.unused1=++cloneBatch;
   }
   Bind();ID3D11ShaderResourceView* geom[]={cloneFaces.srv.Get(),cloneView.srv.Get()};context->CSSetShaderResources(22,2,geom);
   ID3D11UnorderedAccessView* addresses=cloneAddresses.uav.Get();context->CSSetUnorderedAccessViews(7,1,&addresses,nullptr);
   ID3D11UnorderedAccessView* pixelCache=clonePixelCache.uav.Get();
   context->CSSetUnorderedAccessViews(6,1,&pixelCache,nullptr);
   context->CSSetShader(cloneLocateShader.Get(),nullptr,0);context->Dispatch(groups,1,1);
   if(model){
    context->CSSetShader(cloneResolveShader.Get(),nullptr,0);context->Dispatch(groups,1,1);
   }
   Unbind();
   for(size_t i=0;i<sources.size();i++){
    State& donor=*sources[i]->gpu;
    auto old=donor.constants;
    donor.constants.brush.width=donor.width;
    donor.constants.brush.height=donor.height;
    donor.constants.unused0=donor.open ? 1u : 0u; // Only an open donor has a current before-stroke snapshot.
    donor.constants.unused1=cloneDonors[i];
    donor.Bind();
    donor.constants=old;
    ID3D11ShaderResourceView* input[]={cloneAddresses.srv.Get(),cloneView.srv.Get()};context->CSSetShaderResources(22,2,input);
    ID3D11UnorderedAccessView* ink=cloneInk.uav.Get();context->CSSetUnorderedAccessViews(7,1,&ink,nullptr);
    context->CSSetShader(cloneReadShader.Get(),nullptr,0);context->Dispatch(groups,1,1);Unbind();
   }
   Bind();ID3D11ShaderResourceView* colors=cloneInk.srv.Get();context->CSSetShaderResources(22,1,&colors);
   context->CSSetShader(clonePaintShader.Get(),nullptr,0);context->Dispatch(groups,1,1);Unbind();
  }
 }
 Buffer texelMask; // By Claude (2026-11-15d): Blur's surface texels, one bit each
 // By Claude (2026-11-18a): brush selection bits (one per texel) and their pending copies.
 Buffer selectionBits;std::deque<std::pair<ComPtr<ID3D11Buffer>,int>> selectionReads;std::vector<ComPtr<ID3D11Buffer>> spareReads;
 // By Claude (2026-11-18b): the selection picture (style -1 = none) and whether it needs drawing.
 PreviewResource selectionPicture;ComPtr<ID3D11ComputeShader> pictureShader;int lookStyle=-1;uint32_t lookOutline=0,lookFill=0,lookAlphas=0,lookGrid=0;bool pictureDirty=false;
 Buffer normalBefore; Buffer original,before,active,owners,amounts,composite,triangles,jobs,seams,layerInfo,indices,tiles,surface,bvh,shape,shapeMips,smear,dirty,transparencyBase,pixelSelection;
 Buffer visibility[2];float visibilityView[2][3]={};bool visibilityValid[2]={};int nextVisibility=0;
 ComPtr<ID3D11Buffer> cb;PreviewResource preview,transparencyPreview,inspectionPreview;
 PreviewResource modelInspectionPreview,guideVisibilityPreview;
 ComPtr<ID3D11ComputeShader> guideVisibilityShader;
 bool guideVisibilityPending=false;
 static constexpr uint32_t ChannelDirty=2u, GuideDirty=4u;
 ComPtr<ID3D11ComputeShader> inspectModel;
 bool modelInspectionPending=false,modelInspectionUnavailable=false;
 Constants constants={};int width,height,stroke=0,committed=0,cancelled=0,dabs=0;
 uint32_t previousDabFirst=0,previousDabEnd=0;
 bool normalCaptured=false; bool open=false,ready=false,srgb=false,layerPriorityPadding=false;int inspectionMode=-1;size_t triangleCapacity=0,jobCapacity=0;
 State(ID3D11Resource* value,int w,int h,bool useSrgb):anchor(value),width(w),height(h),srgb(useSrgb){
  anchor->GetDevice(&device);if(!device||device->GetFeatureLevel()<D3D_FEATURE_LEVEL_11_0)throw std::runtime_error("GPU texture painting requires Direct3D 11 feature level 11.0.");
  device->GetImmediateContext(&context);D3D11_FEATURE_DATA_DOUBLES doubles={};Check(device->CheckFeatureSupport(D3D11_FEATURE_DOUBLES,&doubles,sizeof(doubles)),"Check precise brush edges");if(!doubles.DoublePrecisionFloatShaderOps)throw std::runtime_error("This GPU lacks precise brush-edge support.");
  claim=Compile("ClaimTiled");paint=Compile("PaintTiled");compose=Compile("Compose");initialize=Compile("InitializeLayer");padding=Compile("PadSeams");gather=Compile("GatherTiles");inspect=Compile("Inspect");
  size_t count=(size_t)width*height;active=Make(8,count,nullptr,true);before=Make(8,count,nullptr,false);owners=Make(4,count,nullptr,true);amounts=Make(4,count,nullptr,true);composite=Make(4,count,nullptr,true);
  constants.brush.width=width;constants.brush.height=height;constants.columns=(width+31)/32;
  dirty=Make(4,constants.columns*((height+31)/32),nullptr,true);
  const UINT clean[4]={};context->ClearUnorderedAccessViewUint(dirty.uav.Get(),clean);
  D3D11_BUFFER_DESC desc={};desc.ByteWidth=sizeof(Constants);desc.Usage=D3D11_USAGE_DEFAULT;desc.BindFlags=D3D11_BIND_CONSTANT_BUFFER;Check(device->CreateBuffer(&desc,nullptr,&cb),"Create brush constants");
  preview=Texture();
 }
 ComPtr<ID3D11ComputeShader> Compile(const char* entry){
  // By Claude (2026-11-17b): use the shader baked at build time; no runtime compile.
  struct Baked{const char* name;const void* code;size_t size;};
  static const Baked baked[]={{"ClaimTiled",MainClaimTiledBytecode,sizeof(MainClaimTiledBytecode)},{"PaintTiled",MainPaintTiledBytecode,sizeof(MainPaintTiledBytecode)},
   {"Compose",MainComposeBytecode,sizeof(MainComposeBytecode)},{"InitializeLayer",MainInitializeLayerBytecode,sizeof(MainInitializeLayerBytecode)},
   {"PadSeams",MainPadSeamsBytecode,sizeof(MainPadSeamsBytecode)},{"GatherTiles",MainGatherTilesBytecode,sizeof(MainGatherTilesBytecode)},{"SelectionPicture",MainSelectionPictureBytecode,sizeof(MainSelectionPictureBytecode)},{"Inspect",MainInspectBytecode,sizeof(MainInspectBytecode)}};
  for(const auto& item:baked)if(std::strcmp(item.name,entry)==0){ComPtr<ID3D11ComputeShader> made;Check(device->CreateComputeShader(item.code,item.size,nullptr,&made),"Create paint shader");return made;}
  ComPtr<ID3DBlob> bytes,errors;auto cached=shaderBytecode.find(entry);
  if(cached!=shaderBytecode.end())bytes=cached->second;
  else{HRESULT hr=D3DCompile(ShaderSource,sizeof(ShaderSource)-1,"ClothingFitPaintGpu",nullptr,nullptr,entry,"cs_5_0",D3DCOMPILE_ENABLE_STRICTNESS|D3DCOMPILE_IEEE_STRICTNESS|D3DCOMPILE_OPTIMIZATION_LEVEL3,0,&bytes,&errors);
   if(FAILED(hr))throw std::runtime_error(std::string("GPU paint shader: ")+(errors?std::string((const char*)errors->GetBufferPointer(),errors->GetBufferSize()):"compile error"));shaderBytecode.emplace(entry,bytes);}
  ComPtr<ID3D11ComputeShader> result;Check(device->CreateComputeShader(bytes->GetBufferPointer(),bytes->GetBufferSize(),nullptr,&result),"Create paint shader");return result;
 }
 Buffer Make(UINT stride,size_t count,const void* data,bool writable){
  if(!count||count>UINT_MAX/stride)throw std::runtime_error("Invalid GPU buffer size.");Buffer result;result.bytes=(UINT)(stride*count);
  D3D11_BUFFER_DESC desc={};desc.ByteWidth=result.bytes;desc.Usage=D3D11_USAGE_DEFAULT;desc.BindFlags=D3D11_BIND_SHADER_RESOURCE|(writable?D3D11_BIND_UNORDERED_ACCESS:0);desc.MiscFlags=D3D11_RESOURCE_MISC_BUFFER_STRUCTURED;desc.StructureByteStride=stride;
  D3D11_SUBRESOURCE_DATA initial={};initial.pSysMem=data;Check(device->CreateBuffer(&desc,data?&initial:nullptr,&result.resource),"Allocate paint buffer");
  D3D11_SHADER_RESOURCE_VIEW_DESC srv={};srv.Format=DXGI_FORMAT_UNKNOWN;srv.ViewDimension=D3D11_SRV_DIMENSION_BUFFER;srv.Buffer.NumElements=(UINT)count;Check(device->CreateShaderResourceView(result.resource.Get(),&srv,&result.srv),"Create paint buffer view");
  if(writable){D3D11_UNORDERED_ACCESS_VIEW_DESC uav={};uav.Format=DXGI_FORMAT_UNKNOWN;uav.ViewDimension=D3D11_UAV_DIMENSION_BUFFER;uav.Buffer.NumElements=(UINT)count;Check(device->CreateUnorderedAccessView(result.resource.Get(),&uav,&result.uav),"Create writable paint buffer");}return result;
 }
 PreviewResource Texture(bool thumbnail=false,bool linear=false,bool optional=false){
  PreviewResource result;D3D11_TEXTURE2D_DESC desc={};desc.Width=thumbnail?256:width;desc.Height=thumbnail?256:height;desc.MipLevels=1;desc.ArraySize=1;desc.Format=DXGI_FORMAT_R8G8B8A8_TYPELESS;desc.SampleDesc.Count=1;desc.Usage=D3D11_USAGE_DEFAULT;desc.BindFlags=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_UNORDERED_ACCESS;
  auto allocated=[&](HRESULT hr,const char* operation){
   if(optional&&hr==E_OUTOFMEMORY)return false;
   Check(hr,operation);return true;
  };
  if(!allocated(device->CreateTexture2D(&desc,nullptr,&result.texture),"Create live paint preview"))return {};
  D3D11_SHADER_RESOURCE_VIEW_DESC srv={};srv.Format=srgb&&!thumbnail&&!linear?DXGI_FORMAT_R8G8B8A8_UNORM_SRGB:DXGI_FORMAT_R8G8B8A8_UNORM;srv.ViewDimension=D3D11_SRV_DIMENSION_TEXTURE2D;srv.Texture2D.MipLevels=1;
  if(!allocated(device->CreateShaderResourceView(result.texture.Get(),&srv,&result.srv),"Create live preview view"))return {};
  D3D11_UNORDERED_ACCESS_VIEW_DESC uav={};uav.Format=DXGI_FORMAT_R8G8B8A8_UNORM;uav.ViewDimension=D3D11_UAV_DIMENSION_TEXTURE2D;
  if(!allocated(device->CreateUnorderedAccessView(result.texture.Get(),&uav,&result.uav),"Create live preview output"))return {};
  return result;
 }
 void Upload(const Buffer& buffer,const void* data,size_t bytes){D3D11_BOX box={0,0,0,(UINT)bytes,1,1};context->UpdateSubresource(buffer.resource.Get(),0,&box,data,0,0);}
 void UseFalloff(const FalloffCurve* curve){
  constants.falloffInfo[0]=curve?1u:0u;
  if(curve)memcpy(constants.falloff,curve->table,sizeof(curve->table));
 }
 void BindConstants(const Constants& values){
  context->UpdateSubresource(cb.Get(),0,nullptr,&values,0,0);ID3D11Buffer* b=cb.Get();context->CSSetConstantBuffers(0,1,&b);
 }
 void Bind(const Constants* overrideValues=nullptr){
  BindConstants(overrideValues?*overrideValues:constants);
  ID3D11ShaderResourceView* srvs[]={triangles.srv.Get(),before.srv.Get(),original.srv.Get(),jobs.srv.Get(),seams.srv.Get(),layerInfo.srv.Get(),indices.srv.Get(),tiles.srv.Get(),surface.srv.Get(),bvh.srv.Get(),shape.srv.Get(),shapeMips.srv.Get(),smear.srv.Get(),transparencyBase.srv.Get(),nullptr,pixelSelection.srv.Get()};context->CSSetShaderResources(0,16,srvs);ID3D11ShaderResourceView* normalView=normalBefore.srv.Get();context->CSSetShaderResources(19,1,&normalView);ID3D11ShaderResourceView* maskView=texelMask.srv.Get();context->CSSetShaderResources(20,1,&maskView);
  if(alphaFaces.resource){ID3D11ShaderResourceView* masks[]={alphaFaces.srv.Get(),alphaMaps.srv.Get(),alphaBytes.srv.Get()};context->CSSetShaderResources(16,3,masks);}
  ID3D11UnorderedAccessView* uavs[]={owners.uav.Get(),amounts.uav.Get(),active.uav.Get(),composite.uav.Get(),preview.uav.Get(),dirty.uav.Get(),transparencyPreview.uav.Get()};context->CSSetUnorderedAccessViews(0,7,uavs,nullptr);
 }
 void Unbind(){ID3D11ShaderResourceView* srvs[30]={};ID3D11UnorderedAccessView* uavs[8]={};context->CSSetShaderResources(0,30,srvs);context->CSSetUnorderedAccessViews(0,8,uavs,nullptr);}
 void DispatchImage(ID3D11ComputeShader* shader){Bind();context->CSSetShader(shader,nullptr,0);context->Dispatch((width+15)/16,(height+15)/16,1);Unbind();}
 ComPtr<ID3D11ComputeShader> skinPadding;
 bool directSkinStroke=false;
 void Pad(bool full,bool commitSkin=false){
  if(!constants.seams)return;
  bool skin=open && directSkinStroke;
  constants.fullPadding=(full?1u:0u)|(layerPriorityPadding?2u:0u)|(commitSkin?4u:0u);
  Bind();context->CSSetShader(skin?skinPadding.Get():padding.Get(),nullptr,0);
  context->Dispatch((constants.seams+63)/64,1,1);Unbind();
 }
 void FlushGuideVisibility(bool full=false){
  if(!guideVisibilityPreview.texture || (!full && !guideVisibilityPending))return;
  Constants args=constants;
  args.unused0=full?1u:0u;
  args.modelDirtyBit=GuideDirty;
  Bind(&args);
  ID3D11UnorderedAccessView* output=guideVisibilityPreview.uav.Get();
  context->CSSetUnorderedAccessViews(6,1,&output,nullptr);
  context->CSSetShader(guideVisibilityShader.Get(),nullptr,0);
  context->Dispatch(constants.columns,(height+31)/32,1);
  Unbind();
  guideVisibilityPending=false;
 }
 void SetGuideVisibility(bool enabled){
  if(!enabled){
   guideVisibilityPreview=PreviewResource();
   guideVisibilityPending=false;
   constants.modelDirtyBit&=~GuideDirty;
   return;
  }
  if(!guideVisibilityShader){
   HRESULT hr=device->CreateComputeShader(GuideVisibilityBytes,sizeof(GuideVisibilityBytes),nullptr,&guideVisibilityShader);
   if(hr==E_OUTOFMEMORY)return;
   Check(hr,"Create guide visibility shader");
  }
  if(!guideVisibilityPreview.texture)guideVisibilityPreview=Texture(false,true,true);
  if(!guideVisibilityPreview.texture)return;
  constants.modelDirtyBit|=GuideDirty;
  if(ready)FlushGuideVisibility(true);
 }
 void FlushModelInspection(bool full=false){
  if(!(constants.modelDirtyBit&ChannelDirty) || (!full && !modelInspectionPending))return;
  if(!inspectModel){
   HRESULT hr=device->CreateComputeShader(MainInspectModelBytecode,sizeof(MainInspectModelBytecode),nullptr,&inspectModel);
   if(hr!=E_OUTOFMEMORY)Check(hr,"Create 3D channel shader");
  }
  if(inspectModel&&!modelInspectionPreview.texture)modelInspectionPreview=Texture(false,true,true);
  if(!modelInspectionPreview.texture){
   modelInspectionUnavailable=true;modelInspectionPending=false;constants.modelDirtyBit&=~ChannelDirty;
   return;
  }
  Constants args=constants;
  args.unused0=full?1u:0u;
  args.unused1=(uint32_t)(inspectionMode-8);
  args.modelDirtyBit=ChannelDirty;
  Bind(&args);
  ID3D11UnorderedAccessView* view=modelInspectionPreview.uav.Get();
  context->CSSetUnorderedAccessViews(6,1,&view,nullptr);
  context->CSSetShader(inspectModel.Get(),nullptr,0);
  context->Dispatch(constants.columns,(height+31)/32,1);
  Unbind();
  modelInspectionPending=false;
 }
 void Inspect(bool full=false){
  if(ready && guideVisibilityPreview.texture){
   if(full)FlushGuideVisibility(true); else guideVisibilityPending=true;
  }
  if(inspectionMode<0||!ready)return;
  if(inspectionMode>=9){
   if(modelInspectionUnavailable)return;
   if(full)FlushModelInspection(true);
   else modelInspectionPending=true;
   return;
  }
  if(!inspectionPreview.texture)inspectionPreview=Texture(true);
  Constants args=constants;args.unused1=(uint32_t)inspectionMode;Bind(&args);
  ID3D11UnorderedAccessView* view=inspectionPreview.uav.Get();context->CSSetUnorderedAccessViews(6,1,&view,nullptr);
  context->CSSetShader(inspect.Get(),nullptr,0);context->Dispatch(16,16,1);Unbind();
 }
 void SetInspectionMode(int mode){
  inspectionMode=mode;
  if(mode<9){modelInspectionPending=false;modelInspectionUnavailable=false;modelInspectionPreview=PreviewResource();}
  constants.modelDirtyBit=(constants.modelDirtyBit&~ChannelDirty)|(mode>=9&&!modelInspectionUnavailable?ChannelDirty:0u);
  Inspect(true);
 }
 void Compose(){DispatchImage(compose.Get());Pad(true);Inspect(true);}
 // By Claude (0.50.237): new settings for the layers of the last Reset (same count), then the whole preview again.
 void SetLayerInfo(const Command& c){
  if(!ready)return;
  if(open)throw std::runtime_error("Finish the current stroke before changing layer settings.");
  if(c.layers.size()!=constants.layers)throw std::runtime_error("The layer settings do not match the GPU layers.");
  layerInfo=Make(sizeof(CfmpLayerInfo),c.layers.size(),c.layers.data(),false);
  Compose();
 }
 void Reset(const Command& c){
  if(open)throw std::runtime_error("Finish the current stroke before changing layers.");
  ClearLookup();
  original=Make(4,(size_t)width*height,c.bytes.data(),false);layerInfo=Make(sizeof(CfmpLayerInfo),c.layers.size(),c.layers.data(),false);indices=Make(4,c.indices.size(),c.indices.data(),false);
  uint64_t zero=0;tiles=Make(8,std::max<size_t>(1,c.tileBytes.size()/8),c.tileBytes.empty()?(const void*)&zero:(const void*)c.tileBytes.data(),false);
  constants.layers=(uint32_t)c.layers.size();constants.active=c.active;ready=true;committed=cancelled=0;
  DispatchImage(initialize.Get());Compose();
 }
 void Geometry(Command& command){
  InvalidateClonePixels();
  std::vector<CfmpSurfaceTriangle>& input=command.surface;
  if(command.alphaFaces.empty()){alphaFaces=Buffer();alphaMaps=Buffer();alphaBytes=Buffer();}
  else Alpha(command);
  BuildTree(input);
 }
 // Preserve original rank for receiver lookups and sorted BVH intersections.
 // By Claude (2026-11-15b): buffers of the same size are updated in place, and an
 // empty coverage list (refit only) keeps the coverage bytes already on the GPU.
 void Alpha(Command& command){
  if(alphaFaces.resource&&alphaFaces.bytes==sizeof(CfmpAlphaFace)*command.alphaFaces.size())Upload(alphaFaces,command.alphaFaces.data(),alphaFaces.bytes);
  else alphaFaces=Make(sizeof(CfmpAlphaFace),command.alphaFaces.size(),command.alphaFaces.data(),false);
  if(alphaMaps.resource&&alphaMaps.bytes==sizeof(CfmpAlphaMap)*command.alphaMaps.size())Upload(alphaMaps,command.alphaMaps.data(),alphaMaps.bytes);
  else alphaMaps=Make(sizeof(CfmpAlphaMap),command.alphaMaps.size(),command.alphaMaps.data(),false);
  if(command.bytes.empty()){if(!alphaBytes.resource)throw std::runtime_error("Alpha-mask coverage is missing.");return;}
  command.bytes.resize((command.bytes.size()+3)&~size_t(3),0);
  if(alphaBytes.resource&&alphaBytes.bytes==command.bytes.size())Upload(alphaBytes,command.bytes.data(),command.bytes.size());
  else alphaBytes=Make(4,command.bytes.size()/4,command.bytes.data(),false);
 }
 // By Claude (2026-11-15a): the tree of the last full upload, kept so a later
 // upload of the same faces with new positions can be refitted instead of rebuilt.
 std::vector<BvhNode> treeNodes; std::vector<uint32_t> treeOrder;
 void BuildTree(std::vector<CfmpSurfaceTriangle>& input){
  visibilityValid[0]=visibilityValid[1]=false;
  for(size_t i=0;i<input.size();i++)input[i].selected=((uint32_t)i<<1)|(input[i].selected?1u:0u);
  std::vector<BvhNode> nodes;nodes.reserve(input.size()/2+8);
  std::function<void(size_t,size_t)> build=[&](size_t first,size_t count){
   size_t index=nodes.size();nodes.push_back({});BvhNode node={};for(int axis=0;axis<3;axis++){node.lo[axis]=FLT_MAX;node.hi[axis]=-FLT_MAX;}
   for(size_t i=first;i<first+count;i++)for(int axis=0;axis<3;axis++){node.lo[axis]=std::min({node.lo[axis],input[i].a[axis],input[i].b[axis],input[i].c[axis]});node.hi[axis]=std::max({node.hi[axis],input[i].a[axis],input[i].b[axis],input[i].c[axis]});}
   for(int axis=0;axis<3;axis++){node.lo[axis]-=.000001f;node.hi[axis]+=.000001f;}
   if(count<=8){node.first=(uint32_t)first;node.count=(uint32_t)count;}
   else{int axis=0;for(int a=1;a<3;a++)if(node.hi[a]-node.lo[a]>node.hi[axis]-node.lo[axis])axis=a;size_t mid=first+count/2;std::nth_element(input.begin()+first,input.begin()+mid,input.begin()+first+count,[&](const CfmpSurfaceTriangle& a,const CfmpSurfaceTriangle& b){return a.a[axis]+a.b[axis]+a.c[axis]<b.a[axis]+b.b[axis]+b.c[axis];});build(first,count/2);build(mid,count-count/2);}
   node.escape=(uint32_t)nodes.size();nodes[index]=node;
  };
  if(!input.empty())build(0,input.size());constants.surface=(uint32_t)input.size();constants.bvh=(uint32_t)nodes.size();
  surface=input.empty()?Buffer():Make(sizeof(CfmpSurfaceTriangle),input.size(),input.data(),false);bvh=nodes.empty()?Buffer():Make(sizeof(BvhNode),nodes.size(),nodes.data(),false);
  treeOrder.resize(input.size());for(size_t k=0;k<input.size();k++)treeOrder[k]=input[k].selected>>1;
  treeNodes.swap(nodes);
 }
 // By Claude (2026-11-15a): same faces in the same order, new positions. Keeps the
 // tree's shape and alpha data; recomputes every box bottom-up (same boxes a full
 // build of this order gives) and updates the existing buffers. O(n), no sort.
 void Refit(Command& command){
  InvalidateClonePixels();
  std::vector<CfmpSurfaceTriangle>& input=command.surface;
  if(!command.alphaFaces.empty())Alpha(command); // By Claude (2026-11-15b): new alpha UVs/maps, same faces
  if(input.empty()||input.size()!=treeOrder.size()||treeNodes.empty()||!surface.resource||!bvh.resource){BuildTree(input);return;}
  visibilityValid[0]=visibilityValid[1]=false;
  std::vector<CfmpSurfaceTriangle> sorted(input.size());
  for(size_t k=0;k<sorted.size();k++){uint32_t o=treeOrder[k];sorted[k]=input[o];sorted[k].selected=(o<<1)|(input[o].selected?1u:0u);}
  for(size_t i=treeNodes.size();i-->0;){
   BvhNode& node=treeNodes[i];
   if(node.count>0){
    for(int axis=0;axis<3;axis++){node.lo[axis]=FLT_MAX;node.hi[axis]=-FLT_MAX;}
    for(size_t t=node.first;t<(size_t)node.first+node.count;t++)for(int axis=0;axis<3;axis++){node.lo[axis]=std::min({node.lo[axis],sorted[t].a[axis],sorted[t].b[axis],sorted[t].c[axis]});node.hi[axis]=std::max({node.hi[axis],sorted[t].a[axis],sorted[t].b[axis],sorted[t].c[axis]});}
    for(int axis=0;axis<3;axis++){node.lo[axis]-=.000001f;node.hi[axis]+=.000001f;}
   }
   else{
    const BvhNode& left=treeNodes[i+1];const BvhNode& right=treeNodes[left.escape];
    for(int axis=0;axis<3;axis++){node.lo[axis]=std::min(left.lo[axis],right.lo[axis]);node.hi[axis]=std::max(left.hi[axis],right.hi[axis]);}
   }
  }
  Upload(surface,sorted.data(),sorted.size()*sizeof(CfmpSurfaceTriangle));
  Upload(bvh,treeNodes.data(),treeNodes.size()*sizeof(BvhNode));
 }
 // By Claude (2026-11-15d): Blur's surface mask; an empty upload removes it.
 void SetTexelMask(const Command& c){
  pictureDirty=lookStyle>=0; // By Claude (2026-11-18c): the picture may use this mask
  if(c.pairs.empty()){texelMask=Buffer();return;}
  if(texelMask.resource&&texelMask.bytes==c.pairs.size()*4)Upload(texelMask,c.pairs.data(),c.pairs.size()*4);
  else texelMask=Make(4,c.pairs.size(),c.pairs.data(),false);
 }
 void Selection(const Command& c){
  if(open)throw std::runtime_error("Finish the stroke before changing its pixel selection.");
  if(c.bytes.empty()){pixelSelection=Buffer();return;}
  std::vector<uint32_t> bits((c.bytes.size()+31)/32,0);
  for(size_t i=0;i<c.bytes.size();i++)if(c.bytes[i])bits[i/32]|=1u<<(i%32);
  pixelSelection=Make(4,bits.size(),bits.data(),false);
 }
 void Shape(const Command& c){
  if(c.bytes.empty()){shape=Buffer();shapeMips=Buffer();constants.mips=0;return;}
  bool colored = c.colorShape;
  std::vector<uint32_t> level((size_t)c.width*c.height),data;
  std::vector<std::array<uint32_t,4>> mips;
  if(colored) std::memcpy(level.data(),c.bytes.data(),c.bytes.size());
  else for(size_t i=0;i<level.size();++i) level[i]=(uint32_t)c.bytes[i]<<24;
  int w=c.width,h=c.height;
  for(;;){
   mips.push_back({(uint32_t)data.size(),(uint32_t)w,(uint32_t)h,0});
   data.insert(data.end(),level.begin(),level.end());
   if(w==1&&h==1)break;
   int nw=(w+1)/2,nh=(h+1)/2;
   std::vector<uint32_t> next(nw*nh);
   for(int y=0;y<nh;y++)for(int x=0;x<nw;x++){
    unsigned sums[3]={},alpha=0,count=0;
    for(int iy=y*2;iy<std::min(h,y*2+2);iy++)for(int ix=x*2;ix<std::min(w,x*2+2);ix++){
     uint32_t texel=level[iy*w+ix];unsigned a=texel>>24;
     alpha+=a;++count;
     if(colored)for(int k=0;k<3;k++)sums[k]+=((texel>>(8*k))&255u)*a;
    }
    uint32_t texel=((alpha+count/2)/count)<<24;
    if(colored&&alpha)for(int k=0;k<3;k++)texel|=((sums[k]+alpha/2)/alpha)<<(8*k);
    next[y*nw+x]=texel;
   }
   level.swap(next);w=nw;h=nh;
  }
  constants.mips=(uint32_t)mips.size();shape=Make(4,data.size(),data.data(),false);shapeMips=Make(16,mips.size(),mips.data(),false);
 }
 void Seams(const std::vector<uint32_t>& pairs,bool layerPriority){
  if(open)throw std::runtime_error("Finish this stroke before changing seam support.");size_t pixels=(size_t)width*height;std::vector<unsigned char> destinations(pixels,0);
  for(size_t i=0;i<pairs.size();i+=2){if(pairs[i]>=pixels||pairs[i+1]>=pixels||pairs[i]==pairs[i+1]||destinations[pairs[i]])throw std::runtime_error("Invalid seam map.");destinations[pairs[i]]=1;}
  for(size_t i=1;i<pairs.size();i+=2)if(destinations[pairs[i]])throw std::runtime_error("Seam sources overlap destinations.");
  layerPriorityPadding=layerPriority;
  constants.seams=(uint32_t)pairs.size()/2;seams=pairs.empty()?Buffer():Make(8,pairs.size()/2,pairs.data(),false);if(ready)Compose();
 }
 void Transparency(const std::vector<unsigned char>& data){
  constants.transparency=data.empty()?0:1;transparencyBase=data.empty()?Buffer():Make(4,(size_t)width*height,data.data(),false);
  if(!data.empty()&&!transparencyPreview.texture)transparencyPreview=Texture();if(ready)Compose();
 }
 // Restore only the tiles touched by the previous preview. The immutable
 // before buffer and the stroke identity survive until Apply or Cancel.
 void RewindDrawing(int id){
  if(!open || stroke!=id)throw std::runtime_error("The drawing preview is no longer active.");
  constants.drawing.kind=-1;
  DispatchImage(compose.Get());
  constants.drawing={};
  Pad(true);
  Inspect(true);
  const UINT zero[4]={};
  context->ClearUnorderedAccessViewUint(amounts.uav.Get(),zero);
  context->ClearUnorderedAccessViewUint(dirty.uav.Get(),zero);
 }
 void Begin(int id,bool skin){
  if(!ready||open)throw std::runtime_error("The GPU target is not ready for another stroke.");
  if(skin && !skinPadding)Check(device->CreateComputeShader(SkinPadBytes,sizeof(SkinPadBytes),nullptr,&skinPadding),"Create skin-layer edge shader");
  FlushModelInspection();FlushGuideVisibility();ClearLookup();context->CopyResource(before.resource.Get(),active.resource.Get());
  normalCaptured=false;const UINT zero[4]={};context->ClearUnorderedAccessViewUint(amounts.uav.Get(),zero);context->ClearUnorderedAccessViewUint(dirty.uav.Get(),zero);
  stroke=id;open=true;directSkinStroke=skin;committed=cancelled=0;
 }
 Buffer* VisibilityFor(const float* view){
  for(int i=0;i<2;i++)if(visibilityValid[i]&&std::memcmp(visibilityView[i],view,3*sizeof(float))==0)return &visibility[i];
  int index=nextVisibility;nextVisibility=(nextVisibility+1)%2;
  if(!visibility[index].resource)visibility[index]=Make(8,(size_t)width*height,nullptr,true);
  const UINT zero[4]={};context->ClearUnorderedAccessViewUint(visibility[index].uav.Get(),zero);
  std::memcpy(visibilityView[index],view,3*sizeof(float));visibilityValid[index]=true;return &visibility[index];
 }
 bool CanPaintFlat(const Command& c)const {
  if(!(c.parameters.flags&256u) || c.parameters.mode>1 || (c.parameters.flags&(1u|4u|128u)) ||
     alphaFaces.resource || c.triangles.size()>2)return false;
  const float aspect=(float)width/height;
  auto atCorner=[aspect](const float* uv,const float* point){
   return (uv[0]==0.f || uv[0]==1.f) && (uv[1]==0.f || uv[1]==1.f) &&
          point[0]==uv[0]*aspect && point[1]==uv[1] && point[2]==0.f;
  };
  for(const auto& t:c.triangles){
   if(t.x0<0 || t.x1>=width || t.y0<0 || t.y1>=height || t.det!=1.f ||
      !atCorner(t.ua,t.a) || !atCorner(t.ub,t.b) || !atCorner(t.uc,t.c))return false;
  }
  return true;
 }
 void PaintFlat(const Command& c){
  if(!flatCanvas)Check(device->CreateComputeShader(FlatCanvasBytecode,sizeof(FlatCanvasBytecode),nullptr,&flatCanvas),"Create flat canvas paint shader");
  if(c.triangles.size()>triangleCapacity){
   triangleCapacity=c.triangles.size();
   triangles=Make(sizeof(CfmpTriangle),triangleCapacity,nullptr,false);
  }
  Upload(triangles,c.triangles.data(),c.triangles.size()*sizeof(CfmpTriangle));
  auto& rect=constants.flatRect;
  rect[0]=width;rect[1]=height;rect[2]=0;rect[3]=0;
  for(const auto& t:c.triangles){
   rect[0]=std::min(rect[0],(uint32_t)t.x0);rect[1]=std::min(rect[1],(uint32_t)t.y0);
   rect[2]=std::max(rect[2],(uint32_t)t.x1);rect[3]=std::max(rect[3],(uint32_t)t.y1);
  }
  Bind();context->CSSetShader(flatCanvas.Get(),nullptr,0);
  context->Dispatch((rect[2]-rect[0]+8)/8,(rect[3]-rect[1]+8)/8,1);Unbind();
  Pad(false);Inspect();dabs++;
 }
 // Give this dab a lower interval of triangle ranks than every earlier dab.
 // Atomic min then elects the same face as a fresh buffer, including on UV
 // overlaps, without clearing the full image for each brush impression.
 void ReserveOwnerRanks(uint32_t count,bool secondary=false){
  // Reserve headroom so a lining paired to this primary cannot wrap the
  // counter and erase its shared-UV ownership before the secondary claim.
  if(constants.ownerBase<count+(secondary?0u:2000000u)){
   const UINT empty[4]={UINT_MAX,UINT_MAX,UINT_MAX,UINT_MAX};
   context->ClearUnorderedAccessViewUint(owners.uav.Get(),empty);
   constants.ownerBase=UINT_MAX;
  }
  constants.ownerBase-=count;
 }
 void Dab(const Command& c){
  if(!open||stroke!=c.stroke)throw std::runtime_error("This GPU dab has no matching stroke.");if(c.triangles.empty())return;
  if((c.parameters.flags&2)&&!constants.mips)throw std::runtime_error("The image brush has not been uploaded.");if((!(c.parameters.flags&1)||c.parameters.mode==2)&&!constants.bvh)throw std::runtime_error("Surface detection is unavailable.");
  if((c.parameters.flags&16)&&!pixelSelection.resource)throw std::runtime_error("The pixel selection has not been uploaded.");
  // Allocate and snapshot normal data only for a normal painting stroke.
  // Ordinary color painting keeps its previous allocation and copy costs.
  if((c.parameters.flags&512u) && c.parameters.mode==0 && !normalCaptured){
   if(!normalBefore.resource)normalBefore=Make(4,(size_t)width*height,nullptr,false);
   context->CopyResource(normalBefore.resource.Get(),composite.resource.Get());normalCaptured=true;
  }
  constants.brush=c.parameters;constants.brush.width=width;constants.brush.height=height;constants.brush.triangleCount=(uint32_t)c.triangles.size();
  constants.drawing=c.drawing;UseFalloff((c.parameters.flags&2u)||c.parameters.softness<=.001f?nullptr:c.falloff.get()); // Image brushes fade with their own picture, hard edges not at all.
  bool clone=(c.parameters.flags&2097152u)!=0;
  if(clone && cloneDonors.empty())throw std::runtime_error("Missing clone source.");
  bool flat=!clone && !c.drawing.kind && CanPaintFlat(c);
  if(!flat || constants.seams){
   bool lining=(c.parameters.flags&4194304u)!=0;
   if(lining){constants.flatRect[0]=previousDabFirst;constants.flatRect[1]=previousDabEnd;}
   ReserveOwnerRanks(constants.brush.triangleCount,lining);
   previousDabFirst=constants.ownerBase;previousDabEnd=previousDabFirst+constants.brush.triangleCount;
  }
  if(flat){PaintFlat(c);return;}
  constants.brush.flags&=~256u;
  std::vector<Job> work;
  for(uint32_t i=0;i<c.triangles.size();i++){const auto& t=c.triangles[i];int64_t dx=(int64_t)t.x1-t.x0+1,dy=(int64_t)t.y1-t.y0+1;if(dx<=0||dy<=0||dx>width||dy>height)throw std::runtime_error("This repeating UV mapping needs the CPU painting path.");uint32_t count=(uint32_t)(dx*dy);for(uint32_t j=0;j<count;j+=256)work.push_back({i,j});if(work.size()>1048576)throw std::runtime_error("This GPU stroke covers too much texture space.");}
  if(c.triangles.size()>triangleCapacity){triangleCapacity=std::max(c.triangles.size(),triangleCapacity*2+128);triangles=Make(sizeof(CfmpTriangle),triangleCapacity,nullptr,false);}if(work.size()>jobCapacity){jobCapacity=std::max(work.size(),jobCapacity*2+512);jobs=Make(sizeof(Job),jobCapacity,nullptr,false);}
  Upload(triangles,c.triangles.data(),c.triangles.size()*sizeof(CfmpTriangle));Upload(jobs,work.data(),work.size()*sizeof(Job));constants.brush.jobCount=(uint32_t)work.size();
  if((c.parameters.flags&262144u)&&!texelMask.resource)throw std::runtime_error("The blur surface mask has not been uploaded.");
  // Smear and Blur (mode 4) both read a snapshot of the active layer taken for this dab.
  if(c.parameters.mode==2||c.parameters.mode==4){if(!smear.resource)smear=Make(8,(size_t)width*height,nullptr,false);context->CopyResource(smear.resource.Get(),active.resource.Get());}
  bool lining=(c.parameters.flags&4194304u)!=0;
  Buffer* cache=!lining && (!(c.parameters.flags&1u)||(c.parameters.flags&128u))&&c.parameters.mode!=3?VisibilityFor(c.parameters.view):nullptr;constants.unused0=cache?1:0;
  bool multi=(c.parameters.flags&128u)!=0;
  ID3D11ComputeShader* claimPass=claim.Get(),*paintPass=paint.Get();
  if(lining){
   if(!liningClaim)Check(device->CreateComputeShader(LiningClaimBytecode,sizeof(LiningClaimBytecode),nullptr,&liningClaim),"Create fabric lining shader");
   claimPass=liningClaim.Get();constants.unused0=alphaFaces.resource?1u:0u;
  }else if(alphaFaces.resource && c.parameters.mode!=3){
   if(multi){if(!alphaMultiClaim)Check(device->CreateComputeShader(AlphaMultiClaimBytecode,sizeof(AlphaMultiClaimBytecode),nullptr,&alphaMultiClaim),"Create masked group paint shader");claimPass=alphaMultiClaim.Get();}
   else{if(!alphaClaim)Check(device->CreateComputeShader(AlphaClaimBytecode,sizeof(AlphaClaimBytecode),nullptr,&alphaClaim),"Create masked paint shader");claimPass=alphaClaim.Get();}
   if(c.parameters.mode==2){if(!alphaPaint)Check(device->CreateComputeShader(AlphaPaintBytecode,sizeof(AlphaPaintBytecode),nullptr,&alphaPaint),"Create masked smear shader");paintPass=alphaPaint.Get();}
  }else if(multi){if(!multiClaim)Check(device->CreateComputeShader(MultiClaimBytecode,sizeof(MultiClaimBytecode),nullptr,&multiClaim),"Create multi-mesh paint shader");claimPass=multiClaim.Get();}
  for(auto shader:{claimPass,paintPass}){if(clone && shader==paintPass){ClonePaint(work.size());break;}for(uint32_t offset=0;offset<work.size();offset+=65535){constants.jobOffset=offset;Bind();if(cache){ID3D11UnorderedAccessView* view=cache->uav.Get();context->CSSetUnorderedAccessViews(7,1,&view,nullptr);}context->CSSetShader(shader,nullptr,0);context->Dispatch(std::min<uint32_t>(65535,(uint32_t)work.size()-offset),1,1);Unbind();}}
  Pad(false);Inspect();dabs++;
 }
 // By Claude (2026-11-18a): GPU brush selection. The selection lives in selectionBits
 // (bit per texel, row-major). A selection dab (mode 5 add, 6 remove) runs only the
 // claim pass: the same footprint, visibility, alpha-cutout and blocker tests as a
 // projected paint dab, with u1 bound to the selection bits. No layer changes.
 void SetSelectionTarget(const Command& c){
  size_t words=((size_t)width*height+31)/32;
  if(!selectionBits.resource)selectionBits=Make(4,words,nullptr,true);
  if(c.pairs.empty()){const UINT zero[4]={};context->ClearUnorderedAccessViewUint(selectionBits.uav.Get(),zero);}
  else Upload(selectionBits,c.pairs.data(),words*4);
  pictureDirty=lookStyle>=0;
 }
 // By Claude (2026-11-18b): pairs = outline, fill, alphas, grid; active = style (-1 frees it).
 void SetSelectionLook(const Command& c){
  lookStyle=c.active;if(lookStyle<0){selectionPicture=PreviewResource();pictureDirty=false;return;}
  lookOutline=c.pairs[0];lookFill=c.pairs[1];lookAlphas=c.pairs[2];lookGrid=c.pairs[3]; // lookAlphas bit 16 (2026-11-18c): use the texel mask
  if(!selectionPicture.texture)selectionPicture=Texture();
  pictureDirty=true;
 }
 // Once per render event at most, after the commands that changed the selection or its look.
 void DrawSelectionPicture(){
  if(!pictureDirty||lookStyle<0||!selectionPicture.texture)return;pictureDirty=false;
  if(!selectionBits.resource){const FLOAT zero[4]={};context->ClearUnorderedAccessViewFloat(selectionPicture.uav.Get(),zero);return;}
  if(!pictureShader)pictureShader=Compile("SelectionPicture");
  CfmpParams saved=constants.brush;constants.brush.width=width;constants.brush.height=height;
  constants.brush.mode=(uint32_t)lookStyle;constants.brush.packedColor=lookOutline;constants.brush.channels=lookFill;constants.brush.flags=lookGrid;
  constants.brush.jobCount=texelMask.resource?lookAlphas:(lookAlphas&0xffffu); // no mask uploaded: every pixel counts as the mesh's
  Bind();ID3D11ShaderResourceView* bits=selectionBits.srv.Get();context->CSSetShaderResources(21,1,&bits);ID3D11UnorderedAccessView* out=selectionPicture.uav.Get();context->CSSetUnorderedAccessViews(4,1,&out,nullptr);
  context->CSSetShader(pictureShader.Get(),nullptr,0);context->Dispatch((width+15)/16,(height+15)/16,1);Unbind();
  constants.brush=saved;
 }
 void SelectDab(const Command& c){
  if(!ready)throw std::runtime_error("The GPU target is not ready for brush selection.");
  if(!selectionBits.resource)throw std::runtime_error("The brush selection has not been uploaded.");
  if(c.triangles.empty())return;
  if(!constants.bvh)throw std::runtime_error("Surface detection is unavailable.");
  constants.brush=c.parameters;constants.brush.width=width;constants.brush.height=height;constants.brush.triangleCount=(uint32_t)c.triangles.size();
  std::vector<Job> work;
  for(uint32_t i=0;i<c.triangles.size();i++){const auto& t=c.triangles[i];int64_t dx=(int64_t)t.x1-t.x0+1,dy=(int64_t)t.y1-t.y0+1;if(dx<=0||dy<=0||dx>width||dy>height)throw std::runtime_error("This repeating UV mapping needs the CPU selection path.");uint32_t count=(uint32_t)(dx*dy);for(uint32_t j=0;j<count;j+=256)work.push_back({i,j});if(work.size()>1048576)throw std::runtime_error("This GPU selection dab covers too much texture space.");}
  if(c.triangles.size()>triangleCapacity){triangleCapacity=std::max(c.triangles.size(),triangleCapacity*2+128);triangles=Make(sizeof(CfmpTriangle),triangleCapacity,nullptr,false);}if(work.size()>jobCapacity){jobCapacity=std::max(work.size(),jobCapacity*2+512);jobs=Make(sizeof(Job),jobCapacity,nullptr,false);}
  Upload(triangles,c.triangles.data(),c.triangles.size()*sizeof(CfmpTriangle));Upload(jobs,work.data(),work.size()*sizeof(Job));constants.brush.jobCount=(uint32_t)work.size();
  bool multi=(c.parameters.flags&128u)!=0;ID3D11ComputeShader* pass=claim.Get();
  // One repeating texel can refer to several points on the same face. Strict
  // multimesh selection traces each point, so it needs no per-eye visibility UAV.
  bool repeat=bool(c.parameters.flags&4u);
  Buffer* cache=multi&&repeat?nullptr:VisibilityFor(c.parameters.view);
  constants.unused0=cache?1u:0u;
  if(alphaFaces.resource){
   if(multi){if(!alphaMultiSelection)Check(device->CreateComputeShader(AlphaMultiSelectionBytecode,sizeof(AlphaMultiSelectionBytecode),nullptr,&alphaMultiSelection),"Create masked group selection shader");pass=alphaMultiSelection.Get();}
   else{if(!alphaClaim)Check(device->CreateComputeShader(AlphaClaimBytecode,sizeof(AlphaClaimBytecode),nullptr,&alphaClaim),"Create masked selection shader");pass=alphaClaim.Get();}
  }else if(multi){if(!multiSelection)Check(device->CreateComputeShader(MultiSelectionBytecode,sizeof(MultiSelectionBytecode),nullptr,&multiSelection),"Create multi-mesh selection shader");pass=multiSelection.Get();}
  for(uint32_t offset=0;offset<work.size();offset+=65535){
   constants.jobOffset=offset;Bind();ID3D11UnorderedAccessView* bits=selectionBits.uav.Get();context->CSSetUnorderedAccessViews(1,1,&bits,nullptr);
   ID3D11UnorderedAccessView* view=cache?cache->uav.Get():nullptr;context->CSSetUnorderedAccessViews(7,1,&view,nullptr);
   context->CSSetShader(pass,nullptr,0);context->Dispatch(std::min<uint32_t>(65535,(uint32_t)work.size()-offset),1,1);Unbind();
  }
  dabs++;pictureDirty=lookStyle>=0;
 }
 void RequestSelection(int sequence){
  if(!selectionBits.resource)throw std::runtime_error("The brush selection has not been uploaded.");
  ComPtr<ID3D11Buffer> staging;
  if(!spareReads.empty()){staging=spareReads.back();spareReads.pop_back();}
  else{D3D11_BUFFER_DESC desc={};desc.ByteWidth=selectionBits.bytes;desc.Usage=D3D11_USAGE_STAGING;desc.CPUAccessFlags=D3D11_CPU_ACCESS_READ;Check(device->CreateBuffer(&desc,nullptr,&staging),"Allocate brush selection readback");}
  context->CopyResource(staging.Get(),selectionBits.resource.Get());context->Flush();selectionReads.emplace_back(staging,sequence);
 }
 // Never waits for the GPU: a copy that has not finished yet is taken on a later frame.
 int PollSelection(std::vector<uint32_t>& words){
  int finished=0;
  while(!selectionReads.empty()){
   auto& next=selectionReads.front();D3D11_MAPPED_SUBRESOURCE mapped={};
   HRESULT hr=context->Map(next.first.Get(),0,D3D11_MAP_READ,D3D11_MAP_FLAG_DO_NOT_WAIT,&mapped);
   if(hr==DXGI_ERROR_WAS_STILL_DRAWING)break;Check(hr,"Read the brush selection");
   words.resize(selectionBits.bytes/4);std::memcpy(words.data(),mapped.pData,selectionBits.bytes);
   context->Unmap(next.first.Get(),0);finished=next.second;
   if(spareReads.size()<2)spareReads.push_back(next.first);
   selectionReads.pop_front();
  }
  return finished;
 }
 std::vector<unsigned char> Read(const Buffer& buffer){
  D3D11_BUFFER_DESC desc={};desc.ByteWidth=buffer.bytes;desc.Usage=D3D11_USAGE_STAGING;desc.CPUAccessFlags=D3D11_CPU_ACCESS_READ;ComPtr<ID3D11Buffer> staging;Check(device->CreateBuffer(&desc,nullptr,&staging),"Allocate changed paint readback");context->CopyResource(staging.Get(),buffer.resource.Get());D3D11_MAPPED_SUBRESOURCE mapped={};Check(context->Map(staging.Get(),0,D3D11_MAP_READ,0,&mapped),"Read changed paint tiles");std::vector<unsigned char> result(buffer.bytes);std::memcpy(result.data(),mapped.pData,result.size());context->Unmap(staging.Get(),0);return result;
 }
 void Commit(int id,std::vector<int32_t>& keys,std::vector<unsigned char>& values){
  if(!open||stroke!=id)throw std::runtime_error("This stroke is no longer current.");
  if(directSkinStroke){Pad(true,true);FlushGuideVisibility(true);}
  keys.clear();values.clear();auto flags=Read(dirty);for(size_t i=0;i<flags.size()/4;i++){uint32_t value;std::memcpy(&value,flags.data()+i*4,4);if(value&1u)keys.push_back((int32_t)i);}
  if(!keys.empty()){
   Buffer keyBuffer=Make(4,keys.size(),keys.data(),false),packed=Make(8,keys.size()*1024,nullptr,true);constants.unused0=(uint32_t)keys.size();Bind();ID3D11ShaderResourceView* k=keyBuffer.srv.Get();context->CSSetShaderResources(14,1,&k);ID3D11UnorderedAccessView* output=packed.uav.Get();context->CSSetUnorderedAccessViews(7,1,&output,nullptr);context->CSSetShader(gather.Get(),nullptr,0);context->Dispatch((uint32_t)keys.size(),1,1);Unbind();values=Read(packed);
  }
  ClearLookup();ClearClone();open=false;committed=id;
 }
 int Cancel(int id){if(id==cancelled)return 1;if((open&&stroke==id)||(!open&&committed==id)){context->CopyResource(active.resource.Get(),before.resource.Get());ClearLookup();ClearClone();open=false;committed=0;cancelled=id;Compose();return 1;}return 2;}
 uint64_t Bytes()const{uint64_t sum=(uint64_t)width*height*4*(1+(transparencyPreview.texture?1:0)+(modelInspectionPreview.texture?1:0)+(guideVisibilityPreview.texture?1:0))+(inspectionPreview.texture?256u*256u*4u:0u);for(auto p:{&original,&normalBefore,&before,&active,&owners,&amounts,&composite,&triangles,&jobs,&seams,&layerInfo,&indices,&tiles,&surface,&bvh,&shape,&shapeMips,&smear,&dirty,&transparencyBase,&pixelSelection,&texelMask,&alphaFaces,&alphaMaps,&alphaBytes,&visibility[0],&visibility[1],&selectionBits,&cloneView,&cloneFaces,&cloneAddresses,&cloneInk,&clonePixelCache,&smearTaps,&smearResults,&lookupFaces,&lookupWords,&lookupChart,&lookupReceiver,&lookupLocations,&lookupGrid,&lookupEntries})sum+=p->bytes;return sum+sizeof(Constants)+(uint64_t)(selectionReads.size()+spareReads.size())*selectionBits.bytes+(selectionPicture.texture?(uint64_t)width*height*4:0);}
};
void ErrorLocked(const std::shared_ptr<Record>& r,const char* text){if(r)r->error=text;}
std::shared_ptr<Record> FindLocked(int id){auto at=records.find(id);return at==records.end()?nullptr:at->second;}
bool References(const Command& c,int id,int stroke=0){
 if(!c.groupedSmear)return c.id==id && (!stroke||stroke==c.stroke);
 const auto& s=*c.groupedSmear;
 for(size_t i=0;i<s.contexts.size();++i)if(s.contexts[i]==id && (!stroke||stroke==s.strokes[i]))return true;
 return false;
}
template<class F> void ForRecordsLocked(const Command& c,F visit){
 if(c.groupedSmear){
  for(int id:c.groupedSmear->contexts){auto r=FindLocked(id);if(r)visit(*r);}
 }else{auto r=FindLocked(c.id);if(r)visit(*r);}
}
void FinishPendingLocked(const Command& c){
 ForRecordsLocked(c,[](Record& r){--r.status.pendingCount;});
 if(c.groupedSmear)queuedSmearTaps-=c.groupedSmear->reservedTaps;
}
// Commands in one grouped stroke share a single D3D11 immediate context.
void RunSmearLookup(const SmearCommand&,State&,const std::vector<std::shared_ptr<Record>>&);
// GL.IssuePluginEvent runs this entire batch on Unity's rendering thread.
// Resolve sparse immutable pre-dab results first, even for reciprocal A/B
// transfers. No active layer is written until every source has been sampled.
void RunGroupedSmear(const SmearCommand& s){
 std::vector<std::shared_ptr<Record>> participants;
 {
  std::lock_guard<std::mutex> guard(queueMutex);
  for(int id:s.contexts){
   auto r=FindLocked(id);
   if(!r || !r->gpu || r->status.failed)throw std::runtime_error("A grouped Smear texture is unavailable.");
   participants.push_back(r);
  }
 }
 State& host=*participants.front()->gpu;
 for(size_t i=0;i<participants.size();++i){
  State& part=*participants[i]->gpu;
  if(part.device.Get()!=host.device.Get() || !part.open || part.stroke!=s.strokes[i])
   throw std::runtime_error("A grouped Smear texture changed during the stroke.");
 }
 if(!s.faces.empty() || !s.batches.empty()){RunSmearLookup(s,host,participants);return;}
 if(!host.smearGather)Check(host.device->CreateComputeShader(GroupSmearGatherBytes,sizeof(GroupSmearGatherBytes),nullptr,&host.smearGather),"Create grouped Smear sampler");
 if(!host.smearApply)Check(host.device->CreateComputeShader(GroupSmearApplyBytes,sizeof(GroupSmearApplyBytes),nullptr,&host.smearApply),"Create grouped Smear painter");
 if(host.smearTaps.bytes/sizeof(CfmpSmearTap)<s.taps.size()){
  size_t oldCapacity=host.smearTaps.bytes/sizeof(CfmpSmearTap);
  size_t capacity=std::min<size_t>(MaxSmearTaps,std::max(s.taps.size(),oldCapacity+oldCapacity/2+256));
  auto inputs=host.Make(sizeof(CfmpSmearTap),capacity,nullptr,false);
  auto results=host.Make(8,capacity,nullptr,true);
  host.smearTaps=std::move(inputs);host.smearResults=std::move(results);
 }
 host.Upload(host.smearTaps,s.taps.data(),s.taps.size()*sizeof(CfmpSmearTap));
 host.Unbind();
 ID3D11DeviceContext* context=host.context.Get();
 std::vector<bool> touched(participants.size(),false);
 for(int phase=0;phase<2;++phase){
  for(const auto& group:s.groups){
   State& dst=*participants[group.destination]->gpu;
   State& src=*participants[group.source]->gpu;
   if(phase && !touched[group.destination]){
    dst.constants.brush.flags=0;dst.constants.brush.triangleCount=1;
    if(dst.constants.seams)dst.ReserveOwnerRanks(1);
    touched[group.destination]=true;
   }
   for(int offset=0;offset<group.count;){
    unsigned count=std::min(64*65535,group.count-offset);
    Constants args=dst.constants;
    args.brush.jobCount=count;
    args.jobOffset=group.first+offset;
    if(!phase){
     args.brush.channels=group.channels;args.brush.flags=group.lockTransparency?1048576u:0u;
     args.brush.width=src.width;args.brush.height=src.height;
     dst.BindConstants(args);
     ID3D11ShaderResourceView* receiver=dst.active.srv.Get();
     ID3D11ShaderResourceView* donor=src.active.srv.Get();
     ID3D11UnorderedAccessView* output=host.smearResults.uav.Get();
     context->CSSetShaderResources(1,1,&receiver);
     context->CSSetShaderResources(12,1,&donor);
     context->CSSetUnorderedAccessViews(7,1,&output,nullptr);
     context->CSSetShader(host.smearGather.Get(),nullptr,0);
    }else{
     dst.Bind(&args);
     ID3D11ShaderResourceView* samples=host.smearResults.srv.Get();
     context->CSSetShaderResources(23,1,&samples);
     context->CSSetShader(host.smearApply.Get(),nullptr,0);
    }
    ID3D11ShaderResourceView* input=host.smearTaps.srv.Get();
    context->CSSetShaderResources(22,1,&input);
    context->Dispatch((count+63)/64,1,1);
    dst.Unbind();
    offset+=count;
   }
  }
 }
 for(size_t i=0;i<participants.size();++i)if(touched[i]){
  State& dst=*participants[i]->gpu;dst.Pad(false);dst.Inspect();++dst.dabs;
 }
}
int EnqueueLocked(Command&& c,const std::shared_ptr<Record>& r){if(!r||r->releaseSequence)return -1;if(queue.size()>=MaxQueue&&c.kind!=Kind::Release&&c.kind!=Kind::Cancel)return -2;c.falloff=currentFalloff;c.sequence=nextSequence++;int sequence=c.sequence;queue.push_back(std::move(c));r->status.pendingCount++;return sequence;}
void __stdcall RenderEvent(int){
 std::lock_guard<std::mutex> renderLock(renderMutex);auto start=Clock::now();
 ProcessBrushBoxes();
 for(int processed=0;processed<MaxQueue;processed++){
  Command c;std::shared_ptr<Record> r;{std::lock_guard<std::mutex> lock(queueMutex);if(queue.empty())break;c=std::move(queue.front());queue.pop_front();r=FindLocked(c.id);}if(!r)continue;auto op=Clock::now();
  try{
   if(c.kind==Kind::Release){
    r->gpu.reset();
    std::lock_guard<std::mutex> lock(queueMutex);
    std::vector<int32_t>().swap(r->keys);
    std::vector<unsigned char>().swap(r->tiles);
    std::vector<uint32_t>().swap(r->selectionWords);
    r->selectionSequence=0;
    r->released=true;
    r->status.failed=0;
   }
   else if(c.kind==Kind::Create){ComPtr<ID3D11Device> device;ComPtr<ID3D11DeviceContext> context;c.anchor->GetDevice(&device);device->GetImmediateContext(&context);ContextState restore(context.Get());r->gpu.reset(new State(c.anchor.Get(),c.width,c.height,c.srgb!=0));}
   else{
    if(!r->gpu)throw std::runtime_error("The GPU painting context is unavailable.");State& s=*r->gpu;ContextState restore(s.context.Get());
    switch(c.kind){case Kind::CloneSource:s.SetClone(c);break;case Kind::Reset:s.ClearClone();s.Reset(c);break;case Kind::Geometry:s.Geometry(c);break;case Kind::Refit:s.Refit(c);break;case Kind::Shape:s.Shape(c);break;case Kind::Selection:s.Selection(c);break;case Kind::TexelMask:s.SetTexelMask(c);break;case Kind::Seams:s.Seams(c.pairs,c.active!=0);break;case Kind::Transparency:s.Transparency(c.bytes);break;case Kind::Inspection:s.SetInspectionMode(c.active);break;case Kind::GuideVisibility:s.SetGuideVisibility(c.active!=0);break;case Kind::LayerInfo:s.SetLayerInfo(c);break;case Kind::Begin:s.Begin(c.stroke,c.active!=0);break;case Kind::Dab:if(c.groupedSmear)RunGroupedSmear(*c.groupedSmear);else s.Dab(c);s.constants.drawing={};break;
    case Kind::RewindDrawing:s.RewindDrawing(c.stroke);break;
    case Kind::SelectionTarget:s.SetSelectionTarget(c);break;case Kind::SelectDab:s.SelectDab(c);break;case Kind::SelectionRead:s.RequestSelection(c.sequence);break; // By Claude (2026-11-18a)
    case Kind::SelectionLook:s.SetSelectionLook(c);break; // By Claude (2026-11-18b)
    case Kind::Commit:{std::vector<int32_t> keys;std::vector<unsigned char> values;s.Commit(c.stroke,keys,values);std::lock_guard<std::mutex> lock(queueMutex);r->keys=std::move(keys);r->tiles=std::move(values);r->status.readbackSequence=c.sequence;r->status.changedTiles=(int)r->keys.size();break;}
    case Kind::Cancel:{int result=s.Cancel(c.stroke);std::lock_guard<std::mutex> lock(queueMutex);r->cancellations[c.sequence]=result;break;}default:break;}
    Check(s.device->GetDeviceRemovedReason(),"Check paint GPU device");
   }
  }catch(const std::exception& error){
   std::lock_guard<std::mutex> lock(queueMutex);
   auto fail=[&](Record& part){part.error=error.what();part.status.failed=1;part.producerOpen=false;
    for(auto& entry:part.cancellations)if(!entry.second)entry.second=-1;};
   std::vector<int> failedIds;
   if(c.groupedSmear)failedIds=c.groupedSmear->contexts;else failedIds.push_back(c.id);
   ForRecordsLocked(c,fail);
   queue.erase(std::remove_if(queue.begin(),queue.end(),[&](const Command& pending){
    if(pending.kind==Kind::Release)return false;
    if(!std::any_of(failedIds.begin(),failedIds.end(),[&](int id){return References(pending,id);}))return false;
    if(pending.groupedSmear)for(int id:pending.groupedSmear->contexts){
     if(std::find(failedIds.begin(),failedIds.end(),id)==failedIds.end())failedIds.push_back(id);
    }
    ForRecordsLocked(pending,fail);FinishPendingLocked(pending);return true;
   }),queue.end());
  }
  {
   std::lock_guard<std::mutex> lock(queueMutex);
   FinishPendingLocked(c);
   ForRecordsLocked(c,[&](Record& part){
    State* state=part.gpu.get();
    part.status.completedSequence=c.sequence;part.status.lastSubmitMs=Milliseconds(op);
    part.status.ready=state&&state->ready;part.status.strokeOpen=state&&state->open;
    part.status.processedDabs=state?state->dabs:0;part.status.gpuBytes=state?state->Bytes():0;
    part.preview=state?state->preview.srv.Get():nullptr;part.transparency=state?state->transparencyPreview.srv.Get():nullptr;
    part.guideVisibility=state?state->guideVisibilityPreview.srv.Get():nullptr;
    part.modelInspection=state?state->modelInspectionPreview.srv.Get():nullptr;part.inspection=state?state->inspectionPreview.srv.Get():nullptr;part.selectionPicture=state?state->selectionPicture.srv.Get():nullptr;
   });
  }
  if(Milliseconds(start)>=2.0)break;
 }
 // By Claude (2026-11-18a): take finished brush-selection copies without waiting.
 std::vector<std::shared_ptr<Record>> reading;
 {std::lock_guard<std::mutex> lock(queueMutex);for(auto& entry:records)if(entry.second->gpu&&!entry.second->gpu->selectionReads.empty())reading.push_back(entry.second);}
 for(auto& r:reading){
  try{std::vector<uint32_t> words;int done=r->gpu->PollSelection(words);if(done){std::lock_guard<std::mutex> lock(queueMutex);r->selectionWords.swap(words);r->selectionSequence=done;}}
  catch(const std::exception& error){std::lock_guard<std::mutex> lock(queueMutex);r->error=error.what();r->status.failed=1;}
 }
 // Refresh all changed 3D channel tiles once after this event's batch of dabs.
 // Grouped strokes can mark several documents in a single queued command.
 std::vector<std::shared_ptr<Record>> drawing;
 {std::lock_guard<std::mutex> lock(queueMutex);for(auto& entry:records){
   auto* state=entry.second->gpu.get();
   if(state&&(state->pictureDirty||state->modelInspectionPending||state->guideVisibilityPending))drawing.push_back(entry.second);
 }}
 for(auto& r:drawing){
  try{ContextState restore(r->gpu->context.Get());r->gpu->DrawSelectionPicture();r->gpu->FlushModelInspection();r->gpu->FlushGuideVisibility();}
  catch(const std::exception& error){std::lock_guard<std::mutex> lock(queueMutex);r->error=error.what();r->status.failed=1;}
 }
}
bool Finite(const void* values,size_t count){const float* p=(const float*)values;for(size_t i=0;i<count;i++)if(!std::isfinite(p[i]))return false;return true;}
}
CFMP_API int __cdecl CFMP_GetAbiVersion(){return 0x00220006;}
CFMP_API int __cdecl CFMP_GetLinearSkinBlendVersion(){return 1;}
// By Claude (0.50.277): 65 weights from the start of the soft edge (0) to the brush edge (64).
// Used by the marks queued from now on. Null or 0 returns to the built-in smooth fade.
CFMP_API int __cdecl CFMP_SetFalloff(const float* weights,int count)try{
 std::shared_ptr<FalloffCurve> curve;
 if(weights&&count){
  if(count!=65||!Finite(weights,65))return -1;
  for(int i=0;i<65;++i)if(weights[i]<0.f||weights[i]>1.f)return -1;
  curve=std::make_shared<FalloffCurve>();
  for(int i=0;i<64;++i){curve->table[i][0]=weights[i];curve->table[i][1]=weights[i+1]-weights[i];}
 }
 std::lock_guard<std::mutex> lock(queueMutex);currentFalloff=curve;return 1;
}catch(...){return -1;}
#include "brush_box.inl"
#include "smear_lookup.inl"
CFMP_API int __cdecl CFMP_GetGroupedSmearVersion(){return 1;}
CFMP_API int __cdecl CFMP_GroupedSmearDab(const int* ids,int contextCount,
 const CfmpSmearGroup* groups,int groupCount,const CfmpSmearTap* taps,int tapCount)try{
 if(!ids||!groups||!taps||contextCount<1||contextCount>256||
    groupCount<1||groupCount>65536||tapCount<1||tapCount>MaxSmearTaps)return -1;
 // Validate and copy the sparse packet outside the render-queue lock.
 std::unique_ptr<SmearCommand> s(new SmearCommand);
 s->contexts.assign(ids,ids+contextCount);
 auto unique=s->contexts;std::sort(unique.begin(),unique.end());
 if(std::adjacent_find(unique.begin(),unique.end())!=unique.end())return -1;
 std::vector<int> pixelCounts(contextCount);
 {
  std::lock_guard<std::mutex> lock(queueMutex);
  if(queue.size()>=MaxQueue || queuedSmearTaps+tapCount>MaxQueuedSmearTaps)return -2;
  for(int i=0;i<contextCount;++i){
   auto r=FindLocked(ids[i]);
   if(!r||r->releaseSequence||r->status.failed||!r->producerOpen)return -1;
   s->strokes.push_back(r->producerStroke);
   pixelCounts[i]=r->width*r->height;
  }
 }
 int end=0;
 for(int i=0;i<groupCount;++i){
  const auto& g=groups[i];
  if(g.destination<0||g.destination>=contextCount||g.source<0||g.source>=contextCount||
     g.first!=end||g.count<1||g.count>tapCount-end||g.channels<1||g.channels>15||
     (g.lockTransparency!=0&&g.lockTransparency!=1))return -1;
  end+=g.count;
  for(int j=g.first;j<end;++j){
   const auto& t=taps[j];
   if(t.destination>=(uint32_t)pixelCounts[g.destination]||!Finite(&t.sourceX,3)||
      std::abs(t.sourceX)>1073741824.f||std::abs(t.sourceY)>1073741824.f||
      t.strength<=0.f||!t.validTaps||t.validTaps>15u||t.repeat>1u)return -1;
  }
 }
 if(end!=tapCount)return -1;
 s->groups.assign(groups,groups+groupCount);s->taps.assign(taps,taps+tapCount);s->reservedTaps=tapCount;
 std::lock_guard<std::mutex> lock(queueMutex);
 if(queue.size()>=MaxQueue||queuedSmearTaps+tapCount>MaxQueuedSmearTaps)return -2;
 for(int i=0;i<contextCount;++i){
  auto r=FindLocked(ids[i]);
  if(!r||r->releaseSequence||r->status.failed||!r->producerOpen||r->producerStroke!=s->strokes[i])return -1;
 }
 Command c;c.kind=Kind::Dab;c.id=ids[0];c.stroke=s->strokes[0];c.groupedSmear=std::move(s);
 c.sequence=nextSequence++;int sequence=c.sequence;
 queue.push_back(std::move(c));queuedSmearTaps+=tapCount;
 ForRecordsLocked(queue.back(),[](Record& r){++r.status.pendingCount;});
 return sequence;
}catch(...){return -1;}
// 3 (By Claude, 2026-11-06): alpha faces may carry a negative map index for
// faces that are solid together with their neighbours.
// 5 (By Codex, 2026-11-11): connected multi-mesh wrap uses component ownership
// and still checks unrelated occluders. Existing projection behavior is unchanged.
CFMP_API int __cdecl CFMP_GetMultiMeshVersion(){return 5;}
CFMP_API int __cdecl CFMP_GetSurfaceWrapVersion(){return 2;}
CFMP_API int __cdecl CFMP_GetStrokeQualityVersion(){return 20;} // 20 = layer masks and Clip to layer below in LayerInfo.visible bits 1-3 (By Claude, 2026-11-28a). // 19 = Heal blend modes and pinned active-layer sources. // 18 = Heal takes detail from the pre-stroke donor and applies a per-dab RGB offset. // 17 = lining visibility and shared primary ownership. // 16 = alpha-weighted Clone. 15 = GPU Clone source sampling. 14 = layer hue in LayerInfo.visible bits 16-31 + Lock transparency (Flags 1048576). By Claude (2026-11-25a). 13 = stable round coverage. By Claude (2026-11-18c: 12 = CFMP_SetSelectionLookMasked (seam-aware picture); 2026-11-18b: 11 = selection picture, CFMP_SetSelectionLook/CFMP_GetSelectionTexture; 2026-11-18a: 10 = GPU brush selection, CFMP_SetSelectionTarget/SelectDab/RequestSelection/GetSelectionSequence/CopySelection; 2026-11-17a: 9 = layer blend modes in LayerInfo.visible bits 8-15; 2026-11-14b: 1, 2026-11-14c: 2, 2026-11-15a: 3 = CFMP_RefitGeometry, 2026-11-15b: 4 = CFMP_RefitAlphaGeometry, 2026-11-15c: 5 = wrapped dabs ignore other meshes, 2026-11-15d: 6 = Blur mode 4 + CFMP_SetTexelMask, 2026-11-16a: 7 = signed relief brushes, 2026-11-16b: 8 = layer brightness/contrast in LayerInfo.reserved1)
// By Claude (2026-11-15a): new positions for exactly the faces of the last
// CFMP_SetGeometry/CFMP_SetAlphaGeometry, in the same order. The helper refits its
// tree instead of rebuilding it; alpha data stays. Any other count rebuilds.
CFMP_API int __cdecl CFMP_RefitGeometry(int id,const CfmpSurfaceTriangle* triangles,int count)try {std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(!r||count<=0||count>2000000||!triangles)return -1;for(int i=0;i<count;i++)if(!Finite(&triangles[i],15)){ErrorLocked(r,"Non-finite surface geometry.");return -1;}Command c;c.kind=Kind::Refit;c.id=id;c.surface.assign(triangles,triangles+count);return EnqueueLocked(std::move(c),r);} catch(const std::exception& error){try{std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(r)r->error=error.what();}catch(...){}return -1;} catch(...){return -1;}
CFMP_API int __cdecl CFMP_Create(void* anchor,int width,int height,int srgb)try {
 std::lock_guard<std::mutex> lock(queueMutex);if(!anchor||width<1||height<1||width>MaxDimension||height>MaxDimension||queue.size()>=MaxQueue)return -1;
 int id=nextId++;auto r=std::make_shared<Record>();r->width=width;r->height=height;records[id]=r;Command c;c.kind=Kind::Create;c.id=id;c.width=width;c.height=height;c.srgb=srgb;c.anchor=(ID3D11Resource*)anchor;EnqueueLocked(std::move(c),r);return id;
} catch(const std::exception& error){try{std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(0);if(r)r->error=error.what();}catch(...){}return -1;} catch(...){return -1;}
CFMP_API int __cdecl CFMP_Reset(int id,const void* rgba,int byteCount,const CfmpLayerInfo* layers,int layerCount,int activeLayer,const int32_t* tileIndices,int indexCount,const void* tileBytes,int tileByteCount)try {
 std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(!r)return -1;
 int count=((r->width+31)/32)*((r->height+31)/32);
 if(r->producerOpen||!rgba||byteCount!=r->width*r->height*4||!layers||layerCount<1||layerCount>16||activeLayer<0||activeLayer>=layerCount||!tileIndices||indexCount!=count*layerCount||tileByteCount<0||tileByteCount>256*1024*1024||tileByteCount%TileBytes||(!tileBytes&&tileByteCount)){ErrorLocked(r,"Invalid GPU document snapshot.");return -1;}
 for(int i=0;i<layerCount;i++)if(!std::isfinite(layers[i].opacity)||layers[i].opacity<0||layers[i].opacity>1||!std::isfinite(layers[i].saturation)||layers[i].saturation<0||layers[i].saturation>2){ErrorLocked(r,"Invalid layer opacity.");return -1;}
 for(int i=0;i<indexCount;i++)if(tileIndices[i]<-1||tileIndices[i]>=tileByteCount/TileBytes){ErrorLocked(r,"Invalid sparse layer tile.");return -1;}
 Command c;c.kind=Kind::Reset;c.id=id;c.active=activeLayer;c.bytes.assign((const unsigned char*)rgba,(const unsigned char*)rgba+byteCount);c.layers.assign(layers,layers+layerCount);c.indices.assign(tileIndices,tileIndices+indexCount);if(tileByteCount)c.tileBytes.assign((const unsigned char*)tileBytes,(const unsigned char*)tileBytes+tileByteCount);r->status.readbackSequence=0;r->keys.clear();r->tiles.clear();return EnqueueLocked(std::move(c),r);
} catch(const std::exception& error){try{std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(r)r->error=error.what();}catch(...){}return -1;} catch(...){return -1;}
// By Claude (0.50.237): new layer settings (opacity, visibility bits, hue, saturation, brightness,
// contrast) for the layers of the last CFMP_Reset, without re-sending their pixels. Same count.
CFMP_API int __cdecl CFMP_SetLayerInfo(int id,const CfmpLayerInfo* layers,int layerCount)try {
 std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);
 if(!r||r->producerOpen||!layers||layerCount<1||layerCount>16)return -1;
 for(int i=0;i<layerCount;i++)if(!std::isfinite(layers[i].opacity)||layers[i].opacity<0||layers[i].opacity>1||!std::isfinite(layers[i].saturation)||layers[i].saturation<0||layers[i].saturation>2)return -1;
 Command c;c.kind=Kind::LayerInfo;c.id=id;c.layers.assign(layers,layers+layerCount);return EnqueueLocked(std::move(c),r);
} catch(...){return -1;}
CFMP_API int __cdecl CFMP_SetGeometry(int id,const CfmpSurfaceTriangle* triangles,int count)try {std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(!r||count<0||count>2000000||(!triangles&&count))return -1;for(int i=0;i<count;i++)if(!Finite(&triangles[i],15)){ErrorLocked(r,"Non-finite surface geometry.");return -1;}Command c;c.kind=Kind::Geometry;c.id=id;if(count)c.surface.assign(triangles,triangles+count);return EnqueueLocked(std::move(c),r);} catch(const std::exception& error){try{std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(r)r->error=error.what();}catch(...){}return -1;} catch(...){return -1;}
CFMP_API int __cdecl CFMP_SetAlphaGeometry(int id,const CfmpSurfaceTriangle* triangles,int count,
 const CfmpAlphaFace* faces,const CfmpAlphaMap* maps,int mapCount,const uint8_t* coverage,int byteCount)try {
 std::lock_guard<std::mutex> lock(queueMutex);auto record=FindLocked(id);
 if(!record||record->released)return -1;
 if(queue.size()>=MaxQueue)return -2;
 if(!triangles||!faces||!maps||!coverage||count<1||count>2000000||mapCount<1||mapCount>4096||byteCount<1||byteCount>MaxAlphaMaskBytes)
  throw std::invalid_argument("Alpha-mask geometry or sampling data exceeds the supported limits.");
 for(int i=0;i<mapCount;i++){
  const auto& map=maps[i];
  if(map.offset<0||map.width<1||map.height<1||(int64_t)map.offset+(int64_t)map.width*map.height>byteCount||
     (map.flags&~7)||!std::isfinite(map.cutoff)||map.cutoff<0||map.cutoff>1)
   throw std::invalid_argument("Invalid alpha-mask texture sampling data.");
 }
 for(int i=0;i<count;i++){
  if(!Finite(&triangles[i],15)||faces[i].map< -mapCount||faces[i].map>mapCount||(faces[i].map&&!Finite(&faces[i],6)))
   throw std::invalid_argument("Invalid alpha-mask triangle mapping.");
 }
 Command command;command.kind=Kind::Geometry;command.id=id;
 command.surface.assign(triangles,triangles+count);command.alphaFaces.assign(faces,faces+count);
 command.alphaMaps.assign(maps,maps+mapCount);command.bytes.assign(coverage,coverage+byteCount);
 return EnqueueLocked(std::move(command),record);
}catch(const std::exception& error){try{std::lock_guard<std::mutex> lock(queueMutex);ErrorLocked(FindLocked(id),error.what());}catch(...){}return -1;}catch(...){return -1;}
// By Claude (2026-11-15b, version 4): like CFMP_RefitGeometry, plus new alpha faces
// and maps for the same faces (an alpha mask moved, for example eyes following the
// camera). byteCount 0 keeps the coverage bytes of the last alpha upload.
CFMP_API int __cdecl CFMP_RefitAlphaGeometry(int id,const CfmpSurfaceTriangle* triangles,int count,
 const CfmpAlphaFace* faces,const CfmpAlphaMap* maps,int mapCount,const uint8_t* coverage,int byteCount)try {
 std::lock_guard<std::mutex> lock(queueMutex);auto record=FindLocked(id);
 if(!record||record->released)return -1;
 if(queue.size()>=MaxQueue)return -2;
 if(!triangles||!faces||!maps||count<1||count>2000000||mapCount<1||mapCount>4096||byteCount<0||byteCount>MaxAlphaMaskBytes||(byteCount&&!coverage))
  throw std::invalid_argument("Alpha-mask geometry or sampling data exceeds the supported limits.");
 for(int i=0;i<mapCount;i++){
  const auto& map=maps[i];
  if(map.offset<0||map.width<1||map.height<1||(byteCount&&(int64_t)map.offset+(int64_t)map.width*map.height>byteCount)||
     (map.flags&~7)||!std::isfinite(map.cutoff)||map.cutoff<0||map.cutoff>1)
   throw std::invalid_argument("Invalid alpha-mask texture sampling data.");
 }
 for(int i=0;i<count;i++){
  if(!Finite(&triangles[i],15)||faces[i].map< -mapCount||faces[i].map>mapCount||(faces[i].map&&!Finite(&faces[i],6)))
   throw std::invalid_argument("Invalid alpha-mask triangle mapping.");
 }
 Command command;command.kind=Kind::Refit;command.id=id;
 command.surface.assign(triangles,triangles+count);command.alphaFaces.assign(faces,faces+count);
 command.alphaMaps.assign(maps,maps+mapCount);if(byteCount)command.bytes.assign(coverage,coverage+byteCount);
 return EnqueueLocked(std::move(command),record);
}catch(const std::exception& error){try{std::lock_guard<std::mutex> lock(queueMutex);ErrorLocked(FindLocked(id),error.what());}catch(...){}return -1;}catch(...){return -1;}
// By Claude (2026-11-15d): Blur's surface mask, ceil(width*height/32) words (bit per
// texel, row-major); wordCount 0 removes it. Allowed during a stroke (read by dabs only).
CFMP_API int __cdecl CFMP_SetTexelMask(int id,const uint32_t* bits,int wordCount)try {
 std::lock_guard<std::mutex> lock(queueMutex);auto record=FindLocked(id);
 if(!record||wordCount<0||(wordCount&&(!bits||(int64_t)wordCount!=((int64_t)record->width*record->height+31)/32)))return -1;
 Command command;command.kind=Kind::TexelMask;command.id=id;
 if(wordCount)command.pairs.assign(bits,bits+wordCount);
 return EnqueueLocked(std::move(command),record);
} catch(const std::exception& error){try{std::lock_guard<std::mutex> lock(queueMutex);auto record=FindLocked(id);if(record)record->error=error.what();}catch(...){}return -1;}catch(...){return -1;}
CFMP_API int __cdecl CFMP_SetPixelSelection(int id,const void* mask,int byteCount)try {
 std::lock_guard<std::mutex> lock(queueMutex);auto record=FindLocked(id);
 if(!record||record->producerOpen||byteCount<0||(byteCount&&(byteCount!=record->width*record->height||!mask)))return -1;
 Command command;command.kind=Kind::Selection;command.id=id;
 if(byteCount)command.bytes.assign((const unsigned char*)mask,(const unsigned char*)mask+byteCount);
 return EnqueueLocked(std::move(command),record);
} catch(const std::exception& error){try{std::lock_guard<std::mutex> lock(queueMutex);auto record=FindLocked(id);if(record)record->error=error.what();}catch(...){}return -1;}catch(...){return -1;}
static int QueueShape(int id,const void* coverage,int width,int height,bool colored)try {std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(!r||width<0||height<0||width>2048||height>2048||((width||height)&&(!width||!height||!coverage)))return -1;Command c;c.kind=Kind::Shape;c.colorShape=colored;c.id=id;c.width=width;c.height=height;if(width&&height)c.bytes.assign((const unsigned char*)coverage,(const unsigned char*)coverage+width*height*(colored?4:1));return EnqueueLocked(std::move(c),r);} catch(const std::exception& error){try{std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(r)r->error=error.what();}catch(...){}return -1;} catch(...){return -1;}
CFMP_API int __cdecl CFMP_SetShape(int id,const void* coverage,int width,int height){return QueueShape(id,coverage,width,height,false);}
CFMP_API int __cdecl CFMP_SetColorShape(int id,const void* rgba,int width,int height){return QueueShape(id,rgba,width,height,true);}
CFMP_API int __cdecl CFMP_SetSeamMapWithLayerPriority(int id,const uint32_t* pairs,int count,int layerPriority)try {std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(!r||count<0||count>r->width*r->height||(!pairs&&count))return -1;Command c;c.kind=Kind::Seams;c.id=id;c.active=layerPriority?1:0;if(count)c.pairs.assign(pairs,pairs+(size_t)count*2);return EnqueueLocked(std::move(c),r);} catch(const std::exception& error){try{std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(r)r->error=error.what();}catch(...){}return -1;} catch(...){return -1;}
CFMP_API int __cdecl CFMP_SetSeamMap(int id,const uint32_t* pairs,int count){return CFMP_SetSeamMapWithLayerPriority(id,pairs,count,0);}
CFMP_API int __cdecl CFMP_SetTransparencyBase(int id,const void* rgba,int byteCount)try {std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(!r||byteCount<0||(byteCount&&(byteCount!=r->width*r->height*4||!rgba)))return -1;Command c;c.kind=Kind::Transparency;c.id=id;if(byteCount)c.bytes.assign((const unsigned char*)rgba,(const unsigned char*)rgba+byteCount);return EnqueueLocked(std::move(c),r);} catch(const std::exception& error){try{std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(r)r->error=error.what();}catch(...){}return -1;} catch(...){return -1;}
CFMP_API int __cdecl CFMP_SetInspectionMode(int id,int mode)try {std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(!r||mode< -1||mode>12||(mode>5&&mode<9))return -1;Command c;c.kind=Kind::Inspection;c.id=id;c.active=mode;return EnqueueLocked(std::move(c),r);} catch(const std::exception& error){try{std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(r)r->error=error.what();}catch(...){}return -1;} catch(...){return -1;}
CFMP_API int __cdecl CFMP_SetGuideVisibility(int id,int enabled)try {
 std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(!r)return -1;
 Command c;c.kind=Kind::GuideVisibility;c.id=id;c.active=enabled;return EnqueueLocked(std::move(c),r);
} catch(...){return -1;}
CFMP_API void* __cdecl CFMP_GetGuideVisibilityTexture(int id){
 std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);return r?r->guideVisibility:nullptr;
}
static int QueueBeginStroke(int id,bool skin)try {std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(!r||r->producerOpen)return -1;Command c;c.kind=Kind::Begin;c.id=id;c.active=skin?1:0;c.stroke=nextSequence;int sequence=EnqueueLocked(std::move(c),r);if(sequence>0){r->producerStroke=sequence;r->producerOpen=true;r->status.readbackSequence=0;r->status.changedTiles=0;r->keys.clear();r->tiles.clear();}return sequence;} catch(const std::exception& error){try{std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(r)r->error=error.what();}catch(...){}return -1;} catch(...){return -1;}
CFMP_API int __cdecl CFMP_BeginStroke(int id){return QueueBeginStroke(id,false);}
CFMP_API int __cdecl CFMP_BeginSkinStroke(int id){return QueueBeginStroke(id,true);}
CFMP_API int __cdecl CFMP_SetCloneSource(int id,const CfmpCloneView* view,const CfmpCloneFace* faces,int faceCount,const int* donors,int donorCount)try {
 std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);
 if(!r||!r->producerOpen||!view||!Finite(view->rows,48)||faceCount<0||faceCount>2000000||(faceCount&&!faces)||!donors||donorCount<1||donorCount>4096)return -1;
 if(view->rows[10][2]!=(float)faceCount||view->rows[10][0]!=(float)id)return -1;
 Command c;c.id=id;c.stroke=r->producerStroke;c.kind=Kind::CloneSource;c.cloneView=*view;
 for(int k=0;k<donorCount;k++){auto d=FindLocked(donors[k]);if(!d||d->releaseSequence)return -1;}
 if(faceCount)c.cloneFaces.assign(faces,faces+faceCount);
 c.indices.assign(donors,donors+donorCount);return EnqueueLocked(std::move(c),r);
} catch(...){return -1;}
CFMP_API int __cdecl CFMP_RewindDrawing(int id,int stroke)try {
 std::lock_guard<std::mutex> lock(queueMutex);
 auto r=FindLocked(id);
 if(!r||!r->producerOpen||r->producerStroke!=stroke)return -1;
 Command c;c.kind=Kind::RewindDrawing;c.id=id;c.stroke=stroke;
 return EnqueueLocked(std::move(c),r);
} catch(...){return -1;}
static int QueuePaintDab(int id,const CfmpTriangle* triangles,int count,const CfmpParams* parameters,const CfmpDrawing* drawing)try {
 std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(!r||!r->producerOpen||!parameters||!triangles||count<1||count>2000000)return -1;
 if((parameters->flags&128u) && parameters->mode>1 && parameters->mode!=4){ErrorLocked(r,"Multi-mesh GPU painting supports Paint, Eraser and Blur.");return -1;}
 if(parameters->mode==4 && !(parameters->reserved>=1 && parameters->reserved<=16)){ErrorLocked(r,"Invalid blur amount.");return -1;}
 if(!Finite(&parameters->radius,4)||!Finite(parameters->hit,24)||(parameters->radius<=0&&parameters->mode!=3)||parameters->flow<0||parameters->opacity<0||parameters->mode>4){ErrorLocked(r,"Invalid GPU brush settings.");return -1;}
 for(int i=0;i<count;i++){const auto& t=triangles[i];if(!Finite(t.ua,12)||!Finite(&t.det,4)||!Finite(t.a,12)||std::abs(t.det)<1e-12f||t.x1<t.x0||t.y1<t.y0||(int64_t)t.x1-t.x0+1>r->width||(int64_t)t.y1-t.y0+1>r->height){ErrorLocked(r,"This UV brush footprint needs the CPU painting path.");return -1;}}
 if((parameters->flags&24576u)!=0 && parameters->mode!=3){
  bool round=(parameters->flags&8192u)!=0, flexible=(parameters->flags&16384u)!=0,shape=(parameters->flags&2u)!=0;
  if((parameters->flags&4097u)!=4097u || round==flexible || round==shape){ErrorLocked(r,"Invalid improved wrap mode.");return -1;}
  if(flexible){float cx=parameters->brushRight[0],cy=parameters->brushRight[1],rx=parameters->brushUp[0],ry=parameters->brushUp[1];
   if(cx*cx+cy*cy>=.999999f || std::abs(rx*rx+ry*ry-1)>1e-3f){ErrorLocked(r,"Invalid flexible wrap transform.");return -1;}}
 }
 if((parameters->flags&129u)==129u)for(int i=0;i<count;i++)if(triangles[i].pad1<1.f||triangles[i].pad1>16777216.f||std::floor(triangles[i].pad1)!=triangles[i].pad1){ErrorLocked(r,"Wrapped multi-mesh geometry has no valid connected-surface identity.");return -1;}
 if((parameters->flags&4097u)==4097u&&parameters->mode!=3)for(int i=0;i<count;i++)for(int c=0;c<3;c++)if(triangles[i].pad2[c]<0){ErrorLocked(r,"Wrapped brush surface distances must be nonnegative.");return -1;}
 Command c;c.kind=Kind::Dab;c.id=id;c.stroke=r->producerStroke;c.parameters=*parameters;
 if(drawing)c.drawing=*drawing;
 c.triangles.assign(triangles,triangles+count);return EnqueueLocked(std::move(c),r);
} catch(const std::exception& error){try{std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(r)r->error=error.what();}catch(...){}return -1;} catch(...){return -1;}
CFMP_API int __cdecl CFMP_Dab(int id,const CfmpTriangle* triangles,int count,const CfmpParams* parameters){
 return QueuePaintDab(id,triangles,count,parameters,nullptr);
}
CFMP_API int __cdecl CFMP_DrawShapeV2(int id,const CfmpTriangle* triangles,int count,const CfmpParams* parameters,const CfmpDrawing* drawing){
 if(!drawing || !Finite(drawing->end,12) || drawing->kind<1 || drawing->kind>4 || drawing->filled<0 || drawing->filled>2 || drawing->penRadius<=0 || drawing->unitsPerPixel<=0)return -1;
 return QueuePaintDab(id,triangles,count,parameters,drawing);
}
CFMP_API int __cdecl CFMP_CommitStroke(int id,int stroke)try {std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(!r||!r->producerOpen||r->producerStroke!=stroke)return -1;Command c;c.kind=Kind::Commit;c.id=id;c.stroke=stroke;int result=EnqueueLocked(std::move(c),r);if(result>0)r->producerOpen=false;return result;} catch(const std::exception& error){try{std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(r)r->error=error.what();}catch(...){}return -1;} catch(...){return -1;}
CFMP_API int __cdecl CFMP_CancelStroke(int id,int stroke)try {
 std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(!r||stroke<=0)return -1;
 // Cancel queued dabs and commit only for the requested stroke, preserving Begin.
 queue.erase(std::remove_if(queue.begin(),queue.end(),[&](const Command& c){if(References(c,id,stroke)&&(c.kind==Kind::Dab||c.kind==Kind::Commit||c.kind==Kind::CloneSource)){FinishPendingLocked(c);return true;}return false;}),queue.end());
 Command c;c.kind=Kind::Cancel;c.id=id;c.stroke=stroke;int result=EnqueueLocked(std::move(c),r);if(result>0){r->cancellations[result]=0;if(r->producerStroke==stroke)r->producerOpen=false;}return result;
} catch(const std::exception& error){try{std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(r)r->error=error.what();}catch(...){}return -1;} catch(...){return -1;}
CFMP_API int __cdecl CFMP_GetCancellationResult(int id,int sequence){std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(!r)return -1;auto result=r->cancellations.find(sequence);return result==r->cancellations.end()?-1:result->second;}
CFMP_API int __cdecl CFMP_Release(int id)try {
 std::lock_guard<std::mutex> lock(queueMutex);
 auto r=FindLocked(id);
 if(!r)return -1;
 if(r->releaseSequence)return r->releaseSequence;
 queue.erase(std::remove_if(queue.begin(),queue.end(),[&](const Command& c){
  if(!References(c,id))return false;
  FinishPendingLocked(c);
  return true;
 }),queue.end());
 for(auto& cancellation:r->cancellations)if(cancellation.second==0)cancellation.second=-1;
 r->producerOpen=false;
 Command c;c.kind=Kind::Release;c.id=id;
 r->releaseSequence=EnqueueLocked(std::move(c),r);
 return r->releaseSequence;
} catch(const std::exception& error){try{std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(r)r->error=error.what();}catch(...){}return -1;} catch(...){return -1;}

CFMP_API int __cdecl CFMP_AcknowledgeRelease(int id,int sequence){
 std::lock_guard<std::mutex> lock(queueMutex);
 auto it=records.find(id);
 if(it==records.end())return 0;
 const Record& r=*it->second;
 if(!r.released||r.releaseSequence!=sequence||r.status.completedSequence!=sequence)return 0;
 records.erase(it);
 return 1;
}
// By Claude (2026-11-18a, version 10): GPU brush selection. See paint_api.h.
CFMP_API int __cdecl CFMP_GetMultiSelectionVersion(){return 1;}
CFMP_API int __cdecl CFMP_SetSelectionTarget(int id,const uint32_t* words,int wordCount)try {
 std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);
 if(!r||r->released||wordCount<0||(wordCount&&(!words||(int64_t)wordCount!=((int64_t)r->width*r->height+31)/32)))return -1;
 Command c;c.kind=Kind::SelectionTarget;c.id=id;if(wordCount)c.pairs.assign(words,words+wordCount);return EnqueueLocked(std::move(c),r);
} catch(const std::exception& error){try{std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(r)r->error=error.what();}catch(...){}return -1;} catch(...){return -1;}
CFMP_API int __cdecl CFMP_SelectDab(int id,const CfmpTriangle* triangles,int count,const CfmpParams* parameters)try {
 std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(!r||r->released||!parameters||!triangles||count<1||count>2000000)return -1;
 if((parameters->mode!=5&&parameters->mode!=6)||(parameters->flags&~(4u|128u|131072u))||!Finite(&parameters->radius,4)||!Finite(parameters->hit,24)||parameters->radius<=0){ErrorLocked(r,"Invalid GPU brush selection settings.");return -1;}
 for(int i=0;i<count;i++){const auto& t=triangles[i];if(!Finite(t.ua,12)||!Finite(&t.det,4)||!Finite(t.a,12)||std::abs(t.det)<1e-12f||t.x1<t.x0||t.y1<t.y0||(int64_t)t.x1-t.x0+1>r->width||(int64_t)t.y1-t.y0+1>r->height){ErrorLocked(r,"This UV brush footprint needs the CPU selection path.");return -1;}}
 Command c;c.kind=Kind::SelectDab;c.id=id;c.parameters=*parameters;c.triangles.assign(triangles,triangles+count);return EnqueueLocked(std::move(c),r);
} catch(const std::exception& error){try{std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(r)r->error=error.what();}catch(...){}return -1;} catch(...){return -1;}
CFMP_API int __cdecl CFMP_RequestSelection(int id)try {std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(!r||r->released)return -1;Command c;c.kind=Kind::SelectionRead;c.id=id;return EnqueueLocked(std::move(c),r);} catch(...){return -1;}
CFMP_API int __cdecl CFMP_GetSelectionSequence(int id){std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);return r?r->selectionSequence:-1;}
CFMP_API int __cdecl CFMP_CopySelection(int id,uint32_t* words,int wordCount){std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(!r||!words||r->selectionWords.empty()||wordCount!=(int)r->selectionWords.size())return -1;std::memcpy(words,r->selectionWords.data(),r->selectionWords.size()*4);return r->selectionSequence;}
// By Claude (2026-11-18b, version 11): selection picture. See paint_api.h.
CFMP_API int __cdecl CFMP_SetSelectionLook(int id,int style,uint32_t outline,uint32_t fill,int fillAlpha,int tintAlpha,int period,int gridLine)try {
 std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);
 if(!r||r->released||style<-1||style>3||fillAlpha<0||fillAlpha>255||tintAlpha<0||tintAlpha>255||period<1||period>65535||gridLine<1||gridLine>65535)return -1;
 Command c;c.kind=Kind::SelectionLook;c.id=id;c.active=style;c.pairs={outline&0xffffffu,fill&0xffffffu,(uint32_t)fillAlpha|((uint32_t)tintAlpha<<8),(uint32_t)period|((uint32_t)gridLine<<16)};return EnqueueLocked(std::move(c),r);
} catch(...){return -1;}
// By Claude (2026-11-18c, version 12): as CFMP_SetSelectionLook; useTexelMask != 0 makes the picture
// treat pixels outside the texel mask (CFMP_SetTexelMask) as not part of the mesh (UV seams).
CFMP_API int __cdecl CFMP_SetSelectionLookMasked(int id,int style,uint32_t outline,uint32_t fill,int fillAlpha,int tintAlpha,int period,int gridLine,int useTexelMask)try {
 std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);
 if(!r||r->released||style<-1||style>3||fillAlpha<0||fillAlpha>255||tintAlpha<0||tintAlpha>255||period<1||period>65535||gridLine<1||gridLine>65535)return -1;
 Command c;c.kind=Kind::SelectionLook;c.id=id;c.active=style;c.pairs={outline&0xffffffu,fill&0xffffffu,(uint32_t)fillAlpha|((uint32_t)tintAlpha<<8)|(useTexelMask?65536u:0u),(uint32_t)period|((uint32_t)gridLine<<16)};return EnqueueLocked(std::move(c),r);
} catch(...){return -1;}
CFMP_API void* __cdecl CFMP_GetSelectionTexture(int id){std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);return r?r->selectionPicture:nullptr;}
CFMP_API void* __cdecl CFMP_GetRenderEventFunc(){return(void*)&RenderEvent;}
CFMP_API void __cdecl CFMP_GetStatus(int id,CfmpStatus* status){if(!status)return;std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);*status=r?r->status:CfmpStatus{};if(!r)status->failed=1;}
CFMP_API void* __cdecl CFMP_GetPreviewTexture(int id){std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);return r?r->preview:nullptr;}
CFMP_API void* __cdecl CFMP_GetTransparencyTexture(int id){std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);return r?r->transparency:nullptr;}
CFMP_API void* __cdecl CFMP_GetInspectionTexture(int id){std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);return r?r->inspection:nullptr;}
CFMP_API void* __cdecl CFMP_GetModelInspectionTexture(int id){std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);return r?r->modelInspection:nullptr;}
CFMP_API int __cdecl CFMP_CopyChangedTiles(int id,int32_t* keys,int keyCapacity,void* bytes,int byteCapacity){std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);if(!r||!r->status.readbackSequence||keyCapacity<(int)r->keys.size()||byteCapacity<(int)r->tiles.size()||(!keys&&!r->keys.empty())||(!bytes&&!r->tiles.empty()))return -1;if(!r->keys.empty())std::memcpy(keys,r->keys.data(),r->keys.size()*4);if(!r->tiles.empty())std::memcpy(bytes,r->tiles.data(),r->tiles.size());int copied=(int)r->keys.size();std::vector<int32_t>().swap(r->keys);std::vector<unsigned char>().swap(r->tiles);return copied;}
CFMP_API int __cdecl CFMP_GetError(int id,char* destination,int capacity){std::lock_guard<std::mutex> lock(queueMutex);auto r=FindLocked(id);std::string error=r?r->error:"GPU context unavailable.";if(destination&&capacity>0){size_t count=std::min(error.size(),(size_t)capacity-1);std::memcpy(destination,error.data(),count);destination[count]=0;}return(int)error.size()+1;}
#include "overlay_placement.inl"
