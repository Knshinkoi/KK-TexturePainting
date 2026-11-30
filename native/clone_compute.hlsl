// By Codex. Each donor runs CloneRead with its own resident layer stack bound.
// A bounded batch is fully sampled before any destination lanes in that batch write.
#include "paint_compute.hlsl"
StructuredBuffer<float4> CloneView : register(t23);
// Rows 0..3 project world -> clip, 4..7 unproject. 8 is viewport scale/bias in GUI pixels.
// 9 is xy offset, canvas, source flags (bits 0/1/2: layer only/respect alpha/Heal,
// bits 3+: picked layer index + 1). 10 is target id, canvas repeat or model's picked document id, receiver face count, multi.
float4 TransformClone(float4 p,uint row) {
    return float4(dot(CloneView[row],p),dot(CloneView[row+1],p),dot(CloneView[row+2],p),dot(CloneView[row+3],p));
}
#ifdef CF_CLONE_LOCATE
struct DonorFace {float2 a,b,c;uint doc,repeat;};
StructuredBuffer<DonorFace> CloneFaces : register(t22);
RWStructuredBuffer<uint4> AddressesOut : register(u7);
uint4 CloneAt(float2 screen) {
    float2 ndc=(screen-CloneView[8].zw)/CloneView[8].xy;
    float4 a=TransformClone(float4(ndc,-1,1),4), b=TransformClone(float4(ndc,0,1),4);
    float3 origin=a.xyz/a.w, direction=normalize(b.xyz/b.w-origin);
    double best=3.402823e38;float blocker=3.402823e38f;uint rank=0xffffffffu;float2 bary=0;
    for(uint node=0;node<BvhCount;) {
        BvhNode n=Bvh[node];if(!BoxHit(origin,direction,n.lo,n.hi,(float)best)){node=n.escape;continue;}
        for(uint j=0;j<n.count;j++){
            SurfaceTriangle tri=Surface[n.first+j];uint index=tri.selected>>1;
            bool receiver=index<(uint)CloneView[10].z;
            if(!receiver && !CloneView[10].w)continue;
            double d;float2 uv;
            if(!RayTriangle(origin,direction,tri,d,uv)||d>best||!MaskVisible(index,uv))continue;
            if(!receiver){blocker=min(blocker,(float)d+max(0.f,tri.ua.y)+.000015f);continue;}
            if(d<best||index<rank){best=d;rank=index;bary=uv;}
        }
        node++;
    }
    if(rank==0xffffffffu || (float)best>blocker)return 0;
    DonorFace f=CloneFaces[rank];float2 texel=f.a*(1-bary.x-bary.y)+f.b*bary.x+f.c*bary.y;
    return uint4(f.doc,asuint(texel),f.repeat);
}
// Each cache slot has one writer per dispatch. The resolve dispatch starts after
// all writers finish and verifies the full pixel key before consuming an address.
struct SourcePixel { uint batch; uint key; uint4 address; };
RWStructuredBuffer<SourcePixel> PixelCache : register(u6);
bool CachePixel(float2 pixel, out uint slot, out uint key) {
    slot=0; key=0;
    if(any(abs(pixel)>32767.f))return false;
    uint2 xy=asuint((int2)pixel);
    key=((xy.y&65535u)<<16)|(xy.x&65535u);
    slot=((xy.y&255u)<<8)|(xy.x&255u);
    return true;
}
void PreparePixel(float2 pixel) {
    uint slot,key,previous;
    if(!CachePixel(pixel,slot,key))return;
    InterlockedExchange(PixelCache[slot].batch,Unused1,previous);
    if(previous==Unused1)return;
    if(previous==0 || PixelCache[slot].key!=key){
        PixelCache[slot].key=key;
        PixelCache[slot].address=CloneAt(pixel+.5f);
    }
}
uint4 SourceAddress(float2 pixel) {
    uint slot,key;
    if(CachePixel(pixel,slot,key) && PixelCache[slot].key==key)
        return PixelCache[slot].address;
    return CloneAt(pixel+.5f);
}
uint4 PrepareModel(float3 world) {
    float4 clip=TransformClone(float4(world,1),0);
    if(clip.w<=0 || dot(CloneView[11],float4(world,1))<=0)return 0;
    float2 at=clip.xy/clip.w*CloneView[8].xy+CloneView[8].zw+CloneView[9].xy-.5f;
    float2 base=floor(at);
    [loop]for(uint k=0;k<4;k++)PreparePixel(base+float2(k&1,k>>1));
    return uint4(1,asuint(at),0);
}
uint4 ResolveModel(float2 at) {
    float2 base=floor(at),f=frac(at),uv[4];uint4 picked=0;float best=-1;bool together=true;uint first=0;
    [loop]for(uint k=0;k<4;k++){
        uint4 tap=SourceAddress(base+float2(k&1,k>>1));uv[k]=asfloat(tap.yz);
        if(k==0)first=tap.x;
        float2 delta=uv[k]-uv[0];together=together&&tap.x!=0&&tap.x==first&&dot(delta,delta)<64.f;
        float w=((k&1)?f.x:1-f.x)*((k&2)?f.y:1-f.y);
        if(tap.x && w>best){picked=tap;best=w;}
    }
    if(together)picked.yz=asuint(lerp(lerp(uv[0],uv[1],f.x),lerp(uv[2],uv[3],f.x),f.y));
    return picked;
}
[numthreads(64,1,1)]void CloneLocate(uint3 group:SV_GroupID,uint thread:SV_GroupIndex){
    uint2 job=Jobs[group.x+JobOffset];Triangle t=Triangles[job.x];
    uint span=t.x1-t.x0+1,count=span*(t.y1-t.y0+1);
    for(uint k=thread;k<256;k+=64){
        uint i=job.y+k,slot=group.x*256+k;uint4 addr=0;
        if(i<count){
            int2 xy=int2(t.x0+(int)(i%span),t.y0+(int)(i/span));
            uint pixel=Mod(xy.y,Height)*Width+Mod(xy.x,Width);float feather;float3 world;float2 local;
            if(Owners[pixel]==OwnerBase+job.x && Evaluate(t,i,false,pixel,feather,world,local)){
                if(CloneView[9].z!=0)addr=uint4((uint)CloneView[10].x,asuint(float2(pixel%Width,pixel/Width)+CloneView[9].xy),(uint)CloneView[10].y);
                else addr=PrepareModel(world);
            }
        }
        AddressesOut[slot]=addr;
    }
}
[numthreads(256,1,1)]void CloneResolve(uint slot:SV_DispatchThreadID){
    uint4 projected=AddressesOut[slot];
    if(projected.x)AddressesOut[slot]=ResolveModel(asfloat(projected.yz));
}
#endif
#ifdef CF_CLONE_READ
StructuredBuffer<uint4> CloneAddresses : register(t22);
RWStructuredBuffer<uint2> InkOut : register(u7);
[numthreads(256,1,1)]void CloneRead(uint slot:SV_DispatchThreadID){
    uint4 addr=CloneAddresses[slot];if(addr.x!=Unused1)return;
    float2 texel=asfloat(addr.yz),f=frac(texel);int2 base=(int2)floor(texel);
    precise float4 sum=0;precise float amount=0;
    [loop]for(uint k=0;k<4;k++){
        float w=((k&1)?f.x:1-f.x)*((k&2)?f.y:1-f.y);if(w<=0)continue;
        int2 p=base+int2(k&1,k>>1);
        if(addr.w)p=int2(Mod(p.x,Width),Mod(p.y,Height));
        else if(any(p<0)||any(p>=int2(Width,Height)))continue;
        uint pixel=p.y*Width+p.x;float4 color;
        uint sourceFlags=(uint)CloneView[9].w;
        bool strokeStart=(sourceFlags&4u)!=0 && Unused0!=0;
        if(sourceFlags&1u){
            uint picked=sourceFlags>>3;
            uint index=picked && (CloneView[9].z || Unused1==(uint)CloneView[10].y) ? picked-1 : ActiveLayer;
            if(index>=LayerCount)continue;
            uint2 layer=index==ActiveLayer ? (strokeStart?Before[pixel]:Active[pixel]) : Sparse(index,pixel);
            float rgbCoverage=max(max(Byte(layer.y,0),Byte(layer.y,1)),Byte(layer.y,2));
            float alphaCoverage=Byte(layer.y,3);
            float coverage=(sourceFlags&2u) ? rgbCoverage : max(rgbCoverage,alphaCoverage);
            w*=coverage/255.f*saturate(Layers[index].opacity);
            color=float4(Byte(layer.x,0),Byte(layer.x,1),Byte(layer.x,2),Byte(layer.x,3));
            // RGB-only bakes have color coverage but no alpha edits. Only this
            // layer's explicit transparency can hide its color in layer-only mode.
            if(sourceFlags&2u)w*=1.f-alphaCoverage/255.f*(1.f-color.a/255.f);
        }else{
            color=CloneChannels(pixel,strokeStart);
            if(sourceFlags&2u)w*=color.a/255.f;
        }
        sum+=w*color;amount+=w;
    }
    if(amount>1e-6f){
        uint packed=0;[unroll]for(uint c=0;c<4;c++)packed=Put(packed,c,Rounded(sum[c]/amount));
        InkOut[slot]=uint2(packed,asuint(amount));
    }
}
#endif
