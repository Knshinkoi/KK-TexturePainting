using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool wrapSurface = false;
        private bool alternativeStampWrapping = false;
        private const float DefaultWrapBendDegrees = 135f;
        private float wrapBendDegrees = DefaultWrapBendDegrees;
        private bool limitWrapBending = false;
        private float EffectiveWrapMaximumBend { get { return limitWrapBending ? wrapBendDegrees * Mathf.Deg2Rad : float.PositiveInfinity; } }
        // By Grok (0.41.20): user control for the sharpest corner the wrap may cross.
        // By Claude (0.50.287): 180, was 170 (user request): no fold stops the brush unless the user lowers it.
        private const float DefaultWrapCornerDegrees = 180f;
        private float wrapCornerDegrees = DefaultWrapCornerDegrees;
        // By Grok (0.41.21): how far apart seam points may be and still count as joined.
        private const float DefaultSeamJoinMillimetres = .02f;
        private float seamJoinMillimetres = DefaultSeamJoinMillimetres;
        private readonly WrapPreviewState directWrapPreview=new WrapPreviewState(),mirrorWrapPreview=new WrapPreviewState();
        private readonly WrapPreviewState multiWrapPreview=new WrapPreviewState();
        private readonly WrapPreviewState multiMirrorWrapPreview=new WrapPreviewState();
        private struct WrapLine {internal Vector3 A,B;}
        private struct WrapContour {internal Vector2 A,B;}
        private sealed class WrapPreviewState
        {
            internal TexturePaintSurface Surface;internal TextureBrushShape Shape;
            internal TexturePaintSurface Owner;
            internal int Revision,Face=-1,UpdatedAt;internal Vector3 Point,Right,Up;
            internal float Radius, CursorRadius, Rotation, Aspect, BendLimit, CornerLimit, SeamJoin;internal readonly List<WrapLine> Lines=new List<WrapLine>();
            internal TexturePaintWrapMode Mode, ResolvedMode;internal bool HasResolvedMode,Restricted,Flipped,BendLimited;internal readonly HashSet<int> Selection=new HashSet<int>();
        }
        private void DrawWrapOptions(UiTheme theme)
        {
            if(!toolChips) // By Claude (0.43.84): a chip in the Paint tools card
            wrapSurface=GUILayout.Toggle(wrapSurface,new GUIContent("Wrap around surface","Follow connected grooves and curves with round or image brushes. Brush reach uses approximate distance along the surface. Artwork stays joined across shared edges; round brushes follow the reachable surface without needing to flatten it. Alternative image stamp wrapping helps individual designs follow creases. Allow extra brush stretching gives the usual wrap more freedom to reshape an image. The choice is kept for each stroke; release and start again to adapt to a different surface. A surface that cannot keep one continuous image may skip an impression. The outline is an approximate guide. Checked meshes share a mark where whole boundary edges match; gaps, ambiguous joins and differently divided edges stay separate. Wrapped paint also reaches parts covered by an arm, hair or other meshes; start the stroke on a visible part of the surface. Starts off each game session."));
            if (wrapSurface)
            {
                if (!DrawingMode) DrawStampFitOption();
                if (!DrawingMode) allowExtraBrushStretching=GUILayout.Toggle(allowExtraBrushStretching,new GUIContent("Allow extra brush stretching","Allow image, text, color-image and stretched brushes to reshape on difficult curves to leave fewer gaps. Their design and outside outline may stretch noticeably. Leave off for the familiar, gentler layout; some gaps can remain. Ordinary round brushes keep their improved coverage either way. Applies to 3D wrapping on one mesh or across checked meshes; 2D painting is unchanged. The choice is kept until the stroke finishes. A small stretching mark beside the cursor means the displayed outline or current stroke is using extra stretching. After changing the brush, settings or surface, the mark waits for the outline to update. With the coverage display off, it appears only during a stroke. Starts off each game session."));
                limitWrapBending=GUILayout.Toggle(limitWrapBending,new GUIContent("Limit total bending","Stop after the brush has crossed this much total bending. Every downward and upward turn counts, so this can leave gaps across several grooves. Leave off to let brush size and the sharp-corner limit control its reach. Starts off each game session."));
                if(limitWrapBending)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(new GUIContent("Wrap bend limit: "+Mathf.RoundToInt(wrapBendDegrees)+"°", "How far the brush can turn while following connected faces. Higher values reach farther around curves; lower values stop sooner. The default is 135 degrees. Gaps and sharp folds still stop wrapping, and large curved impressions can stretch."));
                    if (GUILayout.Button(new GUIContent("Reset bend limit", "Return Wrap bend limit to its original 135 degrees. Your painted layers and selection stay unchanged."),GUILayout.Width(145)))wrapBendDegrees=DefaultWrapBendDegrees;
                    GUILayout.EndHorizontal();
                    wrapBendDegrees = PaintSliderTrack(wrapBendDegrees,30f,720f,theme);
                }
                GUILayout.BeginHorizontal();
                GUILayout.Label(new GUIContent("Sharpest corner to cross: "+Mathf.RoundToInt(wrapCornerDegrees)+"°", "The sharpest single corner the brush may cross. 90 degrees is a box corner; 180 is a surface folded flat back on itself. Lower it to stop at sharp edges. The default is 180 degrees. This still applies when Limit total bending is off."));
                if (GUILayout.Button(new GUIContent("Reset corner", "Return Sharpest corner to cross to its default 180 degrees. Your painted layers and selection stay unchanged."),GUILayout.Width(145)))wrapCornerDegrees=DefaultWrapCornerDegrees;
                GUILayout.EndHorizontal();
                wrapCornerDegrees = PaintSliderTrack(wrapCornerDegrees,30f,180f,theme);
                TexturePaintWrapTopology.MaximumCorner=wrapCornerDegrees*Mathf.Deg2Rad;
                GUILayout.BeginHorizontal();
                GUILayout.Label(new GUIContent("Seam join distance: "+seamJoinMillimetres.ToString("0.000",System.Globalization.CultureInfo.InvariantCulture)+" mm", "Allow this small mismatch when joining a pair of matching boundary edges, including seams between checked meshes. It does not join nearby points inside a surface. For tiny edges, the mismatch is also limited to one tenth of the shorter edge's length. Keep this small to avoid confusing separate edges; ambiguous or differently divided borders stay separate. The default is 0.020 mm."));
                if (GUILayout.Button(new GUIContent("Reset seam join", "Return Seam join distance to its default 0.020 mm. Your painted layers and selection stay unchanged."),GUILayout.Width(145)))seamJoinMillimetres=DefaultSeamJoinMillimetres;
                GUILayout.EndHorizontal();
                seamJoinMillimetres = PaintSliderTrack(seamJoinMillimetres,.001f,5f,theme); // By Grok (0.43.0): was up to 1 mm
                TexturePaintWrapTopology.SeamJoinDistance=seamJoinMillimetres/1000f;
            }
        }
        // By Claude (0.43.19): was 60 ms. Each rebuild makes 3-5 MB of short-lived
        // data; fewer rebuilds keep the game's memory from fragmenting as fast.
        private const int WrapPreviewIntervalMs=100;
        private void DrawWrappedBrushPreview(Camera camera,TexturePaintSurface.Hit hit,float size,bool mirrored)
        {
            if(!wrapSurface||surface==null||size<=0)return;
            WrapPreviewState state=mirrored?mirrorWrapPreview:directWrapPreview;
            Quaternion turn=Quaternion.AngleAxis(brushRotation,camera.transform.forward);
            Vector3 right=turn*camera.transform.right,up=turn*camera.transform.up;
            if(mirrored){right=TexturePaintSurface.ReflectDirection(right,MirrorNormal);up=TexturePaintSurface.ReflectDirection(up,MirrorNormal);}
            if (alternativeStampWrapping && CanFitImageStamp && !gesture && !Busy &&
                DrawStampFitHover(camera, surface, hit, size, right, up, mirrored: mirrored)) return;
            int now=Environment.TickCount,revision=surface.Surface.Revision;
            bool selectionChanged=state.Restricted!=restrict||(restrict&&!state.Selection.SetEquals(surface.SelectedFaces));
            // The marker describes the outline currently displayed. Pointer and
            // camera motion may leave that outline cached until the next rebuild;
            // new brush settings or another receiver must not reuse its meaning.
            bool configurationChanged=state.Mode!=ResolveWrapPreviewMode()||state.BendLimited!=limitWrapBending||state.BendLimit!=wrapBendDegrees||state.CornerLimit!=wrapCornerDegrees||state.SeamJoin!=seamJoinMillimetres||state.Aspect!=brushAspect||state.CursorRadius!=radius||state.Rotation!=brushRotation||state.Surface!=surface||state.Shape!=brushShape||state.Flipped!=brushFlipped||state.Revision!=revision||selectionChanged;
            bool changed=configurationChanged||state.Face!=hit.Face||state.Point!=hit.Point||state.Right!=right||state.Up!=up||Mathf.Abs(state.Radius-size)>1e-7f;
            // Only the visual contour is throttled; paint uses the exact hit.
            if(changed&&(state.Surface==null||selectionChanged||unchecked(now-state.UpdatedAt)>=WrapPreviewIntervalMs))
            {
                state.Mode=ResolveWrapPreviewMode();state.Surface=surface;state.Shape=brushShape;state.Flipped=brushFlipped;state.Revision=revision;state.Face=hit.Face;
                state.BendLimited=limitWrapBending;state.BendLimit=wrapBendDegrees;state.CornerLimit=wrapCornerDegrees;state.SeamJoin=seamJoinMillimetres;state.Aspect=brushAspect;state.Point=hit.Point;state.Right=right;state.Up=up;state.Radius=size;state.CursorRadius=radius;state.Rotation=brushRotation;state.UpdatedAt=now;state.Lines.Clear();
                state.HasResolvedMode=false;
                state.Restricted=restrict;state.Selection.Clear();if(restrict)state.Selection.UnionWith(surface.SelectedFaces);
                try{BuildWrappedPreview(state,TexturePaintWrapPatch.Create(surface,hit,size,right,up,EffectiveWrapMaximumBend,null,state.Mode,delegate(int f,Vector3 bary){return WrapReceiverVisible(surface,f,bary);}),size);}
                catch(InvalidOperationException){state.Lines.Clear();state.HasResolvedMode=false;}
                configurationChanged=false;
            }
            if(!mirrored && !configurationChanged && state.HasResolvedMode)cursorUsesExtraStretching=state.ResolvedMode==TexturePaintWrapMode.FlexibleImage;
            Color color=mirrored?mirrorColor:tool==1?Color.white:paintColor;
            var shift = WrappedCursorOffset(camera,surface,state.Point,mirrored);
            foreach(WrapLine line in state.Lines)DrawWorldLine(camera,line.A,line.B,color,shift);
        }
        private void DrawMultiWrappedBrushPreview(Camera camera, TexturePaintSurface owner,
            TexturePaintSurface.Hit hit, float size, bool mirrored = false)
        {
            if(!wrapSurface||owner==null||size<=0)return;
            Quaternion turn=Quaternion.AngleAxis(brushRotation,camera.transform.forward);
            Vector3 right=turn*camera.transform.right,up=turn*camera.transform.up;
            if (mirrored)
            {
                right = TexturePaintSurface.ReflectDirection(right, MirrorNormal);
                up = TexturePaintSurface.ReflectDirection(up, MirrorNormal);
            }
            if (alternativeStampWrapping && CanFitImageStamp && !gesture && !Busy)
            {
                try
                {
                    CollectMultiBlockers(camera);
                    if (DrawStampFitHover(camera, owner, hit, size, right, up, PrepareMultiWrapGeometry(), mirrored)) return;
                }
                catch (InvalidOperationException)
                {
                    (mirrored ? mirroredStampFitHover : directStampFitHover).Reset();
                }
            }
            WrapPreviewState state=mirrored?multiMirrorWrapPreview:multiWrapPreview;
            int now=Environment.TickCount,revision=17;
            unchecked
            {
                foreach(var part in multiViewTargets)
                {
                    revision=revision*397+part.Surface.GetHashCode();
                    revision=revision*397+(part.Surface.Surface==null?0:part.Surface.Surface.Revision);
                }
            }
            bool configurationChanged=state.Mode!=ResolveWrapPreviewMode()||state.Surface==null||state.Owner!=owner||state.Revision!=revision||state.Shape!=brushShape||
                state.Flipped!=brushFlipped||state.Aspect!=brushAspect||state.CursorRadius!=radius||state.Rotation!=brushRotation||state.BendLimited!=limitWrapBending||
                state.BendLimit!=wrapBendDegrees||state.CornerLimit!=wrapCornerDegrees||state.SeamJoin!=seamJoinMillimetres;
            bool changed=configurationChanged||state.Face!=hit.Face||state.Point!=hit.Point||state.Right!=right||state.Up!=up||state.Radius!=size;
            if(changed&&(state.Surface==null||unchecked(now-state.UpdatedAt)>=WrapPreviewIntervalMs))
            {
                state.HasResolvedMode=false;
                state.Mode=ResolveWrapPreviewMode();state.UpdatedAt=now;state.Lines.Clear();state.Surface=owner;state.Owner=owner;
                state.Revision=revision;state.Face=hit.Face;state.Point=hit.Point;state.Right=right;state.Up=up;state.Radius=size;state.CursorRadius=radius;state.Rotation=brushRotation;
                state.Shape=brushShape;state.Flipped=brushFlipped;state.Aspect=brushAspect;state.BendLimited=limitWrapBending;
                state.BendLimit=wrapBendDegrees;state.CornerLimit=wrapCornerDegrees;state.SeamJoin=seamJoinMillimetres;
                try
                {
                    TexturePaintSurface geometry;TexturePaintWrapPatch patch;
                    if(TryBuildSharedWrap(camera,owner,hit,size,right,up,EffectiveWrapMaximumBend,out geometry,out patch))
                    {
                        state.Surface=geometry;
                        BuildWrappedPreview(state,patch,size,geometry);
                    }
                }
                catch(InvalidOperationException){state.Lines.Clear();state.HasResolvedMode=false;}
                configurationChanged=false;
            }
            if(!mirrored && !configurationChanged && state.HasResolvedMode)cursorUsesExtraStretching=state.ResolvedMode==TexturePaintWrapMode.FlexibleImage;
            Color color=mirrored?mirrorColor:tool==1?Color.white:WorldBrushColor;
            var shift = WrappedCursorOffset(camera,owner,state.Point,mirrored);
            foreach(WrapLine line in state.Lines)DrawWorldLine(camera,line.A,line.B,color,shift);
        }
        private void BuildWrappedPreview(WrapPreviewState state,ITexturePaintWrapMap patch,float size,TexturePaintSurface previewSurface=null)
        {
            state.ResolvedMode=patch.Mode;state.HasResolvedMode=true;
            TexturePaintSurface geometry=previewSurface??surface;
            if(patch.Mode==TexturePaintWrapMode.DistanceRound)
            { BuildMetricPreview(state,patch,size,geometry,previewSurface!=null,false);return; }
            var contour=new List<WrapContour>();
            if(brushShape==null)
            {
                Vector2 last=new Vector2(size,0);
                for(int i=1;i<=48;i++){float angle=i*Mathf.PI*2/48;Vector2 next=new Vector2(Mathf.Cos(angle),Mathf.Sin(angle))*size;contour.Add(new WrapContour{A=last,B=next});last=next;}
            }
            else
            {
                // This outline is intentionally coarse and bounded. The image
                // itself is still sampled at full quality when paint is applied.
                const int cells=24;float step=2f/cells;var values=new float[cells+1,cells+1];
                for(int y=0;y<=cells;y++)for(int x=0;x<=cells;x++)values[x,y]=brushShape.Sample(-1+x*step,-1+y*step)-.2f;
                var crossings=new Vector2[4];
                for(int y=0;y<cells;y++)for(int x=0;x<cells;x++)
                {
                    Vector2 a=new Vector2(-1+x*step,-1+y*step),b=a+new Vector2(step,0),c=a+new Vector2(step,step),d=a+new Vector2(0,step);
                    int n=0;ContourCross(a,b,values[x,y],values[x+1,y],crossings,ref n);ContourCross(b,c,values[x+1,y],values[x+1,y+1],crossings,ref n);
                    ContourCross(c,d,values[x+1,y+1],values[x,y+1],crossings,ref n);ContourCross(d,a,values[x,y+1],values[x,y],crossings,ref n);
                    for(int j=0;j+1<n;j+=2)contour.Add(new WrapContour{A=crossings[j]*size,B=crossings[j+1]*size});
                }
                // A fully dark image also needs its outside boundary.
                for(int i=0;i<cells;i++)
                {
                    float at=-1+i*step,mid=at+step*.5f;
                    if(brushShape.Sample(mid,-1)>.2f)contour.Add(new WrapContour{A=new Vector2(at,-1)*size,B=new Vector2(at+step,-1)*size});
                    if(brushShape.Sample(mid,1)>.2f)contour.Add(new WrapContour{A=new Vector2(at,1)*size,B=new Vector2(at+step,1)*size});
                    if(brushShape.Sample(-1,mid)>.2f)contour.Add(new WrapContour{A=new Vector2(-1,at)*size,B=new Vector2(-1,at+step)*size});
                    if(brushShape.Sample(1,mid)>.2f)contour.Add(new WrapContour{A=new Vector2(1,at)*size,B=new Vector2(1,at+step)*size});
                }
                if(brushFlipped)
                    for(int i=0;i<contour.Count;i++)
                        contour[i]=new WrapContour{A=new Vector2(-contour[i].A.x,contour[i].A.y),B=new Vector2(-contour[i].B.x,contour[i].B.y)};
            }
            if(patch.Mode==TexturePaintWrapMode.FlexibleImage)
            {
                var curved=new List<WrapContour>();
                foreach(WrapContour line in contour)
                {
                    Vector2 from=Vector2.Scale(line.A,new Vector2(Mathf.Min(1f,brushAspect),Mathf.Min(1f,1f/brushAspect)));
                    Vector2 to=Vector2.Scale(line.B,new Vector2(Mathf.Min(1f,brushAspect),Mathf.Min(1f,1f/brushAspect)));
                    Vector2 previous=UndoFlexibleChart(from,patch,size);
                    for(int i=1;i<=4;i++)
                    {Vector2 next=UndoFlexibleChart(Vector2.Lerp(from,to,i/4f),patch,size);curved.Add(new WrapContour{A=previous,B=next});previous=next;}
                }
                contour=curved;
                BuildMetricPreview(state,patch,size,geometry,previewSurface!=null,true);
            }
            foreach(int face in patch.Faces)
            {
                bool restricted=previewSurface==null?restrict:geometry.Restrict;
                if(restricted&&!geometry.SelectedFaces.Contains(geometry.SourceFaces==null?face:geometry.SourceFaces[face]))continue;
                Vector2 a,b,c;patch.TryGetTriangle(face,out a,out b,out c);int at=face*3;
                Vector3 wa=geometry.Positions[geometry.Triangles[at]],wb=geometry.Positions[geometry.Triangles[at+1]],wc=geometry.Positions[geometry.Triangles[at+2]];
                foreach(WrapContour line in contour)
                {
                    Vector2 from=patch.Mode==TexturePaintWrapMode.FlexibleImage?line.A:Vector2.Scale(line.A,new Vector2(Mathf.Min(1f,brushAspect),Mathf.Min(1f,1f/brushAspect)));
                    Vector2 to=patch.Mode==TexturePaintWrapMode.FlexibleImage?line.B:Vector2.Scale(line.B,new Vector2(Mathf.Min(1f,brushAspect),Mathf.Min(1f,1f/brushAspect)));
                    Vector3 p,q;if(!TexturePaintWrapGeometry.ClipLineToTriangle(from,to,a,b,c,out p,out q))continue;
                    if((patch.Mode==TexturePaintWrapMode.FlexibleImage || (patch is TexturePaintWrapPatch && ((TexturePaintWrapPatch)patch).IsFittedStamp))&&!PreviewInsideReach(patch,face,(p+q)*.5f,wa,wb,wc,state.Point,size*1.414214f))continue;
                    state.Lines.Add(new WrapLine{A=wa*p.x+wb*p.y+wc*p.z,B=wa*q.x+wb*q.y+wc*q.z});
                    if(state.Lines.Count>=4096)return;
                }
            }
        }
        private static void ContourCross(Vector2 a,Vector2 b,float av,float bv,Vector2[] output,ref int count)
        {if((av>=0)!=(bv>=0))output[count++]=Vector2.Lerp(a,b,av/(av-bv));}
    }

}
