#include "paint_compute.hlsl"

// Match BuildOriginalVisibility, using the in-flight layer instead of its saved tiles.
float OriginalVisibility(uint pixel)
{
    precise float shows = 1.f;
    precise float3 base = 0.f;
    for (uint layer = 0; layer < LayerCount; ++layer) {
        LayerInfo info = Layers[layer];
        if (info.visible & 4u) continue; // Mask, applied by its owner below.
        bool clipped = (info.visible & 2u) != 0u;
        if (!clipped) base = 0.f;
        if (!(info.visible & 1u) || (info.visible & 64u) || info.opacity <= 0.f) continue;

        uint weights = layer == ActiveLayer ? Active[pixel].y : Sparse(layer, pixel).y;
        precise float3 w = float3(Byte(weights,0), Byte(weights,1), Byte(weights,2)) * (info.opacity / 255.f);
        if (layer + 1u < LayerCount) {
            uint maskFlags = Layers[layer + 1u].visible;
            if ((maskFlags & 5u) == 5u) {
                uint m = layer + 1u == ActiveLayer ? Active[pixel].y : Sparse(layer + 1u, pixel).y;
                float hidden = max(max(Byte(m,0), Byte(m,1)), max(Byte(m,2), Byte(m,3))) / 255.f;
                w *= (maskFlags & 8u) ? hidden : 1.f - hidden;
            }
        }
        if (clipped) w *= base; else base = w;
        shows *= 1.f - saturate(max(w.x, max(w.y, w.z)));
    }
    return shows;
}

[numthreads(64,1,1)]
void GuideVisibility(uint3 group : SV_GroupID, uint thread : SV_GroupIndex)
{
    uint key = group.y * TileColumns + group.x;
    if (thread == 0) {
        uint flags = Dirty[key];
        InspectThisTile = Unused0 | (flags & ModelDirtyBit);
        if (flags & ModelDirtyBit) Dirty[key] = flags & ~ModelDirtyBit;
    }
    GroupMemoryBarrierWithGroupSync();
    if (!InspectThisTile) return;
    for (uint i = thread; i < 1024u; i += 64u) {
        uint2 xy = group.xy * 32u + uint2(i % 32u, i / 32u);
        if (xy.x >= Width || xy.y >= Height) continue;
        // The UI's alpha-only pass squares the sample. The 3D sprite uses red directly.
        float a = round(sqrt(saturate(OriginalVisibility(xy.y * Width + xy.x))) * 255.f) / 255.f;
        TransparencyPreview[xy] = float4(a*a, 0.f, 0.f, a);
    }
}
