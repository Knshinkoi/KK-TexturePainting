// Per-texture selection bits are shared across checked surfaces. Overlapping islands
// and repeated UVs are deduplicated by atomically setting the same destination bit.
struct Span { int receiver, x, y, count; float startX, sampleY; };
struct Receiver {
    float4 s,sb,sc;
    float3 eyeA,eb,ec;
    float2 uv,ub,uc,alpha,alphaB,alphaC;
    int map,tree,face,width,height,repeatUV,wordOffset;
};
struct DepthFace {
    float2 origin,gradB,gradC,alphaA,alphaB,alphaC;
    float za,zb,zc,minDepth,contact;
    int tree,face,map;
};
struct AlphaMap { int offset,width,height,flags; float threshold; };
StructuredBuffer<Span> spans:register(t0);
StructuredBuffer<Receiver> receivers:register(t1);
StructuredBuffer<DepthFace> depths:register(t2);
StructuredBuffer<uint> starts:register(t3);
StructuredBuffer<uint> indices:register(t4);
StructuredBuffer<AlphaMap> maps:register(t5);
StructuredBuffer<uint> alphaWords:register(t6);
StructuredBuffer<uint> uiWords:register(t7);
RWStructuredBuffer<uint> result:register(u0);
cbuffer Parameters:register(b0) {
    float left,top; int columns,rows;
    int uiX,uiY,uiWidth,uiHeight;
    int ortho,firstGroup,wordCount,rectCount;
    int canvasWidth,canvasHeight,hasUI,weighted;
    int4 rects[4];
    float4 paintRect;
    float softness;
    uint customFalloff; // By Claude (0.50.277): as FalloffInfo.x and FalloffTable in paint_compute.hlsl
    float4 falloffTable[64];
};

int address(int p,int size,bool repeatUV)
{
    if(!repeatUV)return clamp(p,0,size-1);
    int a=p%size;
    return a<0 ? a+size : a;
}
uint alphaAt(AlphaMap m,int x,int y)
{
    bool repeatUV=(m.flags&1)!=0;
    int pixel=m.offset+address(y,m.height,repeatUV)*m.width+address(x,m.width,repeatUV);
    return (alphaWords[(uint)pixel>>2] >> ((pixel&3)*8)) & 255;
}
bool visible(int index,float2 uv)
{
    if(index==0 || !all(isfinite(uv)))return true;
    AlphaMap m=maps[index-1];
    uv=(m.flags&1)!=0 ? frac(uv) : saturate(uv);
    if((m.flags&2)!=0){
        int2 p=min((int2)(uv*int2(m.width,m.height)),int2(m.width-1,m.height-1));
        return alphaAt(m,p.x,p.y)/255.0f>=m.threshold;
    }
    float2 scaled=uv*int2(m.width,m.height)-.5f;
    int2 p=(int2)floor(scaled);
    float2 f=scaled-p;
    float lo=lerp((float)alphaAt(m,p.x,p.y),(float)alphaAt(m,p.x+1,p.y),f.x);
    float hi=lerp((float)alphaAt(m,p.x,p.y+1),(float)alphaAt(m,p.x+1,p.y+1),f.x);
    return lerp(lo,hi,f.y)/255.0f>=m.threshold;
}
float cross2(float2 a,float2 b){return a.x*b.y-a.y*b.x;}

