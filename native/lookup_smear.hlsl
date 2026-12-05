#include "grouped_smear.hlsl"

// A sparse result for one receiver triangle/texel. The owner is claimed only
// after resolving a usable donor, so overlapping UVs get one valid impression.
struct LocatedSmear {
    uint destination, sourceIndex;
    float2 source;
    float strength;
    uint validTaps, repeat, owner;
};
static const uint NoSmearSource = 0xffffffffu;

#if defined(CF_SMEAR_LOCATE)
struct LookupFace {
    float2 ua, ub, uc, scale, offset;
    int sourceIndex, owner, width, height, repeat, wordStart, wordCount, selected;
};
struct LookupChart {
    float2 a, b, c;
    int sceneFace;
};
StructuredBuffer<LookupFace> LookupFaces : register(t24);
StructuredBuffer<LookupChart> LookupCharts : register(t25);
StructuredBuffer<uint2> IslandWords : register(t26);
StructuredBuffer<int> ReceiverCharts : register(t27);
StructuredBuffer<uint2> ChartCellRanges : register(t28);
StructuredBuffer<uint> ChartCellFaces : register(t29);
RWStructuredBuffer<LocatedSmear> LookupOutput : register(u6);
cbuffer SmearLookupParameters : register(b1) {
    uint ChartCount, AllowLocal;
    float ChartReach, ChartCellSize;
    float2 PreviousChartPoint;
    uint LookupFaceCount, GridSide;
};

// Unity's Mono evaluates scalar products/subtraction at double precision and
// narrows the result at the float return. Keeping that same rounding point
// matters on repeating UVs: one UV ULP can change a bilinear coverage byte.
float LookupCross(float2 a, float2 b) {
    precise double crossValue = (double)a.x * (double)b.y - (double)a.y * (double)b.x;
    return (float)crossValue;
}

float3 LookupBary(float v, float w) {
    precise double u = (double)1 - (double)v - (double)w;
    return float3((float)u, v, w);
}

float3 ReceiverBarycentric(Triangle tri, uint index) {
    uint span = (uint)(tri.x1 - tri.x0 + 1);
    int2 xy = int2(tri.x0, tri.y0) + int2(index % span, index / span);
    precise float2 uv = float2(RoundedDivide((float)xy.x + .5f, (float)Width),
        RoundedDivide((float)xy.y + .5f, (float)Height));
    precise float v = RoundedDivide(LookupCross(uv - tri.ua, tri.uc - tri.ua), tri.det);
    precise float w = RoundedDivide(LookupCross(tri.ub - tri.ua, uv - tri.ua), tri.det);
    return LookupBary(v, w);
}

bool ChartDonor(float2 chartPoint, out uint face, out float3 bary) {
    face = NoSmearSource;
    bary = 0;
    if (!GridSide || ChartCellSize <= 0 || any(abs(chartPoint) > ChartReach)) return false;
    int gridMin = (int)floor(RoundedDivide(-ChartReach, ChartCellSize));
    int2 cell = (int2)floor(float2(RoundedDivide(chartPoint.x, ChartCellSize),
        RoundedDivide(chartPoint.y, ChartCellSize))) - gridMin;
    if (any(cell < 0) || any((uint2)cell >= GridSide)) return false;
    uint2 candidates = ChartCellRanges[(uint)cell.y * GridSide + (uint)cell.x];
    float best = -.00001f;
    // Each cell contains only the nearby faces in original chart insertion
    // order. Shared edges retain the same winner as the CPU chart search.
    [loop] for (uint i = 0; i < candidates.y; ++i) {
        LookupChart tri = LookupCharts[ChartCellFaces[candidates.x + i]];
        precise float2 ab = tri.b - tri.a, ac = tri.c - tri.a, delta = chartPoint - tri.a;
        precise float area = LookupCross(ab, ac);
        if (abs(area) < 1e-20f) continue;
        precise float v = RoundedDivide(LookupCross(delta, ac), area);
        precise float w = RoundedDivide(LookupCross(ab, delta), area);
        precise float3 weights = LookupBary(v, w);
        float inside = min(weights.x, min(v, w));
        if (inside <= best) continue;
        best = inside;
        face = (uint)tri.sceneFace;
        bary = weights;
    }
    if (face >= LookupFaceCount) return false;
#if defined(CF_ALPHA_GEOMETRY)
    if (!MaskVisible(face, bary.yz)) return false;
#endif
    return true;
}

