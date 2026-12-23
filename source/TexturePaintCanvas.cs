using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool canvasStroke,canvasSelection,canvasBox,canvasRemove,canvasInside,canvasPixelBrush;
        private bool canvasCursorAdd;
        private Vector2 canvasStart,canvasLast,canvasPointer;
        private TexturePaintSurface canvasPage,canvasMesh,canvasFootprint,canvasCompanion;
        private float canvasPageAspect;
        private readonly TextureBrushSpacing canvasSpacing=new TextureBrushSpacing();
        private readonly List<float> canvasFractions=new List<float>();


        // UV layout, not the current pose, determines where a 2D stroke lands.
        // Keep the last layout across strokes; rebuilding the island BVH for
        // every press is especially noticeable on linked body overlay textures.
        private sealed class CanvasLayoutCache
        {
            private Vector2[] mainUv,destUv;
            private int[] mainIndex,destIndex;
            private Vector2 mainScale,mainOffset,destScale,destOffset;
            private bool mainRepeat,destRepeat;
            private float ratio;
            private TexturePaintSurface islands;
            internal long Bytes
            {get{return islands==null?0:islands.Positions.LongLength*12+islands.UV.LongLength*8+islands.Triangles.LongLength*4+islands.SourceFaces.LongLength*4;}}
            internal TexturePaintSurface Get(TexturePaintSurface main,TexturePaintSurface dest,float aspect)
            {
                if(mainUv!=main.UV || mainIndex!=main.Triangles || destUv!=dest.UV || destIndex!=dest.Triangles ||
                    !main.Scale.Equals(mainScale)||!main.Offset.Equals(mainOffset)||!dest.Scale.Equals(destScale)||!dest.Offset.Equals(destOffset)||
                    mainRepeat!=main.Repeat||destRepeat!=dest.Repeat||ratio!=aspect)
                {
                    var next=TexturePaintSurface.CanvasIslands(main,dest,aspect);
                    mainUv=main.UV;mainIndex=main.Triangles;destUv=dest.UV;destIndex=dest.Triangles;
                    mainScale=main.Scale;mainOffset=main.Offset;mainRepeat=main.Repeat;
                    destScale=dest.Scale;destOffset=dest.Offset;destRepeat=dest.Repeat;ratio=aspect;
                    islands=next;
                }
                if(islands!=null){islands.Restrict=false;islands.SelectedFaces.Clear();}
                return islands;
            }
        }
        private CanvasLayoutCache primaryCanvasLayout=new CanvasLayoutCache(), linkedCanvasLayout=new CanvasLayoutCache();
        private readonly List<Vector2> canvasSeamUvs = new List<Vector2>();
        private readonly List<int> canvasSeamIndices = new List<int>();

        // A plain image stroke uses CanvasPage even if the garment changes pose.
        // The exceptions below map between garment faces and the image. Let
        // them capture exactly the same fresh pose as a stroke on the model.
        private bool NeedsCanvasSurfaceCapture(bool selecting)
        {
            if (selecting || restrict || surface == null || surface.Restrict ||
                mode == ClothingMaskMode)
                return true;

            Material material = SourceMaterial();
            if (!material) return true;
            if (!PaintAcrossCheckedMeshes && paintOvertex1 && mode == 0 && !mainTransparency &&
                material.HasProperty("_overtex1") && material.GetTexture("_overtex1"))
                return true;

            // GPU edge padding still uses the garment's UVs. Detect edits by
            // other tools (even on the same Mesh instance) without baking skin.
            if (canvasPaintLimit == CanvasPaintLimit.Everywhere && (!preferGpu || !exportPadding)) return false;
            if (UsesHairGlossShaderMapping(material, document.Property)) return true;
            Mesh mesh = ClothingUvController.MeshForRenderer(target);
            int submesh = PaintingMeshIdentity.SubmeshForMaterial(mesh, slot);
            if (submesh < 0 || !mesh.isReadable ||
                mesh.GetTopology(submesh) != MeshTopology.Triangles || surface.UvChannel != uvChannel)
                return true;
            Vector2 scale, offset;
            Texture texture;
            PaintTextureMapping(material, document.Property, out scale, out offset, out texture);
            bool repeat = !texture || texture.wrapMode == TextureWrapMode.Repeat;
            if (!surface.Scale.Equals(scale) || !surface.Offset.Equals(offset) || surface.Repeat != repeat)
                return true;
            mesh.GetUVs(uvChannel, canvasSeamUvs);
            if (canvasSeamUvs.Count != surface.UV.Length) return true;
            for (int i = 0; i < canvasSeamUvs.Count; i++)
            {
                Vector2 current = canvasSeamUvs[i], captured = surface.UV[i];
                if (current.x != captured.x || current.y != captured.y) return true;
            }
            mesh.GetTriangles(canvasSeamIndices, submesh);
            if (canvasSeamIndices.Count != surface.Triangles.Length) return true;
            for (int i = 0; i < canvasSeamIndices.Count; i++)
                if (canvasSeamIndices[i] != surface.Triangles[i]) return true;
            return false;
        }

        private void HandleCanvasInput(Rect viewport,Rect image,Event e,int control)
        {
            if (drawing != null)
            {
                if (drawing.Canvas) ContinueDrawing(e);
                return;
            }
            if(canvasStroke)
            {
                ContinueCanvasStroke(viewport,image,e);
                return;
            }
            if(tool==PathTool){HandleCanvasPathInput(viewport,image,e,control);return;} // By Claude (0.50.238): the Path tool in the 2D view
            if(!GUI.enabled || !active || !enabled || !CanEditTarget || TargetHidden || makerFraming || picker.IsOpen || !textureGeometryReady ||
                e.type!=EventType.MouseDown || e.button!=0 || e.alt || GUIUtility.hotControl!=0 ||
                !viewport.Contains(e.mousePosition)||!image.Contains(e.mousePosition)||tool==3||tool==PathTool||tool==NormalsTool||PickingSelectionColor)return; // By Claude (0.43.62; 0.50.238: the Path tool is handled above); 0.50.49 (audit #8): so does Normals (X), whose Ctrl+Z only undoes normals
            if(BakeDecisionPending){Message(FinishBakeFirst);e.Use();return;}
            if(Busy||gesture||finishStroke)return;
            GUIUtility.keyboardControl=0;
            if(MaskToolBlocked()){e.Use();return;} // By Claude (0.50.109)
            if(UsingBrushBox){Attempt(delegate { BeginBrushBox(e,control,null,true); });e.Use();return;}
            // By Claude (0.50.77): Clone in 2D view: Ctrl+click sets the source; a stroke needs one on this texture.
            if(tool==CloneTool)
            {
                Vector2 uv=InspectionUv(e.mousePosition,image);
                if(WantsCloneSource(e.control)){Attempt(delegate{SetCloneSourceOnCanvas(uv);});e.Use();return;}
                if(!BeginCloneCanvasStroke(uv)){e.Use();return;}
            }
            Attempt(delegate {
                bool selecting=tool==2;
                if (NeedsCanvasSurfaceCapture(selecting)) CaptureSurface();
                if(!selecting && (document.Active.Locked || !document.Active.Visible))throw new InvalidOperationException("Choose an unlocked, visible painting layer.");
                if(!selecting && document.HasColorRestriction && document.ColorSelectionCount==0)throw new InvalidOperationException("Choose a color or clear the empty color selection before painting.");
                SyncFaceRestriction();
                // By Claude (0.43.18): Brush selection paints pixels directly; it needs no face layout.
                bool pixelBrush=selecting && selectionMethod==0;
                float aspect=(float)document.Width/document.Height;
                if(canvasPage==null||canvasPageAspect!=aspect){canvasPage=TexturePaintSurface.CanvasPage(aspect);canvasPageAspect=aspect;}
                bool linked=!selecting && canvasPaintLimit!=CanvasPaintLimit.Outside && !PaintAcrossCheckedMeshes && PrepareCompanion() && tool!=CloneTool;
                bool faces=(selecting && !pixelBrush) || surface.Restrict;
                if(faces && surface.MissingHairGlossUvs)throw new InvalidOperationException(MissingHairGlossUvsMessage);
                canvasFootprint=faces ? primaryCanvasLayout.Get(surface,surface,aspect):null;
                if(faces&&canvasFootprint==null)throw new InvalidOperationException("This material has no selectable UV face area.");
                if(pixelBrush && !BeginBrushSelection(e.shift))return;
                canvasMesh=surface.Restrict?canvasFootprint:canvasPage;
                canvasCompanion=linked?linkedCanvasLayout.Get(surface,companionSurface,aspect):null;
                if(surface.Restrict)
                {
                    canvasMesh.Restrict=true;canvasMesh.SelectedFaces.UnionWith(surface.SelectedFaces);
                    if(canvasCompanion!=null){canvasCompanion.Restrict=true;canvasCompanion.SelectedFaces.UnionWith(surface.SelectedFaces);}
                }
                canvasBox=selecting && SelectingFacesOrIslands;canvasRemove=e.shift;canvasCursorAdd=e.control;canvasSelection=selecting;canvasPixelBrush=pixelBrush;
                canvasStart=canvasLast=canvasPointer=canvasLastInput=e.mousePosition;canvasInside=true;canvasSpacing.Reset();
                if (DrawingMode)
                {
                    BeginDrawing(e, control, null, new TexturePaintSurface.Hit { Point = CanvasPoint(canvasStart, image), Normal = Vector3.forward }, image);
                    return;
                }
                if(!selecting) BeginCanvasPaintStroke();
                canvasStroke=gesture=true;finishStroke=false;paintHotControl=control;GUIUtility.hotControl=control;
                if(pixelBrush)StampCanvasSelection(image,canvasStart,canvasStart);
                else if(selecting)
                {
                    BeginSelectionRecord(); // By Claude (0.43.34)
                    if(!SelectingUvIslands && !e.control && !e.shift)surface.SelectedFaces.Clear();
                    if(!canvasBox)SelectCanvas(image,canvasStart,false);
                }
                else if(Spraying)SprayBegin(canvasStart); // By Claude (0.43.96)
                else if(!StraightStroke)QueueCanvasLine(image,canvasStart,canvasStart,true);
            });
            e.Use();
        }

        private Vector2 canvasLastInput;

        // The press owns this stroke until release. The window disables the other
        // controls while it paints; Layout can supply a different rect/ID and
        // a scroll view can consume drag events. Repaint samples the pointer
        // in the same scroll group as MouseDown. Mixing screen pixels into
        // this path offsets the brush when the window is scaled.
        private void ContinueCanvasStroke(Rect viewport,Rect image,Event e)
        {
            if(brushBoxPress!=null)
            {
                Rect bounds=Rect.MinMaxRect(Mathf.Max(viewport.xMin,image.xMin),Mathf.Max(viewport.yMin,image.yMin),
                    Mathf.Min(viewport.xMax,image.xMax),Mathf.Min(viewport.yMax,image.yMax));
                ContinueBrushBox(e,bounds,image,true);
                return;
            }
            if(!enabled || !CanEditTarget || !active || AltKey.Held)
            {
                EndCanvasStroke();
                return;
            }
            bool repaint=e.type==EventType.Repaint;
            bool drag=e.rawType==EventType.MouseDrag && e.button==0;
            bool release=e.rawType==EventType.MouseUp && e.button==0;
            if(!repaint && !drag && !release)return;
            Vector2 point=e.mousePosition;
            if(repaint)
            {
                release=!Input.GetMouseButton(0);
            }
            // By Claude (0.43.96): Spray paints on every repaint while held, even standing still.
            if(Spraying && !canvasSelection)
            {
                canvasPointer=point;
                if(repaint && !release && viewport.Contains(point))Attempt(delegate { SprayCanvas(viewport,image,point); });
                if(release)EndCanvasStroke();
                if(!repaint && e.type!=EventType.Used)e.Use();
                return;
            }
            if(release || (point-canvasLastInput).sqrMagnitude>.0001f)
            {
                canvasLastInput=point;
                Attempt(delegate { AdvanceCanvasStroke(viewport,image,point,release); });
            }
            if(release)EndCanvasStroke();
            if(!repaint && e.type!=EventType.Used)e.Use();
        }

        private void AdvanceCanvasStroke(Rect viewport,Rect image,Vector2 point,bool release)
        {
            bool inside=viewport.Contains(point) && image.Contains(point);
            canvasPointer=point;
            Rect visible=Rect.MinMaxRect(Mathf.Max(viewport.xMin,image.xMin),Mathf.Max(viewport.yMin,image.yMin),
                Mathf.Min(viewport.xMax,image.xMax),Mathf.Min(viewport.yMax,image.yMax));
            Vector2 start,endPoint;
            if(canvasSelection && canvasPixelBrush)
            {
                if(inside){StampCanvasSelection(image,canvasInside?canvasLast:point,point);canvasLast=point;}
            }
            else if(canvasSelection)
            {
                if(canvasBox && release || !canvasBox && inside)
                    SelectCanvas(image,new Vector2(Mathf.Clamp(point.x,visible.xMin,visible.xMax),Mathf.Clamp(point.y,visible.yMin,visible.yMax)),release);
            }
            else if(StraightStroke)
            {
                if(release && TexturePaintUvGuideMath.ClipLine(canvasStart,point,visible,out start,out endPoint))
                    QueueCanvasLine(image,start,endPoint,true);
            }
            else if(inside)
            {
                if(canvasInside)
                {
                    Vector2 next=release?point:FollowStroke(point);
                    if(Vector2.Distance(canvasLast,next)>.01f)
                    {
                        QueueCanvasLine(image,canvasLast,next,false);
                        canvasLast=next;
                    }
                }
                else {canvasLast=point;canvasSpacing.Reset();QueueCanvasLine(image,point,point,true);}
            }
            else if(canvasInside && TexturePaintUvGuideMath.ClipLine(canvasLast,point,visible,out start,out endPoint))
                QueueCanvasLine(image,start,endPoint,false);
            canvasInside=inside;
        }

        private void EndCanvasStroke()
        {
            if(!canvasStroke)return;
            gesture=false;finishStroke=!canvasSelection;ReleasePaintControl();
        }
        private static Vector3 CanvasPoint(Vector2 pixel,Rect image)
        {
            Vector2 uv = CanvasPreviewGeometry.ToUv(pixel, image);
            return new Vector3(uv.x * (image.width / image.height), uv.y, 0);
        }

        private void SelectCanvas(Rect image,Vector2 mouse,bool end)
        {
            if(canvasBox&&!end || canvasFootprint==null)return;
            Vector2 a=CanvasPoint(canvasStart,image),b=CanvasPoint(mouse,image);
            Rect box=Rect.MinMaxRect(Mathf.Min(a.x,b.x),Mathf.Min(a.y,b.y),Mathf.Max(a.x,b.x),Mathf.Max(a.y,b.y));
            bool isBox=canvasBox && (mouse-canvasStart).magnitude>=3 && box.width>0 && box.height>0;
            if (!SelectingUvIslands)
            {
                canvasFootprint.SelectCanvasFaces(box,b,canvasBox?0:radius/image.height,isBox,canvasRemove,surface.SelectedFaces);
                return;
            }
            var pickedFaces = new HashSet<int>();
            canvasFootprint.SelectCanvasFaces(box,b,0,isBox,false,pickedFaces);
            var hits = new List<long>(pickedFaces.Count);
            foreach (int face in pickedFaces) hits.Add(face);
            ApplyFaceSelectionHits(new List<TexturePaintSurface> { surface }, hits, !canvasCursorAdd && !canvasRemove, canvasRemove);
        }

        private void QueueCanvasLine(Rect image,Vector2 from,Vector2 to,bool initial)
        {
            canvasPointer=to;
            NoteCloneCanvasPointer(InspectionUv(to,image)); // By Claude (0.50.77)
            if(initial)PenStrokeStart(from);
            float penFrom,penTo;PenSegment(initial,out penFrom,out penTo);
            float spacedRadius=radius*PenSpacingScale(penFrom,penTo);
            float length=Vector2.Distance(from,to);
            bool custom=brushShape!=null;
            int count=length>0?Mathf.Clamp(Mathf.CeilToInt(length/Mathf.Max(1,spacedRadius*brushSpacing)),1,4096):0;
            // Only position 0 is guaranteed for a click. Straight lines place
            // their first impression on release; dragging images uses spacing.
            if(custom && length>0)
            {canvasSpacing.Positions(length,spacedRadius*2*imageSpacing,canvasFractions);count=canvasFractions.Count;}
            if(count==0&&!initial)return;
            var samples=new List<PaintSample>();
            Vector3 prior=CanvasPoint(from,image);float size=radius/image.height;
            float radians=brushRotation*Mathf.Deg2Rad;
            Vector3 right=new Vector3(Mathf.Cos(radians),Mathf.Sin(radians),0);
            Vector3 up=new Vector3(-right.y,right.x,0);
            for(int i=initial?0:1;i<=count;i++)
            {
                float t=i==0?0:custom?canvasFractions[i-1]:i/(float)count;
                Vector3 p=CanvasPoint(Vector2.Lerp(from,to,t),image);
                float pen=Mathf.Lerp(penFrom,penTo,t);
                var sample=new PaintSample{Hit=new TexturePaintSurface.Hit{Point=p,Normal=Vector3.forward},Radius=size*PenPressure.SizeScale(pen),
                    View=new Vector3(0,0,5),Right=right,Up=up,Delta=p-prior};
                ApplyPen(ref sample,pen);
                // By Claude (0.41.15): canvas units are texture heights, so one pixel is 1/height.
                if(document!=null&&document.Height>0)ApplyThinBrush(ref sample,1f/document.Height);
                samples.Add(sample);
                AppendImageMirrors(samples,sample);
                prior=p;
            }
            jobs.Enqueue(CloneJob(CanvasDabs(samples,canvasMesh,canvasCompanion,paintColor,ChannelBits,tool==4||tool==5?1:flow,opacity,
                brushShape==null&&Mathf.Abs(brushAspect-1f)>.001f?0:softness,StrokeErases,tool==4,StrokeShape(),UsesOriginalBrushColors,tool==5?BlurRadius:0).GetEnumerator()));
        }

        private IEnumerable<int> CanvasDabs(List<PaintSample> samples,TexturePaintSurface main,TexturePaintSurface linked,
            Color color,int bits,float strokeFlow,float strokeOpacity,float strokeSoftness,bool erase,bool smear,TextureBrushShape shape,bool original,int blur=0)
        {
            // By Claude (0.43.56/0.43.59): Blur on the GPU with helper 2026-11-15d. 0.43.55 put this
            // comment in the middle of the line and cut off the wait below, so 2D-view strokes
            // painted nothing (CPU) or failed (GPU).
            if((blur==0||TexturePaintGpuNative.SupportsGpuBlur)&&TexturePaintGpuNative.PaintsShape(shape)&&TryPrepareGpu(linked!=null,main,linked))foreach(int wait in WaitGpuReady())yield return wait;
            foreach(PaintSample s in samples)
            {
                foreach(int work in CanvasDab(gpuMain,main,document,s,color,bits,strokeFlow,strokeOpacity,strokeSoftness,erase,smear,shape,original,blur))yield return work;
                if(linked!=null)foreach(int work in CanvasDab(gpuLinked,linked,document.Companion,s,color,7,strokeFlow,strokeOpacity,strokeSoftness,erase,smear,shape,original,blur))yield return work;
            }
        }

        private IEnumerable<int> CanvasDab(GpuPaintTarget item,TexturePaintSurface mesh,TexturePaintDocument targetDoc,PaintSample s,
            Color color,int bits,float f,float opacityValue,float soft,bool erase,bool smear,TextureBrushShape shape,bool original,int blur=0)
        {
            if(gpuStroke) return SubmitGpuSample(item,mesh,s,color,bits,f,opacityValue,soft,erase,smear,shape,false,0,original,blur);
            return mesh.Stamp(targetDoc,s.Hit,s.View,s.Radius,color,bits,DabFlow(s,f),DabOpacity(s,opacityValue),DabSoftness(s,soft),erase,shape,s.Right,s.Up,s.Delta,smear,false,0,original,null,null,null,blur);
        }

        private void DrawCanvasOverlay(Rect viewport,Rect image,Event e)
        {
            if(e.type!=EventType.Repaint||!enabled||makerFraming||MirrorPositioning||!CanEditTarget||BakeDecisionPending)return;
            if (drawing != null)
            {
                if (drawing.Canvas) DrawCurveHandle();
                return;
            }
            Vector2 pointer = e.mousePosition;
            if (tool == PathTool) DrawFlatPathOverlay(viewport, image, pointer); // By Claude (0.50.238)
            if (!viewport.Contains(pointer) && !canvasStroke) return;
            Rect visible = Rect.MinMaxRect(Mathf.Max(viewport.xMin,image.xMin),Mathf.Max(viewport.yMin,image.yMin),
                Mathf.Min(viewport.xMax,image.xMax),Mathf.Min(viewport.yMax,image.yMax));
            if (visible.width <= 0 || visible.height <= 0) return;
            bool brushBox = brushBoxPress != null && brushBoxPress.OnCanvas;
            if (brushBox || (canvasStroke && canvasSelection && canvasBox))
            {
                Vector2 a = ClampBrushBoxPoint(visible,brushBox?brushBoxPress.Start:canvasStart);
                Vector2 b = ClampBrushBoxPoint(visible,brushBox?brushBoxPress.End:canvasPointer);
                GUI.BeginGroup(visible);
                try { OutlineCanvasRect(a-visible.position,b-visible.position,selectedEdgeColor); }
                finally { GUI.EndGroup(); }
            }
            // By Claude (0.50.49, audit #8): no brush ring in 2D for the Path and Normals tools, which don't paint here.
            bool ring = visible.Contains(pointer) && tool!=3 && tool!=PathTool && tool!=NormalsTool && !PickingSelectionColor && !(tool==2 && SelectingFacesOrIslands) && !UsingBrushBox;
            if (ring && tool!=2 && brushShapePreview) DrawCanvasStampGhost(visible,pointer);
            DrawCanvasOutline(visible,pointer,ring,canvasStroke && !canvasSelection && StraightStroke && !Spraying);
        }

        private void DrawCanvasStampGhost(Rect visible, Vector2 pointer)
        {
            float x=radius*Mathf.Min(1,brushAspect), y=radius*Mathf.Min(1,1/brushAspect);
            Vector2 p = pointer - visible.position;
            GUI.BeginGroup(visible);
            Matrix4x4 old=GUI.matrix;Color oldColor=GUI.color;
            Color color=tool==1?new Color(1,.6f,.4f):paintColor;
            try
            {
                PreviewGuiGeometry.Rotate(-brushRotation,p);
                bool original=UsesOriginalBrushColors && brushColorPreview;
                GUI.color=original?new Color(1,1,1,.65f):new Color(color.r,color.g,color.b,.65f);
                GUI.DrawTexture(new Rect(p.x-x,p.y-y,2*x,2*y),original?brushColorPreview:brushShapePreview);
            }
            finally{GUI.matrix=old;GUI.color=oldColor;GUI.EndGroup();}
        }
        private static void OutlineCanvasRect(Vector2 a,Vector2 b,Color color)
        {
            // By Claude (0.43.33): draw the four edges as plain axis-aligned
            // rectangles instead of rotated RawLine strips. RawLine lays down a
            // 1px strip whose un-rotated length equals the edge, then rotates it;
            // on a large box that strip overran the GUI group and was clipped
            // before the rotation, so long edges tore ("box breaks when too big").
            // A box is always axis-aligned, so these rects need no rotation and
            // clip cleanly at any size. Fixes the 2D face-selection box and the
            // UV boxes, which all share this helper.
            float x0=Mathf.Min(a.x,b.x),x1=Mathf.Max(a.x,b.x),y0=Mathf.Min(a.y,b.y),y1=Mathf.Max(a.y,b.y);
            EdgeRect(x0,y0,x1-x0,1,color);      // top
            EdgeRect(x0,y1-1,x1-x0,1,color);    // bottom
            EdgeRect(x0,y0,1,y1-y0,color);      // left
            EdgeRect(x1-1,y0,1,y1-y0,color);    // right
        }
        private static void EdgeRect(float x,float y,float w,float h,Color color)
        {
            Color prev=GUI.color; GUI.color=new Color(color.r,color.g,color.b,1);
            try { GUI.DrawTexture(new Rect(x,y,Mathf.Max(1,w),Mathf.Max(1,h)),Texture2D.whiteTexture); }
            finally { GUI.color=prev; }
        }
    }
}
