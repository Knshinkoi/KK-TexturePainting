using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private IntPtr skinGpuHandle;
        private Texture2D skinGpuFlat, skinGpuPadded;
        private byte[] skinGpuMask;
        private uint[] skinGpuSeams;
        private string skinGpuFailure;

        private void ReleaseSkinGpu()
        {
            if (skinGpuHandle != IntPtr.Zero) {
                TexturePaintGpuNative.FreeSkinPreview(skinGpuHandle);
                skinGpuHandle = IntPtr.Zero;
            }
            if (skinGpuFlat) UnityEngine.Object.Destroy(skinGpuFlat);
            if (skinGpuPadded) UnityEngine.Object.Destroy(skinGpuPadded);
            skinGpuFlat = skinGpuPadded = null;
            skinGpuMask = null; skinGpuSeams = null;
        }

        private static Texture2D SkinPreviewTarget(int w, int h)
        {
            var t = new Texture2D(w,h,TextureFormat.RGBA32,false,false) {
                hideFlags=HideFlags.HideAndDontSave, wrapMode=TextureWrapMode.Clamp, filterMode=FilterMode.Bilinear };
            t.Apply(false,true);
            return t;
        }

        private bool DrawSkinGpu(PlacementPreviewState state, byte[] mask)
        {
            if (skinGpuFailure != null || SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 ||
                !SystemInfo.supportsComputeShaders) return false;
            OverlayEdit edit;
            uint[] seams = exportPadding && overlayEdits.TryGetValue(OverlayTypeOf(document.Property),out edit) ? edit.SeamPairs : null;
            try {
                bool newSize = !skinGpuFlat || skinGpuFlat.width != state.Width || skinGpuFlat.height != state.Height;
                bool baseChanged = newSize || skinPlacementRevision != state.Revision;
                bool rebuild = baseChanged || skinGpuHandle == IntPtr.Zero || skinGpuMask != mask || skinGpuSeams != seams;
                if (skinGpuHandle != IntPtr.Zero && TexturePaintGpuNative.SkinFailed(skinGpuHandle)) throw new InvalidOperationException("GPU overlay dispatch failed.");
                if (!rebuild && hasSkinPlacementState && state.Matches(skinPlacementState) && placementRt && placementRt.IsCreated()) return true;
                if (rebuild) {
                    if (newSize) ReleaseSkinGpu();
                    if (skinGpuHandle != IntPtr.Zero) {
                        TexturePaintGpuNative.FreeSkinPreview(skinGpuHandle);
                        skinGpuHandle = IntPtr.Zero;
                    }
                    // Staging holds the immutable image, optional mask and seam table until
                    // the render thread uploads them. The placement keeps the composed base.
                    long canvasBytes = (long)state.Width * state.Height * 4;
                    long staging = placement.Pixels.LongLength * 4 + (mask == null ? 0L : mask.LongLength) +
                        (seams == null ? 0L : seams.LongLength * 4);
                    EnsureWorkspaceGrowth(staging + (baseChanged ? canvasBytes * 2 : skinPlacementBase == null ? 0L : skinPlacementBase.LongLength));
                    if (baseChanged) {
                        skinPlacementBase = document.RenderSkinPlacementBase();
                        skinPlacementRevision = state.Revision;
                    }
                    if (!skinGpuFlat) skinGpuFlat = SkinPreviewTarget(state.Width,state.Height);
                    if (seams != null && seams.Length != 0 && !skinGpuPadded)
                        skinGpuPadded = SkinPreviewTarget(state.Width,state.Height);
                    skinGpuHandle = TexturePaintGpuNative.CreateSkinPreview(placement,skinGpuFlat,skinGpuPadded,skinPlacementBase,mask,seams);
                    skinGpuMask=mask; skinGpuSeams=seams;
                }
                EnsurePlacementUploadTarget(state.Width,state.Height);
                TexturePaintGpuNative.DrawSkinPreview(skinGpuHandle,placement,state.Width,state.Height,mask!=null);
                var previous = RenderTexture.active;
                bool srgb = GL.sRGBWrite;
                try { GL.sRGBWrite=state.Linear; Graphics.Blit(skinGpuFlat,placementRt); }
                finally { GL.sRGBWrite=srgb; RenderTexture.active=previous; }
                skinPlacementState=state; hasSkinPlacementState=true;
                placementOverlayDirty=true; nextReferenceRefresh=0; lastInspect=-1;
                return true;
            }
            catch (Exception ex) {
                ReleaseSkinGpu();
                hasSkinPlacementState=false;
                skinGpuFailure=ex.Message;
                Debug.LogWarning("Texture Painting: using CPU overlay placement. "+ex.Message);
                return false;
            }
        }
    }

    internal static partial class TexturePaintGpuNative
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct SkinTransform {
            internal float X,Y,InvX,InvY,Cos,Sin;
            internal int Tile,Masked,Left,Bottom,Right,Top;
        }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr NewSkinCall(IntPtr target,IntPtr padded,int w,int h,IntPtr image,int iw,int ih,IntPtr background,IntPtr mask,IntPtr pairs,int count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int DrawSkinCall(IntPtr handle,ref SkinTransform transform);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void FreeSkinCall(IntPtr handle);
        private static NewSkinCall newSkin;
        private static DrawSkinCall drawSkin;
        private static FreeSkinCall freeSkin;
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int SkinStatusCall(IntPtr handle);
        private static SkinStatusCall skinStatus;
        internal static bool SkinFailed(IntPtr handle){return skinStatus(handle)<0;}
        private static IntPtr skinEvent;

        internal static IntPtr CreateSkinPreview(ImagePlacement p,Texture2D target,Texture2D padded,byte[] background,byte[] mask,uint[] seams)
        {
            Load();
            if(skinEvent==IntPtr.Zero) {
                newSkin=Bind<NewSkinCall>("CFMP_NewOverlayPlacement");
                drawSkin=Bind<DrawSkinCall>("CFMP_QueueOverlayPlacement");
                skinStatus=Bind<SkinStatusCall>("CFMP_OverlayStatus");
                freeSkin=Bind<FreeSkinCall>("CFMP_FreeOverlayPlacement");
                skinEvent=Bind<EventCall>("CFMP_OverlayRenderEvent")();
            }
            int size=checked(target.width*target.height);
            if(p.Pixels.Length!=checked(p.Width*p.Height) || (background!=null && background.Length!=size*4) ||
                (mask!=null && mask.Length!=size) || (seams!=null && seams.Length%2!=0))
                throw new InvalidOperationException("Overlay placement dimensions changed.");
            using(var imagePin=new Pin(p.Pixels))
            using(var basePin=new Pin(background))
            using(var maskPin=new Pin(mask))
            using(var seamPin=new Pin(seams)) {
                IntPtr handle=newSkin(target.GetNativeTexturePtr(),padded?padded.GetNativeTexturePtr():IntPtr.Zero,
                    target.width,target.height,imagePin.Pointer,p.Width,p.Height,basePin.Pointer,maskPin.Pointer,seamPin.Pointer,seams==null?0:seams.Length/2);
                if(handle==IntPtr.Zero)throw new InvalidOperationException("GPU overlay: "+Marshal.PtrToStringAnsi(Bind<EventCall>("CFMP_OverlayCreateError")()));
                return handle;
            }
        }

        internal static void DrawSkinPreview(IntPtr handle,ImagePlacement p,int w,int h,bool masked)
        {
            float angle=p.Angle*Mathf.Deg2Rad;
            var t=new SkinTransform {
                X=p.Center.x,Y=p.Center.y,InvX=(p.FlipX?-1f:1f)/Mathf.Max(1e-6f,p.ScaleX),
                InvY=(p.FlipY?-1f:1f)/Mathf.Max(1e-6f,p.ScaleY),Cos=Mathf.Cos(angle),Sin=Mathf.Sin(angle),
                Tile=p.Tile?1:0,Masked=masked?1:0
            };
            p.DestinationBounds(w,h,out t.Left,out t.Bottom,out t.Right,out t.Top);
            int ticket=drawSkin(handle,ref t);
            if(ticket<=0)throw new InvalidOperationException("GPU overlay submission failed.");
            GL.IssuePluginEvent(skinEvent,ticket);
        }

        internal static void FreeSkinPreview(IntPtr handle){freeSkin(handle);}
    }
}
