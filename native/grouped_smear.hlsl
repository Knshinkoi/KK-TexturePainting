#include "paint_compute.hlsl"

struct GroupSmearTap {
    uint destination;
    float2 source;
    float strength;
    uint validTaps;
    uint repeat;
};
StructuredBuffer<GroupSmearTap> SmearTaps : register(t22);
StructuredBuffer<uint2> ResolvedSmear : register(t23);

// Each group reads its donor (SmearSource) and receiver (Before) while the
// complete dab still has its original pixels. Only the sparse results are
// staged, so a small brush never needs to copy a whole 2K or 4K layer.
uint2 SampleGroupSmear(uint2 old, GroupSmearTap t) {
    uint2 result = old;
    int2 base = int2(floor(t.source));
    precise float2 fracPart = t.source - base;
    precise float4 coverage = 0, premultiplied = 0;
    precise float total = 0;
    [unroll] for (uint i=0; i<4; ++i) {
        if (!(t.validTaps & (1u<<i))) continue;
        int2 p = base + int2(i&1u,i>>1);
        if (t.repeat) p = int2(Mod(p.x,(int)Width), Mod(p.y,(int)Height));
        else if (any(p < 0) || any(uint2(p) >= uint2(Width,Height))) continue;
        precise float w = (i&1u ? fracPart.x : 1-fracPart.x) * (i>>1 ? fracPart.y : 1-fracPart.y);
        uint2 sample = SmearSource[(uint)p.y * Width + (uint)p.x];
        precise float4 a = Rgba(sample.y);
        total += w;
        coverage += a*w;
        premultiplied += Rgba(sample.x)*a*w;
    }
    if (total > .000001f) {
        precise float mix = saturate(t.strength);
        [unroll] for (uint c=0; c<4; ++c) if (Channels & (1u<<c)) {
            precise float value = coverage[c] > .000001f*total ? premultiplied[c]/coverage[c] : 0;
            precise float a = coverage[c]/total;
            precise float oldA = (float)Byte(old.y,c)/255.f;
            precise float oldV = (float)Byte(old.x,c)/255.f;
            precise float newA = oldA + (a-oldA)*mix;
            precise float newV = newA > .000001f ? (oldV*oldA*(1-mix) + value*a*mix)/newA : 0;
            result.x = Put(result.x,c,Unit(newV));
            result.y = Put(result.y,c,Unit(newA));
        }
        if (Flags & 1048576u) KeepShapeResult(result,old);
    }
    return result;
}

[numthreads(64,1,1)]
void GatherSmear(uint3 thread : SV_DispatchThreadID) {
    if (thread.x >= JobCount) return;
    uint index = JobOffset + thread.x;
    GroupSmearTap t = SmearTaps[index];
    Gathered[index] = SampleGroupSmear(Before[t.destination], t);
}

[numthreads(64,1,1)]
void ApplySmear(uint3 thread : SV_DispatchThreadID) {
    if (thread.x >= JobCount) return;
    uint index = JobOffset + thread.x;
    uint pixel = SmearTaps[index].destination;
    uint2 value = ResolvedSmear[index];
    if (any(Active[pixel] != value)) {
        Active[pixel] = value;
        if (SeamCount) Owners[pixel] = OwnerBase;
        InterlockedOr(Dirty[TileKey(pixel)],1u|ModelDirtyBit);
        ComposePixel(pixel);
    }
}
