#pragma once
#include <stdint.h>
#ifdef CFMP_BUILD
#define CFMP_API extern "C" __declspec(dllexport)
#else
#define CFMP_API extern "C" __declspec(dllimport)
#endif
#pragma pack(push,4)
struct CfmpTriangle {
    float ua[2],ub[2],uc[2],pa[2],pb[2],pc[2];
    int32_t x0,y0,x1,y1;
    // pad0 carries original surface face index + 1 for exact visibility reuse;
    // zero disables caching. For multi-mesh dabs (flag 128), pad1 is the
    // positive receiver-slot ID. Scene triangles carry the slot ID in ua[0].
    // With multi + wrap (129), both carry the connected-surface component ID;
    // unrelated parts must have different IDs, including disconnected islands
    // inside one renderer. Only validated matching boundaries share an ID.
    float det,shapeLod,pad0,pad1;
    // With flag 4096 + wrap, pad2 contains squared surface travel at A/B/C.
    float a[3],b[3],c[3],pad2[3];
};
struct CfmpSurfaceTriangle { float a[3],b[3],c[3],ua[2],ub[2],uc[2]; uint32_t selected; };
// Parallel to the original scene triangle order, before BVH sorting.
// Map 0 denotes an opaque face; positive values reference maps[map-1].
struct CfmpAlphaFace {float a[2],b[2],c[2];int32_t map;};
struct CfmpAlphaMap {int32_t offset,width,height,flags;float cutoff;};
struct CfmpLayerInfo { float opacity; uint32_t visible; float saturation; uint32_t reserved1; };
// Modes: 0 paint, 1 erase, 2 smear, 3 fill. Flags: 1 wrap, 2 image shape,
// 4 repeat, 128 multi-mesh, 256 plain flat canvas page. Multi + wrap requires
// CFMP_GetMultiMeshVersion() >= 5 and preserves unrelated-surface occlusion.
// 4096 enables the surface-distance footprint, requires
// CFMP_GetSurfaceWrapVersion() >= 1, and has no effect without wrap or on fill.
// 8192 selects chart-independent round distance coverage; 16384 selects a
// flexible image chart. Both require surface-wrap capability 2 and flag4097.
// Flexible pa/pb/pc hold radius-scaled raw disk coordinates; brushRight.xy is
// disk center, brushUp.xy is its complex rotation (cos,sin).
// The canvas hint uses the normal
// triangle packets so older libraries can paint them without the fast path.
// 524288 enables integrated coverage for round paint and erase on coarse texels.
// It requires stroke quality capability 13. The brush radius remains in world units.
// With mode 3, 0x10000000 erases coverage under the fill mask.
// Geometry coordinates are world units; pa/pb/pc are brush-local.
struct CfmpParams {
    uint32_t width,height,triangleCount,channels;
    float radius,flow,opacity,softness;
    uint32_t packedColor,mode,flags,jobCount;
    float hit[3],visibilityTolerance;
    float normal[3],depthLimit;
    float view[3],smearTolerance;
    float smearDelta[3],reserved;
    float brushRight[3],reserved2;
    float brushUp[3],reserved3;
};
// Screen-space dimensions in pixels. The two axes of CfmpParams form the drawing plane.
// CFMP_DrawShapeV2: filled 0 = outline, 1 = solid, 2 = single stamp. A stamp
// uses end for signed half extents and bend for source width/height divided
// by the longer side. Image shapes use shapeLod at a one-pixel pen radius.
struct CfmpDrawing {
 float end[2],bend[2];
 float kind,filled,penRadius,unitsPerPixel;
 float spacing,angle,projection,aspect;
};
// By Codex: source lookup in original face order; coordinates are donor texel centres.
struct CfmpCloneFace {float a[2],b[2],c[2];uint32_t document,repeat;};
struct CfmpCloneView {float rows[12][4];};
// Source coordinates are fractional texel-centre positions in the source
// document. Mask bit (dy*2+dx) accepts the corresponding bilinear tap.
struct CfmpSmearTap {
    uint32_t destination; float sourceX, sourceY, strength;
    uint32_t validTaps, repeat;
};
struct CfmpSmearGroup {
    int32_t destination, source, first, count, channels, lockTransparency;
};
struct CfmpLookupFace {
    float ua[2],ub[2],uc[2],scale[2],offset[2];
    int32_t source,owner,width,height,repeat,wordStart,wordCount,selected;
};
struct CfmpLookupWord { uint32_t index,mask; };
struct CfmpLookupChart { float a[2],b[2],c[2]; int32_t face; };
struct CfmpLookupBatch {
    CfmpParams brush;
    int32_t destination,first,count; float previousX,previousY;
    int32_t allowLocal; float chartReach,chartCellSize;
};
// Upload the original checked face order and sparse UV-island masks once per
// grouped stroke. IDs must match that same open group for all subsequent dabs.
// Each chart uses original scene-face indices and the existing unfolding order.
// A positive sequence queues the whole dab; -2 means retry, and -3 means its
// workload exceeds the bounded GPU path. Neither rejection changes paint.
CFMP_API int __cdecl CFMP_GetSmearLookupVersion();
CFMP_API int __cdecl CFMP_SetSmearLookup(int host,const int* ids,int contextCount,
    const CfmpLookupFace* faces,int faceCount,const CfmpLookupWord* words,int wordCount);
