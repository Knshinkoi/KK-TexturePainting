// The render thread owns these buffers. Stroke setup uploads the immutable
// donor UVs and island masks once. A dab only supplies its brush triangles
// and a small unfolding of the surface around the cursor.
namespace {
struct SmearLookupConstants {
 uint32_t chartCount,allowLocal;
 float chartReach,chartCell;
 float previousX,previousY;
 uint32_t faceCount,gridSide;
};
static_assert(sizeof(SmearLookupConstants)==32,"Surface lookup constants");
// A dab's unfolded UV chart is local to the brush. Index its triangles once
// in stable order. Extreme overlap is declined before any GPU work is queued.
bool IndexLookupChart(SmearCommand& command,const CfmpLookupChart* chart,int chartCount,float reach,float cell){
 if(!chartCount)return true;
 float extent=reach/cell;
 if(!(reach>0&&cell>0&&std::isfinite(extent)&&extent<=35.f))return false;
 int base=(int)std::floor(-extent);
 int side=(int)std::floor(extent)-base+1;
 auto cellOf=[&](float coordinate){
  return std::clamp((int)std::floor(std::clamp(coordinate,-reach,reach)/cell)-base,0,side-1);
 };
 command.gridSide=side;
 command.chartRanges.resize(side*side);
 struct CellBox {int x0,x1,y0,y1;};
 std::vector<CellBox> boxes;
 boxes.reserve(chartCount);
 uint32_t total=0,largest=0;
 for(int i=0;i<chartCount;++i){
  const auto& t=chart[i];
  CellBox box={cellOf(std::min({t.a[0],t.b[0],t.c[0]})),cellOf(std::max({t.a[0],t.b[0],t.c[0]})),
               cellOf(std::min({t.a[1],t.b[1],t.c[1]})),cellOf(std::max({t.a[1],t.b[1],t.c[1]}))};
  boxes.push_back(box);
  total+=(box.x1-box.x0+1)*(box.y1-box.y0+1);
  if(total>512*1024)return false;
  for(int y=box.y0;y<=box.y1;++y)for(int x=box.x0;x<=box.x1;++x){
   uint32_t count=++command.chartRanges[y*side+x].count;
   if(count>256)return false;
   largest=std::max(largest,count);
  }
 }
 if(command.lookupSlots*largest>64u*1024u*1024u)return false;
 uint32_t offset=0;
 std::vector<uint32_t> cursor;
 cursor.reserve(command.chartRanges.size());
 for(auto& range:command.chartRanges){
  cursor.push_back(offset);range.first=offset;offset+=range.count;
 }
 command.chartIndices.resize(total);
 for(size_t i=0;i<boxes.size();++i){
  const auto& box=boxes[i];
  for(int y=box.y0;y<=box.y1;++y)for(int x=box.x0;x<=box.x1;++x)
   command.chartIndices[cursor[y*side+x]++]=(uint32_t)i;
 }
 return true;
}

void EnsureLookupBuffer(State& owner,Buffer& buffer,UINT stride,size_t count,bool writable){
 if(buffer.bytes/stride<count)buffer=owner.Make(stride,count,nullptr,writable);
}
void EnsureLookupShader(State& host,ComPtr<ID3D11ComputeShader>& shader,const void* code,size_t size){
 if(!shader)Check(host.device->CreateComputeShader(code,size,nullptr,&shader),"Create Smear surface lookup shader");
}
void RunSmearLookup(const SmearCommand& s,State& host,const std::vector<std::shared_ptr<Record>>& parts){
 if(!s.faces.empty()){
  host.lookupFaces=host.Make(sizeof(CfmpLookupFace),s.faces.size(),s.faces.data(),false);
  host.lookupWords=s.words.empty()?Buffer():host.Make(sizeof(CfmpLookupWord),s.words.size(),s.words.data(),false);
  host.lookupSources.resize(s.faces.size());
  for(size_t i=0;i<s.faces.size();++i)host.lookupSources[i]=s.faces[i].source;
  host.lookupContexts=s.contexts;host.lookupStroke=s.strokes[0];host.lookupFaceCount=(int)s.faces.size();
  return;
 }
 if(host.lookupStroke!=s.strokes[0]||host.lookupContexts!=s.contexts)
  throw std::runtime_error("Smear surface data doesn't match the current grouped stroke.");
 if(!host.lookupCB){
  D3D11_BUFFER_DESC desc={};desc.ByteWidth=sizeof(SmearLookupConstants);
  desc.BindFlags=D3D11_BIND_CONSTANT_BUFFER;desc.Usage=D3D11_USAGE_DEFAULT;
  Check(host.device->CreateBuffer(&desc,nullptr,&host.lookupCB),"Create surface lookup constants");
 }
 EnsureLookupShader(host,host.lookupGather,GatherLocatedSmearBytes,sizeof(GatherLocatedSmearBytes));
 EnsureLookupShader(host,host.lookupApply,ApplyLocatedSmearBytes,sizeof(ApplyLocatedSmearBytes));
 EnsureLookupBuffer(host,host.lookupLocations,32,s.lookupSlots,true);
 EnsureLookupBuffer(host,host.smearResults,8,s.lookupSlots,true);
 if(!s.chart.empty()){
  EnsureLookupBuffer(host,host.lookupChart,sizeof(CfmpLookupChart),s.chart.size(),false);
  host.Upload(host.lookupChart,s.chart.data(),s.chart.size()*sizeof(CfmpLookupChart));
  EnsureLookupBuffer(host,host.lookupGrid,sizeof(LookupRange),s.chartRanges.size(),false);
  host.Upload(host.lookupGrid,s.chartRanges.data(),s.chartRanges.size()*sizeof(LookupRange));
  EnsureLookupBuffer(host,host.lookupEntries,4,s.chartIndices.size(),false);
  host.Upload(host.lookupEntries,s.chartIndices.data(),s.chartIndices.size()*4);
 }
 std::unordered_map<int,int> chartIndices;
 std::vector<bool> chartDonors(parts.size(),false);
 for(size_t i=0;i<s.chart.size();++i){
  int face=s.chart[i].face;
  if(face<0||face>=host.lookupFaceCount)throw std::runtime_error("Invalid face in Smear surface chart.");
  chartIndices.emplace(face,(int)i);chartDonors[host.lookupSources[face]]=true;
 }
 auto* context=host.context.Get();
 host.Unbind();
 std::vector<unsigned> offsets;
 unsigned start=0;
 for(const auto& batch:s.batches){
  State& dst=*parts[batch.destination]->gpu;
  if(!dst.bvh.resource)throw std::runtime_error("The Smear receiver has no GPU surface geometry.");
  if((batch.brush.flags&2u)&&!dst.constants.mips)throw std::runtime_error("The Smear brush image is unavailable.");
  if((batch.brush.flags&16u)&&!dst.pixelSelection.resource)throw std::runtime_error("The Smear selection is unavailable.");
  const auto* first=s.receivers.data()+batch.first;
  std::vector<int> receiverChart(batch.count,-1);
  std::vector<Job> work;
  for(int i=0;i<batch.count;++i){
   const auto& t=first[i];
   int face=(int)t.pad0-1;
   if(face<0||face>=host.lookupFaceCount)throw std::runtime_error("The Smear receiver lost its mesh face.");
   auto found=chartIndices.find(face);
   if(found!=chartIndices.end())receiverChart[i]=found->second;
   unsigned count=(t.x1-t.x0+1)*(t.y1-t.y0+1);
   for(unsigned j=0;j<count;j+=256)work.push_back({(unsigned)i,j});
  }
  offsets.push_back(start);
  if(work.size()>(s.lookupSlots-start)/256)throw std::runtime_error("Invalid Smear surface job range.");
  EnsureLookupBuffer(host,host.lookupReceiver,4,receiverChart.size(),false);
  host.Upload(host.lookupReceiver,receiverChart.data(),receiverChart.size()*4);
  if(dst.triangleCapacity<(size_t)batch.count){
   dst.triangles=dst.Make(sizeof(CfmpTriangle),batch.count,nullptr,false);dst.triangleCapacity=batch.count;
  }
  if(dst.jobCapacity<work.size()){dst.jobs=dst.Make(sizeof(Job),work.size(),nullptr,false);dst.jobCapacity=work.size();}
  dst.Upload(dst.triangles,first,batch.count*sizeof(CfmpTriangle));
  dst.Upload(dst.jobs,work.data(),work.size()*sizeof(Job));
  dst.constants.brush=batch.brush;
  dst.UseFalloff((batch.brush.flags&2u)?nullptr:s.falloff.get());
  dst.constants.brush.width=dst.width;dst.constants.brush.height=dst.height;
  dst.constants.brush.jobCount=(uint32_t)work.size();dst.constants.brush.triangleCount=batch.count;
  dst.ReserveOwnerRanks(batch.count);
  dst.constants.unused0=0;
  dst.constants.flatRect[3]=start/256;
  SmearLookupConstants local={(uint32_t)s.chart.size(),(uint32_t)batch.allowLocal,batch.chartReach,
   batch.chartCellSize,batch.previousX,batch.previousY,(uint32_t)host.lookupFaceCount,s.gridSide};
  context->UpdateSubresource(host.lookupCB.Get(),0,nullptr,&local,0,0);
  ID3D11Buffer* lcb=host.lookupCB.Get();context->CSSetConstantBuffers(1,1,&lcb);
  if(dst.alphaFaces.resource)EnsureLookupShader(host,host.lookupAlpha,LookupAlphaSmearBytes,sizeof(LookupAlphaSmearBytes));
  else EnsureLookupShader(host,host.lookup,LookupSmearBytes,sizeof(LookupSmearBytes));
  // Keep long visibility walks preemptible on devices doing display work.
  const unsigned jobsPerDispatch=256;
  for(unsigned offset=0;offset<work.size();offset+=jobsPerDispatch){
   dst.constants.jobOffset=offset;dst.Bind();
   ID3D11ShaderResourceView* meta[]={host.lookupFaces.srv.Get(),s.chart.empty()?nullptr:host.lookupChart.srv.Get(),
    host.lookupWords.srv.Get(),host.lookupReceiver.srv.Get(),s.gridSide?host.lookupGrid.srv.Get():nullptr,
    s.gridSide?host.lookupEntries.srv.Get():nullptr};
   context->CSSetShaderResources(24,6,meta);
   auto* loc=host.lookupLocations.uav.Get();context->CSSetUnorderedAccessViews(6,1,&loc,nullptr);
   context->CSSetShader(dst.alphaFaces.resource?host.lookupAlpha.Get():host.lookup.Get(),nullptr,0);
   context->Dispatch(std::min<unsigned>(jobsPerDispatch,(unsigned)work.size()-offset),1,1);dst.Unbind();
  }
  start+=(unsigned)work.size()*256;
 }
 offsets.push_back(start);
 // Sample all participating layers before writing to any of them, so two
 // textures may both be a donor and receiver during this dab.
 for(int phase=0;phase<2;++phase)for(size_t b=0;b<s.batches.size();++b){
  const auto& batch=s.batches[b];State& dst=*parts[batch.destination]->gpu;
  for(size_t source=0;source<(phase?1:parts.size());++source){
   if(!phase && !chartDonors[source] && (!batch.allowLocal||(int)source!=batch.destination))continue;
   State& src=*parts[source]->gpu;
   for(unsigned offset=offsets[b];offset<offsets[b+1];){
    unsigned count=std::min<unsigned>(65535*64,offsets[b+1]-offset);
    Constants args=dst.constants;args.brush.jobCount=count;args.jobOffset=offset;
    if(!phase){
     args.brush.width=src.width;args.brush.height=src.height;args.flatRect[0]=(uint32_t)source;
     dst.BindConstants(args);
     auto* donor=src.active.srv.Get();auto* before=dst.active.srv.Get();
     context->CSSetShaderResources(1,1,&before);context->CSSetShaderResources(12,1,&donor);
     auto* owner=dst.owners.uav.Get();context->CSSetUnorderedAccessViews(0,1,&owner,nullptr);
     auto* sampled=host.smearResults.uav.Get();context->CSSetUnorderedAccessViews(7,1,&sampled,nullptr);
     context->CSSetShader(host.lookupGather.Get(),nullptr,0);
    }else{
     dst.Bind(&args);
     auto* sampled=host.smearResults.srv.Get();context->CSSetShaderResources(23,1,&sampled);
     context->CSSetShader(host.lookupApply.Get(),nullptr,0);
    }
    auto* loc=host.lookupLocations.srv.Get();context->CSSetShaderResources(22,1,&loc);
    context->Dispatch((count+63)/64,1,1);dst.Unbind();offset+=count;
   }
  }
  if(phase){dst.Pad(false);dst.Inspect();++dst.dabs;}
 }
}

struct LookupSize { int width,height; };
int CaptureLookup(SmearCommand& s,const int* ids,int n,std::vector<LookupSize>& sizes){
 std::lock_guard<std::mutex> lock(queueMutex);
 if(queue.size()>=MaxQueue || queuedSmearTaps+s.reservedTaps>MaxQueuedSmearTaps)return -2;
 for(int i=0;i<n;++i){
  auto r=FindLocked(ids[i]);
  if(!r||r->releaseSequence||r->status.failed||!r->producerOpen)return -1;
  if(std::find(s.contexts.begin(),s.contexts.end(),ids[i])!=s.contexts.end())return -1;
  s.contexts.push_back(ids[i]);s.strokes.push_back(r->producerStroke);
  sizes.push_back({r->width,r->height});
 }
 return 1;
}
int EnqueueLookup(std::unique_ptr<SmearCommand> s){
 std::lock_guard<std::mutex> lock(queueMutex);
 if(queue.size()>=MaxQueue||queuedSmearTaps+s->reservedTaps>MaxQueuedSmearTaps)return -2;
 for(size_t i=0;i<s->contexts.size();++i){
  auto r=FindLocked(s->contexts[i]);
  if(!r||r->releaseSequence||r->status.failed||!r->producerOpen||r->producerStroke!=s->strokes[i])return -1;
 }
 Command c;c.kind=Kind::Dab;c.id=s->contexts[0];c.stroke=s->strokes[0];c.groupedSmear=std::move(s);
 c.groupedSmear->falloff=currentFalloff;
 int seq=c.sequence=nextSequence++;size_t taps=c.groupedSmear->reservedTaps;
 queue.push_back(std::move(c));queuedSmearTaps+=taps;
 ForRecordsLocked(queue.back(),[](Record& r){++r.status.pendingCount;});
 return seq;
}
}
CFMP_API int __cdecl CFMP_GetSmearLookupVersion(){return 1;}
CFMP_API int __cdecl CFMP_SetSmearLookup(int host,const int* ids,int n,const CfmpLookupFace* faces,
 int faceCount,const CfmpLookupWord* words,int wordCount)try{
 if(!ids||n<1||n>256||host!=ids[0]||!faces||faceCount<1||wordCount<0||(wordCount&&!words))return -1;
 if(faceCount>500000||wordCount>4*1024*1024)return -3;
 std::unique_ptr<SmearCommand> c(new SmearCommand);
 c->reservedTaps=(faceCount*sizeof(CfmpLookupFace)+wordCount*sizeof(CfmpLookupWord)+31)/32;
 std::vector<LookupSize> sizes;int captured=CaptureLookup(*c,ids,n,sizes);if(captured<0)return captured;
 for(int i=0;i<faceCount;++i){
  const auto& f=faces[i];
  if(!Finite(f.ua,10)||f.source<0||f.source>=n||f.owner<=0||f.width!=sizes[f.source].width||
     f.height!=sizes[f.source].height||(f.repeat&~1)||(f.selected&~1)||f.wordStart<0||
     f.wordStart>wordCount||f.wordCount<0||f.wordCount>wordCount-f.wordStart)return -1;
 }
 c->faces.assign(faces,faces+faceCount);if(wordCount)c->words.assign(words,words+wordCount);
 return EnqueueLookup(std::move(c));
}catch(...){return -1;}
CFMP_API int __cdecl CFMP_GroupedSmearLookup(const int* ids,int n,const CfmpLookupBatch* batches,int batchCount,
 const CfmpTriangle* triangles,int triangleCount,const CfmpLookupChart* chart,int chartCount)try{
 if(!ids||n<1||n>256||!batches||batchCount<1||batchCount>n||!triangles||triangleCount<1||
    chartCount<0||(chartCount&&!chart))return -1;
 if(triangleCount>MaxSmearTaps/256||chartCount>12000)return -3;
 std::unique_ptr<SmearCommand> c(new SmearCommand);
 std::vector<LookupSize> sizes;int captured=CaptureLookup(*c,ids,n,sizes);if(captured<0)return captured;
 std::vector<bool> seen(n,false);
 size_t samples=0;int end=0;
 for(int i=0;i<batchCount;++i){
  const auto& b=batches[i];
  if(b.destination<0||b.destination>=n||seen[b.destination]||b.first!=end||
     b.count<1||b.count>triangleCount-end||(b.allowLocal&~1)||!Finite(&b.previousX,2)||
     !Finite(&b.chartReach,2)||!b.brush.channels||(b.brush.channels&~15u)||
     !Finite(&b.brush.radius,4)||!Finite(b.brush.hit,24)||b.brush.radius<=0||b.brush.flow<0||b.brush.opacity<0)return -1;
  if(chartCount&&(b.chartCellSize!=batches[0].chartCellSize||b.chartReach!=batches[0].chartReach))return -1;
  seen[b.destination]=true;end+=b.count;
  for(int j=b.first;j<end;++j){
   const auto& t=triangles[j];int64_t w=(int64_t)t.x1-t.x0+1,h=(int64_t)t.y1-t.y0+1;
   if(w<1||h<1||w>sizes[b.destination].width||h>sizes[b.destination].height||!Finite(t.ua,12)||
      !Finite(&t.det,16)||std::abs(t.det)<1e-12f||t.pad0<1||t.pad0>500000||std::floor(t.pad0)!=t.pad0)return -1;
   samples+=(size_t)((w*h+255)/256)*256;
   if(samples>MaxSmearTaps)return -3;
  }
 }
 if(end!=triangleCount)return -1;
 // Each donor texture is sampled through its own D3D11 view. Bound that
 // pass count too when many checked documents share a very large brush.
 if(samples*(size_t)std::min(n,chartCount+1)>64u*1024u*1024u)return -3;
 for(int i=0;i<chartCount;++i)if(chart[i].face<0||!Finite(chart[i].a,6))return -1;
 c->lookupSlots=samples;
 if(!IndexLookupChart(*c,chart,chartCount,batches[0].chartReach,batches[0].chartCellSize))return -3;
 c->batches.assign(batches,batches+batchCount);c->receivers.assign(triangles,triangles+triangleCount);
 if(chartCount)c->chart.assign(chart,chart+chartCount);
 c->reservedTaps=samples+(chartCount*sizeof(CfmpLookupChart)+c->chartRanges.size()*sizeof(LookupRange)+
                          c->chartIndices.size()*sizeof(uint32_t)+31)/32;
 return EnqueueLookup(std::move(c));
}catch(...){return -1;}
