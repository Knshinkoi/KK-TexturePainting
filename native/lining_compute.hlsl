// The primary pass uses the same unchanged shader as ordinary paint. This pass
// shares its brush coverage but tests a receiving face against the visible shell.
#define CF_ALPHA_GEOMETRY 1
#include "paint_compute.hlsl"

// Only the lining pass looks outward through the fabric. The first real
// intersection must be a face of the original shell, with opposite winding
// from this receiving triangle. Then depth-test that shell from the camera.
bool LiningVisible(Triangle receiver,float3 texelPoint) {
    float3 outward=SmearDelta, raw=Reserved>0.f?outward:-outward;
    float3 n=cross(receiver.b-receiver.a,receiver.c-receiver.a);
    if(dot(n,raw)>=-.35f*length(n))return false;
    float3 origin=texelPoint+outward*1e-6f;
    float closest=abs(Reserved);
    uint chosen=0xffffffffu,node=0;
    [loop]while(node<BvhCount){
        BvhNode box=Bvh[node];
        if(!BoxHit(origin,outward,box.lo,box.hi,closest)){node=box.escape;continue;}
        [loop]for(uint k=0;k<box.count;k++){
            uint index=box.first+k;SurfaceTriangle tri=Surface[index];
            uint rank=tri.selected>>1u;
            if(rank+1u==(uint)receiver.pad0)continue;
            double d;float2 bary;
            if(!RayTriangle(origin,outward,tri,d,bary) || d>closest)continue;
            if(Unused0 && !MaskVisible(rank,bary))continue;
            if(chosen==0xffffffffu || d<closest || (d==closest && rank<(Surface[chosen].selected>>1u))){
                closest=(float)d;chosen=index;
            }
        }
        node++;
    }
    if(chosen==0xffffffffu)return false;
    SurfaceTriangle shell=Surface[chosen];
    uint rank=shell.selected>>1u;
    if(rank<(uint)Reserved2 || rank>=(uint)Reserved3)return false;
    n=cross(shell.b-shell.a,shell.c-shell.a);
    if(dot(n,raw)<=.35f*length(n))return false;
    float3 where=origin+closest*outward, delta=where-View;
    float depth=length(delta);
    if(depth<1e-6f)return false;
    // The same contact allowance as ordinary painting for unrelated meshes,
    // including skin. Always depth test the shell itself, also for wrapped dabs.
    float tolerance=.000015f;
    node=0;
    [loop]while(node<BvhCount){
        BvhNode box=Bvh[node];
        if(!BoxHit(View,delta/depth,box.lo,box.hi,depth-tolerance)){node=box.escape;continue;}
        [loop]for(uint k=0;k<box.count;k++){
            SurfaceTriangle tri=Surface[box.first+k]; uint other=tri.selected>>1u;
            float allowed=tolerance;
            bool foreign=(Flags&128u) ? (other<(uint)Reserved2 || other>=(uint)Reserved3) :
                ((Flags&131072u)!=0u && tri.uc.x < -1e29f);
            if(foreign)allowed+=max(0.f,tri.ua.y);
            double d;float2 bary;
            if(!RayTriangle(View,delta/depth,tri,d,bary) || d>=depth-allowed)continue;
            if(Unused0 && !MaskVisible(other,bary))continue;
            return false;
        }
        node++;
    }
    return true;
}

[numthreads(64,1,1)]
void LiningClaim(uint3 group:SV_GroupID,uint thread:SV_GroupIndex) {
    uint jobIndex=group.x+JobOffset;
    if(jobIndex>=JobCount)return;
    uint2 job=Jobs[jobIndex];Triangle tri=Triangles[job.x];
    uint end=min((uint)(tri.x1-tri.x0+1)*(uint)(tri.y1-tri.y0+1),job.y+256u);
    for(uint i=job.y+thread;i<end;i+=64u){
        uint pixel;float feather;float3 worldPoint;float2 brushLocal;
        if(!Evaluate(tri,i,false,pixel,feather,worldPoint,brushLocal))continue;
        if(Flags&8388608u){
            uint prior=Owners[pixel];
            if(prior>=FlatRect.x && prior<FlatRect.y)continue;
        }
        if(Unused0 && tri.pad0>=1 && tri.pad0<=SurfaceCount &&
           !MaskVisible((uint)tri.pad0-1u,WorldBarycentric(tri,worldPoint).yz))continue;
        if(LiningVisible(tri,worldPoint)) InterlockedMin(Owners[pixel],OwnerBase+job.x);
    }
}
