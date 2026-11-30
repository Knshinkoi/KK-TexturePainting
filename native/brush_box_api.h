#pragma once
// Included by paint_api.h; shares the bridge's C calling convention.
#pragma pack(push,4)
struct CfmpBoxSpan { int receiver,x,y,count; float startX,sampleY; };
struct CfmpBoxReceiver {
    float s[4],sb[4],sc[4],eyeA[3],eb[3],ec[3],uv[2],ub[2],uc[2],alpha[2],alphaB[2],alphaC[2];
    int map,tree,face,width,height,repeatUV,wordOffset;
};
struct CfmpBoxDepth {
    float origin[2],gradB[2],gradC[2],alphaA[2],alphaB[2],alphaC[2],za,zb,zc,minDepth,contact;
    int tree,face,map;
};
struct CfmpBoxView { float left,top; int columns,rows,uiX,uiY,uiWidth,uiHeight,ortho; };
struct CfmpBoxPaintView { CfmpBoxView view; float x0,y0,x1,y1,softness; };
#pragma pack(pop)
CFMP_API int __cdecl CFMP_GetBrushBoxVersion();
// Return a positive ticket or a negative error. Inputs are copied before return.
CFMP_API int __cdecl CFMP_BrushBoxModel(void* anchor,const CfmpBoxView* view,int wordCount,
    const CfmpBoxSpan* spans,int spanCount,const CfmpBoxReceiver* receivers,int receiverCount,const CfmpBoxDepth* depth,int depthCount,
    const int* starts,int startCount,const int* indices,int indexCount,const CfmpAlphaMap* maps,int mapCount,
    const uint8_t* alpha,int alphaBytes,const uint8_t* ui,int uiBytes);
CFMP_API int __cdecl CFMP_BrushBoxPaint(void* anchor,const CfmpBoxPaintView* view,int wordCount,
    const CfmpBoxSpan* spans,int spanCount,const CfmpBoxReceiver* receivers,int receiverCount,const CfmpBoxDepth* depth,int depthCount,
    const int* starts,int startCount,const int* indices,int indexCount,const CfmpAlphaMap* maps,int mapCount,
    const uint8_t* alpha,int alphaBytes,const uint8_t* ui,int uiBytes);
CFMP_API int __cdecl CFMP_BrushBoxCanvas(void* anchor,int width,int height,const int* inclusiveRects,int count);
// Submit via CFMP_GetRenderEventFunc. Result is 1 complete, 0 pending, -1 failed.
// Canvas requires width*height result bytes; model requires wordCount*32, feathered paint requires wordCount*4.
CFMP_API int __cdecl CFMP_BrushBoxRead(int ticket,uint8_t* result,int bytes);
CFMP_API void __cdecl CFMP_BrushBoxRelease(int ticket);
