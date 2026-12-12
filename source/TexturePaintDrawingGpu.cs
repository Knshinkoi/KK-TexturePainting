using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class DrawingBatch
        {
            internal GpuPaintTarget Target;
            internal TexturePaintGpuNative.Triangle[] Triangles;
            internal TexturePaintGpuNative.Parameters Brush;
            internal int Sequence;
            internal TexturePaintWrapPatch Stamp;
            internal DrawingBatch Primary;
            internal int SubmittedFaces;
        }

        private IEnumerable<int> PrepareDrawing(DrawingSession state)
        {
            if (state.Group)
            {
                if (!PrepareMultiGpu(state.Wrap, requireLining:state.LiningMaximum>0, guided:state)) throw new NotSupportedException(gpuFallback);
                state.Targets.AddRange(multiGpuStrokeTargets);
            }
            else
            {
                if (!TryPrepareGpu(state.Linked, state.Main, state.Companion, state.Wrap, requireLining:state.LiningMaximum>0)) throw new NotSupportedException(gpuFallback);
                state.Targets.Add(gpuMain);
                if (state.Linked) state.Targets.Add(gpuLinked);
            }
            if (state.Mode == DrawMode.Bucket)
                foreach (int wait in PrepareBucket(state)) yield return wait;
            if (state.Group)
            {
                float start = Time.realtimeSinceStartup;
                while (!BeginReadyMultiGpuTargets())
                {
                    if (Time.realtimeSinceStartup - start > 10) throw new TimeoutException("GPU drawing setup timed out.");
                    yield return 0;
                }
            }
            else
            {
                foreach (int wait in WaitGpuReady()) yield return wait;
                if (!gpuStroke) throw new NotSupportedException(gpuFallback);
            }
        }

        private int DrawingChannels(DrawingSession state, GpuPaintTarget item)
        {
            return (state.Group ? MultiPaintsMainColor && !PaintingMask : item == gpuLinked) ? 7 : ChannelBits;
        }

        // Grow GPU candidates only when needed. A smaller preview reuses
        // their UV bounds and the same chart, including across joined meshes.
        private void BuildDrawingBatches(DrawingSession state, float reach)
        {
            state.Batches.Clear();
            state.Reach = Mathf.Max(32, reach*1.25f);
            for (int i=0; i<state.Samples.Count; ++i)
            {
                var origin = state.Samples[i];
                origin.Radius = state.Reach*state.Units;
                bool projected = !state.Canvas && !state.Wrap;
                Vector3 forward = state.Canvas ? Vector3.zero : state.Camera.transform.forward;
                if (i != 0 && !state.Canvas) forward = TexturePaintSurface.ReflectDirection(forward,MirrorNormal);
                if (projected && state.Depth>0)
                {
                    var offset = (origin.Hit.Point-origin.View)/state.Depth;
                    origin.Right -= forward*Vector3.Dot(offset,origin.Right);
                    origin.Up -= forward*Vector3.Dot(offset,origin.Up);
                }
                MultiWrapGeometry.PreparedPatch joined=null;
                if (!state.LiningOnly && state.Group && state.Wrap && !state.GroupCharts.TryGetValue(i,out joined))
                {
                    var book=multiGpuBook.WrapGeometry;
                    TexturePaintSurface.Hit combined;
                    if (!book.TryGetCombinedHit(origin.OwnerSurface,origin.Hit,out combined)) continue;
                    var patch=TexturePaintWrapPatch.CreateDrawing(book.Geometry,combined,origin.Right,origin.Up,
                        forward,origin.View,state.Depth,EffectiveWrapMaximumBend,book.Topology,state.Stretch);
                    joined=new MultiWrapGeometry.PreparedPatch(book,patch,book.ComponentFor(origin.OwnerSurface,origin.Hit.Face),combined.Point);
                    state.GroupCharts.Add(i,joined);
                }
                foreach (var item in state.Targets)
                {
                    var sample = origin;
                    var mesh = item == gpuLinked ? state.Companion : state.Main;
                    if (item == gpuLinked && !state.Canvas && !state.Group)
                    {
                        var ray = new Ray(sample.Hit.Point+sample.Hit.Normal*.0005f,-sample.Hit.Normal);
                        if (!mesh.Raycast(ray,out sample.Hit)) continue;
                    }
                    // The outside anchors the shape but must never receive a
                    // batch in this mode, even if the lining ends mid-garment.
                    if (state.LiningOnly)
                    {
                        AppendDrawingLining(state,i,item,sample,mesh,forward,projected,null);
                        continue;
                    }
                    TexturePaintGpuNative.Triangle[] faces;
                    TexturePaintWrapPatch map=joined==null ? null : joined.Patch;
                    if (state.Group && projected)
                        faces = multiGpuBook.ProjectedDrawing(item.Document,sample.Hit,sample.Radius,sample.Right,sample.Up,
                            state.Tip,sample.View,state.Depth);
                    else if (state.Group)
                        faces = multiGpuBook.Dab(item.Document,sample.Hit,sample.Radius,sample.Right,sample.Up,
                            state.Tip,sample.View,joined);
                    else
                    {
                        int key=i*2+(item==gpuLinked ? 1 : 0);
                        if (state.Wrap && !state.Charts.TryGetValue(key,out map))
                        {
                            map=TexturePaintWrapPatch.CreateDrawing(mesh,sample.Hit,sample.Right,sample.Up,
                                forward,sample.View,state.Depth,EffectiveWrapMaximumBend,mesh.GetWrapTopology(),state.Stretch);
                            state.Charts.Add(key,map);
                        }
                        faces = projected ? TexturePaintProjectionChart.Project(mesh,item.Document,sample.Hit,sample.Radius,
                            sample.Right,sample.Up,state.Tip,state.Depth) :
                            mesh.PrepareGpuDab(sample.Hit,sample.Radius,sample.Right,sample.Up,item.Document.Width,
                            item.Document.Height,state.Tip,state.Wrap,EffectiveWrapMaximumBend,map);
                    }
                    var primary=faces.Length==0 ? null : AddDrawingBatch(state,item,sample,mesh,faces,forward,projected,map);
                    AppendDrawingLining(state,i,item,sample,mesh,forward,projected,primary);
                }
            }
        }

        private DrawingBatch AddDrawingBatch(DrawingSession state, GpuPaintTarget item, PaintSample sample,
            TexturePaintSurface mesh, TexturePaintGpuNative.Triangle[] faces, Vector3 forward,
            bool projected, TexturePaintWrapPatch map, DrawingBatch primary=null)
        {
            if (state.Tip!=null)
            {
                // Store log2 footprint at a one-pixel radius. The shader
                // adjusts it as the pen pressure or stamp size changes.
                float scale=state.Tip.Side/(2*state.Units);
                for (int j=0;j<faces.Length;j++)
                {
                    var t=faces[j];
                    Vector2 u=t.Ub-t.Ua, v=t.Uc-t.Ua, b=t.Pb-t.Pa, c=t.Pc-t.Pa;
                    float dx=(b*v.y-c*u.y).magnitude/item.Document.Width;
                    float dy=(c*u.x-b*v.x).magnitude/item.Document.Height;
                    float footprint=Mathf.Max(dx,dy)*scale/Mathf.Abs(t.Det);
                    faces[j].ShapeLod=Mathf.Log(Mathf.Max(1e-8f,footprint),2f);
                }
            }
            uint flags = state.Group ? 128u : item.ForeignBlockers && !state.Canvas ? TexturePaintGpuNative.ForeignBlockersFlag : 0u;
            var p = GpuBrushParameters(item,faces.Length,sample,state.Group ? WorldBrushColor : paintColor,
                DrawingChannels(state,item),state.Filled || state.Stretch ? 1f : flow,opacity,softness,StrokeErases,false,state.Tip,state.Wrap,
                state.Group ? item.Repeat : mesh.Repeat,state.Tip != null && (state.Group && MultiPaintsMainColor ?
                GroupBrushHasColors : UsesOriginalBrushColors),flags,null,Vector3.zero);
            p.VisibilityTolerance = Mathf.Max(.000015f,radius*state.Units*.001f);
            if (projected && state.Depth>0) p.Normal=forward;
            if (sample.Lining != null) SetDrawingLining(ref p, sample.Lining, state.Group, primary!=null);
            var batch=new DrawingBatch { Target=item, Triangles=faces, Brush=p, Primary=primary,
                Stamp=state.Stretch ? map : null };
            state.Batches.Add(batch);
            return batch;
        }

        // Keep the original order for overlapping UVs. The native queue
        // copies the submitted prefix, so one buffer serves the whole drag.
        private static int StampTriangles(DrawingBatch batch,TexturePaintGpuNative.Drawing shape,
            ref TexturePaintGpuNative.Triangle[] buffer)
        {
            var chart=batch.Stamp;
            chart.ReachStamp(shape.End,shape.UnitsPerPixel,shape.Angle,shape.Spacing<=0);
            var faces=batch.Triangles;
            if (buffer==null || buffer.Length<faces.Length) buffer=new TexturePaintGpuNative.Triangle[faces.Length];
            int count=0;
            // Pad0 is the one-based scene face. Joined wrap charts and the
            // GPU scene concatenate receivers in the same order, before blockers.
            for (int j=0;j<faces.Length;j++)
                if (chart.StampReachedFace((int)faces[j].Pad0-1)) buffer[count++]=faces[j];
            return count;
        }

        private IEnumerable<int> DrawShapes(DrawingSession state)
        {
            foreach (int wait in PrepareDrawing(state)) yield return wait;
            foreach (var item in state.Targets)
                foreach (int wait in PrepareGpuShape(item,state.Tip)) yield return wait;
            TexturePaintGpuNative.Triangle[] stampBuffer=null;
            int last = -1;
            while (true)
            {
                int revision = state.Revision;
                if (revision != last)
                {
                    // Let the render thread consume the last preview before
                    // replacing it. Coalesce motion instead of replaying a backlog.
                    bool waiting=false;
                    foreach (var b in state.Batches)
                    {
                        var status=TexturePaintGpuNative.Status(b.Target.Id);
                        if (status.Failed!=0) throw new InvalidOperationException(TexturePaintGpuNative.Error(b.Target.Id));
                        if (status.CompletedSequence < b.Sequence) waiting=true;
                    }
                    if (waiting) { yield return 0; continue; }
                    Vector2 end = state.End-state.Start, bend = state.Bend-state.Start;
                    end.y = -end.y; bend.y = -bend.y;
                    bool area=state.Filled || state.Stretch;
                    float response = Mathf.Lerp(area ? PenPressure.MinimumOpacity : PenPressure.MinimumSize,
                        1f,PenPressure.Shaped(state.Pressure));
                    float penRadius = Mathf.Max(.1f,radius*response);
                    if (state.Stretch)
                    {
                        bend=state.StampFraction;
                        penRadius=Mathf.Min(Mathf.Max(.5f,Mathf.Abs(end.x))/bend.x,Mathf.Max(.5f,Mathf.Abs(end.y))/bend.y);
                    }
                    else if (state.Filled) penRadius=Mathf.Max(.5f,.5f*Mathf.Min(Mathf.Abs(end.x),Mathf.Abs(end.y)));
                    // The bend handle is the midpoint on the quadratic, not its
                    // control point. Bound the curve by the offset from its chord.
                    float reach = end.magnitude + (state.Mode==DrawMode.Curve ? (bend-.5f*end).magnitude : 0) +
                        (area ? 0f : penRadius*1.5f)+2;
                    if (reach > state.Reach) BuildDrawingBatches(state,reach);
                    if (last < 0 && state.LiningOnly && !state.LiningFound) NoteLiningMiss();
                    var shape = new TexturePaintGpuNative.Drawing {
                        // The native API accepts only Line through Ellipse. A single
                        // brush stamp uses the rectangle's extent and fill code 2.
                        End=end, Bend=bend, Kind=(float)(state.Stretch ? DrawMode.Rectangle : state.Mode),
                        Filled=state.Stretch ? 2 : state.Filled ? 1 : 0,
                        PenRadius=penRadius, UnitsPerPixel=state.Units,
                        Spacing=state.Tip == null ? 0 : penRadius*2*imageSpacing,
                        Angle=brushRotation*Mathf.Deg2Rad, ProjectionDepth=state.Wrap ? 0 : state.Depth,
                        Aspect=!area && state.Tip == null ? brushAspect : 1
                    };
                    if (last >= 0)
                    {
                        foreach (var item in state.Targets)
                        {
                            int result;
                            while ((result=TexturePaintGpuNative.RewindDrawing(item.Id,item.Stroke)) == -2) yield return 0;
                            TexturePaintGpuNative.Check(item.Id,result);
                        }
                    }
                    foreach (var batch in state.Batches)
                    {
                        int result;
                        var brush=batch.Brush;
                        var triangles=batch.Triangles;
                        batch.SubmittedFaces=triangles.Length;
                        if (batch.Stamp!=null)
                        {
                            batch.SubmittedFaces=StampTriangles(batch,shape,ref stampBuffer);
                            if (batch.SubmittedFaces==0) continue;
                            triangles=stampBuffer;
                            brush.TriangleCount=(uint)batch.SubmittedFaces;
                            if (batch.Primary!=null && batch.Primary.SubmittedFaces==0)
                                brush.Flags &= ~TexturePaintGpuNative.LiningSharesPrimaryFlag;
                        }
                        if (area) brush.Opacity*=response;
                        while ((result=TexturePaintGpuNative.DrawShape(batch.Target.Id,triangles,ref brush,ref shape)) == -2) yield return 0;
                        batch.Sequence=TexturePaintGpuNative.Check(batch.Target.Id,result);
                        gpuSubmitted=true;
                    }
                    GL.IssuePluginEvent(gpuRenderCallback,1);
                    last = revision;
                }
                if (state.Done && last == state.Revision) yield break;
                yield return 0;
            }
        }
    }
}