CFMP_API int __cdecl CFMP_GroupedSmearLookup(const int* ids,int contextCount,
    const CfmpLookupBatch* batches,int batchCount,const CfmpTriangle* triangles,int triangleCount,
    const CfmpLookupChart* chart,int chartCount);
struct CfmpStatus {
    int32_t ready,strokeOpen,pendingCount,completedSequence,failed,processedDabs,readbackSequence,changedTiles;
    double lastSubmitMs;
    uint64_t gpuBytes;
};
#pragma pack(pop)
// Contexts are independent; all D3D work runs only in the supplied render event.
CFMP_API int __cdecl CFMP_GetAbiVersion();
CFMP_API int __cdecl CFMP_GetLinearSkinBlendVersion();
CFMP_API int __cdecl CFMP_GetMultiMeshVersion();
CFMP_API int __cdecl CFMP_GetSurfaceWrapVersion();
// By Claude (2026-11-14b): version 1 accepts flag 32768 (anti-aliased round
// brush edge, about one texel wide) and flag 65536 (Raise/Recess keeps each
// texel's highest bump in a stroke). Older helpers ignore both flags.
// Version 2 (2026-11-14c) adds flag 131072: in a single-mesh scene, faces with
// uc.x < -1e29 are other meshes that only block (ua.x -1 body / 0 other,
// ua.y contact allowance as in multi-mesh); they are never a surface hit.
// Quality 19: Heal blend mode in dab flags bits 25..27 (0 Normal, then layer blend order).
// Clone view row 9.w bits 3 and above hold the pinned donor layer index plus one.
// For model strokes, row 10.y identifies the pinned donor document.
// Quality 18: Clone view row 9.w bit 2 freezes Heal source pixels at stroke start.
// A Clone dab with flags 0x1000000 uses smearDelta as its signed byte-space RGB tone correction.
// Quality 17: a lining impression (0x400000) uses smearDelta for shell outward,
// reserved for signed maximum gap, and reserved2/3 for the exterior face interval.
// 0x800000 shares UV coverage with the preceding ordinary dab in this context.
CFMP_API int __cdecl CFMP_GetStrokeQualityVersion();
// By Claude (2026-11-15a, version 3): same faces in the same order as the last
// geometry upload, new positions only. Refits the search tree, keeps alpha data.
CFMP_API int __cdecl CFMP_RefitGeometry(int id,const CfmpSurfaceTriangle* triangles,int count);
// By Claude (2026-11-15c, version 5): wrapped dabs (flag 1) are no longer blocked by
// other meshes, in single-mesh (flag 131072) and multi-mesh scenes. No API change.
// By Claude (2026-11-15b, version 4): refit plus new alpha faces/maps for the same
// faces; byteCount 0 keeps the coverage bytes already uploaded.
CFMP_API int __cdecl CFMP_RefitAlphaGeometry(int id,const CfmpSurfaceTriangle* triangles,int count,const CfmpAlphaFace* faces,const CfmpAlphaMap* maps,int mapCount,const uint8_t* coverage,int byteCount);
// Positive queued return = globally unique command sequence; -1 error, -2 full.
CFMP_API int __cdecl CFMP_Create(void* anchorTexture,int width,int height,int srgbSampling);
// Every layer tile is 32x32 pixels, 8 bytes/pixel: RGBA value then RGBA coverage.
// tileIndices has layerCount*ceil(width/32)*ceil(height/32) entries. -1 means
// empty, otherwise the index of an 8192-byte tile in tileBytes. Copies inputs.
CFMP_API int __cdecl CFMP_Reset(int id,const void* rgba,int byteCount,const CfmpLayerInfo* layers,int layerCount,int activeLayer,const int32_t* tileIndices,int indexCount,const void* tileBytes,int tileByteCount);
// By Claude (0.50.237): new settings for the layers of the last CFMP_Reset (same count), without their pixels.
CFMP_API int __cdecl CFMP_SetLayerInfo(int id,const CfmpLayerInfo* layers,int layerCount);
CFMP_API int __cdecl CFMP_SetGeometry(int id,const CfmpSurfaceTriangle* triangles,int count);
CFMP_API int __cdecl CFMP_SetAlphaGeometry(int id,const CfmpSurfaceTriangle* triangles,int count,const CfmpAlphaFace* faces,const CfmpAlphaMap* maps,int mapCount,const uint8_t* coverage,int byteCount);
// Upload mip 0 coverage bytes; native builds the same rounded box mip chain.
// Optional byte-per-pixel selection. Nonzero pixels can be edited; an empty buffer disables it.
CFMP_API int __cdecl CFMP_SetPixelSelection(int id,const void* mask,int byteCount);
// By Claude (2026-11-15d, stroke-quality version 6): Blur = dab mode 4 (reserved = blur
// amount 1..16, flow/opacity/softness as Smear; also allowed with multi-mesh flag 128).
// Flag 262144 limits Blur's neighbours to the texels set in the mask below.
CFMP_API int __cdecl CFMP_SetTexelMask(int id,const uint32_t* bits,int wordCount);
CFMP_API int __cdecl CFMP_SetShape(int id,const void* coverage,int width,int height);
CFMP_API int __cdecl CFMP_SetColorShape(int id,const void* rgba,int width,int height);
CFMP_API int __cdecl CFMP_SetSeamMap(int id,const uint32_t* pairs,int count);
CFMP_API int __cdecl CFMP_SetSeamMapWithLayerPriority(int id,const uint32_t* pairs,int count,int layerPriority);
// Optional resampled main texture for alpha-mask fallback preview. Empty clears.
CFMP_API int __cdecl CFMP_SetTransparencyBase(int id,const void* rgba,int byteCount);
// -1 hides/disables thumbnail work; 0 RGB, 1 R, 2 G, 3 B, 4 A, 5 checker transparency.
// Modes 9..12 select R/G/B/A at the full document dimensions for 3D inspection.
CFMP_API int __cdecl CFMP_SetInspectionMode(int id,int mode);
CFMP_API int __cdecl CFMP_SetGuideVisibility(int id,int enabled);
CFMP_API void* __cdecl CFMP_GetGuideVisibilityTexture(int id);
CFMP_API int __cdecl CFMP_BeginStroke(int id);
CFMP_API int __cdecl CFMP_BeginSkinStroke(int id);
CFMP_API int __cdecl CFMP_GetGroupedSmearVersion();
// One complete logical dab. Context IDs are unique and all have open strokes.
// Groups use indices in that array and contiguous ranges covering every tap.
// The caller supplies the first accepted mapping for each destination texel.
// D3D resolves all samples before applying any writes, including across contexts.
CFMP_API int __cdecl CFMP_GroupedSmearDab(const int* ids,int contextCount,
    const CfmpSmearGroup* groups,int groupCount,const CfmpSmearTap* taps,int tapCount);
