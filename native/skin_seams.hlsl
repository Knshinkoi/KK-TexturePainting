#include "paint_compute.hlsl"

// Each pair owns a unique destination that is never another pair's donor.
// The brush always reads its actual ink. Only the displayed gutter uses the
// extended sample until the stroke commits and returns its editable tiles.
[numthreads(64,1,1)]
void SkinPad(uint3 pos : SV_DispatchThreadID) {
    if (pos.x >= SeamCount) return;
    uint2 pair = SeamPairs[pos.x];
    bool commit = (FullPadding & 4u) != 0;
    if (!(FullPadding & 1u) && !SeamPointTouched(pair.y) && !SeamPointTouched(pair.x)) return;

    uint2 donor = Active[pair.y], donorBefore = Before[pair.y];
    uint2 gutter = Active[pair.x], gutterBefore = Before[pair.x];
    uint2 extended = gutter;
    [unroll] for (uint c = 0; c < 4; ++c) {
        uint mask = 255u << (c * 8);
        if (any((donor ^ donorBefore) & mask) && !any((gutter ^ gutterBefore) & mask)) {
            extended = (extended & ~mask) | (donor & mask);
        }
    }
    bool changed = any(extended != gutter);
    if (changed) Active[pair.x] = extended;
    if (commit) {
        if (changed) InterlockedOr(Dirty[TileKey(pair.x)], 1u);
        return;
    }
    // Reuse ordinary composition, including the upper layers, masks, skin
    // blending, channel priority and preview tint. Restore the brush input
    // so the next dab can still distinguish direct edits from extended ink.
    PadSeams(pos);
    if (changed) Active[pair.x] = gutter;
}