float3 LocalBarycentric(SurfaceTriangle tri, float3 hitPoint) {
    precise float3 ab = tri.b - tri.a, ac = tri.c - tri.a, delta = hitPoint - tri.a;
    precise float aa = (float)DotD(ab, ab), bb = (float)DotD(ab, ac), cc = (float)DotD(ac, ac);
    precise float det = (float)((double)aa * cc - (double)bb * bb);
    if (abs(det) < 1e-18f) return float3(1, 0, 0);
    precise float dab = (float)DotD(delta, ab), dac = (float)DotD(delta, ac);
    precise float v = (float)(((double)cc * dab - (double)bb * dac) / det);
    precise float w = (float)(((double)aa * dac - (double)bb * dab) / det);
    return LookupBary(v, w);
}

// Outside a joined chart the original projected smear looks for a donor on
// this receiving surface alone. Nearby lining and other checked pieces must
// not displace that hit, even if they share its document.
bool LocalDonor(float3 worldPoint, int receiverOwner, out uint face, out float3 bary) {
    face = NoSmearSource;
    bary = 0;
    precise float3 expected = worldPoint - SmearDelta;
    precise float tolerance = max(.0005f, Radius * .5f);
    precise float3 origin = expected + Normal * tolerance;
    precise float normalLength = RoundedSqrt(dot(Normal, Normal));
    if (normalLength < .00001f) return false;
    precise float3 direction = -Normal / normalLength;
    uint sortedFace = NoSmearSource;
    precise double closest = (double)(2.f * tolerance);
    uint node = 0;
    [loop] while (node < BvhCount) {
        BvhNode n = Bvh[node];
        if (!BoxHit(origin, direction, n.lo, n.hi, (float)closest)) {
            node = n.escape;
            continue;
        }
        [loop] for (uint k = 0; k < n.count; ++k) {
            SurfaceTriangle tri = Surface[n.first + k];
            if (tri.ua.x != (float)receiverOwner) continue;
            uint rank = tri.selected >> 1;
            if (rank >= LookupFaceCount) continue;
            double d;
            float2 hitBary;
            if (!RayTriangle(origin, direction, tri, d, hitBary)) continue;
            if (d > closest || (d == closest && rank >= face)) continue;
#if defined(CF_ALPHA_GEOMETRY)
            if (!MaskVisible(rank, hitBary)) continue;
#endif
            closest = d;
            face = rank;
            sortedFace = n.first + k;
        }
        ++node;
    }
    if (sortedFace == NoSmearSource) return false;
    precise double3 exactHit = (double3)origin + (double3)direction * closest;
    precise float3 hitPoint = (float3)exactHit;
    precise float3 error = hitPoint - expected;
    if (dot(error, error) > tolerance * tolerance) return false;
    bary = LocalBarycentric(Surface[sortedFace], hitPoint);
    return true;
}

bool IslandContains(uint first, uint count, uint pixel) {
    uint key = pixel >> 5;
    uint lo = first, hi = first + count;
    [loop] while (lo < hi) {
        uint mid = lo + (hi - lo) / 2;
        if (IslandWords[mid].x < key) lo = mid + 1;
        else hi = mid;
    }
    if (lo == first + count) return false;
    uint2 word = IslandWords[lo];
    return word.x == key && (word.y & (1u << (pixel & 31u))) != 0;
}

bool DonorTaps(LookupFace face, float2 source, out uint taps) {
    taps = 0;
    precise float total = 0;
    int2 base = (int2)floor(source);
    precise float2 f = source - base;
    [unroll] for (uint tap = 0; tap < 4; ++tap) {
        int2 p = base + int2(tap & 1, tap >> 1);
        if (face.repeat) p = int2(Mod(p.x, face.width), Mod(p.y, face.height));
        else if (any(p < 0) || any(p >= int2(face.width, face.height))) continue;
        if (!IslandContains((uint)face.wordStart, (uint)face.wordCount, (uint)(p.y * face.width + p.x))) continue;
        taps |= 1u << tap;
        total += ((tap & 1) ? f.x : 1.f - f.x) * ((tap >> 1) ? f.y : 1.f - f.y);
    }
    return total > .000001f;
}