CFMP_API int __cdecl CFMP_Dab(int id,const CfmpTriangle* triangles,int count,const CfmpParams* parameters);
CFMP_API int __cdecl CFMP_DrawShapeV2(int id,const CfmpTriangle* triangles,int count,const CfmpParams* parameters,const CfmpDrawing* drawing);
CFMP_API int __cdecl CFMP_RewindDrawing(int id,int stroke);
// Commit performs changed-tile readback, retaining the pre-stroke snapshot until
// a newer Begin or Reset, so cancelling a just-finished stroke is still exact.
CFMP_API int __cdecl CFMP_SetCloneSource(int id,const CfmpCloneView* view,const CfmpCloneFace* faces,int faceCount,const int* donors,int donorCount);
CFMP_API int __cdecl CFMP_CommitStroke(int id,int strokeId);
CFMP_API int __cdecl CFMP_CancelStroke(int id,int strokeId);
CFMP_API int __cdecl CFMP_GetCancellationResult(int id,int sequence);
CFMP_API int __cdecl CFMP_Release(int id);
// Called by the target owner. Returns 1 once, after this exact release finishes.
// Other callers can poll GetStatus without consuming the completion.
CFMP_API int __cdecl CFMP_AcknowledgeRelease(int id,int sequence);
CFMP_API void* __cdecl CFMP_GetRenderEventFunc();
CFMP_API void __cdecl CFMP_GetStatus(int id,CfmpStatus* status);
CFMP_API void* __cdecl CFMP_GetPreviewTexture(int id);
CFMP_API void* __cdecl CFMP_GetTransparencyTexture(int id);
CFMP_API void* __cdecl CFMP_GetInspectionTexture(int id);
CFMP_API void* __cdecl CFMP_GetModelInspectionTexture(int id);
// Once readbackSequence reaches Commit: returns tile count, copies sorted keys
// and count*8192 raw bytes. Zero-coverage tiles are returned too for erasure.
// A successful copy consumes and frees its native CPU readback storage.
CFMP_API int __cdecl CFMP_CopyChangedTiles(int id,int32_t* keys,int keyCapacity,void* bytes,int byteCapacity);
CFMP_API int __cdecl CFMP_GetError(int id,char* destination,int capacity);
// By Claude (2026-11-18a, stroke-quality version 10): GPU brush selection.
// The helper keeps a selection of ceil(width*height/32) words, one bit per texel,
// row-major. SetSelectionTarget uploads the starting area (wordCount 0 = empty).
// SelectDab: mode 5 adds, mode 6 removes the texels a hard round projected dab
// reaches (radius, depthLimit, visibilityTolerance, view as for painting; flags
// only 4 repeat, 128 multi-mesh, 131072 single-mesh blockers). No stroke needed,
// layers are unchanged. RequestSelection queues a copy (returns its sequence);
// GetSelectionSequence returns the newest finished copy's sequence (0 none), and
// CopySelection copies those words and returns that sequence.
// Version 1 adds strict texel-centre multimesh selection, including alpha cutouts.
CFMP_API int __cdecl CFMP_GetMultiSelectionVersion();
CFMP_API int __cdecl CFMP_SetSelectionTarget(int id,const uint32_t* words,int wordCount);
CFMP_API int __cdecl CFMP_SelectDab(int id,const CfmpTriangle* triangles,int count,const CfmpParams* parameters);
CFMP_API int __cdecl CFMP_RequestSelection(int id);
CFMP_API int __cdecl CFMP_GetSelectionSequence(int id);
CFMP_API int __cdecl CFMP_CopySelection(int id,uint32_t* words,int wordCount);
// By Claude (2026-11-18b, stroke-quality version 11): a picture of the brush selection,
// width x height RGBA8 (sRGB view when the context was created with sRGB), drawn
// after every change exactly like the plugin's 1-pixel SelectionLook: style 0 outline
// + tint, 1 two-tone, 2 tint, 3 grid; colors are 0xBBGGRR. Style -1 frees it.
CFMP_API int __cdecl CFMP_SetSelectionLook(int id,int style,uint32_t outline,uint32_t fill,int fillAlpha,int tintAlpha,int period,int gridLine);
CFMP_API void* __cdecl CFMP_GetSelectionTexture(int id);
// By Claude (2026-11-18c, version 12): with useTexelMask, pixels outside the texel mask
// (CFMP_SetTexelMask: the pixels the mesh covers) never make an outline, and one touching a
// selected pixel takes the inside look, so UV seams show no line.
CFMP_API int __cdecl CFMP_SetSelectionLookMasked(int id,int style,uint32_t outline,uint32_t fill,int fillAlpha,int tintAlpha,int period,int gridLine,int useTexelMask);

#include "brush_box_api.h"
