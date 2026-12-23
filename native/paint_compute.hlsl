struct Triangle {
    float2 ua,ub,uc,pa,pb,pc; int x0,y0,x1,y1;
    float det,shapeLod,pad0,pad1; float3 a,b,c,pad2;
};
struct SurfaceTriangle {float3 a,b,c;float2 ua,ub,uc;uint selected;};
struct BvhNode {float3 lo;uint escape;float3 hi;uint first;uint count,pad0,pad1,pad2;};
struct LayerInfo {float opacity;uint visible;float saturation;uint reserved1;};
cbuffer Parameters : register(b0) {
    uint Width,Height,TriangleCount,Channels;
    float Radius,Flow,Opacity,Softness;
    uint PackedColor,Mode,Flags,JobCount;
    float3 Hit;float VisibilityTolerance;
    float3 Normal;float DepthLimit;
    float3 View;float SmearTolerance;
    float3 SmearDelta;float Reserved;
    float3 BrushRight;float Reserved2;
    float3 BrushUp;float Reserved3;
    uint LayerCount,ActiveLayer,TileColumns,ShapeMipCount;
    uint SeamCount,SurfaceCount,BvhCount,JobOffset;
    uint HasTransparency,FullPadding,Unused0,Unused1;
    uint4 FlatRect; // inclusive min/max of this canvas dab in destination pixels
    uint OwnerBase; // beginning of this dab's exclusive ownership range
    uint ModelDirtyBit; // 2 while a native-size channel is requested, otherwise 0
    uint2 DrawingAlignment;
    float2 DrawingEnd,DrawingBend;
    float DrawingKind,DrawingFilled,PenRadius,UnitsPerPixel;
    float StampStep,StampAngle,ProjectionDepth,PenAspect;
    // By Claude (0.50.277): the painter's own fade. x is 0 for the built-in smooth fade.
    // Each entry holds the weight at i/64 of the way across the fade and the step to the next one.
    uint4 FalloffInfo;
    float4 FalloffTable[64];
};
// t: 0 where the soft edge starts, 1 at the brush edge.
float FalloffCurve(float t) {
    precise float at=t*64.f;
    uint i=min((uint)at,63u);
    float2 entry=FalloffTable[i].xy;
    precise float weight=entry.x+(at-(float)i)*entry.y;
    return weight;
}
StructuredBuffer<Triangle> Triangles:register(t0);
StructuredBuffer<uint2> Before:register(t1);
StructuredBuffer<uint> Original:register(t2);
StructuredBuffer<uint2> Jobs:register(t3);
StructuredBuffer<uint2> SeamPairs:register(t4);
StructuredBuffer<LayerInfo> Layers:register(t5);
StructuredBuffer<uint> NormalBefore:register(t19);
StructuredBuffer<int> TileIndices:register(t6);
StructuredBuffer<uint2> SparseTiles:register(t7);
StructuredBuffer<SurfaceTriangle> Surface:register(t8);
StructuredBuffer<BvhNode> Bvh:register(t9);
StructuredBuffer<uint> Shape:register(t10);
StructuredBuffer<uint4> ShapeMips:register(t11);
StructuredBuffer<uint2> SmearSource:register(t12);
StructuredBuffer<uint> TransparencyBase:register(t13);
StructuredBuffer<uint> GatherKeys:register(t14);
StructuredBuffer<uint> PixelSelection:register(t15);
// By Claude (2026-11-15d): which texels belong to the painted surface (bit per texel),
// used by Blur (Mode 4) when Flags has 262144.
StructuredBuffer<uint> TexelMask:register(t20);
#if defined(CF_ALPHA_GEOMETRY)
struct AlphaFace {float2 a,b,c;int map;};
struct AlphaMap {int offset,width,height,flags;float cutoff;};
StructuredBuffer<AlphaFace> AlphaFaces:register(t16);
StructuredBuffer<AlphaMap> AlphaMaps:register(t17);
StructuredBuffer<uint> AlphaBytes:register(t18);
#endif
RWStructuredBuffer<uint> Owners:register(u0);
// By Claude (2026-11-14b): raw bits. Ordinary strokes store a float coverage;
// Raise/Recess normal strokes store (bump height unorm16 << 16) | coverage unorm16.
RWStructuredBuffer<uint> Amounts:register(u1);
static float evaluatedDistance; // distance/Radius of the texel last accepted by Evaluate
static float evaluatedCoverageLimit; // integrated round-brush limit, or 1 for the ordinary paint path
RWStructuredBuffer<uint2> Active:register(u2);
RWStructuredBuffer<uint> Composite:register(u3);
RWTexture2D<float4> Preview:register(u4);
RWStructuredBuffer<uint> Dirty:register(u5);
RWTexture2D<float4> TransparencyPreview:register(u6);
globallycoherent RWStructuredBuffer<uint2> Gathered:register(u7);