[numthreads(64,1,1)]
void Model(uint gid:SV_GroupID,uint lane:SV_GroupIndex)
{
    Span span=spans[firstGroup+gid];
    if(lane>=(uint)span.count)return;
    Receiver r=receivers[span.receiver];
    float2 delta=float2(span.startX+lane,span.sampleY)-r.uv;
    float det=cross2(r.ub,r.uc);
    float v=cross2(delta,r.uc)/det, w=cross2(r.ub,delta)/det;
    if(!visible(r.map,r.alpha+v*r.alphaB+w*r.alphaC))return;
    float4 screen=r.s+v*r.sb+w*r.sc;
    float2 gui=screen.xy/screen.w;
    int2 p=(int2)floor(gui)-int2(uiX,uiY);
    if(any(p<0)||any(p>=int2(uiWidth,uiHeight)))return;
    uint uiIndex=p.y*uiWidth+p.x;
    if(hasUI&&(uiWords[uiIndex>>5]&(1u<<(uiIndex&31))))return;
    int2 cell=clamp((int2)((gui-float2(left,top))/16.0f),0,int2(columns-1,rows-1));
    uint tile=cell.y*columns+cell.x;
    float cosine=ortho ? 1 : screen.z/max(1e-7f,length(r.eyeA+v*r.eb+w*r.ec));
    for(uint i=starts[tile],end=starts[tile+1];i<end;++i){
        DepthFace f=depths[indices[i]];
        if(f.tree==r.tree&&f.face==r.face)continue;
        float threshold=screen.z-.000015f-(f.tree==r.tree?0:f.contact*cosine);
        if(f.minDepth>=threshold)continue;
        float2 d=gui-f.origin;
        float b=dot(f.gradB,d),c=dot(f.gradC,d),a=1-b-c;
        if(min(a,min(b,c)) < -1e-6f)continue;
        float z=a*f.za+b*f.zb+c*f.zc;
        if(!ortho)z=1/z;
        if(z>=threshold)continue;
        if(f.map==0)return;
        if(!ortho){a*=f.za*z;b*=f.zb*z;c*=f.zc*z;}
        if(visible(f.map,a*f.alphaA+b*f.alphaB+c*f.alphaC))return;
    }
    uint pixel=address(span.y,r.height,r.repeatUV!=0)*r.width+address(span.x+(int)lane,r.width,r.repeatUV!=0);
    if(!weighted){InterlockedOr(result[r.wordOffset+(pixel>>5)],1u<<(pixel&31));return;}
    float2 edge=min(gui-paintRect.xy,paintRect.zw-gui);
    float2 size=paintRect.zw-paintRect.xy;
    float d=saturate(2*min(edge.x,edge.y)/(min(size.x,size.y)*min(softness,1)));
    float smooth=d*d*(3-2*d);
    if(customFalloff){
        float at=(1-d)*64;
        uint i=min((uint)at,63u);
        smooth=falloffTable[i].x+(at-(float)i)*falloffTable[i].y;
    }
    uint weight=(uint)floor(255*(softness<=1?smooth:pow(saturate(smooth),softness))+.5);
    // Several slots can cover the same texel. Keep its strongest impression.
    uint at=r.wordOffset+(pixel>>2),shift=(pixel&3u)*8u,bits=255u<<shift;
    uint seen=result[at],previous;
    [allow_uav_condition] while(((seen>>shift)&255u)<weight){
        InterlockedCompareExchange(result[at],seen,(seen&~bits)|(weight<<shift),previous);
        if(previous==seen)break;
        seen=previous;
    }
}

// One lane owns a complete output word. Do the usual per-row rectangle case
// with bit arithmetic, even when the texture width isn't a multiple of 32.
[numthreads(64,1,1)]
void Canvas(uint gid:SV_GroupID,uint lane:SV_GroupIndex)
{
    uint word=(firstGroup+gid)*64+lane;
    if(word>=(uint)wordCount)return;
    uint pixel=word*32,bits=0;
    for(int used=0;used<32 && pixel<(uint)(canvasWidth*canvasHeight);){
        int y=pixel/(uint)canvasWidth,x=pixel%(uint)canvasWidth;
        int n=min(32-used,canvasWidth-x);
        for(int i=0;i<rectCount;i++){
            int4 rect=rects[i];
            if(y<rect.y || y>rect.w)continue;
            int begin=max(x,rect.x),end=min(x+n-1,rect.z);
            if(begin<=end){
                int length=end-begin+1;
                uint run=0xffffffffu>>(32-length);
                bits|=run<<(used+begin-x);
            }
        }
        used+=n;pixel+=n;
    }
    result[word]=bits;
}