bool LocateSmearPixel(Triangle tri, uint triangleIndex, uint index, out LocatedSmear located) {
    located = (LocatedSmear)0;
    uint pixel;
    float feather;
    float3 worldPoint;
    float2 brushLocal;
    if (!Evaluate(tri, index, true, pixel, feather, worldPoint, brushLocal)) return false;
    precise float strength = Flow * Opacity * feather;
    if (!(strength > 0) || !(Channels & 15u)) return false;
    uint face = NoSmearSource;
    float3 bary = 0;
    int chartIndex = ReceiverCharts[triangleIndex];
    if (chartIndex >= 0) {
        LookupChart receiver = LookupCharts[chartIndex];
        precise float3 uvBary = ReceiverBarycentric(tri, index);
        precise float2 chartPoint = receiver.a * uvBary.x + receiver.b * uvBary.y + receiver.c * uvBary.z;
        if (!ChartDonor(chartPoint + PreviousChartPoint, face, bary)) return false;
    } else {
        if (!AllowLocal || tri.pad0 < 1 || tri.pad0 > (float)LookupFaceCount) return false;
        int owner = LookupFaces[(uint)tri.pad0 - 1].owner;
        precise float3 receiverBary = ReceiverBarycentric(tri, index);
        precise float3 receiverPoint = tri.a * receiverBary.x + tri.b * receiverBary.y + tri.c * receiverBary.z;
        if (!LocalDonor(receiverPoint, owner, face, bary)) return false;
    }
    LookupFace donor = LookupFaces[face];
    if (!donor.selected || donor.sourceIndex < 0) return false;
    precise float2 uv = donor.ua * bary.x + donor.ub * bary.y + donor.uc * bary.z;
    uv = uv * donor.scale + donor.offset;
    if (!all(isfinite(uv)) || any(abs(uv) > 10000.f)) return false;
    precise float2 source = uv * float2(donor.width, donor.height) - .5f;
    uint taps;
    if (!DonorTaps(donor, source, taps)) return false;
    located.destination = pixel;
    located.sourceIndex = (uint)donor.sourceIndex;
    located.source = source;
    located.strength = saturate(strength);
    located.validTaps = taps;
    located.repeat = (uint)donor.repeat;
    located.owner = OwnerBase + triangleIndex;
    return true;
}

[numthreads(64, 1, 1)]
void LookupSmear(uint3 group : SV_GroupID, uint lane : SV_GroupIndex) {
    uint jobIndex = JobOffset + group.x;
    if (jobIndex >= JobCount) return;
    uint2 job = Jobs[jobIndex];
    Triangle tri = Triangles[job.x];
    uint count = (uint)(tri.x1 - tri.x0 + 1) * (uint)(tri.y1 - tri.y0 + 1);
    uint first = (FlatRect.w + jobIndex) * 256u;
    [loop] for (uint i = lane; i < 256u; i += 64u) {
        LocatedSmear located = (LocatedSmear)0;
        bool valid = false;
        if (job.y + i < count) valid = LocateSmearPixel(tri, job.x, job.y + i, located);
        if (valid) InterlockedMin(Owners[located.destination], located.owner);
        else located.sourceIndex = NoSmearSource;
        LookupOutput[first + i] = located;
    }
}
#endif

#if defined(CF_SMEAR_GATHER) || defined(CF_SMEAR_APPLY)
StructuredBuffer<LocatedSmear> LocatedResults : register(t22);
#endif

#if defined(CF_SMEAR_GATHER)
[numthreads(64, 1, 1)]
void GatherLocatedSmear(uint3 thread : SV_DispatchThreadID) {
    if (thread.x >= JobCount) return;
    uint index = JobOffset + thread.x;
    LocatedSmear located = LocatedResults[index];
    if (located.sourceIndex != FlatRect.x) return;
    if (Owners[located.destination] != located.owner) return;
    GroupSmearTap tap;
    tap.destination = located.destination;
    tap.source = located.source;
    tap.strength = located.strength;
    tap.validTaps = located.validTaps;
    tap.repeat = located.repeat;
    Gathered[index] = SampleGroupSmear(Before[tap.destination], tap);
}
#endif

#if defined(CF_SMEAR_APPLY)
[numthreads(64, 1, 1)]
void ApplyLocatedSmear(uint3 thread : SV_DispatchThreadID) {
    if (thread.x >= JobCount) return;
    uint index = JobOffset + thread.x;
    LocatedSmear located = LocatedResults[index];
    if (located.sourceIndex == NoSmearSource) return;
    uint pixel = located.destination;
    if (Owners[pixel] != located.owner) return;
    uint2 value = ResolvedSmear[index];
    if (any(Active[pixel] != value)) {
        Active[pixel] = value;
        InterlockedOr(Dirty[TileKey(pixel)], 1u | ModelDirtyBit);
        ComposePixel(pixel);
    }
}
#endif