uint Byte(uint value,uint c){return(value>>(8*c))&255u;}
uint Put(uint value,uint c,uint b){uint shift=8*c;return(value&~(255u<<shift))|((b&255u)<<shift);}
uint Rounded(float value){return(uint)clamp(value+.5f,0.f,255.f);}
uint Unit(float value){return Rounded(saturate(value)*255.f);}
float Cross2(float2 a,float2 b){return a.x*b.y-a.y*b.x;}
float RoundedDivide(float a,float b){precise double value=(double)a/(double)b;return(float)value;}
float RoundedSqrt(float value){precise float approximate=sqrt(value);if(value<=0)return approximate;precise double root=(double)approximate;precise double residual=(double)value-root*root;return(float)(root+residual/(2.0*root));}
int Mod(int value,int size){int result=value%size;return result<0?result+size:result;}
#if defined(CF_ALPHA_GEOMETRY)
float MaskTap(AlphaMap m,int2 p) {
    p.x=(m.flags&1)?Mod(p.x,m.width):clamp(p.x,0,m.width-1);
    p.y=(m.flags&2)?Mod(p.y,m.height):clamp(p.y,0,m.height-1);
    uint address=(uint)(m.offset+p.y*m.width+p.x);
    return (float)Byte(AlphaBytes[address>>2],address&3u);
}
bool MaskVisible(uint originalFace,float2 bary) {
    AlphaFace face=AlphaFaces[originalFace];
    // By Claude (2026-11-06): a negative map marks a face whose mask, and the
    // masks of every face around it, is fully visible (set by Clothing Fit).
    if(face.map<=0)return true;
    AlphaMap m=AlphaMaps[face.map-1];
    float2 uv=face.a*(1-bary.x-bary.y)+face.b*bary.x+face.c*bary.y;
    uv.x=(m.flags&1)?frac(uv.x):saturate(uv.x);
    uv.y=(m.flags&2)?frac(uv.y):saturate(uv.y);
    float2 pixel=uv*float2(m.width,m.height);
    if(m.flags&4)return MaskTap(m,(int2)floor(pixel))>=m.cutoff*255.f;
    pixel-=.5f;int2 p=(int2)floor(pixel);float2 f=frac(pixel);
    precise float lo=lerp(MaskTap(m,p),MaskTap(m,p+int2(1,0)),f.x);
    precise float hi=lerp(MaskTap(m,p+int2(0,1)),MaskTap(m,p+1),f.x);
    return lerp(lo,hi,f.y)>=m.cutoff*255.f;
}
#endif
float4 Rgba(uint value){return float4(Byte(value,0),Byte(value,1),Byte(value,2),Byte(value,3))/255.f;}
uint TileKey(uint pixel){return(pixel/Width/32u)*TileColumns+(pixel%Width/32u);}
uint2 Sparse(uint layer,uint pixel) {
    uint key=TileKey(pixel),count=TileColumns*((Height+31u)/32u);
    int slot=TileIndices[layer*count+key];if(slot<0)return uint2(0,0);
    uint local=((pixel/Width)%32u)*32u+(pixel%Width)%32u;
    return SparseTiles[(uint)slot*1024u+local];
}
// By Claude (2026-11-28a): Show mask on model. Set by ComposeValue for the pixel it just composed;
// only the on-screen preview is tinted red, never the composite that is saved or exported.
static float MaskTint=0;
// Only PadSeams consumes this value. Other entry points optimize it away.
static uint4 ComposedLayerRanks=0;
void WritePreview(uint pixel,uint packed) {
    if(MaskTint>0.f){float t=.6f*saturate(MaskTint);packed=Put(Put(Put(packed,0,Rounded(lerp((float)Byte(packed,0),255.f,t))),1,Rounded(lerp((float)Byte(packed,1),48.f,t))),2,Rounded(lerp((float)Byte(packed,2),48.f,t)));}
    uint2 pos=uint2(pixel%Width,pixel/Width);Preview[pos]=Rgba(packed);
    if(HasTransparency) {
        uint b=TransparencyBase[pixel];
        uint alpha=min(Byte(b,3),min(Byte(packed,0),Byte(packed,1)));
        TransparencyPreview[pos]=Rgba(Put(b,3,alpha));
    }
}
float SkinDecode(float byteValue) {
    float v = saturate(byteValue / 255.f);
    return v <= 0.04045f ? v / 12.92f : pow((v + 0.055f) / 1.055f, 2.4f);
}
float SkinEncode(float value) {
    float v = saturate(value);
    return 255.f * (v <= 0.0031308f ? 12.92f * v : 1.055f * pow(v, 1.f / 2.4f) - 0.055f);
}
float3 BlendInk(uint mode,float3 b,float3 s) {
    if(mode==1u)return b*s/255.f;
    else if(mode==2u)return 255.f-(255.f-b)*(255.f-s)/255.f;
    else if(mode==3u)return float3(b.r<128.f?2.f*b.r*s.r/255.f:255.f-2.f*(255.f-b.r)*(255.f-s.r)/255.f,b.g<128.f?2.f*b.g*s.g/255.f:255.f-2.f*(255.f-b.g)*(255.f-s.g)/255.f,b.b<128.f?2.f*b.b*s.b/255.f:255.f-2.f*(255.f-b.b)*(255.f-s.b)/255.f);
    else if(mode==4u)return ((255.f-2.f*s)*b*b/255.f+2.f*s*b)/255.f;
    else if(mode==5u)return min(b,s);
    else if(mode==6u)return max(b,s);
    else if(mode==7u)return min(255.f,b+s);
    return s;
}
#if defined(CF_CLONE_READ) || defined(CF_CLONE_PAINT)
float4 CloneChannels(uint pixel, bool strokeStart) {
#else
uint ComposeValue(uint pixel) {
#endif
    uint original=Original[pixel],result=0;
    precise float4 value=float4(Byte(original,0),Byte(original,1),Byte(original,2),Byte(original,3));
    // By Claude (2026-11-28a): layer masks and Clip to layer below. In visible: bit 1 = clipped to the
    // nearest unclipped layer below, bit 2 = this entry is a mask for the layer under it (bit 0 = mask on,
    // bit 3 = inverted). Same steps as the plugin's ComposeWeight.
    precise float4 baseWeight=0;bool baseReady=false;MaskTint=0;ComposedLayerRanks=0;
    [loop]for(uint l=0;l<LayerCount;l++) {
        LayerInfo info=Layers[l];
        if(info.visible&4u)continue;
        bool clipped=(info.visible&2u)!=0u;
        if(!clipped)baseReady=false;
        if(clipped&&!baseReady)continue;
        if(!(info.visible&1u)||info.opacity<=0){if(!clipped){baseWeight=0;baseReady=true;}continue;}
        #if defined(CF_CLONE_READ) || defined(CF_CLONE_PAINT)
        uint2 p=l==ActiveLayer?(strokeStart?Before[pixel]:Active[pixel]):Sparse(l,pixel);
#else
        uint2 p=l==ActiveLayer?Active[pixel]:Sparse(l,pixel);
#endif
        precise float maskFactor=1.f;
        if(l+1u<LayerCount){
            uint maskBits=Layers[l+1u].visible;
            if((maskBits&5u)==5u){
                #if defined(CF_CLONE_READ) || defined(CF_CLONE_PAINT)
                uint2 q=l+1u==ActiveLayer?(strokeStart?Before[pixel]:Active[pixel]):Sparse(l+1u,pixel);
#else
                uint2 q=l+1u==ActiveLayer?Active[pixel]:Sparse(l+1u,pixel);
#endif
                precise float hidden=(float)max(max(Byte(q.y,0),Byte(q.y,1)),max(Byte(q.y,2),Byte(q.y,3)))/255.f;
                maskFactor=(maskBits&8u)?hidden:1.f-hidden;
                if(maskBits&16u)MaskTint=max(MaskTint,1.f-maskFactor);
            }
        }
        precise float opacity=info.opacity/255.f;
        precise float3 ink=float3(Byte(p.x,0),Byte(p.x,1),Byte(p.x,2));
        // By Claude (2026-11-25a): hue in hundredths of a degree, signed, in bits 16-31 of visible (0 = unchanged); turned around the gray axis before saturation. Same as the plugin's Adjust.
        int hueBits=((int)info.visible)>>16;
        if(hueBits!=0){precise float radians=(float)hueBits/100.f*.017453292f,c=cos(radians),sn=sin(radians);precise float k=(1.f-c)/3.f,q=sn*.57735026f,d=c+k;precise float3 turned=float3(ink.r*d+ink.g*(k-q)+ink.b*(k+q),ink.r*(k+q)+ink.g*d+ink.b*(k-q),ink.r*(k-q)+ink.g*(k+q)+ink.b*d);ink=clamp(turned,0.f,255.f);}
        if(info.saturation!=1.f){precise float gray=ink.r*.2126f+ink.g*.7152f+ink.b*.0722f;ink=clamp(gray+(ink-gray)*info.saturation,0.f,255.f);}
        // By Claude (2026-11-16b): brightness (low 16 bits) and contrast - 1 (high 16 bits), signed fractions; 0 = unchanged.
        if(info.reserved1!=0u){precise float brightness=(float)(((int)(info.reserved1<<16))>>16)/32767.f,contrast=1.f+(float)(((int)info.reserved1)>>16)/32767.f;ink=clamp((ink-127.5f)*contrast+127.5f+brightness*255.f,0.f,255.f);}
        // By Claude (2026-11-17a): blend mode in bits 8-15 of visible (0 = normal); same math as the plugin's BlendChannel.
        uint mode=(info.visible>>8u)&255u;
        if(mode!=0u)ink=BlendInk(mode,value.rgb,ink);
        precise float4 weights;
        [unroll]for(uint c=0;c<4;c++) {
            precise float weight=(float)Byte(p.y,c)*opacity;
            weight*=maskFactor;
            if(clipped)weight*=baseWeight[c];
            weights[c]=weight;
            if(weight>0.f)ComposedLayerRanks[c]=l+1u;
            precise float source=float4(ink,(float)Byte(p.x,3))[c];
            if((info.visible & 32u) && mode == 0u && c < 3u && weight > 0.f && weight < 1.f)
                value[c]=SkinEncode(lerp(SkinDecode(value[c]),SkinDecode(source),weight));
            else {
                precise float difference=source-value[c];
                value[c]=value[c]+difference*weight;
            }
        }
        if(!clipped){baseWeight=weights;baseReady=true;}
    }
#if defined(CF_CLONE_READ) || defined(CF_CLONE_PAINT)
    return value;
}
uint ComposeValue(uint pixel){float4 value=CloneChannels(pixel,false);uint result=0;
#endif
    [unroll]for(uint c=0;c<4;c++)result=Put(result,c,Rounded(value[c]));
    return result;
}
void ComposePixel(uint pixel) {uint result=ComposeValue(pixel);Composite[pixel]=result;WritePreview(pixel,result);}
bool BoxHit(float3 origin,float3 direction,float3 lo,float3 hi,float best) {
    float low=0,high=best;
    [unroll]for(uint axis=0;axis<3;axis++) {
        if(abs(direction[axis])<1e-20f){if(origin[axis]<lo[axis]||origin[axis]>hi[axis])return false;}
        else {float a=(lo[axis]-origin[axis])/direction[axis],b=(hi[axis]-origin[axis])/direction[axis];low=max(low,min(a,b));high=min(high,max(a,b));if(low>high)return false;}
    }
    return true;
}
double DotD(double3 a,double3 b){return a.x*b.x+a.y*b.y+a.z*b.z;}
double3 CrossD(double3 a,double3 b){return double3(a.y*b.z-a.z*b.y,a.z*b.x-a.x*b.z,a.x*b.y-a.y*b.x);}
double SegmentDistance(double3 p,double3 a,double3 b){double3 d=b-a,delta=p-a;double length=DotD(d,d);double t=length==0?0:DotD(delta,d)/length;t=t<0?0:(t>1?1:t);delta-=t*d;return DotD(delta,delta);}
bool RayTriangle(float3 origin,float3 direction,SurfaceTriangle tri,out double distance,out float2 bary) {
    distance=0;bary=0;
    // Most BVH leaf triangles miss the ray. Reject only clear misses in float;
    // all possible hits and near-edge/tiny/grazing cases retain the exact test.
    float3 fastE1=tri.b-tri.a,fastE2=tri.c-tri.a,fastN=cross(fastE1,fastE2);
    float fastArea=dot(fastN,fastN),longest=max(dot(fastE1,fastE1),max(dot(fastE2,fastE2),dot(tri.c-tri.b,tri.c-tri.b)));
    float fastDet=dot(fastN,direction);
    if(fastArea>0&&longest>0&&fastDet*fastDet>fastArea*.0001f) {
        float altitude=sqrt(fastArea/longest);
        float coordinateScale=max(max(abs(origin.x),max(abs(origin.y),abs(origin.z))),max(max(abs(tri.a.x),max(abs(tri.a.y),abs(tri.a.z))),max(max(abs(tri.b.x),max(abs(tri.b.y),abs(tri.b.z))),max(abs(tri.c.x),max(abs(tri.c.y),abs(tri.c.z))))));
        float margin=(.000001f+(coordinateScale+1.f)*.00000095367431640625f)/(altitude*(abs(fastDet)/sqrt(fastArea)));
        if(margin<.1f) {
            float3 p=cross(direction,fastE2),t=origin-tri.a,q=cross(t,fastE1);float det=dot(fastE1,p);
            float u=dot(t,p)/det,v=dot(direction,q)/det;
            if(u< -margin||v< -margin||u+v>1.f+margin)return false;
        }
    }
    precise double3 a=(double3)tri.a,b=(double3)tri.b,c=(double3)tri.c,e1=b-a,e2=c-a,n=CrossD(e1,e2),dir=(double3)direction,rayOrigin=(double3)origin;
    precise double denominator=DotD(n,dir);if(denominator==0)return false;
    distance=DotD(n,a-rayOrigin)/denominator;if(distance<0||distance>3.402823e+38)return false;
    precise double3 p=rayOrigin+dir*distance,delta=p-a;
    precise double dot00=DotD(e1,e1),dot01=DotD(e1,e2),dot11=DotD(e2,e2),dot20=DotD(delta,e1),dot21=DotD(delta,e2),area=DotD(n,n);
    if(area==0)return false;precise double u=(dot11*dot20-dot01*dot21)/area,v=(dot00*dot21-dot01*dot20)/area;
    bary=float2((float)u,(float)v);
    return(u>=0&&v>=0&&u+v<=1)||SegmentDistance(p,a,b)<=1e-12||SegmentDistance(p,b,c)<=1e-12||SegmentDistance(p,c,a)<=1e-12;
}
bool Raycast(float3 origin,float3 direction,float maximumDistance,out float distance,out uint face,out float2 bary) {
    distance=maximumDistance;face=0xffffffffu;bary=0;uint node=0,rank=0xffffffffu;double closest=(double)maximumDistance;
#if defined(CF_MULTI_MESH) && defined(CF_ALPHA_GEOMETRY)
    // Multi-mesh callers of this query check the frontmost reachable texel
    // at an alpha edge. Keep skin apart from the other hit candidates so
    // touching skin cannot conceal the garment or another genuine blocker.
    float bodyLimit=3.402823e+38f;
#endif
    [loop]while(node<BvhCount) {
        BvhNode n=Bvh[node];if(!BoxHit(origin,direction,n.lo,n.hi,distance)){node=n.escape;continue;}
        [loop]for(uint k=0;k<n.count;k++) {
#if !defined(CF_MULTI_MESH)
            // By Claude (2026-11-14c): appended blocker faces are never a surface hit.
            if((Flags&131072u)&&Surface[n.first+k].uc.x< -1e29f)continue;
#endif
            double d;float2 uv;uint candidateRank=Surface[n.first+k].selected>>1u;
            if(RayTriangle(origin,direction,Surface[n.first+k],d,uv)&&(d<closest||(d==closest&&candidateRank<rank))){
#if defined(CF_ALPHA_GEOMETRY)
                if(!MaskVisible(candidateRank,uv))continue;
#endif
#if defined(CF_MULTI_MESH) && defined(CF_ALPHA_GEOMETRY)
                if(Surface[n.first+k].ua.x<0) {
                    bodyLimit=min(bodyLimit,(float)d+Surface[n.first+k].ua.y);
                    continue;
                }
#endif
                closest=d;distance=(float)d;face=n.first+k;bary=uv;rank=candidateRank;
            }
        }
        node++;
    }
#if defined(CF_MULTI_MESH) && defined(CF_ALPHA_GEOMETRY)
    if(distance>bodyLimit)return false;
#endif
    return face!=0xffffffffu;
}
float ShapeLevel(float2 coordinate,uint level) {
    if(any(coordinate < -1.f)||any(coordinate>1.f))return 0;
    uint4 m=ShapeMips[level];float2 p=clamp((coordinate*.5f+.5f)*float2(m.y,m.z)-.5f,0,float2(m.y-1,m.z-1));
    uint2 a=(uint2)p,b=min(a+1,m.yz-1);float2 f=p-a;
    precise float lower=(float)(Shape[m.x+a.y*m.y+a.x]>>24)*(1-f.x)+(float)(Shape[m.x+a.y*m.y+b.x]>>24)*f.x;
    precise float upper=(float)(Shape[m.x+b.y*m.y+a.x]>>24)*(1-f.x)+(float)(Shape[m.x+b.y*m.y+b.x]>>24)*f.x;
    return(lower*(1-f.y)+upper*f.y)/255.f;
}
float SampleShape(float2 coordinate,float lod) {
    uint lower=min(ShapeMipCount-1,(uint)max(0,lod)),upper=min(ShapeMipCount-1,lower+1);
    float mix=min(1,max(0,lod)-lower);
    return ShapeLevel(coordinate,lower)*(1-mix)+ShapeLevel(coordinate,upper)*mix;
}
// Return alpha-weighted colors so invisible neighbors cannot tint fine edges.
float4 ShapeColorTap(uint at) {
    float4 color=Rgba(Shape[at]);return float4(color.rgb*color.a,color.a);
}
float4 ShapeColorLevel(float2 coordinate,uint level) {
    uint4 m=ShapeMips[level];float2 p=clamp((coordinate*.5f+.5f)*m.yz-.5f,0,float2(m.y-1,m.z-1));
    uint2 a=(uint2)p,b=min(a+1,m.yz-1);float2 f=p-a;
    return lerp(lerp(ShapeColorTap(m.x+a.y*m.y+a.x),ShapeColorTap(m.x+a.y*m.y+b.x),f.x),
                lerp(ShapeColorTap(m.x+b.y*m.y+a.x),ShapeColorTap(m.x+b.y*m.y+b.x),f.x),f.y);
}
uint SampleBrushColor(float2 coordinate,float lod) {
    uint lower=min(ShapeMipCount-1,(uint)max(0,lod)),upper=min(ShapeMipCount-1,lower+1);
    float4 c=lerp(ShapeColorLevel(coordinate,lower),ShapeColorLevel(coordinate,upper),saturate(lod-lower));
    float3 rgb=c.rgb/max(c.a,1e-10f);
    return (PackedColor&0xff000000u)|Unit(rgb.r)|(Unit(rgb.g)<<8)|(Unit(rgb.b)<<16);
}
// A filtered texture needs support on both sides of an alpha boundary.
// Search only the receiving texel footprint, never an unbounded depth halo.
bool TexelWitness(Triangle tri,float3 center,uint index,out float3 witnessPoint,out float2 bary) {
    float2 step=(float2(index%5,index/5)-2)*1.f;
    float2 ub=tri.ub-tri.ua,uc=tri.uc-tri.ua;
    float3 ab=tri.b-tri.a,ac=tri.c-tri.a;
    float3 offset=(ab*uc.y-ac*ub.y)*(step.x/(tri.det*Width))+
                  (ac*ub.x-ab*uc.x)*(step.y/(tri.det*Height));
    witnessPoint=center+offset;bary=0;
    if(dot(offset,offset)>.005f*.005f)return false;
    float3 n=cross(ab,ac);float area=dot(n,n);
    if(area<=0)return false;
    bary=float2(dot(cross(witnessPoint-tri.a,ac),n),dot(cross(ab,witnessPoint-tri.a),n))/area;
    return true;
}
#if defined(CF_ALPHA_GEOMETRY)
#if defined(CF_MULTI_MESH)
bool SharesReceiverEdge(Triangle receiver,SurfaceTriangle candidate) {
    if((candidate.selected>>1u)==(uint)receiver.pad0-1u)return true;
    float3 rn=cross(receiver.b-receiver.a,receiver.c-receiver.a);
    float3 cn=cross(candidate.b-candidate.a,candidate.c-candidate.a);
    if(dot(rn,cn)<=0)return false;
    uint matches=0;
    float3 corners[3]={receiver.a,receiver.b,receiver.c};
    [unroll]for(uint i=0;i<3;i++) {
        float3 da=corners[i]-candidate.a,db=corners[i]-candidate.b,dc=corners[i]-candidate.c;
        if(min(dot(da,da),min(dot(db,db),dot(dc,dc)))<=1e-12f)matches++;
    }
    return matches>=2;
}
// An affine texel probe can fall just behind a neighbouring face on a curved
// surface. Reproject onto that actual face, instead of relaxing depth tests.
bool VisibleAlphaNeighbour(Triangle receiver,float3 center,float3 witness) {
    float3 ray=witness-View;float len=length(ray);
    float d;uint face;float2 bary;
    if(len<=.000001f || !Raycast(View,ray/len,len+.005f,d,face,bary))return false;
    SurfaceTriangle actual=Surface[face];
    if(actual.ua.x!=receiver.pad1 || !SharesReceiverEdge(receiver,actual))return false;
    float3 actualPoint=View+ray/len*d,offset=actualPoint-center;
    if(abs(d-len)>.005f || dot(offset,offset)>.005f*.005f)return false;
    float3 ab=receiver.b-receiver.a,ac=receiver.c-receiver.a,n=cross(ab,ac);
    float area=dot(n,n);if(area<=0)return false;
    float2 deltaBary=float2(dot(cross(offset,ac),n),dot(cross(ab,offset),n))/area;
    float2 pixelOffset=((receiver.ub-receiver.ua)*deltaBary.x+(receiver.uc-receiver.ua)*deltaBary.y)*float2(Width,Height);
    return all(abs(pixelOffset)<=2.5f);
}
bool SharesAlphaEdge(SurfaceTriangle blocker,SurfaceTriangle candidate) {
    if((candidate.selected>>1u)==(blocker.selected>>1u))return true;
    if(dot(cross(blocker.b-blocker.a,blocker.c-blocker.a),
           cross(candidate.b-candidate.a,candidate.c-candidate.a))<=0)return false;
    float3 corners[3]={blocker.a,blocker.b,blocker.c};uint matches=0;
    [unroll]for(uint i=0;i<3;i++) {
        float3 da=corners[i]-candidate.a,db=corners[i]-candidate.b,dc=corners[i]-candidate.c;
        if(min(dot(da,da),min(dot(db,db),dot(dc,dc)))<=1e-12f)matches++;
    }
    return matches>=2;
}
// Alpha is deliberately ignored until the nearest geometric face is found.
// A transparent face behind an opaque fold must not supply edge support.
bool RawOwnerHit(float3 direction,float maximumDistance,float owner,
                 out float distance,out uint face,out float2 bary) {
    distance=maximumDistance;face=0xffffffffu;bary=0;
    double closest=(double)maximumDistance;uint node=0,rank=0xffffffffu;
    bool closestVisible=false;
    [loop]while(node<BvhCount) {
        BvhNode n=Bvh[node];
        if(!BoxHit(View,direction,n.lo,n.hi,distance)){node=n.escape;continue;}
        [loop]for(uint k=0;k<n.count;k++) {
            SurfaceTriangle candidate=Surface[n.first+k];
            if(candidate.ua.x!=owner)continue;
            double d;float2 uv;uint candidateRank=candidate.selected>>1u;
            if(!RayTriangle(View,direction,candidate,d,uv) || d>closest)continue;
            bool visible=MaskVisible(candidateRank,uv);
            if(d<closest || (d==closest && ((visible&&!closestVisible) ||
               (visible==closestVisible&&candidateRank<rank)))) {
                closest=d;distance=(float)d;face=n.first+k;bary=uv;rank=candidateRank;closestVisible=visible;
            }
        }
        node++;
    }
    return face!=0xffffffffu;
}
bool AlphaEdgeWitness(Triangle receiver,SurfaceTriangle blocker,float3 center) {
    if(AlphaFaces[blocker.selected>>1u].map<=0)return false;
    float3 centerRay=center-View;float centerLength=length(centerRay);double centerDistance;float2 centerBary;
    if(centerLength<.000001f || !RayTriangle(View,centerRay/centerLength,blocker,centerDistance,centerBary))return false;
    float3 blockerCenter=View+centerRay/centerLength*(float)centerDistance;
    [loop]for(uint i=0;i<25;i++) {
        if(i==12)continue;
        float3 witnessPoint;float2 bary;
        if(!TexelWitness(receiver,center,i,witnessPoint,bary))continue;
        float3 ray=witnessPoint-View;float distance=length(ray);double d;
        if(distance<.000001f)continue;
        ray/=distance;
        // Most probes in solid fabric reject here without another BVH walk.
        if(RayTriangle(View,ray,blocker,d,bary) &&
           ((float)d>=distance || MaskVisible(blocker.selected>>1u,bary)))continue;
        float actualDistance;uint actualFace;
        if(!RawOwnerHit(ray,distance,blocker.ua.x,actualDistance,actualFace,bary))continue;
        SurfaceTriangle actual=Surface[actualFace];
        float3 edgeOffset=View+ray*actualDistance-blockerCenter;
        if(dot(edgeOffset,edgeOffset)>.005f*.005f || !SharesAlphaEdge(blocker,actual))continue;
        float3 ab=receiver.b-receiver.a,ac=receiver.c-receiver.a,n=cross(ab,ac);
        float area=dot(n,n);if(area<=0)continue;
        float2 deltaBary=float2(dot(cross(edgeOffset,ac),n),dot(cross(ab,edgeOffset),n))/area;
        float2 pixelOffset=((receiver.ub-receiver.ua)*deltaBary.x+(receiver.uc-receiver.ua)*deltaBary.y)*float2(Width,Height);
        if(any(abs(pixelOffset)>2.5f))continue;
        // A hidden neighbour alone is insufficient: the receiving surface must
        // actually be visible there, with every other garment still respected.
        if(!MaskVisible(actual.selected>>1u,bary) && VisibleAlphaNeighbour(receiver,center,witnessPoint))return true;
    }
    return false;
}
#endif
#endif
#if defined(CF_MULTI_MESH)
bool WithinFace(float3 p,float3 a,float3 b,float3 c,float3 normal) {
    float area=dot(normal,normal);
    if(area<=0)return false;
    float bWeight=dot(cross(p-a,c-a),normal);
    float cWeight=dot(cross(b-a,p-a),normal);
    return bWeight>=-.00001f*area && cWeight>=-.00001f*area && bWeight+cWeight<=1.00001f*area;
}
// Bilinear filtering samples texels on both sides of a real crossing. Only
// extend into the footprint if the two finite triangles meet inside it.
bool CrossesPaintTexel(Triangle receiver,SurfaceTriangle blocker,float3 center) {
    float3 normal=cross(blocker.b-blocker.a,blocker.c-blocker.a);
    float area=dot(normal,normal), plane=dot(center-blocker.a,normal);
    if(area<=0 || plane*plane>.005f*.005f*area)return false;
    float3 ab=receiver.b-receiver.a,ac=receiver.c-receiver.a;
    float2 uvB=receiver.ub-receiver.ua,uvC=receiver.uc-receiver.ua;
    float3 dx=(ab*uvC.y-ac*uvB.y)/(receiver.det*Width);
    float3 dy=(ac*uvB.x-ab*uvC.x)/(receiver.det*Height);
    if(abs(plane)>abs(dot(dx,normal))+abs(dot(dy,normal)))return false;
    float3 receiverNormal=cross(ab,ac);
    [loop]for(uint i=0;i<4;i++) {
        float3 corner=((i&1u)?dx:-dx)+((i&2u)?dy:-dy);
        float denom=dot(corner,normal);
        if(denom*denom<=1e-16f*area*dot(corner,corner))continue;
        float fraction=-plane/denom;
        if(fraction<0 || fraction>1)continue;
        float3 offset=fraction*corner;
        if(dot(offset,offset)>.005f*.005f)continue;
        float3 witness=center+offset;
        if(WithinFace(witness,blocker.a,blocker.b,blocker.c,normal) &&
           WithinFace(witness,receiver.a,receiver.b,receiver.c,receiverNormal))return true;
    }
    return false;
}
// All slots share one world-space BVH. The CPU brush allows a small, radius-
// dependent deviation on its own surface but strictly rejects paint behind
// a different garment. Keep the two decisions independent at seams/folds.
// By Claude (2026-11-06): two passes with the same result as one. The first
// skips the expensive alpha edge witnesses and returns at once when an opaque
// surface (body, unchecked or non-alpha garment) is in front; only when the
// ray met see-through blockers and nothing opaque does the second pass run
// the witnesses exactly as before.
float MultiVisibilityWalk(float3 direction,float expected,Triangle receiver,float3 worldPoint,bool witnesses,out bool pending) {
    pending=false;
    float front=expected-.000015f;
#if defined(CF_MULTI_SELECTION)
    float own=3.402823e+38f;
#else
    float own=expected;
#endif
    uint node=0;
    [loop]while(node<BvhCount) {
        BvhNode n=Bvh[node];
        if(!BoxHit(View,direction,n.lo,n.hi,max(own,front))){node=n.escape;continue;}
        [loop]for(uint k=0;k<n.count;k++) {
            SurfaceTriangle tri=Surface[n.first+k];double d;float2 uv;
            if(!RayTriangle(View,direction,tri,d,uv))continue;
#if defined(CF_ALPHA_GEOMETRY)
            if(!MaskVisible(tri.selected>>1u,uv))continue;
#endif
            if(tri.ua.x==receiver.pad1) {
                // A wrap may pass behind another face of its connected surface.
                // Other components still follow the existing occlusion rules.
                if(!(Flags&1u))own=min(own,(float)d);
            }
            else if((float)d<front) {
#if defined(CF_MULTI_SELECTION)
                // The selection brush tests the texel centre. Its blocker footprint
                // has zero area, so an adjacent visible texel cannot rescue this ray.
                if((float)d<front-tri.ua.y)return 3.402823e+38f;
#else
                // By Claude (2026-11-07c): ua.y is how far in front of the painted
                // point this surface may lie and still let the brush through. It was
                // only read for the body; Clothing Fit 0.41.14 also sets it for other
                // meshes (unticked clothing and other checked meshes).
                if(tri.ua.y>0 && (float)d+tri.ua.y>=expected)continue;
                if(tri.ua.x<=0)return 3.402823e+38f;
                if(!CrossesPaintTexel(receiver,tri,worldPoint)) {
#if defined(CF_ALPHA_GEOMETRY)
                    // AlphaEdgeWitness is always false for a blocker without an alpha map.
                    if(AlphaFaces[tri.selected>>1u].map>0) {
                        if(!witnesses){pending=true;continue;}
                        if(AlphaEdgeWitness(receiver,tri,worldPoint))continue;
                    }
#endif
                    return 3.402823e+38f;
                }
#endif
            }
        }
        node++;
    }
    return abs(own-expected);
}
float MultiVisibilityError(float3 direction,float expected,Triangle receiver,float3 worldPoint) {
    bool pending;
    float error=MultiVisibilityWalk(direction,expected,receiver,worldPoint,false,pending);
#if defined(CF_ALPHA_GEOMETRY)
    if(pending)error=MultiVisibilityWalk(direction,expected,receiver,worldPoint,true,pending);
#endif
    return error;
}
#endif
#if !defined(CF_MULTI_MESH)
// By Claude (2026-11-14c, flag 131072): a single-mesh scene may append other
// meshes' faces as blockers, marked with uc.x < -1e29 (ua.x -1 = body, 0 =
// other; ua.y = how far in front it may lie and still let the brush through,
// as in multi-mesh). Own faces give the usual depth error; a blocker in front
// of the point rejects it. foreignOnly checks the blockers alone (wrap).
float SingleBlockedError(float3 direction,float expected,bool foreignOnly) {
    float own=3.402823e+38f,front=expected-.000015f;uint node=0;
    [loop]while(node<BvhCount) {
        BvhNode n=Bvh[node];
        if(!BoxHit(View,direction,n.lo,n.hi,foreignOnly?front:max(own,front))){node=n.escape;continue;}
        [loop]for(uint k=0;k<n.count;k++) {
            SurfaceTriangle tri=Surface[n.first+k];bool foreign=tri.uc.x< -1e29f;
            if(foreignOnly&&!foreign)continue;
            double d;float2 uv;
            if(!RayTriangle(View,direction,tri,d,uv))continue;
#if defined(CF_ALPHA_GEOMETRY)
            if(!MaskVisible(tri.selected>>1u,uv))continue;
#endif
            if(foreign) {
                if((float)d>=front)continue;
                if(tri.ua.y>0&&(float)d+tri.ua.y>=expected)continue;
                return 3.402823e+38f;
            }
            own=min(own,(float)d);
        }
        node++;
    }
    if(foreignOnly)return 0;
    return own<3.402823e+38f?abs(own-expected):3.402823e+38f;
}
#endif
float VisibilityError(uint pixel,uint key,float3 worldPoint,Triangle receiver) {
    // u7 is the visibility cache while claiming, and the readback output when
    // gathering tiles. Cache publication is atomic; overlapping UV faces never
    // read another face's partially written result and never spin on the GPU.
    bool cache=Unused0!=0&&key>0&&key<=16777216u;
#if defined(CF_MULTI_MESH)
    key|=0x40000000u;
    // Projected and wrapped visibility have different own-surface rules.
    // Never reuse one mode's cached depth result for the other mode.
    if(Flags&1u)key|=0x20000000u;
#if defined(CF_MULTI_SELECTION)
    key|=0x10000000u; // Strict selection and paint may disagree at a cutout edge.
    // Distinct points on a repeating face can map to the same texel.
    if(Flags&4u)cache=false;
#endif
#endif
    if(cache&&Gathered[pixel].x==(key|0x80000000u)){DeviceMemoryBarrier();return asfloat(Gathered[pixel].y);}
    float3 ray=worldPoint-View;float length=sqrt(dot(ray,ray));float d;uint face;float2 bary;
    float error=3.402823e+38f;
#if defined(CF_MULTI_MESH)
    if(length>=.000001f)error=MultiVisibilityError(ray/length,length,receiver,worldPoint);
#else
    if(Flags&131072u){if(length>=.000001f)error=SingleBlockedError(ray/length,length,false);}
    else if(length>=.000001f&&Raycast(View,ray/length,3.402823e+38f,d,face,bary))error=abs(d-length);
#endif
    if(cache){uint prior;InterlockedCompareExchange(Gathered[pixel].x,0,key,prior);if(prior==0){Gathered[pixel].y=asuint(error);DeviceMemoryBarrier();uint ignored;InterlockedExchange(Gathered[pixel].x,key|0x80000000u,ignored);}}
    return error;
}
#if defined(CF_ALPHA_GEOMETRY)
// By Claude (2026-11-06): the alpha rescue searches below test up to 25
// witnesses at most two texels (and never more than 5 mm) from the centre,
// each with a full ray trace. When the centre itself is behind another surface,
// or more than RescueReach behind the nearest visible part of its own mesh
// (the far side of a garment, or anything behind the body), no witness that
// close can be the visible surface, so those searches are skipped. Without this,
// every hidden texel under the brush cost dozens of ray traces.
static const float RescueReach=.01f;
bool ClearlyHidden(Triangle tri,float3 worldPoint) {
    float3 ray=worldPoint-View;float len=sqrt(dot(ray,ray));
    if(len<.000001f)return false;
#if defined(CF_MULTI_MESH)
    return MultiVisibilityError(ray/len,len,tri,worldPoint)>RescueReach;
#else
    float d;uint face;float2 bary;
    return Raycast(View,ray/len,3.402823e+38f,d,face,bary) && abs(d-len)>RescueReach;
#endif
}
#endif
// Squared-distance interpolation subtracts the triangle's spatial variance.
// On a flat triangle this exactly recovers the point-to-hit distance instead
// of clipping small brushes whose seed triangle has distant corners.
float SurfaceDistanceSquared(Triangle tri,float u,float v,float w,float3 worldPoint) {
    precise float3 ab=tri.b-tri.a,bc=tri.c-tri.b,ca=tri.a-tri.c,delta=worldPoint-Hit;
    precise float travel=u*tri.pad2.x+v*tri.pad2.y+w*tri.pad2.z
        -u*v*dot(ab,ab)-v*w*dot(bc,bc)-w*u*dot(ca,ca);
    precise float worldSquared=dot(delta,delta);
    precise float roundoff=2e-6f*(abs(u*tri.pad2.x)+abs(v*tri.pad2.y)+abs(w*tri.pad2.z)
        +abs(u*v*dot(ab,ab))+abs(v*w*dot(bc,bc))+abs(w*u*dot(ca,ca)));
    if(travel-worldSquared<=roundoff)travel=worldSquared;
    return max(0.f,max(worldSquared,travel));
}
// Identical to TexturePaintWrapMetric.TransformChart. A single continuous
// transform applies to the entire impression, including joined mesh parts.
float2 FlexibleChart(float2 raw) {
    float2 z=raw/Radius,c=BrushRight.xy,n=z-c;
    float2 d=float2(1-dot(c,z),c.y*z.x-c.x*z.y);
    float denominator=max(1e-12f,dot(d,d));
    float2 f=float2(n.x*d.x+n.y*d.y,n.y*d.x-n.x*d.y)/denominator;
    f=float2(f.x*BrushUp.x-f.y*BrushUp.y,f.x*BrushUp.y+f.y*BrushUp.x);
    float major=max(abs(f.x),abs(f.y));
    return major>1e-12f?f*(length(f)/major*Radius):float2(0,0);
}
float2 FlexibleDifferential(float2 raw,float2 step) {
    return FlexibleChart(raw+step*.5f)-FlexibleChart(raw-step*.5f);
}
float FlexibleLod(Triangle tri,float2 raw) {
    float2 dx=((tri.pb-tri.pa)*(tri.uc.y-tri.ua.y)-(tri.pc-tri.pa)*(tri.ub.y-tri.ua.y))/(tri.det*Width);
    float2 dy=((tri.pc-tri.pa)*(tri.ub.x-tri.ua.x)-(tri.pb-tri.pa)*(tri.uc.x-tri.ua.x))/(tri.det*Height);
    dx=FlexibleDifferential(raw,dx)*float2(ShapeMips[0].y,ShapeMips[0].z)/(2*Radius);
    dy=FlexibleDifferential(raw,dy)*float2(ShapeMips[0].y,ShapeMips[0].z)/(2*Radius);
    return max(0,log2(max(1e-20f,max(length(dx),length(dy)))));
}
float3 WorldBarycentric(Triangle tri,float3 worldPoint) {
    float3 ab=tri.b-tri.a,ac=tri.c-tri.a,d=worldPoint-tri.a;
    float aa=dot(ab,ab),bb=dot(ab,ac),cc=dot(ac,ac),determinant=aa*cc-bb*bb;
    float v=(dot(d,ab)*cc-dot(d,ac)*bb)/determinant,w=(dot(d,ac)*aa-dot(d,ab)*bb)/determinant;
    return float3(1-v-w,v,w);
}
float RoundHeight(float distance) {
    if(distance>=1)return 0;
    if((uint)Reserved3&1u)return sqrt(max(0,1-distance*distance));
    float soft=max(.02f,Softness),t=saturate((distance-(1-soft))/soft);
    return FalloffInfo.x!=0?FalloffCurve(t):1-t*t*(3-2*t);
}
float RoundDirectionalGradient(Triangle tri,float3 bary,float3 worldPoint,float3 direction) {
    float len=length(direction);if(len<1e-12f)return 0;
    float3 ab=tri.b-tri.a,ac=tri.c-tri.a;
    float aa=dot(ab,ab),bb=dot(ab,ac),cc=dot(ac,ac),determinant=aa*cc-bb*bb;
    if(abs(determinant)<1e-20f)return 0;
    float3 step=direction*(Radius*.01f/len);
    float ad=dot(step,ab),cd=dot(step,ac),dv=(ad*cc-cd*bb)/determinant,dw=(cd*aa-ad*bb)/determinant;
    float3 offset=float3(-dv-dw,dv,dw),bp=bary+offset,bm=bary-offset;
    float positive=SurfaceDistanceSquared(tri,bp.x,bp.y,bp.z,worldPoint+step);
    float negative=SurfaceDistanceSquared(tri,bm.x,bm.y,bm.z,worldPoint-step);
    return (RoundHeight(sqrt(positive)/Radius)-RoundHeight(sqrt(negative)/Radius))/.02f;
}
// By Claude (2026-11-14b): the larger side of one texel, in the brush's own
// units (world for a projected brush, chart for a wrapped one). Same as the CPU.
float TexelReach(Triangle tri,bool wrap) {
    float det=abs(tri.det)<1e-20f?1e-20f:tri.det;
    float pdx,pdy;
    if(wrap){
        pdx=length(((tri.pb-tri.pa)*(tri.uc.y-tri.ua.y)-(tri.pc-tri.pa)*(tri.ub.y-tri.ua.y))/(det*Width));
        pdy=length(((tri.pc-tri.pa)*(tri.ub.x-tri.ua.x)-(tri.pb-tri.pa)*(tri.uc.x-tri.ua.x))/(det*Height));
    } else {
        pdx=length(((tri.b-tri.a)*(tri.uc.y-tri.ua.y)-(tri.c-tri.a)*(tri.ub.y-tri.ua.y))/(det*Width));
        pdy=length(((tri.c-tri.a)*(tri.ub.x-tri.ua.x)-(tri.b-tri.a)*(tri.uc.x-tri.ua.x))/(det*Height));
    }
    return max(pdx,pdy);
}
// The center still owns the texel. Sample only its mapped portion and
// leave the geometric brush radius independent of the texture resolution.
float StableRoundSample(Triangle tri,float3 bary,bool wrap,bool surfaceGate,bool metricRound,out float distance) {
    distance=1.f;
    if(any(bary<-.00001f))return 0.f;
    float3 receiver=tri.a*bary.x+tri.b*bary.y+tri.c*bary.z,delta=receiver-Hit;
    if(!wrap&&abs(dot(delta,Normal))>DepthLimit)return 0.f;
    float square=dot(delta,delta);
    if(wrap) {
        if(!metricRound) {
            float2 local=tri.pa*bary.x+tri.pb*bary.y+tri.pc*bary.z;
            square=dot(local,local);
        }
        if(surfaceGate) {
            float travel=SurfaceDistanceSquared(tri,bary.x,bary.y,bary.z,receiver);
            square=metricRound?travel:max(square,travel);
        }
    }
    if(square>Radius*Radius)return 0.f;
    distance=sqrt(square)/Radius;
    float t=saturate((distance-(1.f-Softness))/max(Softness,1e-20f));
    return Softness<=.001f?1.f:FalloffInfo.x!=0?FalloffCurve(t):1.f-t*t*(3.f-2.f*t);
}
float StableRoundCoverage(Triangle tri,float3 centerBary,float2 uv,float3 center,
    float3 worldDx,float3 worldDy,bool wrap,bool surfaceGate,bool metricRound) {
    float centerReach=.5f*(length(worldDx)+length(worldDy))+Radius;
    if((!wrap||surfaceGate)&&dot(center-Hit,center-Hit)>centerReach*centerReach)return 0.f;
    float2 ab=tri.ub-tri.ua,ac=tri.uc-tri.ua;
    float2 vx=float2(ac.y,-ab.y)/(tri.det*Width),vy=float2(-ac.x,ab.x)/(tri.det*Height);
    float3 baryDx=float3(-vx.x-vx.y,vx),baryDy=float3(-vy.x-vy.y,vy);
    float covered=0.f,distance;
    [loop]for(uint sampleIndex=0;sampleIndex<16;sampleIndex++) {
        float2 offset=float2(sampleIndex%4u,sampleIndex/4u)*.25f-.375f;
        covered+=StableRoundSample(tri,centerBary+baryDx*offset.x+baryDy*offset.y,wrap,surfaceGate,metricRound,distance);
    }
    if(covered>0.f)return covered*(1.f/16.f);

    // A disk can fall entirely between the subcell samples. Give the texel
    // the small area that the disk reaches instead of enlarging the brush.
    float area=length(cross(worldDx,worldDy));
    if(!(area>0.f))return 0.f;
    float3 projection=WorldBarycentric(tri,Hit);
    float2 projectionUV=tri.ua*projection.x+tri.ub*projection.y+tri.uc*projection.z;
    float2 offset=clamp((projectionUV-uv)*float2(Width,Height),-.5f,.5f);
    float coverage=StableRoundSample(tri,centerBary+baryDx*offset.x+baryDy*offset.y,wrap,surfaceGate,metricRound,distance);
    return min(1.f/16.f,3.141592653589793f*Radius*Radius/area)*saturate(1.f-distance)*coverage;
}
// All shape measurements use the same local plane as the brush, in pointer pixels.
// The bend is the midpoint on the curve, so its handle stays under the cursor.
float2 DrawingPoint(float t) {
    return DrawingEnd*t + (DrawingBend-.5f*DrawingEnd)*(4*t*(1-t));
}
float2 NearestStroke(float2 p, out float signedDistance) {
    signedDistance=0;
    float2 center=.5f*DrawingEnd, ext=max(abs(center),.001f);
    float2 q=p-center;
    float2 nearest=0;
    if(DrawingKind>=3 && all(abs(DrawingEnd)>.01f)) {
        if(DrawingKind==3) {
            float2 d=abs(q)-ext;
            signedDistance=length(max(d,0))+min(max(d.x,d.y),0);
            nearest=clamp(q,-ext,ext);
            if(all(d<0)) {
                if(d.x>d.y)nearest.x=q.x<0?-ext.x:ext.x;
                else nearest.y=q.y<0?-ext.y:ext.y;
            }
            if(StampStep>0) {
                if(d.x>d.y)nearest.y=clamp(round((nearest.y+ext.y)/StampStep)*StampStep-ext.y,-ext.y,ext.y);
                else nearest.x=clamp(round((nearest.x+ext.x)/StampStep)*StampStep-ext.x,-ext.x,ext.x);
            }
        } else {
            // Refine the closest point on an ellipse in its first quadrant.
            float2 a=abs(q);
            float angle=atan2(max(a.y*ext.x,.000001f),max(a.x*ext.y,.000001f));
            [unroll]for(int k=0;k<4;k++) {
                float2 unit=float2(cos(angle),sin(angle));
                float2 tangent=ext*float2(-unit.y,unit.x);
                angle=clamp(angle+dot(a-ext*unit,tangent)/max(dot(tangent,tangent),.000001f),0,1.57079633f);
            }
            if(StampStep>0) {
                float step=1.57079633f/max(1,round(1.57079633f*length(ext)*.707107f/StampStep));
                angle=round(angle/step)*step;
            }
            nearest=ext*float2(cos(angle),sin(angle))*float2(q.x<0?-1:1,q.y<0?-1:1);
            signedDistance=length(q-nearest)*(dot(q/ext,q/ext)<1?-1:1);
        }
        return q-nearest;
    }
    float best=1e24f, along=0;
    float2 startPoint=0;
    int count=DrawingKind==2?24:1;
    [loop]for(int i=1;i<=count;i++) {
        float2 finish=DrawingKind==2?DrawingPoint((float)i/count):DrawingEnd;
        float2 segment=finish-startPoint;
        float len=max(length(segment),.00001f);
        float offset=clamp(dot(p-startPoint,segment)/len,0,len);
        if(StampStep>0)offset=round((along+offset)/StampStep)*StampStep-along;
        float2 diff=p-(startPoint+segment*(offset/len));
        float score=dot(diff,diff);
        if(offset>=0 && offset<=len && score<best){best=score;nearest=diff;}
        along+=len;
        startPoint=finish;
    }
    signedDistance=sqrt(best);
    return best>1e23f?float2(1e12f,1e12f):nearest;
}
float DrawingCoverage(float2 p,out float2 tip,float pixelSize) {
    float2 axis=float2(cos(StampAngle),sin(StampAngle));
    float2 up=float2(-axis.y,axis.x);
    float edge, extent;
    if(DrawingFilled>1.5f) {
        // One impression, centered on the initial hit. The shape picker does
        // not clip the artwork. Bend describes its unpadded part in a square mip.
        float2 halfSize=max(abs(DrawingEnd),.5f);
        float2 local=float2(dot(p,axis),dot(p,up))/halfSize;
        tip=local*DrawingBend;
        evaluatedDistance=saturate(max(abs(local.x),abs(local.y)));
        if(StampStep>0)return all(abs(local)<=1)?1:0;
        extent=min(halfSize.x,halfSize.y);
        edge=(length(local)-1)*extent;
    } else if(DrawingFilled>0) {
        float2 halfSize=max(abs(DrawingEnd)*.5f,.5f);
        float2 d=abs(p-DrawingEnd*.5f);
        extent=min(halfSize.x,halfSize.y);
        edge=DrawingKind==3?max(d.x-halfSize.x,d.y-halfSize.y):(length(d/halfSize)-1)*extent;
        tip=p/PenRadius;
    } else {
        float sd;
        float2 delta=NearestStroke(p,sd);
        tip=float2(dot(delta,axis),dot(delta,up))/PenRadius;
        tip*=float2(max(1,1/PenAspect),max(1,PenAspect));
        extent=PenRadius;
        edge=(length(tip)-1)*extent;
        if(StampStep>0) {
            evaluatedDistance=saturate(length(tip));
            return all(abs(tip)<=1)?1:0;
        }
    }
    evaluatedDistance=saturate(1+edge/extent);
    float aa=pixelSize>0?saturate(.5f-edge/max(.00001f,pixelSize)):(edge<=0?1:0);
    if(Softness<=.001f)return aa;
    float fade=max(.001f,extent*(DrawingFilled==1?min(1,Softness):Softness));
    float weight=FalloffInfo.x!=0?FalloffCurve(saturate((edge-.5f*pixelSize+fade)/fade)):1-smoothstep(-fade,0,edge-.5f*pixelSize);
    if(DrawingFilled==1 && Softness>1)weight=pow(saturate(weight),Softness);
    return min(weight,aa);
}
bool Evaluate(Triangle tri,uint index,bool checkVisibility,out uint pixel,out float feather,out float3 worldPoint,out float2 brushLocal) {
    evaluatedCoverageLimit=1.f;
    pixel=0;feather=0;worldPoint=0;brushLocal=0;int span=tri.x1-tri.x0+1;int2 xy=int2(tri.x0+(int)(index%(uint)span),tri.y0+(int)(index/(uint)span));
    pixel=(uint)Mod(xy.y,(int)Height)*Width+(uint)Mod(xy.x,(int)Width);
    if((Flags&16u)&&!(PixelSelection[pixel/32u]&(1u<<(pixel%32u))))return false;
    precise float2 uv=(float2(xy)+.5f)/float2(Width,Height);
    precise float v=Cross2(uv-tri.ua,tri.uc-tri.ua)/tri.det;
    precise float w=Cross2(tri.ub-tri.ua,uv-tri.ua)/tri.det;
    precise float u=1.f-v-w;
    if(Mode==3){if(v<0||w<0||v+w>1)return false;}
    else if(u<-.00001f||v<-.00001f||w<-.00001f)return false;
    worldPoint=tri.a*u+tri.b*v+tri.c*w;
#if defined(CF_MULTI_SELECTION)
    // Match StampSelection's hard sphere, depth gate and visible alpha centre.
    // No neighbouring alpha samples, brush feathering or paint seam extension.
    precise float3 difference=worldPoint-Hit;
    if(abs(dot(difference,Normal))>DepthLimit || dot(difference,difference)>Radius*Radius)return false;
#if defined(CF_ALPHA_GEOMETRY)
    if(tri.pad0<1 || tri.pad0>SurfaceCount || !MaskVisible((uint)tri.pad0-1u,float2(v,w)))return false;
#endif
    feather=1;
    return VisibilityError(pixel,(uint)tri.pad0,worldPoint,tri)<=VisibilityTolerance;
#else
    float3 visibilityPoint=worldPoint;
#if defined(CF_ALPHA_GEOMETRY)
    if(checkVisibility && Mode!=3 && tri.pad0>=1 && tri.pad0<=SurfaceCount &&
       !MaskVisible((uint)tri.pad0-1u,float2(v,w))) {
        // By Claude (2026-11-07): first look for a visible texel within two texels
        // using only the mask (no rays). Texels deep inside a transparent area
        // have none and are rejected here; before, each one paid a full ray walk
        // in ClearlyHidden. Same result: without such a witness the search below
        // could never succeed.
        bool candidate=false;
        [loop]for(uint scan=0;scan<25;scan++) {
            if(scan==12)continue;
            float3 nearPoint;float2 nearBary;
            if(TexelWitness(tri,worldPoint,scan,nearPoint,nearBary) && MaskVisible((uint)tri.pad0-1u,nearBary)){candidate=true;break;}
        }
        if(!candidate)return false;
        if(!(Flags&1u) && ClearlyHidden(tri,worldPoint))return false;
        bool supported=false;
        [loop]for(uint sample=0;sample<25;sample++) {
            if(sample==12)continue;
            float3 witness;float2 bary;
            if(TexelWitness(tri,worldPoint,sample,witness,bary) && MaskVisible((uint)tri.pad0-1u,bary)) {
#if defined(CF_MULTI_MESH)
                // As in a single-surface wrap, the mask witness can lie on a
                // self-hidden part. The unrelated-occluder check below still
                // applies to its visibility point.
                if(!(Flags&1u)&&!VisibleAlphaNeighbour(tri,worldPoint,witness))continue;
#endif
                visibilityPoint=witness;supported=true;break;
            }
        }
        if(!supported)return false;
    }
#endif
    float3 delta=worldPoint-Hit;
    bool wrap=(Flags&1u)!=0,shape=(Flags&2u)!=0;
    precise float2 local=wrap?(tri.pa*u+tri.pb*v+tri.pc*w):float2(dot(delta,BrushRight),dot(delta,BrushUp));
    bool metricRound=wrap&&(Flags&8192u)!=0,flexible=wrap&&(Flags&16384u)!=0;
    float2 rawLocal=local;
    if(flexible)local=FlexibleChart(rawLocal);
    if(Mode!=3) {
#if !defined(CF_SMEAR_LOCATE) && !defined(CF_CLONE_PAINT) && !defined(CF_CLONE_LOCATE) && !defined(CF_SMEAR_APPLY)
        if(DrawingKind>0) {
            float2 pos=local/UnitsPerPixel;
            if(ProjectionDepth>0) {
                float z=dot(worldPoint-View,Normal);
                if(z<=0)return false;
                pos*=ProjectionDepth/z;
            }
            float pixelSize=(Flags&32768u)?TexelReach(tri,wrap)/UnitsPerPixel:0;
            feather=DrawingCoverage(pos,brushLocal,pixelSize);
            if(StampStep>0 && feather>0)feather*=SampleShape(brushLocal,tri.shapeLod-log2(PenRadius));
            if((Flags&512u) && StampStep<=0)brushLocal=pos/PenRadius;
        } else
#endif
        {
        bool surfaceGate=wrap&&(Flags&4096u)!=0;
        float texelSpan=0.f;
        float3 worldDx=0,worldDy=0;
        if((Flags&524288u)&&Mode<=1&&!shape) {
            float2 ab=tri.ub-tri.ua,ac=tri.uc-tri.ua;
            worldDx=((tri.b-tri.a)*ac.y-(tri.c-tri.a)*ab.y)/(tri.det*Width);
            worldDy=((tri.c-tri.a)*ab.x-(tri.b-tri.a)*ac.x)/(tri.det*Height);
            texelSpan=max(length(worldDx),length(worldDy));
        }
        if(texelSpan>Radius) {
            feather=StableRoundCoverage(tri,float3(u,v,w),uv,worldPoint,worldDx,worldDy,wrap,surfaceGate,metricRound);
            evaluatedCoverageLimit=saturate(feather*max(1.f,texelSpan/(2.f*Radius)));
        } else {
        if(!wrap&&abs(dot(delta,Normal))>DepthLimit)return false;
        precise float magnitude=wrap?(local.x*local.x+local.y*local.y):(delta.x*delta.x+delta.y*delta.y+delta.z*delta.z);
        if(surfaceGate) {
            float travel=SurfaceDistanceSquared(tri,u,v,w,worldPoint);
            if(shape) { if(travel>2.f*Radius*Radius)return false; }
            else magnitude=metricRound?travel:max(magnitude,travel);
        }
        precise float distance=shape?max(abs(local.x/Radius),abs(local.y/Radius)):sqrt(magnitude)/Radius;
        // Preserve tiny-brush boundary ownership on hardware reciprocal/sqrt rounding.
        bool preciseEdge=!shape&&wrap&&Softness>.001f&&distance>.999f&&distance<1.001f;
        if(preciseEdge){
            v=RoundedDivide(Cross2(uv-tri.ua,tri.uc-tri.ua),tri.det);w=RoundedDivide(Cross2(tri.ub-tri.ua,uv-tri.ua),tri.det);u=1-v-w;
            if(u<-.00001f||v<-.00001f||w<-.00001f)return false;
            local=tri.pa*u+tri.pb*v+tri.pc*w;worldPoint=tri.a*u+tri.b*v+tri.c*w;
            magnitude=local.x*local.x+local.y*local.y;
            if(surfaceGate){float travel=SurfaceDistanceSquared(tri,u,v,w,worldPoint);magnitude=metricRound?travel:max(magnitude,travel);}
            distance=RoundedDivide(RoundedSqrt(magnitude),Radius);
        }
        if((Flags&32768u)&&!shape) {
            // By Claude (2026-11-14b): anti-aliased round edge. Weight a texel by
            // how much of it the brush disk covers, over about one texel, as image
            // editors do, instead of all-or-nothing at the texel centre.
            float edgeWidth=TexelReach(tri,wrap)/Radius;
            if(distance>1+.5f*edgeWidth)return false;
            evaluatedDistance=distance;
            float shifted=distance-.5f*edgeWidth;
            float t=saturate((shifted-(1.f-Softness))/max(Softness,1e-20f));
            feather=min(Softness<=.001f?1.f:FalloffInfo.x!=0?FalloffCurve(t):1.f-(-2.f*t*t*t+3.f*t*t),saturate((1.f-distance)/max(edgeWidth,1e-6f)+.5f));
        } else {
        if(distance>1)return false;
        evaluatedDistance=distance;
        precise float edgeNumerator=distance-(1.f-Softness);
        precise float t=saturate(preciseEdge?RoundedDivide(edgeNumerator,Softness):edgeNumerator/max(Softness,1e-20f));
        feather=Softness<=.001f?1.f:FalloffInfo.x!=0?FalloffCurve(t):1.f-(-2.f*t*t*t+3.f*t*t);
        }
        }
        brushLocal=local/Radius;
        if(shape){feather*=SampleShape(brushLocal,flexible?FlexibleLod(tri,rawLocal):tri.shapeLod);}
        }
        if(feather<=0)return false;
        // By Claude (2026-11-15c): a wrapped dab follows its connected surface wherever
        // it reaches, in multi-mesh painting too. Other meshes (arms, hair, the body,
        // unticked clothing) no longer block it; the pointer itself must still hit
        // the target. Projected (unwrapped) dabs keep every visibility rule.
        bool requireVisibility=!wrap;
        if(requireVisibility&&checkVisibility){uint cachePixel=(uint)Mod(xy.y,(int)Height)*Width+(uint)Mod(xy.x,(int)Width);float visibilityError=VisibilityError(cachePixel,(uint)tri.pad0,visibilityPoint,tri);if(visibilityError>VisibilityTolerance) {
#if defined(CF_ALPHA_GEOMETRY) && defined(CF_MULTI_MESH)
            bool supported=false;
            if(visibilityError<=RescueReach && tri.pad0>=1 && tri.pad0<=SurfaceCount && AlphaFaces[(uint)tri.pad0-1u].map!=0) {
                [loop]for(uint probe=0;probe<25;probe++) {
                    float3 witness;float2 wb;
                    if(!TexelWitness(tri,worldPoint,probe,witness,wb) || !MaskVisible((uint)tri.pad0-1u,wb))continue;
                    if(VisibleAlphaNeighbour(tri,worldPoint,witness)){supported=true;break;}
                }
            }
            if(!supported)return false;
#else
            return false;
#endif
        }}
        // By Claude (2026-11-15c): the wrapped single-mesh check against other meshes
        // (2026-11-14c) is removed; see requireVisibility above.
    } else feather=1;
    pixel=(uint)Mod(xy.y,(int)Height)*Width+(uint)Mod(xy.x,(int)Width);
    if(Mode==1){uint coverage=Active[pixel].y;bool anyCoverage=false;[unroll]for(uint c=0;c<4;c++)if((Channels&(1u<<c))&&Byte(coverage,c)>0)anyCoverage=true;if(!anyCoverage)return false;}
    return true;
#endif
}
uint2 SmearTap(int x,int y) {
    if(Flags&4u){x=Mod(x,(int)Width);y=Mod(y,(int)Height);}else if(x<0||y<0||x>=(int)Width||y>=(int)Height)return uint2(0,0);
    return SmearSource[(uint)y*Width+(uint)x];
}
bool SmearPixel(uint pixel,float3 worldPoint,float feather,out uint2 result) {
    result=SmearSource[pixel];if(dot(SmearDelta,SmearDelta)<1e-14f)return false;
    float3 expected=worldPoint-SmearDelta;float distance;uint face;float2 bary;
    if(!Raycast(expected+Normal*SmearTolerance,-Normal,2*SmearTolerance+.000001f,distance,face,bary)||!(Surface[face].selected&1u))return false;
    float3 donorPoint=expected+Normal*SmearTolerance-Normal*distance;
    if(dot(donorPoint-expected,donorPoint-expected)>SmearTolerance*SmearTolerance)return false;
    SurfaceTriangle donor=Surface[face];float2 uv=donor.ua*(1-bary.x-bary.y)+donor.ub*bary.x+donor.uc*bary.y;
    float2 location=uv*float2(Width,Height)-.5f;int2 base=(int2)floor(location);float2 f=location-base;
    uint2 taps[4];taps[0]=SmearTap(base.x,base.y);taps[1]=SmearTap(base.x+1,base.y);taps[2]=SmearTap(base.x,base.y+1);taps[3]=SmearTap(base.x+1,base.y+1);
    float weights[4];weights[0]=(1-f.x)*(1-f.y);weights[1]=f.x*(1-f.y);weights[2]=(1-f.x)*f.y;weights[3]=f.x*f.y;
    precise float mix=saturate(Flow*Opacity*feather);uint2 old=result;
    [unroll]for(uint c=0;c<4;c++)if(Channels&(1u<<c)) {
        precise float coverage=0,premultiplied=0;
        [unroll]for(uint tap=0;tap<4;tap++){precise float a=(float)Byte(taps[tap].y,c)/255.f;coverage+=a*weights[tap];premultiplied+=(float)Byte(taps[tap].x,c)/255.f*a*weights[tap];}
        precise float value=coverage>.000001f?premultiplied/coverage:0;
        precise float oldCoverage=(float)Byte(old.y,c)/255.f,oldValue=(float)Byte(old.x,c)/255.f;
        precise float nextCoverage=oldCoverage+(coverage-oldCoverage)*mix;
        precise float nextValue=nextCoverage>.000001f?(oldValue*oldCoverage*(1-mix)+value*coverage*mix)/nextCoverage:0;
        result.x=Put(result.x,c,Unit(nextValue));result.y=Put(result.y,c,Unit(nextCoverage));
    }
    return any(result!=old);
}
// By Claude (2026-11-15d): Blur (Mode 4). The texel moves toward the average of its
// neighbours in this dab's snapshot (SmearSource), weighted by coverage per channel like
// Smear. Weights are a tent of reach 2*half per axis (half = max(1,(Reserved+1)/2)),
// the same as two box passes of half on the CPU (TexturePaintDocument.ApplyBlur); only
// texels inside the surface (TexelMask) and inside the image count. Same blend as Smear.
bool BlurPixel(uint pixel,float feather,out uint2 result) {
    result=SmearSource[pixel];uint2 old=result;
    int half=max(1,((int)Reserved+1)/2),reach=2*half,x=(int)(pixel%Width),y=(int)(pixel/Width);
    bool masked=(Flags&262144u)!=0;
    precise float weight=0;precise float4 coverage=0,weighted=0;
    [loop]for(int dy=-reach;dy<=reach;dy++) {
        int yy=y+dy;if(yy<0||yy>=(int)Height)continue;
        float ky=(float)(2*half+1-abs(dy));
        [loop]for(int dx=-reach;dx<=reach;dx++) {
            int xx=x+dx;if(xx<0||xx>=(int)Width)continue;
            uint q=(uint)yy*Width+(uint)xx;
            if(masked&&!(TexelMask[q>>5]&(1u<<(q&31u))))continue;
            float k=ky*(float)(2*half+1-abs(dx));weight+=k;
            uint2 s=SmearSource[q];
            [unroll]for(uint c=0;c<4;c++){float a=(float)Byte(s.y,c)/255.f;coverage[c]+=k*a;weighted[c]+=k*a*(float)Byte(s.x,c)/255.f;}
        }
    }
    if(weight<=0)return false;
    precise float mix=saturate(Flow*Opacity*feather);
    [unroll]for(uint c=0;c<4;c++)if(Channels&(1u<<c)) {
        precise float cov=coverage[c]/weight,value=coverage[c]>1e-12f?weighted[c]/coverage[c]:0;
        precise float oldCoverage=(float)Byte(old.y,c)/255.f,oldValue=(float)Byte(old.x,c)/255.f;
        precise float nextCoverage=oldCoverage+(cov-oldCoverage)*mix;
        precise float nextValue=nextCoverage>.000001f?(oldValue*oldCoverage*(1-mix)+value*cov*mix)/nextCoverage:0;
        result.x=Put(result.x,c,Unit(nextValue));result.y=Put(result.y,c,Unit(nextCoverage));
    }
    return any(result!=old);
}
uint DetailFillColor(uint color,uint backdrop,float strength) {
    precise float red=Byte(color,0),green=Byte(color,1),blue=Byte(color,2);
    precise float light=(30u*Byte(backdrop,0)+59u*Byte(backdrop,1)+11u*Byte(backdrop,2))/100.f;
    precise float difference=light-(30.f*red+59.f*green+11.f*blue)/100.f;
    precise float r=red+difference,g=green+difference,b=blue+difference;
    precise float low=min(r,min(g,b)),high=max(r,max(g,b));
    if(low<0){precise float factor=light/(light-low);r=light+(r-light)*factor;g=light+(g-light)*factor;b=light+(b-light)*factor;}
    if(high>255){precise float factor=(255-light)/(high-light);r=light+(r-light)*factor;g=light+(g-light)*factor;b=light+(b-light)*factor;}
    uint result=color;result=Put(result,0,Rounded(red+(r-red)*strength));result=Put(result,1,Rounded(green+(g-green)*strength));result=Put(result,2,Rounded(blue+(b-blue)*strength));return result;
}
// By Claude (2026-11-16a): key = the stroke's which-dab-wins value. Reserved3 bit 4 =
// signed relief brush (brightness .5 is level): its key is the outline, not the height.
float NormalHeight(float2 p,Triangle tri,bool key){
#if !defined(CF_SMEAR_APPLY) && !defined(CF_CLONE_PAINT)
 if(DrawingKind>0 && StampStep<=0){float2 tip;return DrawingCoverage(p*PenRadius,tip,0);}
#endif
 float d=(Flags&2u)?max(abs(p.x),abs(p.y)):length(p);if(d>=1)return 0;
 float soft=max(.02f,Softness),v=saturate((d-(1-soft))/soft);
 float h=!(Flags&2u)&&((uint)Reserved3&1u)?sqrt(max(0,1-d*d)):FalloffInfo.x!=0?FalloffCurve(v):1-v*v*(3-2*v);
 if(Flags&2u){h*=SampleShape(p,tri.shapeLod);if(((uint)Reserved3&2u)&& (Flags&64u)){uint c=SampleBrushColor(p,tri.shapeLod);float lum=dot(float3(Byte(c,0),Byte(c,1),Byte(c,2)),float3(.2126f,.7152f,.0722f))/255.f;if((uint)Reserved3&4u){if(!key)h*=lum*2-1;}else h*=lum;}}
 return h;
}
uint NormalInk(Triangle tri,uint pixel,float2 local,float3 worldPoint){
 uint base=NormalBefore[pixel];float g=Byte(base,1)/255.f;
 if(Flags&1024u)g=g<=.04045f?g/12.92f:pow((g+.055f)/1.055f,2.4f);
 float2 xy=float2(Byte(base,3)/255.f,g)*2-1;float z=sqrt(max(.0001f,1-dot(xy,xy)));float2 slope=xy/z;
 if(Reserved2>=2)slope*=Reserved2<3?1+Reserved:max(0,1-Reserved);
 else{
  float2 dx=((tri.pb-tri.pa)*(tri.uc.y-tri.ua.y)-(tri.pc-tri.pa)*(tri.ub.y-tri.ua.y))/tri.det;
  float2 dy=((tri.pc-tri.pa)*(tri.ub.x-tri.ua.x)-(tri.pb-tri.pa)*(tri.uc.x-tri.ua.x))/tri.det;
  if((Flags&16385u)==16385u){
   float3 bary=WorldBarycentric(tri,worldPoint);float2 raw=tri.pa*bary.x+tri.pb*bary.y+tri.pc*bary.z;
   dx=FlexibleDifferential(raw,dx*.001f);dy=FlexibleDifferential(raw,dy*.001f);
  }
  dx=length(dx)>1e-12f?normalize(dx):float2(1,0);dy=length(dy)>1e-12f?normalize(dy):float2(0,1);
  float2 grad=float2(NormalHeight(local+dx*.01f,tri,false)-NormalHeight(local-dx*.01f,tri,false),NormalHeight(local+dy*.01f,tri,false)-NormalHeight(local-dy*.01f,tri,false))/.02f;
  if((Flags&8193u)==8193u){
   float3 bary=WorldBarycentric(tri,worldPoint);
   float3 wx=((tri.b-tri.a)*(tri.uc.y-tri.ua.y)-(tri.c-tri.a)*(tri.ub.y-tri.ua.y))/tri.det;
   float3 wy=((tri.c-tri.a)*(tri.ub.x-tri.ua.x)-(tri.b-tri.a)*(tri.uc.x-tri.ua.x))/tri.det;
   grad=float2(RoundDirectionalGradient(tri,bary,worldPoint,wx),RoundDirectionalGradient(tri,bary,worldPoint,wy));
  }
  slope-=grad*Reserved*(Reserved2>=1?-1:1);
 }
 float3 normal=normalize(float3(slope,1));g=normal.y*.5f+.5f;
 if(Flags&1024u)g=g<=.0031308f?g*12.92f:1.055f*pow(g,1.f/2.4f)-.055f;
 return Put(Put(0x00ff00ffu,1,Unit(g)),3,Unit(normal.x*.5f+.5f));
}
// By Claude (2026-11-25a): Lock transparency (Flags 1048576). Smear and Blur keep each channel's coverage;
// a channel without paint keeps its old value. Same as the plugin's KeepShape.
void KeepShapeResult(inout uint2 result,uint2 old) {
    [unroll]for(uint c=0;c<4;c++)if(Channels&(1u<<c)) {
        uint coverage=Byte(old.y,c);
        if(coverage==0u){result.x=Put(result.x,c,Byte(old.x,c));result.y=Put(result.y,c,0u);continue;}
        if(Byte(result.y,c)==0u)result.x=Put(result.x,c,Byte(old.x,c));
        result.y=Put(result.y,c,coverage);
    }
}
#ifdef CF_CLONE_PAINT
StructuredBuffer<uint2> CloneInk : register(t22);
static uint cloneSlot;
#endif
void ApplyBrushPixel(Triangle tri,uint pixel,float feather,float3 worldPoint,float2 brushLocal) {
#ifdef CF_CLONE_PAINT
    uint2 ink=CloneInk[cloneSlot];if(ink.y==0)return;
    feather*=saturate(asfloat(ink.y));
#endif
    uint2 result;bool keepShape=(Flags&1048576u)!=0u;
    if((Flags&16387u)==16387u){
        float3 bary=WorldBarycentric(tri,worldPoint);float2 raw=tri.pa*bary.x+tri.pb*bary.y+tri.pc*bary.z;
        tri.shapeLod=FlexibleLod(tri,raw);
    }
    if(DrawingKind>0 && StampStep>0)tri.shapeLod-=log2(PenRadius);
    if(Mode==2){if(!SmearPixel(pixel,worldPoint,feather,result))return;if(keepShape)KeepShapeResult(result,SmearSource[pixel]);}
    else if(Mode==4){if(!BlurPixel(pixel,feather,result))return;if(keepShape)KeepShapeResult(result,SmearSource[pixel]);} // By Claude (2026-11-15d)
    else {
        // Bucket uses the selected pixel mask (mode 3) for both tools.
        bool erase=Mode==1 || (Mode==3 && (Flags&0x10000000u));
        if(keepShape&&erase)return; // Lock transparency: the eraser removes nothing
        // By Claude (2026-11-14b): a Raise/Recess stroke keeps each texel's highest
        // bump. A lower bump from a later dab never overwrites a higher one, so the
        // relief no longer depends on the drawing direction. Matches the CPU path.
        bool bump=Mode==0&&(Flags&66048u)==66048u&&Reserved2<2;uint heightBits=0;precise float prior;
        if(bump){
            uint packed=Amounts[pixel];
            float h=(DrawingKind>0 || (Flags&2u))?NormalHeight(brushLocal,tri,true):NormalHeight(float2(evaluatedDistance,0),tri,true);
            heightBits=(uint)(saturate(h)*65535.f+.5f);
            if(heightBits<=(packed>>16))return;
            prior=(float)(packed&65535u)/65535.f;
        }
        else prior=asfloat(Amounts[pixel]);
        precise float next=1-(1-prior)*(1-saturate(Flow*feather));
        if(evaluatedCoverageLimit<1.f)next=max(prior,min(next,evaluatedCoverageLimit));
        if(!bump&&next<=prior+.000001f)return;
        Amounts[pixel]=bump?(heightBits<<16)|(uint)(saturate(next)*65535.f+.5f):asuint(next);precise float strength=next*saturate(Opacity);uint2 before=Before[pixel];result=Active[pixel];
        uint fillColor=Mode==3&&(Flags&32u)?DetailFillColor(PackedColor,Composite[pixel],saturate(Reserved)):PackedColor;
        if(Mode==0 && (Flags&64u)) fillColor=SampleBrushColor(brushLocal,tri.shapeLod);
        if(Mode==0 && (Flags&512u))fillColor=NormalInk(tri,pixel,brushLocal,worldPoint);
#ifdef CF_CLONE_PAINT
        fillColor=ink.x;
        if(Flags&16777216u) {
            uint blend=(Flags>>25u)&7u;
            float3 corrected=float3(Rounded(Byte(ink.x,0)+SmearDelta.r),Rounded(Byte(ink.x,1)+SmearDelta.g),Rounded(Byte(ink.x,2)+SmearDelta.b));
            if(blend!=0u)corrected=BlendInk(blend,CloneChannels(pixel,true).rgb,corrected);
            [unroll]for(uint hc=0;hc<3;hc++)fillColor=Put(fillColor,hc,Rounded(corrected[hc]));
        }
#endif
        [unroll]for(uint c=0;c<4;c++)if(Channels&(1u<<c)) {
            precise float oldCoverage=(float)Byte(before.y,c)/255.f;
            if(keepShape){
                if(oldCoverage<=0.f)continue;
                precise float was=(float)Byte(before.x,c)/255.f,ink=(float)Byte(fillColor,c)/255.f;
                result.x=Put(result.x,c,Unit(was*(1-strength)+ink*strength));continue;
            }
            if(erase){result.y=Put(result.y,c,Unit(oldCoverage*(1-strength)));}
            else {
                precise float oldValue=(float)Byte(before.x,c)/255.f;
                precise float incoming=(float)Byte(fillColor,c)/255.f;
                precise float coverage=oldCoverage*(1-strength)+strength;
                precise float value=(oldValue*oldCoverage*(1-strength)+incoming*strength)/max(coverage,.000001f);
                result.x=Put(result.x,c,Unit(value));result.y=Put(result.y,c,Unit(coverage));
            }
        }
    }
    if(any(Active[pixel]!=result)){Active[pixel]=result;InterlockedOr(Dirty[TileKey(pixel)],1u|ModelDirtyBit);ComposePixel(pixel);}
}
void PaintSample(Triangle tri,uint rank,uint index) {
    int span=tri.x1-tri.x0+1;uint ownerPixel=(uint)Mod(tri.y0+(int)(index/(uint)span),(int)Height)*Width+(uint)Mod(tri.x0+(int)(index%(uint)span),(int)Width);
    if(Owners[ownerPixel]!=OwnerBase+rank)return;
    uint pixel;float feather;float3 worldPoint;float2 brushLocal;
    if(Evaluate(tri,index,false,pixel,feather,worldPoint,brushLocal))
        ApplyBrushPixel(tri,pixel,feather,worldPoint,brushLocal);
}
// A flat page has one surface and a known texel under the pointer. Give each
// texel one thread, retaining the legacy first-face tie break at the diagonal.
// Evaluate and ApplyBrushPixel are shared with the projected brush, including
// the shaped-tip filter, selection mask and within-stroke opacity accumulation.
[numthreads(8,8,1)]void PaintFlatCanvas(uint3 pos:SV_DispatchThreadID) {
    uint2 xy=pos.xy+FlatRect.xy;
    if(any(xy>FlatRect.zw))return;
    uint owner=0xffffffffu;
    for(uint rank=0;rank<TriangleCount;rank++) {
        Triangle tri=Triangles[rank];
        if(any(int2(xy)<int2(tri.x0,tri.y0)) || any(int2(xy)>int2(tri.x1,tri.y1)))continue;
        uint index=(xy.y-tri.y0)*(tri.x1-tri.x0+1)+xy.x-tri.x0;
        uint pixel;float feather;float3 worldPoint;float2 brushLocal;
        if(!Evaluate(tri,index,false,pixel,feather,worldPoint,brushLocal))continue;
        owner=OwnerBase+rank;
        if(Flow>0 && Opacity>0 && (Channels&15u))
            ApplyBrushPixel(tri,pixel,feather,worldPoint,brushLocal);
        break;
    }
    if(SeamCount)Owners[xy.y*Width+xy.x]=owner;
}
[numthreads(64,1,1)]void ClaimTiled(uint3 group:SV_GroupID,uint thread:SV_GroupIndex) {
    uint jobIndex=group.x+JobOffset;if(jobIndex>=JobCount)return;uint2 job=Jobs[jobIndex];Triangle tri=Triangles[job.x];
    uint count=(uint)(tri.x1-tri.x0+1)*(uint)(tri.y1-tri.y0+1),end=min(count,job.y+256u);
    // By Claude (2026-11-18a): modes 5 (add) and 6 (remove) are brush selection. u1 then
    // holds the selection bits, one per texel. A texel already in the wanted state is
    // skipped before any visibility work. Nothing is painted and no owner is claimed.
    if(Mode>=5){
        int span=tri.x1-tri.x0+1;
        for(uint s=job.y+thread;s<end;s+=64u){
            uint at=(uint)Mod(tri.y0+(int)(s/(uint)span),(int)Height)*Width+(uint)Mod(tri.x0+(int)(s%(uint)span),(int)Width);
            uint bit=1u<<(at%32u);bool on=(Amounts[at/32u]&bit)!=0;if(on==(Mode==5))continue;
            uint pixel;float feather;float3 worldPoint;float2 brushLocal;
            if(Evaluate(tri,s,true,pixel,feather,worldPoint,brushLocal)){uint prior;if(Mode==5)InterlockedOr(Amounts[pixel/32u],bit,prior);else InterlockedAnd(Amounts[pixel/32u],~bit,prior);}
        }
        return;
    }
    for(uint i=job.y+thread;i<end;i+=64u){uint pixel;float feather;float3 worldPoint;float2 brushLocal;if(Evaluate(tri,i,true,pixel,feather,worldPoint,brushLocal))InterlockedMin(Owners[pixel],OwnerBase+job.x);}
}
[numthreads(64,1,1)]void PaintTiled(uint3 group:SV_GroupID,uint thread:SV_GroupIndex) {
    uint jobIndex=group.x+JobOffset;if(jobIndex>=JobCount||Flow<=0||Opacity<=0||!(Channels&15u))return;uint2 job=Jobs[jobIndex];Triangle tri=Triangles[job.x];
    uint count=(uint)(tri.x1-tri.x0+1)*(uint)(tri.y1-tri.y0+1),end=min(count,job.y+256u);
    for(uint i=job.y+thread;i<end;i+=64u){
#ifdef CF_CLONE_PAINT
        cloneSlot=group.x*256u+i-job.y;
#endif
        PaintSample(tri,job.x,i);
    }
}
[numthreads(16,16,1)]void InitializeLayer(uint3 pos:SV_DispatchThreadID) {if(pos.x<Width&&pos.y<Height){uint pixel=pos.y*Width+pos.x;Active[pixel]=Sparse(ActiveLayer,pixel);}}
[numthreads(16,16,1)]void Compose(uint3 pos:SV_DispatchThreadID) {
    if(pos.x>=Width||pos.y>=Height)return;
    uint pixel=pos.y*Width+pos.x;
    if(DrawingKind<0) {
        if(!(Dirty[TileKey(pixel)]&1u))return;
        Active[pixel]=Before[pixel];
    }
    ComposePixel(pixel);
}
bool SeamPointTouched(uint pixel) {
    if(Flags&256u) {
        uint2 xy=uint2(pixel%Width,pixel/Width);
        if(any(xy<FlatRect.xy)||any(xy>FlatRect.zw))return false;
    }
    return Owners[pixel]-OwnerBase<TriangleCount;
}
[numthreads(64,1,1)]void PadSeams(uint3 pos:SV_DispatchThreadID) {
    if(pos.x>=SeamCount)return;
    uint2 pair=SeamPairs[pos.x];
    bool layerPriority=(FullPadding&2u)!=0u;
    if(!(FullPadding&1u) && !SeamPointTouched(pair.y) && !(layerPriority && SeamPointTouched(pair.x)))return;
    uint prior=Original[pair.y],original=Original[pair.x],source=Composite[pair.y];
    uint4 sourceRanks=0;
    if(layerPriority) {
        source=ComposeValue(pair.y);
        sourceRanks=ComposedLayerRanks;
    }
    // Compose the destination last so its mask-display tint remains active.
    uint result=ComposeValue(pair.x);
    [unroll]for(uint c=0;c<4;c++){
        bool copy=Byte(source,c)!=Byte(prior,c) && Byte(result,c)==Byte(original,c);
        if(layerPriority && (sourceRanks[c]!=0 || ComposedLayerRanks[c]!=0))
            copy=sourceRanks[c]>ComposedLayerRanks[c];
        if(copy)result=Put(result,c,Byte(source,c));
    }
    Composite[pair.x]=result;WritePreview(pair.x,result);
    // Padding updates the displayed composite independently of editable layer tiles.
    if(ModelDirtyBit && !(FullPadding&1u))InterlockedOr(Dirty[TileKey(pair.x)],ModelDirtyBit);
}
[numthreads(64,1,1)]void GatherTiles(uint3 group:SV_GroupID,uint thread:SV_GroupIndex) {
    if(group.x>=Unused0)return;uint key=GatherKeys[group.x];uint2 origin=uint2(key%TileColumns,key/TileColumns)*32u;
    for(uint local=thread;local<1024u;local+=64u){uint2 pos=origin+uint2(local%32u,local/32u);Gathered[group.x*1024u+local]=pos.x<Width&&pos.y<Height?Active[pos.y*Width+pos.x]:uint2(0,0);}
}
[numthreads(16,16,1)]void Inspect(uint3 pos:SV_DispatchThreadID) {
    if(pos.x>=256||pos.y>=256)return;
    uint2 source=uint2(pos.x*Width/256u,pos.y*Height/256u);uint packed=Composite[source.y*Width+source.x];
    float4 value=Rgba(packed);
    if(Unused1>=1&&Unused1<=4)value.rgb=value[Unused1-1];
    if(Unused1==5){float check=((pos.x/16u+pos.y/16u)%2u==0u)?190.f:105.f;value.rgb=floor(value.rgb*255.f*value.a+check*(1.f-value.a))/255.f;}
    value.a=1;TransparencyPreview[pos.xy]=value;
}
// One group per 32x32 document tile. A normal stroke reads and writes texels
// only in tiles touched since the previous display update, including UV gutters.
groupshared uint InspectThisTile;
[numthreads(64,1,1)]void InspectModel(uint3 group:SV_GroupID,uint thread:SV_GroupIndex) {
    uint key=group.y*TileColumns+group.x;
    if(thread==0) {
        uint flags=Dirty[key];
        InspectThisTile=Unused0|(flags&ModelDirtyBit);
        if(flags&ModelDirtyBit)Dirty[key]=flags&~ModelDirtyBit;
    }
    GroupMemoryBarrierWithGroupSync();
    if(!InspectThisTile)return;
    for(uint index=thread;index<1024u;index+=64u) {
        uint2 xy=group.xy*32u+uint2(index%32u,index/32u);
        if(xy.x<Width && xy.y<Height) {
            float value=Byte(Composite[xy.y*Width+xy.x],Unused1-1u)/255.f;
            TransparencyPreview[xy]=float4(value,value,value,1.f);
        }
    }
}
// By Claude (2026-11-18b): the brush selection's picture, made exactly like the plugin's
// SelectionLook.Build with a 1-pixel outline, from the selection bits (t21) into u4.
// Mode = style (0 outline + tint, 1 two-tone, 2 tint, 3 grid), PackedColor = outline RGB,
// Channels = fill RGB, JobCount = fill alpha | tint alpha << 8, Flags = period | grid line << 16.
// By Claude (2026-11-18c): JobCount bit 16 = use the texel mask (t20) as the pixels the mesh covers:
// pixels outside it never make an outline, and an outside pixel touching a selected one takes the
// inside look (no gap along UV seams). Same rule as the plugin's SelectionLook with 'inside'.
StructuredBuffer<uint> LookBits:register(t21);
bool LookOn(int x,int y){uint p=(uint)y*Width+(uint)x;return ((LookBits[p/32u]>>(p%32u))&1u)!=0;}
bool LookInside(int x,int y){if(!(JobCount&65536u))return true;uint p=(uint)y*Width+(uint)x;return ((TexelMask[p/32u]>>(p%32u))&1u)!=0;}
bool LookOut(int x,int y){return !LookOn(x,y)&&LookInside(x,y);}
[numthreads(16,16,1)]void SelectionPicture(uint3 pos:SV_DispatchThreadID) {
    if(pos.x>=Width||pos.y>=Height)return;
    int x=(int)pos.x,y=(int)pos.y;uint fillAlpha=JobCount&255u,tintAlpha=(JobCount>>8)&255u,period=max(1u,Flags&65535u),gridLine=Flags>>16;
    uint c=0;
    bool on=LookOn(x,y),extended=false;
    if(!on&&(JobCount&65536u)&&!LookInside(x,y)&&((x>0&&LookOn(x-1,y))||(x+1<(int)Width&&LookOn(x+1,y))||(y>0&&LookOn(x,y-1))||(y+1<(int)Height&&LookOn(x,y+1)))){on=true;extended=true;}
    if(on) {
        if(Mode==3){if((uint)y%period<gridLine||(uint)x%period<gridLine)c=(Channels&0xffffffu)|(fillAlpha<<24);}
        else if(Mode==2)c=(Channels&0xffffffu)|(fillAlpha<<24);
        else if(!extended&&((x>0&&LookOut(x-1,y))||(x+1<(int)Width&&LookOut(x+1,y))||(y>0&&LookOut(x,y-1))||(y+1<(int)Height&&LookOut(x,y+1)))) {
            if(Mode==1){uint v=((uint)(x+y)/3u)%2u==0?255u:16u;c=v|(v<<8)|(v<<16)|(255u<<24);}
            else c=(PackedColor&0xffffffu)|(255u<<24);
        }
        else if(Mode==1)c=0xffffffu|(tintAlpha<<24);
        else c=(Channels&0xffffffu)|(fillAlpha<<24);
    }
    Preview[pos.xy]=Rgba(c);
}
